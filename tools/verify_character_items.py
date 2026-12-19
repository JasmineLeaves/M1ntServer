"""Decode character details using saved native field order, without running a client."""
import argparse
import json
import struct
from pathlib import Path

from inspect_nte_client import PeImage
from verify_nte_current_evidence import verify_native

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / 'docs/protocol-update/2026-11-20/character-item-evidence.json'
CURRENT_EVIDENCE = ROOT / 'docs/protocol-update/2026-12-19/character-item-evidence.json'
SYNC_EVIDENCE = ROOT / 'docs/protocol-update/2026-11-22/character-page-sync/evidence.json'
FIELDS = json.loads(CURRENT_EVIDENCE.read_text(encoding='utf-8'))['struct_fields']
_growth_spec = ROOT / 'docs/protocol-update/2026-11-22/character-cultivation/protocol.spec.json'
_kinds = {'NameProperty': 'Name', 'IntProperty': 'Int32', 'Int64Property': 'Int64',
          'BoolProperty': 'Bool', 'StructProperty': 'Struct'}
for _name, _fields in json.loads(_growth_spec.read_bytes())['struct_fields'].items():
    if _name == 'CharacterUpgradeCostItem':
        continue
    FIELDS[_name] = [dict(field, kind=_kinds[field['kind']]) for field in _fields]


def verify_field_order(pe, evidence):
    tags = {0: 'Byte', 3: 'Int32', 6: 'UInt32', 10: 'Float', 11: 'Double',
            0x4c: 'Bool', 0x11: 'Class', 0x14: 'Name', 0x16: 'Array', 0x19: 'Struct'}
    for name, fields in evidence['struct_fields'].items():
        regions = sorted((row for row in evidence['regions'] if row['name'].startswith(name + '.metadata.')),
                         key=lambda row: int(row['name'].rsplit('.', 1)[1]))
        actual = []
        for row in regions:
            prop = pe.property_params(int(row['va'], 0))
            if prop is None:
                raise ValueError('Unparsed native character property: ' + row['name'])
            if prop['flags'] == '0x0':
                continue
            actual.append((prop['name'], tags[int(prop['type_tag'], 0)],
                           prop.get('member_offset_candidate', 0x34)))
        expected = [(field['name'], field['kind'], field['offset']) for field in fields]
        if actual != expected:
            raise ValueError('Character field order/type/offset differs from native registrations: ' + name)


def verify_reload_dispatch(pe, evidence):
    table = next(row for row in evidence['regions'] if row['name'] == 'inventory_notify_jump_table')
    offset = pe.offset(int(table['va'], 0), table['length'])
    cases = struct.unpack('<74I', pe.data[offset:offset + table['length']])
    if (pe.base + cases[2] != 0x149912a3f or pe.base + cases[6] != 0x14991478c
            or pe.base + cases[42] != 0x149912b4f
            or evidence['initial_notify_type'] != 3 or evidence['reload_notify_type'] != 43):
        raise ValueError('Native initial/reload inventory branches differ')


def read_struct(bits, name):
    values = {}
    for field in FIELDS[name]:
        kind = field['kind']
        if kind == 'Array':
            count = bits.read(16)
            element = field['element'].removeprefix('F')
            if element == 'Name':
                value = [bits.name() for _ in range(count)]
            elif element == 'std::int32_t':
                value = [bits.read(32) for _ in range(count)]
            elif count and element not in FIELDS:
                raise ValueError('Unconfirmed nonempty character array: ' + field['name'])
            else:
                value = [read_struct(bits, element) for _ in range(count)]
        elif kind == 'Struct':
            value = read_struct(bits, field['struct'])
        elif kind == 'Name':
            value = bits.name()
        elif kind == 'Class':
            value = bits.packed()
        elif kind == 'SoftClass':
            value = bits.string()
        elif kind == 'String':
            value = bits.string()
        elif kind in ('Float', 'Double'):
            size = 4 if kind == 'Float' else 8
            value = struct.unpack('<f' if size == 4 else '<d', bits.read(size * 8).to_bytes(size, 'little'))[0]
        elif kind == 'Bool':
            value = bool(bits.read(1))
        elif kind == 'Byte':
            value = bits.read(8)
        elif kind in ('Int32', 'UInt32', 'Int64'):
            width = 64 if kind == 'Int64' else 32
            value = bits.read(width)
            if kind in ('Int32', 'Int64') and value >= 1 << (width - 1):
                value -= 1 << width
        else:
            raise ValueError('Unconfirmed character field kind: ' + kind)
        values[field['name']] = value
    return values


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', type=Path, required=True, help='Existing offline code snapshot')
    args = parser.parse_args()
    evidence = json.loads(EVIDENCE.read_text(encoding='utf-8'))
    count = verify_native(args.image, dict(evidence, analysis_sha256=evidence['analysis_image_sha256']))
    pe = PeImage(args.image.read_bytes())
    verify_field_order(pe, evidence)
    sync = json.loads(SYNC_EVIDENCE.read_bytes())
    reload_count = verify_native(args.image, sync)
    verify_reload_dispatch(pe, sync)
    print(f'[PASS] Character details: {count} field regions, {reload_count} reload regions, {len(FIELDS["CharacterItemNetInfo"])} fields; no client execution')


if __name__ == '__main__':
    main()
