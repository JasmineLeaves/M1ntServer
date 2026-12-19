"""Project the current inventory package/table exports into a runtime catalog."""
import argparse
import hashlib
import json
import re
from pathlib import Path


MODULE_SHA256 = '6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3'
ORDINARY_CONTAINERS = {'CONSUMABLE', 'STORE', 'HOME'}
CANONICAL_UPPER_CONTAINERS = {
    'AUTOUSE', 'CAPITAL', 'CARD', 'CONSUMABLE', 'EQUIP', 'FIGURES_FIRST', 'FISH', 'FOOD',
    'FORK', 'FURIT', 'HOME', 'HOSPITAL', 'IMPORTANT', 'INVISIBLE', 'MUSEUM_DETECTIVE',
    'PRISON', 'PUKALAND_MINIGAME', 'ROBBANK', 'SCALED', 'STORE',
}
ROOT = Path(__file__).resolve().parents[1]


def _resolve_table_path(source: Path, name: str) -> Path | None:
    pkg = source / (name + '.package.json')
    if pkg.is_file():
        return pkg
    for ext in ('.json', '.jsonl'):
        direct = source / (name + ext)
        if direct.is_file():
            return direct
    for ext in ('.json', '.jsonl'):
        candidates = sorted(
            (p for p in source.rglob(f'{name}{ext}') if '_offline_pak' not in p.parts or '_offline_pak' in source.parts),
            key=lambda p: (len(p.parts), str(p)),
        )
        if candidates:
            return candidates[0]
    return None


def _load_table(source: Path, name: str) -> tuple[Path, str, bytes, dict]:
    path = _resolve_table_path(source, name)
    if path is None:
        raise ValueError(f'Missing inventory table source for {name} under {source}')
    data = path.read_bytes()
    if path.suffix == '.jsonl':
        lines = [json.loads(line) for line in data.decode('utf-8-sig').splitlines() if line.strip()]
        if not lines or lines[0].get('kind') != 'DataTable':
            raise ValueError(f'Expected a DataTable header in {path}')
        pkg_obj = lines[0]['object'].rsplit('.', 1)[0]
        rows = {entry['row']: entry['values'] for entry in lines[1:] if 'row' in entry and 'values' in entry}
        if not rows:
            raise ValueError(f'Expected a nonempty {name} dump')
        return path, pkg_obj, data, rows
    parsed = json.loads(data.decode('utf-8-sig'))
    tables = [row for row in parsed if isinstance(row, dict) and row.get('Type') == 'DataTable' and row.get('Name') == name]
    if len(tables) != 1 or not tables[0].get('Rows'):
        raise ValueError(f'Expected a nonempty {name} package export')
    table = tables[0]
    return path, table['Package'], data, table['Rows']


def _enum_name(value) -> str:
    if isinstance(value, dict):
        value = value.get('name') or ''
    return str(value).rsplit('::', 1)[-1]


def _ref_short_name(ref) -> str:
    if not isinstance(ref, dict):
        return ''
    obj_name = ref.get('ObjectName')
    if obj_name:
        m = re.match(r"^[A-Za-z0-9_]+'([^']+)'$", str(obj_name))
        return m.group(1) if m else str(obj_name)
    obj_path = ref.get('object') or ref.get('asset_path') or ''
    if obj_path and obj_path != 'None':
        return str(obj_path).rsplit('.', 1)[-1]
    return ''


def _canonical_container_key(name: str) -> str:
    upper = name.upper()
    if upper in CANONICAL_UPPER_CONTAINERS or upper.startswith('FINAL_TOWER_'):
        return upper
    return name


def build_catalog(source: Path, module_sha256: str = MODULE_SHA256) -> dict:
    sources = []

    def read(name):
        path, package, data, rows = _load_table(source, name)
        sources.append({'File': path.name, 'Package': package,
                        'Sha256': hashlib.sha256(data).hexdigest(), 'Rows': len(rows)})
        return rows

    item_rows = read('DT_ItemConfig')
    container_rows = read('DT_InventoryContainer')
    types = {name.casefold(): row for name, row in read('DT_ItemType').items()}
    capital = {name.casefold(): row for name, row in read('DT_CapitalItemConfig').items()}
    if 'gold' not in capital or _enum_name(capital['gold']['ItemType']) != 'ITEM_TYPE_CAPITAL':
        raise ValueError('Missing Capital Gold for recipe fees')

    containers = {}
    for name, row in sorted(container_rows.items(), key=lambda item: _canonical_container_key(item[0])):
        canonical = _canonical_container_key(name)
        containers[canonical] = {
            'Capacity': row['ContainerCapacity'],
            'CanRepeat': row['bCanRepeat'],
            'Types': [_enum_name(value) for value in row['ContainItemTypes']],
        }
    extra_display_ids = {item.casefold() for row in container_rows.values() for item in row['ExtraDisplayItemIDs']}
    items = {}
    for name, row in sorted(item_rows.items()):
        kind = _enum_name(row['ItemType'])
        kind_row = types.get(kind.casefold(), {})
        item_class = _ref_short_name(row.get('ItemClassOverride')) or _ref_short_name(kind_row.get('ItemClassOverride'))
        item_table = _ref_short_name(kind_row.get('ItemDataTable'))
        matching = [key for key, value in containers.items() if kind in value['Types']]
        # DiceNormal is the captured breakthrough reward and uses the same HTItem amount slot.
        ordinary = (len(matching) == 1 and (matching[0].upper() in ORDINARY_CONTAINERS
                    or (name == 'DiceNormal' and kind == 'ITEM_TYPE_Lottery' and matching[0].upper() == 'IMPORTANT'))
                    and item_class == 'HTItem'
                    and item_table == 'DT_ItemConfig'
                    and _enum_name(kind_row['ItemSlotType']) == 'ItemSlot_Amount'
                    and name.casefold() not in extra_display_ids and re.fullmatch(r'[A-Za-z0-9_.-]{1,128}', name)
                    and not any(row[key] for key in ('bAutoUseWhenAdd', 'TimeLimit', 'ExpireTime',
                                                    'bUseMaxAmountLimitID', 'bIsLimitAmount', 'bIsBind')))
        items[name] = {'Type': kind, 'MaxAmount': row['MaxAmount']}
        if ordinary:
            items[name]['Ordinary'] = True

    def recipes(table):
        return {name: [{'TemplateId': 'gold' if str(piece['PieceItemID']).casefold() == 'gold' else piece['PieceItemID'],
                        'Quantity': piece['PieceAmount']}
                       for piece in row['PieceItems']]
                for name, row in sorted(read(table).items())}

    return {'Format': 'MintServerInventory-v1', 'ModuleSha256': module_sha256, 'Sources': sources,
            'Items': items, 'Containers': containers, 'Compose': recipes('DT_ComposeItem'),
            'Decompose': recipes('DT_DeComposeItem')}


def render(catalog: dict) -> bytes:
    blocks = []
    for key, value in catalog.items():
        if isinstance(value, dict):
            rows = ',\n'.join(f'    {json.dumps(name)}: {json.dumps(row)}' for name, row in value.items())
            blocks.append(f'  "{key}": {{\n{rows}\n  }}')
        else:
            blocks.append(f'  "{key}": {json.dumps(value)}')
    return ('{\n' + ',\n'.join(blocks) + '\n}\n').encode('utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', required=True, type=Path)
    parser.add_argument('--output', type=Path, default=ROOT / 'Resources' / 'InventoryCatalog.json')
    parser.add_argument('--module-sha256', default=MODULE_SHA256)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    catalog = build_catalog(args.source, module_sha256=args.module_sha256)
    data = render(catalog)
    if args.check:
        if args.output.read_bytes() != data:
            parser.exit(1, f'{args.output} differs from the package exports\n')
    else:
        args.output.write_bytes(data)
    print(f"Inventory catalog: {len(catalog['Items'])} items, {len(catalog['Containers'])} containers, "
          f"{len(catalog['Compose'])} compose rows, {len(catalog['Decompose'])} decompose rows")


if __name__ == '__main__':
    main()
