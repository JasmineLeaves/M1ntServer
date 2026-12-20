"""Independent Python reader/writer for the supplied fadia-rs wire profile.

Used only by loopback regressions; no client files, keys or processes are accessed.
"""
import json
import math
import socket
import struct
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CURRENT_EVIDENCE = ROOT / 'docs/protocol-update/2026-12-19/sdk-network-evidence.json'
CURRENT_CHARACTER_SCHEMA = ROOT / 'docs/protocol-update/2026-12-19/character-item-evidence.json'


def load_current_profile(variant='Player_019_Mint', evidence_path=CURRENT_EVIDENCE):
    """Load the 1.6.5 SDK evidence into LAYOUTS and return (release, network_version, rpc_map)."""
    evidence = json.loads(Path(evidence_path).read_bytes())
    maxima = {key: limit for key, limit, _ in evidence['bounds']}
    suffix = f'.{variant}_C' if variant else None
    all_keys = {row[0] for row in evidence['fields']} | set(maxima)
    for key in all_keys:
        name, _, class_path = key.partition('@')
        if class_path:
            if name == 'HTPlayerCharacter' and suffix and not class_path.endswith(suffix):
                continue
            if name == 'WeaponBase' and not class_path.endswith('.Weapon_Player_Mint_2_C'):
                continue
        fields = {handle: (field, kind) for layout, field, handle, kind, index, *_ in evidence['fields']
                  if layout == key and not index}
        LAYOUTS[name] = (0 if name == 'GameplayAbilitySpec' else maxima[key], fields)
    if Path(evidence_path).resolve() == CURRENT_EVIDENCE.resolve():
        gameplay_path = ROOT / 'docs/protocol-update/2026-12-19/gameplay-rpc-evidence.json'
        if gameplay_path.is_file():
            gp = json.loads(gameplay_path.read_bytes())
            for layout, field, handle, kind, index, *_ in gp.get('fields', []):
                if index or not handle:
                    continue
                name, _, class_path = layout.partition('@')
                if class_path:
                    if name == 'HTPlayerCharacter' and suffix and not class_path.endswith(suffix):
                        continue
                    if name == 'WeaponBase' and not class_path.endswith('.Weapon_Player_Mint_2_C'):
                        continue
                if name in LAYOUTS:
                    LAYOUTS[name][1][handle] = (field, kind)
        rep_path = ROOT / 'docs/protocol-update/2026-12-19/replication-layout-evidence.json'
        if rep_path.is_file():
            rep = json.loads(rep_path.read_bytes())
            attr_fields = dict(LAYOUTS.get('HTAttributeSet', (0, {}))[1])
            for row in rep['attribute_fields']:
                attr_fields.setdefault(row['rep_layout_handle'], (row['field'], row['kind']))
            if 'HTAttributeSet' in LAYOUTS:
                LAYOUTS['HTAttributeSet'] = (LAYOUTS['HTAttributeSet'][0], attr_fields)
            for row in rep.get('field_bindings', []):
                if row['layout'] in LAYOUTS and row['kind']:
                    LAYOUTS[row['layout']][1][row['rep_layout_handle']] = (row['field'], row['kind'])
    rpcs = {name: index for name, _, index, *_ in evidence['rpcs']}
    return evidence['release'], evidence['network_version'], rpcs


def decode_inventory_payload(bits):
    """Unwrap 1.6.5 ClientInventoryNotifyMessage TArray<uint8> ItemPayload (v3 + MemCrc32)."""
    length = bits.read(16)
    raw = bytes(bits.read(8) for _ in range(length))
    if len(raw) < 10 or len(raw) > 65534:
        raise ValueError(f'Invalid 1.6.5 ItemPayload length: {len(raw)}')
    version, compressed, bit_count, expected_crc = struct.unpack_from('<BBiI', raw, 0)
    if version != 3 or compressed != 0:
        raise ValueError(f'Unsupported 1.6.5 ItemPayload header: version={version}, compressed={compressed}')
    body = raw[10:]
    if len(body) != (bit_count + 7) // 8:
        raise ValueError(f'ItemPayload body length {len(body)} disagrees with bit_count {bit_count}')
    actual_crc = zlib.crc32(body, bit_count & 0xFFFFFFFF) & 0xFFFFFFFF
    if actual_crc != expected_crc:
        raise ValueError(f'ItemPayload CRC mismatch: expected {expected_crc:#x}, got {actual_crc:#x}')
    return Bits(body, bit_count)


class Bits:
    def __init__(self, data=b'', length=None):
        self.data = bytearray(data)
        self.length = len(data) * 8 if length is None else length
        self.pos = 0

    def read(self, count):
        if not 0 <= count <= self.length - self.pos:
            raise ValueError('truncated bits')
        value = 0
        for i in range(count):
            value |= ((self.data[self.pos // 8] >> (self.pos % 8)) & 1) << i
            self.pos += 1
        return value

    def write(self, count, value):
        for i in range(count):
            if self.length % 8 == 0:
                self.data.append(0)
            if value >> i & 1:
                self.data[self.length // 8] |= 1 << (self.length % 8)
            self.length += 1
        return self

    def packed(self, value=None):
        if value is not None:
            while True:
                next_value = value >> 7
                self.write(1, bool(next_value)).write(7, value & 127)
                value = next_value
                if not value:
                    return self
        result = shift = 0
        while True:
            more = self.read(1)
            result |= self.read(7) << shift
            shift += 7
            if not more:
                return result
            if shift > 32:
                raise ValueError('overflow')

    def compressed(self, maximum, value=None):
        mask = 1
        current = 0
        while current + mask < maximum:
            bit = bool(value & mask) if value is not None else self.read(1)
            if value is not None:
                self.write(1, bit)
            if bit:
                current |= mask
            mask <<= 1
        return self if value is not None else current

    def raw(self, count):
        result = Bits()
        for _ in range(count):
            result.write(1, self.read(1))
        return result

    def append(self, other):
        source = Bits(other.data, other.length)
        for _ in range(source.length):
            self.write(1, source.read(1))
        return self

    def string(self, value=None):
        if value is not None:
            data = value.encode()
            self.write(32, len(data) + 1)
            for byte in data + b'\0':
                self.write(8, byte)
            return self
        size = self.read(32)
        if size & 0x80000000:
            size = (1 << 32) - size
            return bytes(self.read(8) for _ in range(size * 2)).decode('utf-16-be')
        return bytes(self.read(8) for _ in range(size))[:-1].decode('utf-8')

    def name(self, value=None):
        if value is not None:
            if isinstance(value, int):
                self.write(1, 1).packed(value)
            else:
                self.write(1, 0).string(value).write(32, 0)
            return self
        if self.read(1):
            return self.packed()
        result = self.string()
        self.read(32)
        return result

    def f64(self):
        return struct.unpack('<d', self.read(64).to_bytes(8, 'little'))[0]

    def vector(self, packed=False, scale=10):
        if not packed:
            return tuple(self.f64() for _ in range(3))
        header = self.read(7)
        count, scaled = header & 63, header >> 6
        if not count:
            if scaled:
                return self.vector()
            return tuple(struct.unpack('<f', self.read(32).to_bytes(4, 'little'))[0] for _ in range(3))
        values = [self.read(count) for _ in range(3)]
        return tuple(((v ^ (1 << (count - 1))) - (1 << (count - 1))) / (scale if scaled else 1) for v in values)

    def terminated(self, double=False):
        result = Bits(self.data, self.length)
        if double:
            result.write(1, 1)
        return bytes(result.write(1, 1).data)

    @classmethod
    def unterminate(cls, data, double=False):
        if not data or not data[-1]:
            raise ValueError('unterminated packet')
        return cls(data, (len(data) - 1) * 8 + data[-1].bit_length() - 1 - int(double))


def flat_field(data, index):
    table = struct.unpack_from('<I', data)[0]
    vtable = table - struct.unpack_from('<i', data, table)[0]
    size = struct.unpack_from('<H', data, vtable)[0]
    if index * 2 + 4 >= size:
        return None
    offset = struct.unpack_from('<H', data, vtable + 4 + 2 * index)[0]
    return table + offset if offset else None


def flat_string(data, index):
    offset = flat_field(data, index)
    if offset is None:
        return None
    start = offset + struct.unpack_from('<I', data, offset)[0]
    length = struct.unpack_from('<I', data, start)[0]
    assert data[start + 4 + length] == 0
    return data[start + 4:start + 4 + length].decode()


def sdk_read(sock):
    def exact(count):
        data = bytearray()
        while len(data) < count:
            part = sock.recv(count - len(data))
            if not part:
                raise EOFError()
            data.extend(part)
        return bytes(data)
    size = struct.unpack('<I', exact(4))[0]
    data = exact(size)
    header_size = struct.unpack_from('<I', data)[0]
    opcode, payload_size = struct.unpack_from('<II', data, 4 + header_size)
    payload = data[12 + header_size:]
    assert len(payload) == payload_size
    return opcode, payload


def sdk_frame(opcode, payload):
    packet = struct.pack('<III', 0, opcode, len(payload)) + payload
    return struct.pack('<I', len(packet)) + packet


def layouts():
    fixture = ROOT / 'tests/MintServer.Tests/Fixtures/mintserver-layouts.json'
    baseline = json.loads(fixture.read_text(encoding='utf-8'))
    return {name: (maximum, {handle: (field, kind) for field, kind, handle, index in fields if index == 0 and handle != 0})
            for name, maximum, fields in baseline['layouts']}


LAYOUTS = layouts()
CHANNEL_LAYOUT = {3: 'PlayerControllerBase', 5: 'PlayerState', 6: 'HTGameState', 7: 'WorldDataLayers'}


class UdpClient:
    def __init__(self, port, network_version, player_state_channel_open=False,
                 expected_spawn=(-79551.5, 158422.4, 4939.1)):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(('127.0.0.1', 0))
        self.sock.connect(('127.0.0.1', port))
        self.sock.settimeout(2)
        self.session, self.client = 1, 2
        self.network_version = network_version
        self.player_state_channel_open = player_state_channel_open
        self.expected_spawn = expected_spawn
        self.spawn_positions = {}
        self.exports = {}
        self.actors = {}
        self.properties = {}
        self.rpcs = []
        self.partial = {}
        self.channel_sequences = {}

    def header(self, handshake=False):
        return Bits().write(2, self.session).write(3, self.client).write(1, handshake)

    def handshake(self):
        initial = self.header(True).write(1, 0).write(8, 3).write(8, 3).write(8, 0).write(8, 0)
        initial.write(32, self.network_version).write(16, 0)
        self.sock.send(initial.terminated())
        challenge = Bits.unterminate(self.sock.recv(1200))
        assert challenge.read(2) == self.session and challenge.read(3) == self.client
        assert challenge.read(1) == 1 and challenge.read(1) == 0
        assert challenge.read(8) == 3 and challenge.read(8) == 3 and challenge.read(8) == 1
        challenge.read(8)
        assert challenge.read(32) == self.network_version and challenge.read(16) == 0
        secret, timestamp = challenge.read(1), challenge.read(64)
        cookie = bytes(challenge.read(8) for _ in range(20))
        self.out_seq = (int.from_bytes(cookie[2:4], 'little') + 1) & 16383
        self.initial_reliable = (self.out_seq - 1) & 1023
        self.acked = (int.from_bytes(cookie[0:2], 'little') - 1) & 16383
        response = self.header(True).write(1, 0).write(8, 3).write(8, 3).write(8, 2).write(8, 1)
        response.write(32, self.network_version).write(16, 0).write(1, secret).write(64, timestamp)
        for byte in cookie:
            response.write(8, byte)
        self.response = response.terminated()
        self.sock.send(self.response)
        ack = Bits.unterminate(self.sock.recv(1200))
        ack.read(6); ack.read(1); ack.read(16)
        assert ack.read(8) == 3

    def send(self, channel, data):
        sequence = (self.channel_sequences.get(channel, self.initial_reliable) + 1) & 1023
        self.channel_sequences[channel] = sequence
        bunch = Bits().write(1, 0).write(1, 0).write(1, 1).packed(channel)
        bunch.write(1, 0).write(1, 0).write(1, 0).write(10, sequence).name(255 if channel == 0 else 102)
        bunch.write(13, data.length).append(data)
        packet = self.header().write(32, (self.out_seq << 18) | (self.acked << 4)).write(32, 0xFFFFFFFF)
        packet.write(1, 0).append(bunch)
        self.out_seq = (self.out_seq + 1) & 16383
        self.sock.send(packet.terminated(double=True))
        return self.drain()

    def control(self, opcode, data=None):
        return self.send(0, Bits().write(8, opcode).append(data or Bits()))

    def actor_layout(self, channel):
        if channel in CHANNEL_LAYOUT:
            return CHANNEL_LAYOUT[channel]
        _, archetype = self.actors[channel]
        name, _ = self.exports.get(archetype, ('', 0))
        short = name.rsplit('.', 1)[-1].casefold()
        if short.startswith('default__player_') and short.endswith('_c'):
            return 'HTPlayerCharacter'
        if short.startswith('default__weapon_') and short.endswith('_c'):
            return 'WeaponBase'
        raise ValueError(f'Unknown actor archetype on channel {channel}: GUID {archetype}, export {name!r}')

    def rpc(self, channel, opcode, data=None, *, present=True):
        maximum = LAYOUTS[self.actor_layout(channel)][0]
        payload = Bits().compressed(maximum + 1, opcode)
        argument = Bits() if data is None else Bits().write(1, present).append(data)
        payload.packed(argument.length).append(argument)
        block = Bits().write(1, 0).write(1, 1).packed(payload.length).append(payload)
        return self.send(channel, block)

    def drain(self):
        controls = []
        self.sock.settimeout(0.15)
        try:
            while True:
                data = self.sock.recv(1201)
                assert len(data) <= 1200
                reader = Bits.unterminate(data, double=True)
                reader.read(5)
                assert reader.read(1) == 0
                header = reader.read(32)
                self.acked = header >> 18
                reader.read(32 * ((header & 15) + 1))
                if reader.read(1):
                    reader.read(10)
                    if reader.read(1):
                        reader.read(8)
                while reader.pos < reader.length:
                    control = reader.read(1)
                    opened, closed = (reader.read(1), reader.read(1)) if control else (0, 0)
                    if closed:
                        reader.read(4)
                    reader.read(1)
                    reliable = reader.read(1)
                    channel = reader.packed()
                    exports, mapped, partial = reader.read(1), reader.read(1), reader.read(1)
                    if reliable:
                        reader.read(10)
                    initial = final = 0
                    if partial:
                        initial = reader.read(1); assert reader.read(1) == 0; final = reader.read(1)
                    if reliable or opened:
                        assert reader.name() == (255 if channel == 0 else 102)
                    payload = reader.raw(reader.read(13))
                    if initial:
                        self.partial[channel] = Bits()
                    if exports:
                        assert payload.read(1) == 0
                        for _ in range(payload.read(32)):
                            self.read_export(payload, payload.packed())
                        continue
                    if partial:
                        self.partial[channel].append(payload)
                        if not final:
                            continue
                        payload = self.partial.pop(channel)
                    if channel == 0:
                        opcode = payload.read(8)
                        controls.append((opcode, payload))
                    else:
                        self.actor_payload(channel, payload, mapped)
        except socket.timeout:
            pass
        finally:
            self.sock.settimeout(2)
        return controls

    def read_export(self, reader, guid):
        if not guid:
            return
        flags = reader.read(8)
        if flags & 1:
            outer = reader.packed()
            if outer:
                self.read_export(reader, outer)
            path = reader.string()
            if flags & 4:
                reader.read(32)
            self.exports[guid] = path, outer
        else:
            self.exports[guid] = '', 0

    def actor_payload(self, channel, reader, mapped):
        if mapped:
            for _ in range(reader.read(16)):
                reader.packed()
        if channel not in self.actors:
            guid = reader.packed()
            archetype = guid
            if guid & 1 == 0:
                archetype = reader.packed()
                assert reader.packed() == 3
                if reader.read(1):
                    quantized = reader.read(1)
                    position = reader.vector(bool(quantized))
                    self.spawn_positions[channel] = position
                    if channel in (3, 4, 11):
                        expected = tuple(math.copysign(math.floor(abs(value) * 10 + 0.5), value) / 10
                                         for value in self.expected_spawn) if quantized else self.expected_spawn
                        assert position == expected, (position, expected)
                if reader.read(1):
                    for _ in range(3):
                        if reader.read(1):
                            reader.read(16)
                assert reader.read(1) == 0 and reader.read(1) == 0
            if channel == 3:
                assert reader.read(8) == 0 and reader.read(32) == 0
            if channel == 5 and self.player_state_channel_open:
                # Current BP_PlayerStateBase_C.OnActorChannelOpen consumes this
                # bit before the first content block (native RVA 0x81f07b0).
                assert reader.read(1) == 1
            self.actors[channel] = guid, archetype
        while reader.pos < reader.length:
            has_layout, is_actor = reader.read(1), reader.read(1)
            if is_actor:
                name = self.actor_layout(channel)
            else:
                guid = reader.packed()
                assert reader.read(1) == 1
                name = self.exports[guid][0]
                name = {'AttributeSet': 'HTAttributeSet'}.get(name, name)
            payload = reader.raw(reader.packed())
            if name not in LAYOUTS:
                assert not has_layout and payload.length == 0
                continue
            maximum, _ = LAYOUTS[name]
            if has_layout:
                assert payload.read(1) == 0
                self.properties.setdefault((channel, name), {}).update(self.read_layout(payload, name))
            while payload.pos < payload.length:
                rpc = payload.compressed(maximum + 1)
                args = payload.raw(payload.packed())
                self.rpcs.append((channel, name, rpc, args))

    def read_layout(self, reader, name):
        properties = {}
        while True:
            handle = reader.packed()
            if not handle:
                return properties
            if handle == 2 and name in ('HTPlayerCharacter', 'WeaponBase') and handle not in LAYOUTS[name][1]:
                # Current combat profile adds the independently captured Actor.bHidden binding.
                field, kind = 'hidden', 'PropertyBool'
            elif handle == 91 and name == 'HTPlayerCharacter' and handle not in LAYOUTS[name][1]:
                # Saved commands for the four supported pawns use this native bool handle.
                field, kind = 'is_controlled_character', 'PropertyBool'
            elif handle == 57 and name == 'HTPlayerCharacter' and handle not in LAYOUTS[name][1]:
                # 1.6.5 HTAbilityCharacter.WeaponHoldState (3-bit EWeaponHoldStateType, HoldWeapon_Max = 5).
                field, kind = 'weapon_hold_state', 'PropertyWeaponHoldState'
            elif handle == 15 and name == 'AbilitySystemComponent' and handle not in LAYOUTS[name][1]:
                # 1.5.14 AbilitySystemComponent.SpawnedAttributes (TArray<UAttributeSet*>).
                field, kind = 'spawned_attributes', 'PropertyArray<PropertyObject>'
            elif name == 'PlayerState' and handle not in LAYOUTS[name][1] and handle in (64, 66, 67, 68, 69, 149, 150):
                # 1.6.5 BP_PlayerStateBase stamina and gait replication handles.
                field, kind = {
                    64: ('strength_max', 'PropertyF32'),
                    66: ('dodge_consume_coe', 'PropertyF32'),
                    67: ('glide_consume_coe', 'PropertyF32'),
                    68: ('swiming_consume_coe', 'PropertyF32'),
                    69: ('vines_consume_coe', 'PropertyF32'),
                    149: ('gait', 'PropertyGait'),
                    150: ('desired_gait', 'PropertyGait'),
                }[handle]
            else:
                field, kind = LAYOUTS[name][1][handle]
            properties[field] = self.read_property(reader, kind)

    def read_property(self, reader, kind):
        if kind == 'PropertyNetRole': return reader.read(3)
        if kind == 'PropertyWeaponHoldState': return reader.read(3)
        if kind == 'PropertyGait': return reader.read(3)
        if kind == 'PropertyBool': return bool(reader.read(1))
        if kind in ('PropertyU32', 'GameplayAbilityHandle'): return reader.read(32)
        if kind == 'PropertyI32':
            value = reader.read(32)
            return value - (1 << 32) if value >> 31 else value
        if kind == 'PropertyU64': return reader.read(64)
        if kind == 'PropertyI64':
            value = reader.read(64)
            return value - (1 << 64) if value >> 63 else value
        if kind in ('PropertyObject', 'PropertyWeakObject'): return reader.packed()
        if kind == 'PropertyString': return reader.string()
        if kind == 'PropertyName': return reader.name()
        if kind == 'PlayerUniqueID': return reader.read(8), reader.string()
        if kind == 'GameplayTagContainer': return reader.read(1)
        if kind in ('PropertyVector', 'PropertyVectorQuantize100'):
            return reader.vector(kind.endswith('100'), 100)
        if kind in ('PropertyF32', 'PropertyF64'):
            bits, fmt = (32, '<f') if kind.endswith('32') else (64, '<d')
            return struct.unpack(fmt, reader.read(bits).to_bytes(bits // 8, 'little'))[0]
        if kind.startswith('PropertyArray<'):
            count = reader.read(16)
            values = []
            while True:
                index = reader.packed()
                if not index:
                    assert len(values) == count
                    return values
                assert index == len(values) + 1
                values.append(reader.name() if 'PropertyName' in kind else reader.packed())
        raise ValueError(kind)

    def close(self):
        self.sock.close()
