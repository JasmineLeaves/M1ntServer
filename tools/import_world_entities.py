"""Append placed world actors observed in a verified Dumper import to the existing map catalog."""
import argparse
import hashlib
import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


def values_of(resources, entry):
    path = (resources / entry['file']).resolve()
    if not path.is_relative_to(resources / 'data'):
        raise ValueError(f'Unsafe world resource path: {path}')
    raw = path.read_bytes()
    if hashlib.sha256(raw).hexdigest() != entry['sha256']:
        raise ValueError(f'World resource fingerprint differs: {path}')
    body = json.loads(raw)
    if (body['object'] != entry['object'] or body['kind'] != entry['kind']
            or body['class'].rsplit('.', 1)[-1] != entry['class'] or body.get('is_default')):
        raise ValueError(f'Unexpected world object: {path}')
    values = {}
    current = body['values']
    while current:
        for key, value in current.items():
            if key != '_super':
                values.setdefault(key, value)
        current = current.get('_super')
    return body, values


def project(resources):
    resources = resources.resolve()
    catalog = json.loads((resources / 'WorldEntities.json').read_bytes())
    state = json.loads((resources / 'resource_state.json').read_bytes())
    observed_build = state.get('build_sha256')
    if (catalog['Format'] != 'MintServerWorldEntities-v1' or not catalog.get('BuildSha256')
            or not observed_build or state['success'] is not True):
        raise ValueError('World catalog and completed resource import must match')
    maps = {row['Package'] for row in catalog['Maps']}
    with (resources / 'resource_manifest.jsonl').open(encoding='utf-8') as stream:
        index = {row['object']: row for row in map(json.loads, stream) if row['kind'] in ('RuntimeActor', 'RuntimeComponent')}
    # Keep authored / package records. Recompute only our previous snapshot rows.
    entities = [row for row in catalog['Entities'] if row.get('SourceKind') != 'DumperPlacedActor']
    existing = {(row['Map'], row['Cell'], row['Name']) for row in entities}
    observed = []
    for path, entry in sorted(index.items()):
        if (entry['kind'] != 'RuntimeActor' or entry['build_sha256'] != observed_build
                or entry['class'] not in ('HTPlayerStart', 'HTAISpawnManager')):
            continue
        package, _, rest = path.partition('.')
        world, _, cell = package.partition('/_Generated_/')
        level, _, name = rest.partition('.PersistentLevel.')
        if world not in maps or level != world.rsplit('/', 1)[-1] or '_UAID_' not in name or '.' in name:
            continue
        if (world, cell, name) in existing:
            continue
        actor, props = values_of(resources, entry)
        ref = (props.get('RootComponent') or {}).get('object')
        root = index.get(ref)
        if (not root or root['kind'] != 'RuntimeComponent' or root['build_sha256'] != observed_build
                or root['source_capture'] != entry['source_capture']):
            raise ValueError(f'Missing matching root component for {path}')
        component, transform = values_of(resources, root)
        if component['outer'] != path or transform.get('AttachParent') is not None:
            raise ValueError(f'Root transform is not world-relative for {path}')
        location = transform['RelativeLocation']
        if not all(math.isfinite(location[axis]) for axis in ('X', 'Y', 'Z')):
            raise ValueError(f'Invalid location for {path}')
        item = dict(Map=world, Cell=cell, Name=name, Type=entry['class'], Class=actor['class'],
                    Location=location, Rotation=transform.get('RelativeRotation'), Scale3D=transform.get('RelativeScale3D'),
                    BoxExtent=transform.get('BoxExtent'), SourceKind='DumperPlacedActor',
                    SourceObject=path, SourceSha256=entry['sha256'], RootSha256=root['sha256'])
        if 'SpawnWaveEntries' in props:
            item['Properties'] = {'SpawnWaveEntries': props['SpawnWaveEntries']}
        observed.append(item)
    if not observed:
        raise ValueError('No new placed actors observed, preserving existing catalog')
    catalog['ObservedBuildSha256'] = observed_build
    catalog['Entities'] = entities + observed
    return catalog


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--resources', type=Path, default=ROOT / 'Resources')
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    path = args.resources / 'WorldEntities.json'
    catalog = project(args.resources)
    if args.check:
        if json.loads(path.read_bytes()) != catalog:
            parser.error('WorldEntities.json differs from the verified import')
    else:
        temporary = path.with_suffix('.json.tmp')
        with temporary.open('x', encoding='utf8') as stream:
            json.dump(catalog, stream, ensure_ascii=False, allow_nan=False, separators=(',', ':'))
        temporary.replace(path)
    print(f'[PASS] {len(catalog["Maps"])} map packages, {len(catalog["Entities"])} entities (loaded actors only)')


if __name__ == '__main__':
    main()
