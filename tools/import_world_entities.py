"""Append world actors with stable identity and verified placement to the map catalog."""
import argparse
import hashlib
import json
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
IDENTITY_PROPERTIES = frozenset({
    'actorid', 'configid', 'eventid', 'id', 'interactid', 'itemid', 'keyid',
    'npcid', 'pointid', 'puzzleid', 'randomkeyid', 'spawnid', 'spawnerid',
    'treasureid',
})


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


def stable_properties(properties):
    """Return authored semantic IDs without transient UObject/network identifiers."""
    return {
        key: value for key, value in properties.items()
        if key.casefold() in IDENTITY_PROPERTIES
        and ((isinstance(value, str) and value.strip() and value.casefold() not in ('none', 'null'))
             or (type(value) is int and value > 0))
    }


def stable_identity(name, properties):
    """Use authored actor names or explicit semantic IDs, never runtime UniqueID values."""
    identifiers = stable_properties(properties)
    if identifiers:
        return ('properties', tuple(sorted(identifiers.items())))
    if '_UAID_' in name:
        return ('name', name)
    return None


def identity_key(row):
    identity = stable_identity(row['Name'], row.get('Properties') or {})
    if identity is None:
        return None
    return row['Map'], row['Cell'], row['Type'], identity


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
    existing_names = {(row['Map'], row['Cell'], row['Name']) for row in entities}
    existing_identities = {key for row in entities if (key := identity_key(row)) is not None}
    observed = []
    for path, entry in sorted(index.items()):
        if (entry['kind'] != 'RuntimeActor' or entry['build_sha256'] != observed_build
                or entry.get('is_default') or not entry.get('source_capture') or not entry.get('class')):
            continue
        package, _, rest = path.partition('.')
        world, _, cell = package.partition('/_Generated_/')
        level, _, name = rest.partition('.PersistentLevel.')
        if world not in maps or level != world.rsplit('/', 1)[-1] or not name or '.' in name:
            continue
        if (world, cell, name) in existing_names:
            continue
        actor, props = values_of(resources, entry)
        identity = stable_identity(name, props)
        if identity is None:
            continue
        ref = (props.get('RootComponent') or {}).get('object')
        root = index.get(ref)
        if (not root or root['kind'] != 'RuntimeComponent' or root['build_sha256'] != observed_build
                or root.get('is_default') or root.get('source_capture') != entry['source_capture']):
            continue
        component, transform = values_of(resources, root)
        if component.get('outer') != path or transform.get('AttachParent') is not None:
            continue
        location = transform.get('RelativeLocation')
        if not isinstance(location, dict) or not all(
                isinstance(location.get(axis), (int, float)) and math.isfinite(location[axis])
                for axis in ('X', 'Y', 'Z')):
            continue
        identity_properties = stable_properties(props)
        properties = dict(identity_properties)
        if 'SpawnWaveEntries' in props:
            properties['SpawnWaveEntries'] = props['SpawnWaveEntries']
        item = dict(Map=world, Cell=cell, Name=name, Type=entry['class'], Class=actor['class'],
                    Location=location, Rotation=transform.get('RelativeRotation'), Scale3D=transform.get('RelativeScale3D'),
                    BoxExtent=transform.get('BoxExtent'), SourceKind='DumperPlacedActor',
                    SourceObject=path, SourceSha256=entry['sha256'], RootSha256=root['sha256'])
        if properties:
            item['Properties'] = properties
        item_key = identity_key(item)
        if item_key is not None and item_key in existing_identities:
            continue
        observed.append(item)
        existing_names.add((world, cell, name))
        if item_key is not None:
            existing_identities.add(item_key)
    if not observed:
        raise ValueError('No new stable world actors observed, preserving existing catalog')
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
    print(f'[PASS] {len(catalog["Maps"])} map packages, {len(catalog["Entities"])} entities (verified loaded actors only)')


if __name__ == '__main__':
    main()
