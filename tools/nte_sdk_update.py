"""Produce the 1.5.13 protocol metadata from the saved SDK and its capture."""
import hashlib
import json
import re
from pathlib import Path

from nte_sdk_network import inspect_network, inspect_runtime_mapping

RELEASE = '1.5.13'
BUILD = 'c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3'
FORMAT = 'mintserver-1.5.13-sdk-evidence-v1'

RPC = re.compile(r'new\(MintServerRpc\.(\w+), "([^"]+)", (\d+), (true|false)\)')
FIELD = re.compile(r'new\("([^"]+)", "([^"]+)", (\d+), "([^"]+)", (\d+)\)')


def project(out, rpc_paths, previous, report, expanded, combat, formations, validate_version, sdk_dir=None):
    sdk = sdk_dir or (out / 'sdk/CppSDK')
    manifest_path = sdk / 'sdk_manifest.json'
    manifest = json.loads(manifest_path.read_bytes())
    build = manifest['source_build']
    if build != {'module': 'HTGame.exe', 'sha256': BUILD}:
        raise ValueError('The SDK does not belong to the reviewed 1.5.13 build')
    capture = out / 'reflection' / Path(manifest['source_capture']).name
    if (not manifest.get('sdk_validated_subset') or not manifest['network_source']['reflection_capture_success']
            or Path(manifest['network_source']['capture']).name != capture.name):
        raise ValueError('The SDK is missing a validated reflection source')
    network_header = sdk / 'Network.hpp'
    network_file = sdk / 'network_metadata.json'
    mapping_file = capture / 'runtime_mapping.json'
    if not mapping_file.exists():
        raise ValueError(f'Capture {capture.name} has no runtime_mapping.json (runtime_mapping_status may be not_observed)')
    version_file = capture / 'network_version.json'
    types_file = capture / 'types.jsonl'
    selected = [{'path': rpc_paths[name], 'direction': 'server' if server == 'true' else 'client'}
                for name, _, _, server in RPC.findall(previous)]
    network = inspect_network(network_header.read_bytes(), manifest, selected)
    inspect_runtime_mapping(mapping_file, build, network)
    mapping = json.loads(mapping_file.read_bytes())
    recorded = json.loads(network_file.read_bytes())['network_version']
    record = json.loads(version_file.read_bytes())
    version = validate_version(json.dumps({
        'format': 'eboncore-observed-local-network-version-v1',
        'source_build_sha256': BUILD,
        'verification_status': 'verified_cached_double_read_and_sdk_cross_check',
        'local_network_version': recorded['value'],
        'captured_record': record,
        'validation_result': recorded,
    }).encode(), BUILD)
    if (manifest['network']['local_network_version'] != version
            or record['status'] != 'observed_cached' or recorded['status'] != record['status']):
        raise ValueError('SDK and capture disagree on the observed local network version')

    old_indices = {row['path']: row for row in report['network_metadata']['runtime_field_indices']}
    indices = {row['path']: row for row in network['runtime_field_indices']}
    declarations = {row['path']: row for row in network['selected_rpcs']}
    rpcs = []
    for name, layout, _, server in RPC.findall(previous):
        path = rpc_paths[name]
        row = indices[path]
        if (row['class'] != old_indices[path]['class'] or row['checksum'] != old_indices[path]['checksum']
                or declarations[path]['field_net_index'] != row['field_net_index']):
            raise ValueError(f'RPC owner, compatibility checksum or declaration changed: {path}')
        rpcs.append([name, layout, row['field_net_index'], server == 'true', path, row['checksum']])

    layouts = {row['class']: row for row in mapping['rep_layouts']}
    caches = {row['class']: row for row in mapping['class_net_caches']}
    classes, net_functions, types_sha256, item_shapes = blueprint_network_members(types_file)
    excluded = manifest['excluded_types']
    bounds, seen_fields = [], {}
    for layout in expanded['layouts']:
        key, owner = layout['layout_key'], layout['class_path']
        current = layouts[owner]
        # The FastArray item has no independent network class cache.
        if key != 'GameplayAbilitySpec':
            anchor = verified_cache_owner(owner, caches, classes, net_functions, excluded)
            cache = caches[anchor]
            bounds.append([key, cache['fields_base'] + len(cache['entries']), anchor])
        for field in layout['fields']:
            previous_parent = field['parent_record']
            command = match_command(current, field)
            parent = current['parents'][command['parent_index']]
            if any(parent[name] != previous_parent[name] for name in
                   ('path', 'array_index', 'cmd_start', 'cmd_end', 'lifetime_condition')):
                raise ValueError(f'Replication parent changed for {key}.{field["field"]}')
            delta = field.get('custom_field_evidence')
            custom_index = 0
            if delta:
                cached = indices[command['parent_path']]
                if cached['checksum'] != delta['checksum']:
                    raise ValueError(f'Custom delta checksum changed for {key}.{field["field"]}')
                custom_index = cached['field_net_index']
            seen_fields[(key, field['field'])] = (command, custom_index)
    owners = {row['layout_key']: row['class_path'] for row in expanded['layouts']}
    for spec, name in ((combat['hidden_fields'], 'hidden'), (formations['controlled_fields'], 'is_controlled_character')):
        for field in spec:
            key = field['layout']
            seen_fields[(key, name)] = (match_command(layouts[owners[key]], field['command']), 0)

    fields = []
    for key, name, _, kind, _ in FIELD.findall(previous):
        command, custom_index = seen_fields.pop((key, name))
        fields.append([key, name, 0 if custom_index else command['relative_handle'],
                       kind, custom_index, command['cmd_index'], command['offset']])
    if seen_fields:
        raise ValueError('SDK projection contains unmapped server field semantics')

    entry = entry_observations(capture, mapping, fields)
    entry['inventory_property_counts'] = item_shapes
    return {
        'format': FORMAT, 'release': RELEASE, 'module_sha256': BUILD,
        'network_version': version, 'packet_verified': False, 'capture': capture.name,
        'source_sha256': {**{path.name: hashlib.sha256(path.read_bytes()).hexdigest()
                             for path in (manifest_path, network_header, network_file, mapping_file, version_file)},
                          types_file.name: types_sha256},
        'entry_observations': entry, 'rpcs': rpcs, 'fields': fields, 'bounds': bounds,
    }


def entry_observations(capture, mapping, fields):
    """Bind the initial PlayerState bit and ability-container dispatch to this build."""
    source = capture / 'network_code_evidence.json'
    if not source.is_file():
        raise ValueError('Entry verification requires a same-build network_code_evidence.json')
    code = json.loads(source.read_bytes())
    if code['module_sha256'] != BUILD:
        raise ValueError('Entry code evidence comes from a different build')

    def region(rva, size, expected):
        for block in code['code_blocks']:
            start = int(block['rva'], 16)
            offset = rva - start
            if block['executable'] and 0 <= offset and offset + size <= block['size']:
                raw = bytes.fromhex(block['bytes'])
                digest = hashlib.sha256(raw[offset:offset + size]).hexdigest()
                if hashlib.sha256(raw).hexdigest() != block['sha256'] or digest != expected:
                    raise ValueError(f'Entry code bytes differ at {rva:#x}')
                return {'rva': hex(rva), 'size': size, 'sha256': digest}
        raise ValueError(f'Entry code region is missing at {rva:#x}')

    state_class = '/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase'
    state = next(v for v in code['vtables'] if v['object'] == state_class + '.Default__BP_PlayerStateBase_C')
    ability = next(s for s in code['struct_ops'] if s['path'] == '/Script/GameplayAbilities.GameplayAbilitySpecContainer')
    container = next(l for l in mapping['rep_layouts'] if l['class'] == '/Script/HTGame.HTAbilitySystemComponent')
    scoped = {row[5] for row in fields if row[0] == 'GameplayAbilitySpec'}
    commands = [c for c in container['commands'] if c['cmd_index'] in scoped]
    if (len(scoped) != 7 or len(commands) != 7 or {c['scope_cmd_index'] for c in commands} != {13}
            or sorted(c['relative_handle'] for c in commands) != list(range(1, 8))):
        raise ValueError('The seven nested ability handles are not present under the observed Items scope')
    return {
        'code_source_sha256': hashlib.sha256(source.read_bytes()).hexdigest(),
        'player_state_open': region(int(state['entries'][0x490 // 8], 16), 77,
            'c12162d7e00ce697a00155616d8822b4066eafc8ac8e764e38726d70ba282b7a'),
        'actor_channel_dispatch': region(0x4223bd2, 20,
            'f4f2992b19725a6b667d7835c11e0e4bc6a10a482affa09e1c059d12dc889336'),
        'ability_delta_entry': region(int(ability['net_delta_serialize_rva'], 16), 8,
            '9417d7c028e9c1027309140bc3ada16aa218d2f2e7b5ef13c6cbda7f6a18cd2b'),
        'ability_delta_dispatch': region(0x50d4380, 15,
            'e44902efc407fb13936effa6360c7a83ec4020e2656f57cff6d437885e408053'),
    }


def blueprint_network_members(types_file):
    classes, net_functions = {}, set()
    digest = hashlib.sha256()
    docs = Path(__file__).resolve().parents[1] / 'docs/protocol-update'
    inventory = json.loads((docs / '2026-11-15/out/inventory-notify-evidence.json').read_bytes())
    characters = json.loads((docs / '2026-11-20/character-item-evidence.json').read_bytes())
    kinds = {'Int32': 'IntProperty', 'UInt32': 'UInt32Property', 'Byte': 'ByteProperty'}
    expected = {'HTItemNetInfo': [(f['name'].casefold(), f['kind']) for f in inventory['item_fields']]}
    for name, fields in characters['struct_fields'].items():
        expected[name] = [(f['name'].casefold(), kinds.get(f['kind'], f['kind'] + 'Property')) for f in fields]
    counts = {}
    init_notify = None
    with types_file.open('rb') as stream:
        for line in stream:
            digest.update(line)
            row = json.loads(line)
            name = row['name']
            if row['kind'] == 'struct' and name in expected and row['path'] == '/Script/HTGame.' + name:
                actual = [(f['name'].casefold(), f['type']) for f in row['fields'] if f['kind'] == 'property']
                if actual != expected[name] or not row['complete']:
                    raise ValueError(f'1.5.13 inventory field order/type changed for {name}')
                counts[name] = len(actual)
            elif row['path'] == '/Script/HTGame.ENotifyItemType' and row['kind'] == 'enum':
                values = {v['name'].split('::')[-1]: v['value'] for v in row['enum_values']}
                init_notify = (values.get('NOTIFY_INIT_ITEMS'), max(values.values()).bit_length())
            if row['kind'] == 'class' and not row['path'].startswith('/Script/'):
                classes[row['path']] = row
            elif row['kind'] == 'function' and int(row['flags'] or '0', 16) & 0x40:
                net_functions.add(row['path'].rsplit('.', 1)[0])
    if set(counts) != set(expected) or init_notify != (3, 7):
        raise ValueError('Missing 1.5.13 inventory schema or initial notification enum evidence')
    return classes, net_functions, digest.hexdigest(), counts


def verified_cache_owner(owner, caches, classes, net_functions, excluded):
    visited = set()
    while owner not in caches:
        row = classes.get(owner)
        if (not row or not row['complete'] or not row['super'] or owner in visited or owner in net_functions
                or any(int(field['flags'], 16) & 0x20 for field in row['fields'])
                or any(item.startswith((owner + ': ', owner + '.')) for item in excluded)):
            raise ValueError(f'No observed cache or complete network-field-free blueprint for {owner}')
        visited.add(owner)
        owner = row['super']
    return owner


def match_command(layout, old):
    identity = ('path', 'parent_path', 'scope_cmd_index', 'type')
    matches = [row for row in layout['commands'] if all(row.get(key) == old[key] for key in identity)]
    if len(matches) != 1:
        raise ValueError(f'Missing or ambiguous replication command for {layout["class"]}: {old["path"]}')
    return matches[0]


def evidence_text(evidence):
    lines = ['{']
    for name, value in evidence.items():
        key = json.dumps(name)
        if name in ('rpcs', 'fields', 'bounds'):
            entries = ',\n'.join('    ' + json.dumps(row) for row in value)
            lines.append(f'  {key}: [\n{entries}\n  ],')
        else:
            lines.append(f'  {key}: {json.dumps(value)},')
    lines[-1] = lines[-1].removesuffix(',')
    return '\n'.join([*lines, '}', ''])


def generate(data, previous):
    evidence = json.loads(data)
    if (evidence['format'] != FORMAT or evidence['release'] != RELEASE or evidence['module_sha256'] != BUILD
            or evidence['packet_verified'] is not False or not 0 <= evidence['network_version'] <= 0xffffffff):
        raise ValueError('Unexpected 1.5.13 SDK evidence identity')
    rpcs, fields, bounds = evidence['rpcs'], evidence['fields'], evidence['bounds']
    if ([(n, l, s) for n, l, _, s, _, _ in rpcs]
            != [(n, l, s == 'true') for n, l, _, s in RPC.findall(previous)]
            or [(l, n) for l, n, *_ in fields] != [(l, n) for l, n, *_ in FIELD.findall(previous)]):
        raise ValueError('1.5.13 evidence must cover every projected RPC and replication field')
    expected_bounds = {key for key, *_ in fields}
    variant_types = {key.split('@', 1)[0] for key in expected_bounds if '@' in key}
    expected_bounds.update(key for _, key, *_ in rpcs if key not in variant_types)
    expected_bounds.remove('GameplayAbilitySpec')
    if {key for key, _, _ in bounds} != expected_bounds or len(bounds) != len(expected_bounds):
        raise ValueError('1.5.13 evidence must contain one bound per network class projection')
    quote = json.dumps
    lines = [
        '// Generated by tools/generate_nte_profile.py from the historical 1.5.13 SDK evidence.',
        '// Evidence SHA-256: ' + hashlib.sha256(data).hexdigest(),
        'using MintServer.NteProtocol;', '',
        'namespace MintServer.Tests;', '',
        'internal static partial class HistoricalClientProfiles', '{',
        '    public static MintServerProtocolProfile Client1513 { get; } = new(',
        f'        "native-{BUILD[:12]}", "{BUILD}", {evidence["network_version"]}U, false,', '    [',
    ]
    lines.extend(f'        new(MintServerRpc.{name}, {quote(layout)}, {index}, {str(server).lower()}),'
                 for name, layout, index, server, _, _ in rpcs)
    lines.extend(['    ],', '    ['])
    lines.extend(f'        new({quote(layout)}, {quote(name)}, {handle}, {quote(kind)}, {index}),'
                 for layout, name, handle, kind, index, _, _ in fields)
    lines.extend(['    ],', '    ['])
    lines.extend(f'        new({quote(layout)}, {maximum}),' for layout, maximum, _ in bounds)
    lines.extend([
        '    ],', '    [',
        '        "1.5.13 ActorChannel open and startup packet framing",',
        '        "1.5.13 custom wire codecs, including GameplayAbilitySpec FastArray, inventory notifications and PlayerState initialization",',
        '        "1.5.13 GameSDK message schema and version notification"',
        f'    ], clientVersion: "{RELEASE}");', '}', '',
    ])
    return '\n'.join(lines)
