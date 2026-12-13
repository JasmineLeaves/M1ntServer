"""Read native UE registration metadata from an NTE PE without executing it.

This produces evidence, not a runtime net-cache dump. Function registration
order and PE addresses MUST NOT be used as RPC indices or replication handles.
"""
import argparse
import hashlib
import json
import mmap
from pathlib import Path
import re
import struct


ANCHORS = [
    'Server_Heartbeat', 'Client_HeartbeatResponse', 'Client_InitialRPCsFinished',
    'ServerPlayerRename', 'ServerRequestActorItems', 'ServerSetLockDirectionType',
    'ServerAcknowledgePossession', 'ClientRestart', 'ClientRetryClientRestart',
    'ClientSetHUD', 'ServerMovePacked', 'ClientDataLayerRPC',
    'ClientReliableQuestInfo', 'ClientReliableSubmittedQuest',
    'SendReplicatedObjectPropertyArrayToClient', 'Client_SetCharacterItems',
]


class PeImage:
    def __init__(self, data):
        self.data = data
        if data[:2] != b'MZ':
            raise ValueError('Expected a PE executable')
        pe = self.u32(60)
        if data[pe:pe + 4] != b'PE\0\0':
            raise ValueError('Invalid PE signature')
        machine, count = struct.unpack_from('<HH', data, pe + 4)
        optional_size = self.u16(pe + 20)
        optional = pe + 24
        if machine != 0x8664 or self.u16(optional) != 0x20B:
            raise ValueError('This extractor requires an AMD64 PE32+ executable')
        self.base = self.u64(optional + 24)
        self.pe_offset = pe
        self.timestamp = self.u32(pe + 8)
        self.image_size = self.u32(optional + 56)
        self.relocation_rva, self.relocation_size = struct.unpack_from('<II', data, optional + 112 + 5 * 8)
        self.sections = []
        for i in range(count):
            offset = optional + optional_size + 40 * i
            virtual_size, rva, size, raw = struct.unpack_from('<IIII', data, offset + 8)
            if raw > len(data) or size > len(data) - raw:
                raise ValueError('Section lies outside the input file')
            self.sections.append((rva, virtual_size, raw, size, self.u32(offset + 36)))

    def u16(self, offset):
        return struct.unpack_from('<H', self.data, offset)[0]

    def u32(self, offset):
        return struct.unpack_from('<I', self.data, offset)[0]

    def u64(self, offset):
        return struct.unpack_from('<Q', self.data, offset)[0]

    def offset(self, va, size=1):
        rva = va - self.base
        for section_rva, _, raw, raw_size, _ in self.sections:
            delta = rva - section_rva
            if 0 <= delta <= raw_size - size:
                return raw + delta
        raise ValueError('Address has no file-backed bytes')

    def va(self, offset):
        for rva, _, raw, size, _ in self.sections:
            if raw <= offset < raw + size:
                return self.base + rva + offset - raw
        raise ValueError('Offset is outside mapped sections')

    def executable(self, va):
        rva = va - self.base
        return any(start <= rva < start + max(virtual, size) and flags & 0x20000000
                   for start, virtual, _, size, flags in self.sections)

    def name(self, va, wide=False):
        try:
            start = self.offset(va)
            if wide:
                chars = []
                for i in range(160):
                    value = self.u16(start + 2 * i)
                    if value == 0:
                        return ''.join(chars) if chars else None
                    if not 32 <= value < 127:
                        return None
                    chars.append(chr(value))
                return None
            end = self.data.find(b'\0', start, min(start + 192, len(self.data)))
            if end <= start:
                return None
            raw = self.data[start:end]
            return raw.decode('ascii') if all(32 <= value < 127 for value in raw) else None
        except (ValueError, struct.error):
            return None

    def references(self, va):
        pattern = struct.pack('<Q', va)
        start = 0
        while True:
            found = self.data.find(pattern, start)
            if found < 0:
                return
            yield found
            start = found + 8

    def function_params(self, offset):
        try:
            owner = self.u64(offset)
            name = self.name(self.u64(offset + 16))
            counts = self.u64(offset + 32)
            flags = self.u32(offset + 40)
            if not self.executable(owner) or not name or not re.fullmatch(r'[A-Za-z_][A-Za-z_0-9]*', name):
                return None
            if counts >> 32 != 0x45 or not flags:
                return None
            count = counts & 0xFFFF
            if count > 1024:
                return None
            properties = []
            pointer = self.u64(offset + 24)
            if count:
                array = self.offset(pointer, 8 * count)
                for index in range(count):
                    prop = self.property_params(self.u64(array + 8 * index))
                    if prop is None:
                        return None
                    properties.append(prop)
            direction = 'server' if flags & 0x00200000 else 'client' if flags & 0x01000000 else 'multicast' if flags & 0x4000 else None
            return {
                'name': name, 'owner_constructor_va': hex(owner),
                'metadata_va': hex(self.va(offset)), 'flags': hex(flags),
                'is_net': bool(flags & 0x40), 'direction': direction,
                'parameter_size': (counts >> 16) & 0xFFFF,
                'registered_properties': properties,
                'rpc_index': None,
            }
        except (ValueError, struct.error):
            return None

    def property_params(self, va):
        try:
            offset = self.offset(va, 56)
            name = self.name(self.u64(offset))
            flags, generated = self.u64(offset + 16), self.u64(offset + 24)
            tag = generated & 0xFFFFFFFF
            if not name or generated >> 32 != 0x45 or tag >= 0x100:
                return None
            result = {'name': name, 'metadata_va': hex(va), 'flags': hex(flags),
                      'type_tag': hex(tag), 'is_parameter': bool(flags & 0x80),
                      'replication_handle': None}
            # This build stores bitfield booleans through setter callbacks, not a scalar offset.
            if tag & 0x3F == 12:
                callback = self.u64(offset + 56)
                result['setter_va'] = hex(callback)
                try:
                    body = self.offset(callback, 32)
                    result['setter_file_prefix_all_zero'] = not any(self.data[body:body + 32])
                except ValueError:
                    result['setter_file_prefix_all_zero'] = None
            else:
                result['member_offset_candidate'] = self.u16(offset + 50)
            return result
        except (ValueError, struct.error):
            return None

    def class_registration(self, constructor):
        for hit in self.references(constructor):
            try:
                static = self.u64(hit + 8)
                name = self.name(self.u64(hit + 16), wide=True)
                if self.executable(static) and name and re.fullmatch(r'[AU][A-Za-z_0-9]+', name):
                    return {'name': name, 'static_class_va': hex(static),
                            'registration_va': hex(self.va(hit))}
            except (ValueError, struct.error):
                continue
        return None


def inspect(path):
    with path.open('rb') as source:
        digest = hashlib.file_digest(source, 'sha256').hexdigest()
    with path.open('rb') as source, mmap.mmap(source.fileno(), 0, access=mmap.ACCESS_READ) as data:
        image = PeImage(data)
        owners = set()
        missing = []
        for anchor in ANCHORS:
            position = data.find((anchor + '\0').encode('ascii'))
            if position < 0:
                missing.append(anchor)
                continue
            for reference in image.references(image.va(position)):
                record = image.function_params(reference - 16)
                if record and record['name'] == anchor and record['is_net']:
                    owners.add(int(record['owner_constructor_va'], 16))
        classes = []
        for owner in sorted(owners):
            functions = []
            for hit in image.references(owner):
                record = image.function_params(hit)
                if record:
                    functions.append(record)
            by_address = {record['metadata_va']: record for record in functions}
            functions = sorted(by_address.values(), key=lambda record: record['name'])
            registration = image.class_registration(owner)
            selected = [record for record in functions if record['name'] in ANCHORS]
            classes.append({
                'registration': registration, 'constructor_va': hex(owner),
                'registered_function_count': len(functions),
                'net_function_count': sum(record['is_net'] for record in functions),
                'selected_functions': selected,
                'maximum_net_index': None,
            })
        return {
            'format': 'nte-static-registration-evidence-v1',
            'input': str(path.resolve()), 'sha256': digest, 'size': len(data),
            'image_base': hex(image.base), 'classes': classes, 'missing_anchors': missing,
            'runtime_profile_ready': False,
            'unresolved': [
                'Runtime FClassNetCache indices and inclusive maximum indices are not stored here.',
                'Static registration order must not be substituted for runtime RPC indices.',
                'Replication handles require an independently validated layout / reflection snapshot.',
                'GameSDK serialization fields and client network version are not inferred from names.',
            ],
        }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('client', type=Path)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    if args.output.resolve() == args.client.resolve():
        parser.error('Output must not overwrite the client')
    report = inspect(args.client)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')
    print(f"[STATIC] Client {report['sha256'][:12]}: {len(report['classes'])} class registrations")
    for row in report['classes']:
        registration = row['registration']
        name = registration['name'] if registration else row['constructor_va']
        print(f"  {name}: {row['net_function_count']} native network declarations; runtime indices unresolved")
    print(f'[EVIDENCE] {args.output.resolve()}')
    print('[PROFILE] Not activated: wire indices / replication handles remain unresolved')


if __name__ == '__main__':
    main()
