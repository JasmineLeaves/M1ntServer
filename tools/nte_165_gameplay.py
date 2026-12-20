"""Offline, build-bound 1.6.5 gameplay declarations. Never use a class position as a wire ID."""
import argparse
import hashlib
import json
from pathlib import Path
import re

from nte_sdk_network import inspect_network, inspect_runtime_mapping, read_array

ROOT = Path(__file__).resolve().parents[1]
DIRECTORY = ROOT / 'docs/protocol-update/2026-12-19'
EVIDENCE = DIRECTORY / 'gameplay-rpc-evidence.json'
BASE = DIRECTORY / 'sdk-network-evidence.json'
PREVIOUS = ROOT / 'docs/protocol-update/2026-12-05/sdk-network-evidence.json'
OWNERS = {'/Script/HTGame.HTPlayerState': 'PlayerState',
          '/Script/HTGame.HTPlayerCharacter': 'HTPlayerCharacter',
          '/Script/HTGame.HTPlayerController': 'PlayerControllerBase'}
SUPPORT = '/Script/HTGame.HTPlayerState.ServerExitGameplay'
RPC_LAYOUT_OVERRIDES = {'/Script/HTGame.HTAbilityCharacter.MulticastShowBuffReactionText': 'HTPlayerCharacter'}
# The inputs include dynamically loaded blueprints. The requested scope is not a raw set difference.
EXTRA_BLUEPRINTS = {'mon_012_2_BP_C', 'BP_MB_Graffiti_New_Base_C'}
PLAYER_CHARACTER_FIELDS = {
    'CurrentInteractVehicle': ('current_interact_vehicle', 'PropertyObject'),
    'bTPSVehicleLeanRequested': ('tps_vehicle_lean_requested', 'PropertyBool'),
    'ReplicatedTPSVehicleAimAngles': ('replicated_tps_vehicle_aim_angles', 'PropertyVector2D'),
    'bTPSAbilityFacing': ('tps_ability_facing', 'PropertyBool'),
    'bTPSHipFireFacing': ('tps_hip_fire_facing', 'PropertyBool'),
}
EXPECTED_SOURCES = {'sdk_manifest.json': 'be69862694bf50881cfd5522b74e1c7121aeeb1c3f662eadbb04aaafd53ba568', 'Network.hpp': '3553906861ae34e8efbcadad293aa0bf79a42432b8b862f3cdce7502c5369e26', 'network_metadata.json': '9a827113e015c886426cceac192d27e25c3c56d6283fcbe3ffa3f9c4c221dace', 'Parameters.hpp': '0233a59b9bf8465a994c688f087d6789d08c2da8e105dbd25dcf8f66b9dff417', 'types.jsonl': 'a0c64cf4afa75cd29edc17bb33ac857413bcd8aa65aa53f276db15996ec15136', 'runtime_mapping.json': 'a0a46111f2051d5b05b2f836595e57c2cdf4c7203c0e0612060089c664fd0cf2', 'previous_network_metadata.json': 'ee081c830856065bbe2b5197a222f0c7dcb4997a33641a1b8695ca7848d4f66a'}
# Only these signatures have consumers. In particular, Vector2D has a custom NetSerialize.
ACTIVE = {
    'ServerSetFormationPersistent': 'std::int32_t bool',
    'ServerSetCampPlanName': 'std::int32_t FString FString',
    'ClientSetCampPlanName': 'std::int32_t FString FString',
    'ServerRequestTPSVehicleLean': 'bool std::uint16_t',
    'ClientConfirmTPSVehicleLean': 'std::uint16_t bool',
    'ServerRequestExitTPSHipFire': 'AWeaponBase*',
    'ServerRegisterGameplayEntranceVisit': 'FName FGuid',
    'ServerExitGameplay': 'std::uint32_t FName',
    'ClientFinishGameplayEntranceUnload': 'FName FGuid',
    'ServerRequestGameplayExitSync': 'std::uint32_t',
    'ClientSyncGameplayExit': 'std::uint32_t FGuid FName FGuid FName ETrialCharacterType',
    'ServerConfirmGameplayTrialExit': 'std::uint32_t FName FGuid FGuid',
    'ClientResetGameplayTrialContext': '',
}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read(path):
    return json.loads(path.read_bytes())


def check(condition, message):
    if not condition:
        raise ValueError(message)


def parameters(header, paths, types):
    # Ignore reflected padding, never parameter values. Check the actual member range against FProperty.
    result = {}
    pattern = r'^// (/[^\n]+) \| size (0x\w+)\nstruct Params_\w+ \{\n(.*?)^\};'
    for path, size, body in re.findall(pattern, header, re.M | re.S):
        if path not in paths:
            continue
        row = types[path]
        check(path not in result and row['complete'] and int(size, 16) == row['parameter_size'],
              f'Invalid parameter record {path}')
        members = [line.strip() for line in body.splitlines() if not line.strip().startswith('std::byte Pad_')]
        args = []
        for member, field in zip(members, row['fields'], strict=True):
            match = re.fullmatch(r'(.+) (\w+); // (0x\w+) \((0x\w+)\)', member)
            check(match and field['role'] in ('in', 'const_ref') and match[2] == field['name'].replace(' ', '_u0020')
                  and (int(match[3], 16), int(match[4], 16)) == (field['offset'], field['size']),
                  f'Parameters.hpp differs from reflection: {path}: {member}')
            args.append([field['name'], match[1], field['offset'], field['size'], field['role']])
        result[path] = (row['parameter_size'], args)
    check(set(result) == paths, f'Missing parameter structs: {paths - result.keys()}')
    return result


def collect(out, previous_sdk):
    base = read(BASE)
    sdk = out / 'sdk/CppSDK'
    manifest = read(sdk / 'sdk_manifest.json')
    build = {'module': 'HTGame.exe', 'sha256': base['module_sha256']}
    old_manifest = read(previous_sdk / 'sdk_manifest.json')
    check(manifest['source_build'] == build and manifest['sdk_validated_subset'] is True
          and manifest['network_source']['reflection_capture_success'] is True
          and manifest['network_source']['capture'] == manifest['source_capture']
          and manifest['network']['local_network_version'] == base['network_version']
          and old_manifest['source_build']['sha256'] == read(PREVIOUS)['module_sha256'], 'SDK identity mismatch')
    capture = out / 'reflection' / Path(manifest['source_capture'].replace('\\', '/')).name
    state = read(capture / 'dump_state.json')
    check(state['build'] == build and state['success'] and state['sdk_validated_subset']
          and state.get('progress_done') == state.get('progress_total')
          and state.get('types') == manifest.get('source_types')
          and state.get('objects') == manifest.get('source_objects'),
          'Unverified or incomplete capture')
    current, old = read(sdk / 'network_metadata.json'), read(previous_sdk / 'network_metadata.json')
    previous_gameplay = read(EVIDENCE)
    before = {r['path'] for r in old['rpcs']}
    paths = {r['path'] for r in current['rpcs']}
    scope = {r['path'] for r in previous_gameplay['rpcs']}
    owners = {row['path'] for row in previous_gameplay['classes']}
    check(len(scope) == 71 and len(owners) == 24, 'The reviewed gameplay scope changed; review it explicitly')
    functions = scope | {SUPPORT}
    header = (sdk / 'Network.hpp').read_bytes()
    inspect = functions | {row[4] for row in base['rpcs']}
    selected_all = [r for r in current['rpcs'] if r['path'] in inspect]
    check({r['path'] for r in selected_all} == inspect, 'The newest SDK is missing a reviewed or anchored RPC')
    selected = [r for r in current['rpcs'] if r['path'] in functions]
    network = inspect_network(header, manifest,
        [{'path': r['path'], 'direction': r['direction']} for r in selected_all])
    inspect_runtime_mapping(capture / 'runtime_mapping.json', build, network)
    net_rows = {row['path']: row for row in network['selected_rpcs']}
    cache_rows = {(row['class'], row['path']): row for row in network['runtime_field_indices']}
    mapping = read(capture / 'runtime_mapping.json')
    runtime_entries = {(cache['class'], row['path']): row for cache in mapping['class_net_caches']
                       for row in cache['entries']}
    tables = {}
    positions = {}
    for owner, layout in OWNERS.items():
        names = [name for cls, name, pos, _ in read_array(header.decode(), 'ClassNetFields') if cls == owner]
        table, = [t for t in current['class_tables'] if t['kind'] == 'class_net_fields' and t['class'] == owner]
        check(table['entries'] == [{'position': i, 'path': p} for i, p in enumerate(names)]
              and len(names) == len(set(names)), f'Invalid owner class table {owner}')
        positions.update({p: i for i, p in enumerate(names)})
        anchors = {path.split('.')[-1]: positions[path] for _, _, _, _, path, _ in base['rpcs']
                   if path.rsplit('.', 1)[0] == owner}
        tables[owner] = {'layout': layout, 'count': len(names), 'ordered_paths_sha256': digest('\n'.join(names).encode()),
                         'anchor_positions': anchors}
    types = {}
    structs = {'HTSwingTraversalStateSnapshot', 'HTTPSCoverMovementState', 'CharacterFormationData',
               'Guid', 'Vector2D', 'CampPlanNameData', 'HTElectricElfSession'}
    enums = {'EEquipmentMsgCToS', 'EEquipmentMsgSToC', 'ETrialCharacterType', 'EHTElectricElfCommand',
             'EHTTPSCoverExitReason', 'EHTTPSCoverAimType'}
    for raw in (capture / 'types.jsonl').open('rb'):
        row = json.loads(raw)
        if row['path'] in functions | owners or row['name'] in structs | enums:
            types[row['path']] = row
    params = parameters((sdk / 'Parameters.hpp').read_text(encoding='utf-8-sig'), functions, types)
    rpcs = []
    for row in selected:
        path = row['path']
        verified = net_rows[path]
        check(all(row[k] == verified[k] for k in ('flags', 'reliable', 'field_net_index'))
              and row['flags'] == types[path]['flags'], f'RPC metadata differs: {path}')
        owner = path.rsplit('.', 1)[0]
        direct = cache_rows.get((owner, path))
        record = runtime_entries.get((owner, path))
        check((direct is None) == (record is None), f'Runtime cache presence disagrees: {path}')
        if direct is not None:
            check(direct['field_net_index'] == row['field_net_index'] == record['field_net_index']
                  and direct['checksum'] == record['checksum'], f'RPC cache entry disagrees: {path}')
        size, args = params[path]
        rpcs.append(dict(path=path, direction=row['direction'], reliable=row['reliable'], flags=row['flags'],
                         parameter_size=size, parameters=args, class_position=positions.get(path),
                         field_net_index=row['field_net_index'],
                         cache_entry=None if record is None else
                         [record['field_net_index'], record['checksum'], record['record_bytes']]))
    classes = []
    for owner in sorted(owners):
        fields = {f['name']: f for f in types[owner]['fields']}
        properties = []
        for prop in current['properties']:
            if prop['owner'] != owner:
                continue
            f = fields[prop['property']]
            properties.append([f['name'], f['type'], f['target'], prop['rep_index'],
                               prop['rep_index_validated'], prop['rep_layout_handle']])
        members = [[f['name'], f['type'], f.get('target'), f.get('offset'), f.get('size'),
                    f.get('array_dim'), f.get('flags')] for f in types[owner]['fields']]
        classes.append(dict(path=owner, parent=types[owner]['super'], properties=properties, members=members))
    fields = []
    captured_player_classes = {key.split('@', 1)[1] for key, _, _ in base['bounds']
                              if key.startswith('HTPlayerCharacter@')}
    for item in network['runtime_rep_handles']:
        name = item['path'].split('.')[-1]
        if (item['class'] in captured_player_classes
                and item['path'] == '/Script/HTGame.HTPlayerCharacter.' + name
                and name in PLAYER_CHARACTER_FIELDS):
            check(item['path'] == item['parent_path'] and item['scope_cmd_index'] == -1,
                  'Unexpected PlayerCharacter replication scope')
            field_name, kind = PLAYER_CHARACTER_FIELDS[name]
            fields.append(['HTPlayerCharacter@' + item['class'], field_name, item['relative_handle'],
                           kind, 0, item['path'], item['cmd_index']])
    sources = {f.name: digest(f.read_bytes()) for f in [sdk / 'sdk_manifest.json', sdk / 'Network.hpp',
               sdk / 'network_metadata.json', sdk / 'Parameters.hpp', capture / 'types.jsonl',
               capture / 'runtime_mapping.json']}
    sources['previous_network_metadata.json'] = digest((previous_sdk / 'network_metadata.json').read_bytes())
    extras = [{'path': row['path'], 'direction': row['direction'],
               'field_net_index': row['field_net_index'], 'reliable': row['reliable']}
              for row in current['rpcs'] if row['path'] not in before | scope]
    return dict(format='mintserver-gameplay-165-v1', module_sha256=build['sha256'], capture=capture.name,
                previous_module_sha256=old_manifest['source_build']['sha256'], source_sha256=sources,
                packet_verified=network['exporter_packet_mapping_verified'], tables=tables,
                absent_from_capture=sorted(before - paths), also_in_previous=sorted(scope & before),
                other_additions=extras,
                rpcs=[row for row in rpcs if row['path'] in scope], support=[r for r in rpcs if r['path'] == SUPPORT],
                classes=classes, fields=sorted(fields),
                structs={s['name']: [[f['name'], f['type'], f['target'], f['offset'], f['size']] for f in s['fields']]
                         for s in types.values() if s['kind'] == 'struct' and s['name'] in structs},
                enums={s['name']: {k['name'].split('::')[-1]: k['value'] for k in s['enum_values']}
                       for s in types.values() if s['kind'] == 'enum' and s['name'] in enums})


def project(data, base):
    """Check the full same-build anchor set and independently measured exclusive cache ends."""
    check(data['format'] == 'mintserver-gameplay-165-v1' and data['module_sha256'] == base['module_sha256']
          and data['packet_verified'] is False and data['source_sha256'] == EXPECTED_SOURCES
          and data['capture'] == 'injected_20261219_205219_31136'
          and data['previous_module_sha256'] == read(PREVIOUS)['module_sha256'],
          'Incorrect or stale gameplay evidence identity')
    check(len({r['path'] for r in data['rpcs']}) == len(data['rpcs']) == 71
          and len({r['path'] for r in data['classes']}) == len(data['classes']) == 24
          and [r['path'] for r in data['support']] == [SUPPORT], 'Incomplete gameplay declarations')
    for owner, layout in OWNERS.items():
        table = data['tables'][owner]
        anchor_positions = table['anchor_positions']
        expected = {path.rsplit('.', 1)[1] for _, name, _, _, path, _ in base['rpcs']
                    if name == layout and path.rsplit('.', 1)[0] == owner}
        check(table['layout'] == layout and set(anchor_positions) == expected
              and len(anchor_positions.values()) == len(set(anchor_positions.values())),
              f'Invalid non-wire class-table observations: {owner}')
    bindings = []
    seen = {(layout, index) for _, layout, index, *_ in base['rpcs']}
    direct_paths = set()
    for rpc in data['rpcs'] + data['support']:
        owner, name = rpc['path'].rsplit('.', 1)
        offset = 0
        for _, _, pos, size, _ in rpc['parameters']:
            check(pos >= offset and size > 0 and pos + size <= rpc['parameter_size'],
                  f'Invalid parameter struct {name}')
            offset = pos + size
        cache = rpc['cache_entry']
        if cache is None:
            check(rpc['field_net_index'] is None, f'Uncorroborated RPC index: {rpc["path"]}')
            continue
        index, checksum, record = cache
        raw = bytes.fromhex(record)
        check(rpc['field_net_index'] == index and checksum >= 0 and len(raw) == 24
              and int.from_bytes(raw[8:12], 'little') == index
              and int.from_bytes(raw[12:16], 'little') == checksum,
              f'RPC field index is not cross-checked against the class cache: {rpc["path"]}')
        path = rpc['path']
        layout = RPC_LAYOUT_OVERRIDES.get(path, OWNERS.get(owner, owner.rsplit('.', 1)[-1]))
        server = rpc['direction'] == 'server'
        check((layout, index) not in seen, f'Duplicate wire index in {layout}: {index}')
        seen.add((layout, index))
        direct_paths.add(path)
        bindings.append((name, layout, index, server))
    for name, signature in ACTIVE.items():
        rpc = next((row for row in data['rpcs'] if row['path'].rsplit('.', 1)[-1] == name), None)
        if rpc is None:
            rpc = next(row for row in data['support'] if row['path'].rsplit('.', 1)[-1] == name)
        check(rpc['direction'] == ('server' if name.startswith('Server') else 'client')
              and rpc['reliable'] and signature.split() == [p[1] for p in rpc['parameters']],
              f'Unexpected RPC direction, reliability or signature: {name}')
    captured_player_classes = {
        key for key, _, _ in base['bounds'] if key.startswith('HTPlayerCharacter@')
    }
    # Character-specific layouts added by the latest dump are represented in this
    # gameplay evidence even when the older SDK projection did not contain a bound.
    captured_player_classes.update(key for key, *_ in data['fields'] if key.startswith('HTPlayerCharacter@'))
    expected_fields = {(key, field_name): kind for key in captured_player_classes
                       for field_name, kind in PLAYER_CHARACTER_FIELDS.values()}
    used = {(key, handle) for key, _, handle, *_ in base['fields']}
    for key, name, handle, kind, custom, path, _ in data['fields']:
        check((key, name) in expected_fields and kind == expected_fields[(key, name)]
              and custom == 0 and handle > 0 and (key, handle) not in used
              and PLAYER_CHARACTER_FIELDS[path.split('.')[-1]] == (name, kind),
              f'Invalid PlayerCharacter handle: {path}')
        del expected_fields[(key, name)]
        used.add((key, handle))
    check(not expected_fields, f'Missing PlayerCharacter handles: {sorted(expected_fields)}')
    return bindings


def unsupported_server_rpcs(data):
    active = {'ServerSetFormationPersistent', 'ServerRequestTPSVehicleLean', 'ServerSetCampPlanName'}
    return [r['path'].rsplit('.', 1)[1] for r in data['rpcs'] + data['support']
            if r['direction'] == 'server' and r['path'].rsplit('.', 1)[1] not in active]


def encode(data):
    lines = []
    for key, val in data.items():
        body = ('[\n    ' + ',\n    '.join(json.dumps(r) for r in val) + '\n  ]'
                if isinstance(val, list) else json.dumps(val, indent=2).replace('\n', '\n  '))
        lines.append(f'  "{key}": {body}')
    return ('{\n' + ',\n'.join(lines) + '\n}\n').encode()


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dumper-out', type=Path)
    parser.add_argument('--previous-sdk', type=Path)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    if bool(args.dumper_out) != bool(args.previous_sdk) or not args.dumper_out and not args.check:
        parser.error('Supply both --dumper-out and --previous-sdk, or use --check for offline validation')
    evidence = collect(args.dumper_out, args.previous_sdk) if args.dumper_out else read(EVIDENCE)
    active = project(evidence, read(BASE))
    raw = encode(evidence)
    if args.check:
        check(raw == EVIDENCE.read_bytes(), 'Gameplay evidence is stale')
    else:
        EVIDENCE.write_bytes(raw)
    print(f'[PASS] {len(evidence["rpcs"])} declarations (direct cache indices: '
          f'{sum(r["cache_entry"] is not None for r in evidence["rpcs"])}/71), '
          f'{len(evidence["classes"])} replicated owners; {len(active)} bindings including support; '
          f'{len(evidence["other_additions"])} additional declarations recorded outside scope; sha256={digest(raw)}')
