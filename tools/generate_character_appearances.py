"""Project saved appearance tables into the server's character appearance catalog."""

import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def _resolve_table_path(source: Path, name: str) -> Path | None:
    pkg = source / f'{name}.package.json'
    if pkg.is_file():
        return pkg
    for ext in ('.json', '.jsonl'):
        direct = source / f'{name}{ext}'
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


def _enum_name(value) -> str:
    if isinstance(value, dict):
        value = value.get('name') or ''
    return str(value).rsplit('::', 1)[-1]


def _asset_path(value) -> str:
    if isinstance(value, dict):
        p = value.get('AssetPathName') or value.get('asset_path') or ''
        return '' if p == 'None' else str(p)
    return ''


def project(source):
    sources = {}

    def rows(name):
        path = _resolve_table_path(source, name)
        if path is None:
            raise ValueError(f'Missing {name} export under {source}')
        raw = path.read_bytes()
        sources[path.name] = hashlib.sha256(raw).hexdigest()
        if path.suffix == '.jsonl':
            lines = [json.loads(line) for line in raw.decode('utf-8-sig').splitlines() if line.strip()]
            return {entry['row']: entry['values'] for entry in lines[1:] if 'row' in entry and 'values' in entry}
        exports = json.loads(raw.decode('utf-8-sig'))
        table, = (export for export in exports if isinstance(export, dict) and export.get('Name') == name and export.get('Type') == 'DataTable')
        return table['Rows']

    appearance = rows('DT_AppearanceData')
    defaults = rows('DT_DefaultAppearanceData')
    fashions = {}
    other = []
    for fashion_id, row in sorted(appearance.items()):
        kind = _enum_name(row['AppearanceType'])
        if kind != 'Fashion':
            if kind not in ('Glide', 'Decoration', 'None'):
                raise ValueError(f'{fashion_id}: unknown appearance type {kind}')
            other.append(fashion_id)
            continue
        character_id = row['CharacterID']
        if not character_id.isascii() or not character_id.isdecimal() or row['ExcludeCharacterID']:
            raise ValueError(f'{fashion_id}: expected a character-specific fashion without exclusions')
        fashions.setdefault(character_id, []).append(fashion_id)

    default_ids = {}
    for character_id, row in sorted(defaults.items()):
        fashion_id = row['DefaultFashionID']
        if fashion_id not in fashions.get(character_id, []) or appearance[fashion_id]['IsDefault'] is not True:
            raise ValueError(f'{character_id}: default fashion {fashion_id} does not match its appearance row')
        if not _asset_path(row['PlayerAppearanceAsset']):
            raise ValueError(f'{character_id}: missing model for default fashion {fashion_id}')
        default_ids[character_id] = fashion_id
    marked_defaults = {fashion_id for ids in fashions.values() for fashion_id in ids if appearance[fashion_id]['IsDefault']}
    if not default_ids or set(default_ids.values()) != marked_defaults:
        raise ValueError('Default fashion rows disagree across the two tables')

    return {'Sources': sources, 'DefaultFashions': default_ids,
            'CharacterFashions': dict(sorted(fashions.items())), 'OtherAppearances': other}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True, help='directory containing both saved package exports')
    parser.add_argument('--check', action='store_true', help='verify the checked-in catalog against the exports')
    args = parser.parse_args()
    try:
        catalog = project(args.source)
        path = ROOT / 'Resources/CharacterAppearances.json'
        expected = json.dumps(catalog, indent=2, ensure_ascii=False) + '\n'
        if args.check:
            if path.read_text(encoding='utf-8') != expected:
                parser.error(f'{path} differs from the saved appearance tables')
        else:
            path.write_text(expected, encoding='utf-8', newline='\n')
    except (OSError, KeyError, TypeError, ValueError) as exc:
        parser.error(str(exc))
    print(f"{len(catalog['DefaultFashions'])} defaults, "
          f"{sum(map(len, catalog['CharacterFashions'].values()))} fashions, "
          f"{len(catalog['OtherAppearances'])} other appearances")


if __name__ == '__main__':
    main()
