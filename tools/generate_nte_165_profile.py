"""Generate a source-bound, code-evidence-verified 1.6.5 profile from the supplied SDK."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
import struct

from generate_nte_profile import validate_native_network_version
from generate_nte_1514_profile import (
    ADDITIONAL_FIELDS_1514,
    blueprint_class_signature,
    cache_signature,
    layout_signature,
    projected_bounds,
    read_code_region,
    read_json,
    sha256,
)
from nte_sdk_network import inspect_network, inspect_runtime_mapping, validate_and_normalize_rep_layout
from nte_sdk_update import evidence_text, match_command, verified_cache_owner
import nte_165_gameplay as gameplay

ROOT = Path(__file__).resolve().parents[1]
RELEASE = '1.6.5'
BUILD = '6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3'
FORMAT = 'mintserver-1.6.5-sdk-evidence-v1'
PREVIOUS = ROOT / 'docs/protocol-update/2026-12-05/sdk-network-evidence.json'
EVIDENCE = ROOT / 'docs/protocol-update/2026-12-19/sdk-network-evidence.json'
CHARACTER_ITEM_EVIDENCE = ROOT / 'docs/protocol-update/2026-12-19/character-item-evidence.json'
EXPANDED = ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json'
COMBAT = ROOT / 'docs/protocol-update/2026-11-21/combat/protocol.spec.json'
FORMATION_DISPLAY = ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json'
OUTPUT = ROOT / 'NteProtocol/MintServer165.Generated.cs'
RPC_ENUM_SOURCE = ROOT / 'NteProtocol/MintServerProtocolProfile.cs'
WIRE_REFERENCE = ROOT / 'docs/protocol-update/2026-11-15/out/custom-wire-evidence.json'

# Directly reflected HTPlayerState world-level RPCs. These are anchored by the
# checked-in client schema/reflection exports (client/one/schema.json and
# docs/protocol-update/2026-12-19/replication-layout-evidence.json), not by
# class position. Keep them here until a packet capture adds them to the
# selected SDK evidence set.
EXTRA_CONFIRMED_RPCS_165 = [
    ('ServerWorldLevelRPC', 'PlayerState', 897, True),
    ('ClientWorldLevelRPC', 'PlayerState', 483, False),
    ('ClientNotifyWorldLevelChange', 'PlayerState', 353, False),
]

WIRE_STRUCTS = {
    '/Script/GameplayAbilities.GameplayAbilitySpecContainer',
    '/Script/Engine.UniqueNetIdRepl',
    '/Script/GameplayTags.GameplayTagContainer',
    '/Script/HottaFramework.ParameterWrapperArray',
    '/Script/HottaFramework.HottaRpcMessage',
    '/Script/HottaFramework.HottaReplicatedObjectPropertyContainer',
    '/Script/HTGame.HTItemNetInfo',
    '/Script/HTGame.CharacterItemNetInfo',
}

PLAYER_STATE_OPEN_SHA256 = '220c57f791557373af9b8f13e9654489e05a3230dd3fc3eae689f2d4b707ab84'
ACTOR_CHANNEL_DISPATCH_RVA = 0x4254912
ACTOR_CHANNEL_DISPATCH_SHA256 = 'f4f2992b19725a6b667d7835c11e0e4bc6a10a482affa09e1c059d12dc889336'
ABILITY_DELTA_DISPATCH_SHA256 = '7aac03c39f7e5775e5a23f5aacdeca61899c377d0584448579777602e9864723'
INVENTORY_PAYLOAD_DESERIALIZE_RVA = 0x8a3d9f0
INVENTORY_PAYLOAD_DESERIALIZE_SIZE = 1517
INVENTORY_PAYLOAD_DESERIALIZE_SHA256 = 'd09e95179e7975b2b24d7c7bdffdeda7577fc79616198d46c2a9f575955c580e'
ENTRY_CODE_SOURCE_SHA256 = 'bd01a7edc0536208f7d707256a74e2e2e26c94eaadc0a265942f0c78d906fd8f'
ENTRY_CODE_BLOCKS = {
    'player_state_slot_0x490': (0x8472810, 2048, '5c26eba1981087506b2f5e3c7899dc62986f3c142e02e946d09a9be4a0e567fd'),
    'ability_net_delta_serialize': (0x5042ed0, 2048, '504e5c19fae6c1f5a2de96e3e4661f9eb0d3c3d638afdae04a22a0aac848b44f'),
    'inventory_payload_deserialize': (
        INVENTORY_PAYLOAD_DESERIALIZE_RVA,
        INVENTORY_PAYLOAD_DESERIALIZE_SIZE,
        INVENTORY_PAYLOAD_DESERIALIZE_SHA256,
    ),
}

PENDING_PACKET_REVIEWS_165 = [
    '1.6.5 real-client world entry and gameplay wire capture (login, ClientInventoryNotifyMessage ItemPayload, gacha, cultivation, teleport, character switch, combat, social/mail)',
    '1.6.5 DT_Character blueprint actor layouts beyond Mint fallback template',
    '1.6.5 offline cooked pak extraction for CurveTables, GachaCatalog, LocalizationCatalog, OfflineCombatSupplement and InventoryCatalog',
]

EXPECTED_INVENTORY_STRUCTS_165 = {
    'HTItemNetInfo': [
        ('ItemID', 'NameProperty'),
        ('UniqueID', 'StructProperty'),
        ('Amount', 'Int64Property'),
        ('Durable', 'IntProperty'),
        ('CreateTime', 'Int64Property'),
        ('ExpireTime', 'Int64Property'),
        ('CharacterNetInfo', 'ArrayProperty'),
        ('ForkNetInfo', 'ArrayProperty'),
        ('EquipmentNetInfo', 'ArrayProperty'),
        ('FishNetInfo', 'ArrayProperty'),
        ('RandomModifyBaseData', 'ArrayProperty'),
        ('RandomModifyData', 'ArrayProperty'),
        ('ShortcutUseTimer', 'DoubleProperty'),
        ('CanUseUtcTimeTicks', 'Int64Property'),
        ('bIsTemporary', 'BoolProperty'),
        ('IsEquiped', 'IntProperty'),
        ('ExtraJsonData', 'StrProperty'),
    ],
    'CharacterItemNetInfo': [
        ('CharacterLevel', 'IntProperty'),
        ('BreakthroughLevel', 'IntProperty'),
        ('ForkItemNetId', 'StructProperty'),
        ('AwakenLevel', 'IntProperty'),
        ('SaveHPPercent', 'FloatProperty'),
        ('SaveHPMax', 'FloatProperty'),
        ('SaveCharge', 'FloatProperty'),
        ('SaveHeterochrome', 'FloatProperty'),
        ('SaveSatiety', 'FloatProperty'),
        ('SaveSatietyChangeTime', 'DoubleProperty'),
        ('SaveSatietyMaxValue', 'FloatProperty'),
        ('SaveIsDead', 'BoolProperty'),
        ('EXP', 'IntProperty'),
        ('SkillLevelData', 'ArrayProperty'),
        ('EquipmentSlots', 'ArrayProperty'),
        ('EquipCoreSlots', 'ArrayProperty'),
        ('FileRead', 'ArrayProperty'),
        ('AwakenEffectDataLists', 'ArrayProperty'),
        ('PassiveSkillData', 'ArrayProperty'),
        ('StolenAbility', 'StructProperty'),
        ('CityAbilityLevelData', 'ArrayProperty'),
        ('AppearanceEquipData', 'ArrayProperty'),
        ('FashionDyeDataArray', 'ArrayProperty'),
        ('DecorationEquipData', 'ArrayProperty'),
        ('DecorationEmojiEquipData', 'ArrayProperty'),
        ('BreakRewardGetLevels', 'ArrayProperty'),
        ('ChiichanRewardCount', 'IntProperty'),
        ('ChiichanDailyMaxFons', 'IntProperty'),
        ('HanielUIStack', 'IntProperty'),
        ('ChaosSinsCore', 'IntProperty'),
    ],
    'StolenAbilityNetInfo': [
        ('AbilityClass', 'SoftClassProperty'),
        ('TargetAvatarClass', 'SoftClassProperty'),
        ('TargetAtk', 'FloatProperty'),
    ],
    'HTItemNetID': [
        ('solt', 'UInt32Property'),
        ('serial', 'UInt32Property'),
    ],
    'CharacterItemFashionDyeData': [
        ('FashionID', 'NameProperty'),
        ('CurrentDyeID', 'IntProperty'),
    ],
    'DecorationEmojiEquipData': [
        ('FashionID', 'NameProperty'),
        ('DecorationId', 'NameProperty'),
        ('EmojiId', 'NameProperty'),
    ],
}


def validate_runtime_mapping_standalone(mapping_path):
    data = mapping_path.read_bytes()
    mapping = json.loads(data)
    if mapping.get('format') != 'EbonRuntimeMapping-v1' or mapping.get('module_sha256') != BUILD:
        raise ValueError(f'Runtime mapping format or target build differs: {mapping_path}')
    for cache in mapping['class_net_caches']:
        owner = cache['class']
        if cache.get('validation') != 'runtime_cross_checked':
            raise ValueError(f'Runtime cache is not cross checked: {owner}')
        base = cache['fields_base']
        indices = [row['field_net_index'] for row in cache['entries']]
        if sorted(indices) != list(range(base, base + len(indices))):
            raise ValueError(f'Runtime cache indices are not contiguous: {owner}')
        header = bytes.fromhex(cache['header_bytes'])
        if (len(header) != 48 or struct.unpack_from('<I', header)[0] != base
                or struct.unpack_from('<I', header, 40)[0] != len(indices)):
            raise ValueError(f'Runtime cache header disagrees: {owner}')
        for row in cache['entries']:
            raw = bytes.fromhex(row['record_bytes'])
            if (row.get('incompatible') or len(raw) != 24
                    or struct.unpack_from('<II', raw, 8) != (row['field_net_index'], row['checksum'])):
                raise ValueError(f'Runtime field bytes disagree: {owner}.{row["path"]}')
    for layout in mapping['rep_layouts']:
        validate_and_normalize_rep_layout(layout)
    return mapping, hashlib.sha256(data).hexdigest()


def inspect_types_165(types_file):
    classes, net_functions = {}, set()
    digest = hashlib.sha256()
    counts = {}
    struct_schemas = {}
    notify_meta = None
    appearance_c2s = None
    appearance_s2c = None
    weapon_hold_state = None
    inventory_rpc_payload = None
    expected_lower = {
        name: [(fname.casefold(), ftype) for fname, ftype in fields]
        for name, fields in EXPECTED_INVENTORY_STRUCTS_165.items()
    }
    schema_export_names = {
        'HTItemNetInfo', 'CharacterItemNetInfo', 'StolenAbilityNetInfo', 'HTItemNetID',
        'CharacterItemFashionDyeData', 'DecorationEmojiEquipData',
        'SkillLevelData', 'CityAbilityLevelData', 'AwakenEffectData',
    }
    with types_file.open('rb') as stream:
        for line in stream:
            digest.update(line)
            row = json.loads(line)
            kind = row['kind']
            path = row['path']
            name = row['name']
            if kind == 'struct' and path == '/Script/HTGame.' + name:
                if name in expected_lower:
                    actual = [(f['name'].casefold(), f['type']) for f in row['fields'] if f['kind'] == 'property']
                    if actual != expected_lower[name] or not row['complete']:
                        raise ValueError(f'1.6.5 inventory field order/type changed for {name}')
                    counts[name] = len(actual)
                if name in schema_export_names:
                    struct_schemas[name] = _export_struct_fields(row)
            elif kind == 'enum' and path == '/Script/HTGame.ENotifyItemType':
                values = {v['name'].split('::')[-1]: v['value'] for v in row['enum_values']}
                notify_meta = (values.get('NOTIFY_INIT_ITEMS'), max(values.values()), max(values.values()).bit_length())
            elif kind == 'enum' and path == '/Script/HTGame.EAppearanceMsgCToS':
                values = {v['name'].split('::')[-1]: v['value'] for v in row['enum_values']}
                appearance_c2s = (max(values.values()), max(values.values()).bit_length())
            elif kind == 'enum' and path == '/Script/HTGame.EAppearanceMsgSToC':
                values = {v['name'].split('::')[-1]: v['value'] for v in row['enum_values']}
                appearance_s2c = (max(values.values()), max(values.values()).bit_length())
            elif kind == 'enum' and path == '/Script/HTGame.EWeaponHoldStateType':
                values = {v['name'].split('::')[-1]: v['value'] for v in row['enum_values']}
                weapon_hold_state = (max(values.values()), max(values.values()).bit_length())
            elif kind == 'function' and path == '/Script/HTGame.HTPlayerController.ClientInventoryNotifyMessage':
                params = [(f['name'], f['type'], (f.get('detail') or {}).get('inner', {}).get('type'))
                          for f in row['fields'] if f['kind'] == 'property']
                inventory_rpc_payload = params
            if kind == 'class' and not path.startswith('/Script/'):
                classes[path] = row
            elif kind == 'function' and int(row['flags'] or '0', 16) & 0x40:
                net_functions.add(path.rsplit('.', 1)[0])
    if set(counts) != set(expected_lower):
        raise ValueError(f'Missing 1.6.5 inventory structs: {sorted(set(expected_lower) - set(counts))}')
    if notify_meta != (3, 77, 7):
        raise ValueError(f'Unexpected 1.6.5 ENotifyItemType metadata: {notify_meta}')
    if appearance_c2s != (9, 4) or appearance_s2c != (6, 3):
        raise ValueError(f'Unexpected 1.6.5 appearance enum widths: c2s={appearance_c2s}, s2c={appearance_s2c}')
    if weapon_hold_state != (5, 3):
        raise ValueError(f'Unexpected 1.6.5 EWeaponHoldStateType metadata: {weapon_hold_state}')
    expected_rpc_params = [
        ('pInventory', 'ObjectProperty', None),
        ('NotifyType', 'EnumProperty', None),
        ('ItemPayload', 'ArrayProperty', 'ByteProperty'),
        ('Parameters', 'StructProperty', None),
    ]
    if inventory_rpc_payload != expected_rpc_params:
        raise ValueError(f'Unexpected 1.6.5 ClientInventoryNotifyMessage signature: {inventory_rpc_payload}')
    return classes, net_functions, digest.hexdigest(), counts, struct_schemas


def _export_struct_fields(row):
    out = []
    kind_map = {
        'IntProperty': 'Int32',
        'UInt32Property': 'UInt32',
        'Int64Property': 'Int64',
        'FloatProperty': 'Float',
        'DoubleProperty': 'Double',
        'BoolProperty': 'Bool',
        'ByteProperty': 'Byte',
        'NameProperty': 'Name',
        'StrProperty': 'String',
        'ClassProperty': 'Class',
        'SoftClassProperty': 'SoftClass',
        'StructProperty': 'Struct',
        'ArrayProperty': 'Array',
    }
    for fld in row['fields']:
        if fld['kind'] != 'property':
            continue
        ftype = fld['type']
        entry = {'name': fld['name'], 'kind': kind_map.get(ftype, ftype), 'offset': fld['offset']}
        if ftype == 'StructProperty':
            entry['struct'] = fld['target'].rsplit('.', 1)[-1]
        elif ftype == 'ArrayProperty':
            inner = (fld.get('detail') or {}).get('inner') or {}
            itype = inner.get('type')
            if itype == 'StructProperty':
                entry['element'] = inner['target'].rsplit('.', 1)[-1]
            elif itype == 'NameProperty':
                entry['element'] = 'FName'
            elif itype == 'IntProperty':
                entry['element'] = 'std::int32_t'
            else:
                entry['element'] = itype or 'Unknown'
        out.append(entry)
    return out


def compare_reflection_165(types_file):
    baseline = read_json(WIRE_REFERENCE)['selected_reflection']
    expected = {row['path']: row for row in baseline}
    found = {}
    keys = ('kind', 'name', 'type', 'offset', 'element_size', 'array_dim', 'size', 'flags', 'target',
            'role', 'bool_mask', 'rep_index', 'rep_condition', 'rep_notify')

    def signature(record):
        return [record.get(k) for k in ('kind', 'size', 'super', 'flags', 'parameter_size')], [
            [field.get(k) for k in keys] for field in record['fields']]

    with types_file.open('rb') as stream:
        for line in stream:
            row = json.loads(line)
            path = row['path']
            if path not in expected:
                continue
            old = expected[path]
            if path in found or not row['complete']:
                raise ValueError(f'Duplicate or incomplete wire declaration: {path}')
            if 'fields' not in old:
                values = {item['name']: item['value'] for item in row['enum_values']}
                if any(values.get(item['name']) != item['value'] for item in old['enum_values']):
                    raise ValueError(f'Wire enum differs from reviewed declarations: {path}')
                found[path] = {'enum_members': len(old['enum_values'])}
                continue
            if signature(row) != signature(old):
                raise ValueError(f'Wire declaration differs from reviewed fields: {path}')
            found[path] = {'fields': len(row['fields'])}
    if found.keys() != expected.keys():
        raise ValueError(f'Missing wire declarations: {sorted(expected.keys() - found.keys())}')
    return dict(sorted(found.items()))


def inspect_entry_code_165(capture, *, require_inventory_payload=True):
    source = capture / 'network_code_evidence.json'
    if not source.is_file():
        raise ValueError(f'Missing network_code_evidence.json in {capture.name}')
    raw_source = source.read_bytes()
    code = json.loads(raw_source)
    if code.get('module_sha256') != BUILD:
        raise ValueError(f'Entry code evidence comes from a different build in {capture.name}')
    ops = {
        op['path']: {
            key: op[key]
            for key in ('struct_flags', 'ops_size', 'ops_align', 'net_serialize_rva', 'net_delta_serialize_rva')
        }
        for op in code['struct_ops'] if op['path'] in WIRE_STRUCTS
    }
    if ops.keys() != WIRE_STRUCTS:
        raise ValueError(f'Missing serializer declarations in {capture.name}: {sorted(WIRE_STRUCTS - ops.keys())}')
    state_class = '/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase'
    state = next(v for v in code['vtables'] if v['object'] == state_class + '.Default__BP_PlayerStateBase_C')
    ps_rva = int(state['entries'][0x490 // 8], 16)
    ps_bytes = read_code_region(code, ps_rva, 77)
    ps_sha = hashlib.sha256(ps_bytes).hexdigest()
    if ps_sha != PLAYER_STATE_OPEN_SHA256:
        raise ValueError(f'BP_PlayerStateBase open callback bytes differ at {ps_rva:#x}')
    ac_bytes = read_code_region(code, ACTOR_CHANNEL_DISPATCH_RVA, 20)
    ac_sha = hashlib.sha256(ac_bytes).hexdigest()
    if ac_sha != ACTOR_CHANNEL_DISPATCH_SHA256:
        raise ValueError(f'ActorChannel dispatch bytes differ at {ACTOR_CHANNEL_DISPATCH_RVA:#x}')
    ability = next(s for s in code['struct_ops'] if s['path'] == '/Script/GameplayAbilities.GameplayAbilitySpecContainer')
    ab_entry_rva = int(ability['net_delta_serialize_rva'], 16)
    ab_entry_bytes = read_code_region(code, ab_entry_rva, 8)
    if ab_entry_bytes[:4] != bytes.fromhex('498bc8e9'):
        raise ValueError(f'Unexpected GameplayAbilitySpecContainer NetDeltaSerialize prologue at {ab_entry_rva:#x}')
    ab_dispatch_rva = ab_entry_rva + 8 + struct.unpack_from('<i', ab_entry_bytes, 4)[0]
    ab_dispatch_bytes = read_code_region(code, ab_dispatch_rva, 15)
    ab_dispatch_sha = hashlib.sha256(ab_dispatch_bytes).hexdigest()
    if ab_dispatch_sha != ABILITY_DELTA_DISPATCH_SHA256:
        raise ValueError(f'Ability delta dispatch bytes differ at {ab_dispatch_rva:#x}')
    inv_obs = None
    try:
        inv_bytes = read_code_region(code, INVENTORY_PAYLOAD_DESERIALIZE_RVA, INVENTORY_PAYLOAD_DESERIALIZE_SIZE)
        inv_sha = hashlib.sha256(inv_bytes).hexdigest()
        if inv_sha != INVENTORY_PAYLOAD_DESERIALIZE_SHA256:
            raise ValueError(f'Inventory payload deserializer bytes differ at {INVENTORY_PAYLOAD_DESERIALIZE_RVA:#x}')
        inv_obs = {
            'rva': hex(INVENTORY_PAYLOAD_DESERIALIZE_RVA),
            'size': INVENTORY_PAYLOAD_DESERIALIZE_SIZE,
            'sha256': inv_sha,
        }
    except ValueError:
        if require_inventory_payload:
            raise
    result = {
        'code_source_sha256': hashlib.sha256(raw_source).hexdigest(),
        'struct_ops': dict(sorted(ops.items())),
        'player_state_open': {'rva': hex(ps_rva), 'size': 77, 'sha256': ps_sha},
        'actor_channel_dispatch': {'rva': hex(ACTOR_CHANNEL_DISPATCH_RVA), 'size': 20, 'sha256': ac_sha},
        'ability_delta_entry': {'rva': hex(ab_entry_rva), 'size': 8, 'sha256': hashlib.sha256(ab_entry_bytes).hexdigest()},
        'ability_delta_dispatch': {'rva': hex(ab_dispatch_rva), 'size': 15, 'sha256': ab_dispatch_sha},
    }
    if inv_obs is not None:
        result['inventory_payload_deserialize'] = inv_obs
    return result


def inspect_confirmed_entry_blocks(source, reflection):
    path = source / 'network_code_evidence.json'
    if not path.is_file():
        return None
    raw = path.read_bytes()
    code_sha = hashlib.sha256(raw).hexdigest()
    if code_sha != ENTRY_CODE_SOURCE_SHA256:
        return None
    code = json.loads(raw)
    if code.get('module_sha256') != BUILD:
        raise ValueError(f'Confirmed entry snapshot belongs to a different build: {source.name}')
    blocks = {}
    for key, (rva, size, expected_sha) in ENTRY_CODE_BLOCKS.items():
        block_sha = hashlib.sha256(read_code_region(code, rva, size)).hexdigest()
        if block_sha != expected_sha:
            raise ValueError(f'Confirmed entry code block {key} differs at {hex(rva)}')
        blocks[key] = {'rva': hex(rva), 'size': size, 'sha256': block_sha}
    return {
        'status': 'code_evidence_verified_pending_real_client',
        'verified_date': '2026-12-19',
        'code_capture': source.relative_to(reflection).as_posix(),
        'code_source_sha256': code_sha,
        **blocks,
    }


def resolve_capture_165(dumper_out, recorded):
    root = (dumper_out / 'reflection').resolve(strict=True)
    path = PureWindowsPath(recorded)
    parts = path.parts
    if '..' in parts:
        raise ValueError(f'Unsafe SDK capture path: {recorded}')
    markers = [i for i, part in enumerate(parts) if part.casefold() == 'reflection']
    if markers:
        parts = parts[markers[-1] + 1:]
    elif path.anchor:
        raise ValueError(f'SDK capture is outside reflection: {recorded}')
    target = root.joinpath(*parts).resolve()
    if not parts or target == root or not target.is_relative_to(root):
        raise ValueError(f'Unsafe SDK capture path: {recorded}')
    state = read_json(target / 'dump_state.json')
    if (state.get('build') != {'module': 'HTGame.exe', 'sha256': BUILD}
            or state.get('success') is not True or state.get('sdk_validated_subset') is not True):
        raise ValueError(f'Unverified or different 1.6.5 capture: {target}')
    return target, state


def discover_supplement_captures_165(dumper_out, primary_capture):
    reflection = dumper_out / 'reflection'
    if not reflection.is_dir():
        return []
    candidates = []
    for entry in sorted(reflection.iterdir(), key=lambda p: p.name):
        if not entry.is_dir():
            continue
        for sub in [entry, *sorted(p for p in entry.iterdir() if p.is_dir() and p.name.startswith('sdk_snapshot'))]:
            if sub.resolve() == primary_capture.resolve():
                continue
            state_file = sub / 'dump_state.json'
            mapping_file = sub / 'runtime_mapping.json'
            types_file = sub / 'types.jsonl'
            if not (state_file.is_file() and mapping_file.is_file() and types_file.is_file()):
                continue
            state = read_json(state_file)
            if (state.get('build') == {'module': 'HTGame.exe', 'sha256': BUILD}
                    and state.get('success') is True and state.get('sdk_validated_subset') is True):
                candidates.append(sub)
    return candidates


def project(dumper_out, supplement_captures=None, *, evidence_dir=EVIDENCE.parent):
    sdk = dumper_out / 'sdk/CppSDK'
    manifest_path = sdk / 'sdk_manifest.json'
    network_header = sdk / 'Network.hpp'
    network_metadata = sdk / 'network_metadata.json'
    manifest = read_json(manifest_path)
    build = manifest.get('source_build', {})
    if build != {'module': 'HTGame.exe', 'sha256': BUILD}:
        raise ValueError('The supplied SDK does not match the reviewed 1.6.5 client build')
    if (manifest.get('sdk_validated_subset') is not True
            or manifest.get('network_source', {}).get('reflection_capture_success') is not True):
        raise ValueError('The supplied SDK is missing its validated same-build reflection capture')
    reflection = (dumper_out / 'reflection').resolve(strict=True)
    source, state = resolve_capture_165(dumper_out, manifest['source_capture'])
    capture, _ = resolve_capture_165(dumper_out, manifest['network_source']['capture'])
    for name in ('types', 'objects'):
        if not state.get(name) or state[name] != manifest.get('source_' + name):
            raise ValueError(f'SDK source {name} count disagrees with reflection capture')
    required = (network_header, network_metadata, capture / 'runtime_mapping.json',
                capture / 'network_version.json', capture / 'types.jsonl', source / 'network_version.json')
    missing_files = [str(path) for path in required if not path.is_file()]
    if missing_files:
        raise ValueError('Missing same-build SDK evidence: ' + ', '.join(missing_files))

    previous = read_json(PREVIOUS)
    expanded = read_json(EXPANDED)
    combat = read_json(COMBAT)
    formation_display = read_json(FORMATION_DISPLAY)
    if previous.get('release') != '1.5.14' or len(previous.get('rpcs', [])) != 119:
        raise ValueError('The reviewed 1.5.14 RPC projection changed; update its explicit mapping first')

    rpc_specs = [(name, layout, server, path) for name, layout, _, server, path, _ in previous['rpcs']]
    selected = [{'path': path, 'direction': 'server' if server else 'client'} for _, _, server, path in rpc_specs]
    network = inspect_network(network_header.read_bytes(), manifest, selected)
    mapping_path = capture / 'runtime_mapping.json'
    runtime = inspect_runtime_mapping(mapping_path, build, network)
    metadata = read_json(network_metadata)
    version_record = read_json(capture / 'network_version.json')
    network_version = metadata.get('network_version', {})
    if (network_version.get('source_build') != BUILD
            or network_version.get('value') != manifest['network'].get('local_network_version')
            or network_version.get('verified') != manifest['network'].get('network_version_verified')):
        raise ValueError('SDK network-version metadata disagrees with the manifest')
    if version_record.get('build_sha256') != BUILD:
        raise ValueError('Network-version capture belongs to a different build')

    def check_version(record, meta):
        wrapped = {
            'format': 'eboncore-observed-local-network-version-v1',
            'source_build_sha256': BUILD,
            'verification_status': 'verified_cached_double_read_and_sdk_cross_check',
            'local_network_version': record.get('value'),
            'captured_record': record,
            'validation_result': meta,
        }
        return validate_native_network_version(json.dumps(wrapped).encode(), BUILD)

    version = None
    if version_record.get('status') != 'disabled':
        version = check_version(version_record, network_version)
    elif network_version.get('value') is not None or network_version.get('verified'):
        raise ValueError('Disabled network-version capture disagrees with the SDK metadata')

    primary_mapping = read_json(mapping_path)
    for layout in primary_mapping['rep_layouts']:
        validate_and_normalize_rep_layout(layout)
    primary_classes, primary_net_fns, types_hash, item_shapes, struct_schemas = inspect_types_165(capture / 'types.jsonl')
    entry_code = inspect_entry_code_165(capture)
    declarations = compare_reflection_165(source / 'types.jsonl')

    caches = {row['class']: row for row in primary_mapping['class_net_caches']}
    layouts = {row['class']: row for row in primary_mapping['rep_layouts']}
    classes = dict(primary_classes)
    net_functions = set(primary_net_fns)
    excluded = list(manifest.get('excluded_types', []))
    packet_verified = runtime['packet_verified_by_exporter'] is True
    supplement_info = []

    supplements = ([p.resolve(strict=True) for p in supplement_captures]
                   if supplement_captures is not None else discover_supplement_captures_165(dumper_out, capture))
    if source != capture:
        supplements = [source, *supplements]
    for sup_dir in dict.fromkeys(supplements):
        if sup_dir.resolve() == capture.resolve():
            continue
        sup_state = read_json(sup_dir / 'dump_state.json')
        if (sup_state.get('build') != build or sup_state.get('success') is not True
                or sup_state.get('sdk_validated_subset') is not True):
            raise ValueError(f'Supplemental capture {sup_dir.name} does not match verified 1.6.5 build')
        sup_mapping, sup_mapping_sha = validate_runtime_mapping_standalone(sup_dir / 'runtime_mapping.json')
        sup_ver_path = sup_dir / 'network_version.json'
        if sup_ver_path.is_file():
            sup_ver = read_json(sup_ver_path)
            if sup_ver.get('build_sha256') != BUILD:
                raise ValueError(f'Supplemental network_version belongs to a different build: {sup_dir.name}')
            if sup_ver.get('status') != 'disabled':
                sup_val = check_version(sup_ver, {
                    'verified': sup_ver.get('verified'),
                    'value': sup_ver.get('value'),
                    'source_build': BUILD,
                })
                if version is not None and version != sup_val:
                    raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on NetworkVersion')
                version = sup_val
        if sup_dir == source or (sup_dir / 'network_code_evidence.json').is_file():
            sup_code = inspect_entry_code_165(sup_dir, require_inventory_payload=False)
            for key in ('player_state_open', 'actor_channel_dispatch', 'ability_delta_entry',
                        'ability_delta_dispatch', 'struct_ops'):
                if sup_code[key] != entry_code[key]:
                    raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on entry code {key}')
            if 'inventory_payload_deserialize' in sup_code and sup_code['inventory_payload_deserialize'] != entry_code['inventory_payload_deserialize']:
                raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on entry code inventory_payload_deserialize')
        sup_classes, sup_net_fns, sup_types_sha, sup_shapes, _ = inspect_types_165(sup_dir / 'types.jsonl')
        if sup_shapes != item_shapes:
            raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on inventory schema shapes')

        for cache in sup_mapping['class_net_caches']:
            owner = cache['class']
            # Some captures enumerate several empty UObject ClassNetCache instances at distinct
            # addresses. They have no FieldNetIndex evidence to merge or compare.
            if not cache['entries'] and owner in caches and not caches[owner]['entries']:
                continue
            if owner in caches:
                if cache_signature(caches[owner]) != cache_signature(cache):
                    raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on class net cache {owner}')
            else:
                caches[owner] = cache
        for layout in sup_mapping['rep_layouts']:
            owner = layout['class']
            if owner in layouts:
                if layout_signature(layouts[owner]) != layout_signature(layout):
                    raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on rep layout {owner}')
            else:
                layouts[owner] = layout
        for path, row in sup_classes.items():
            if path in classes and blueprint_class_signature(classes[path]) != blueprint_class_signature(row):
                raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on blueprint class {path}')
            classes.setdefault(path, row)
        net_functions.update(sup_net_fns)
        supplement_info.append({
            'capture': sup_dir.relative_to(reflection).as_posix() if sup_dir.is_relative_to(reflection) else sup_dir.name,
            **({'code_source_sha256': sup_code['code_source_sha256']} if sup_dir == source else {}),
            'runtime_mapping_sha256': sup_mapping_sha,
            'types_sha256': sup_types_sha,
        })

    merged_runtime_fields = {(owner, row['path']): row
                             for owner, cache in caches.items() for row in cache['entries']}
    for row in network['runtime_field_indices']:
        merged = merged_runtime_fields.get((row['class'], row['path']))
        if (merged is None or merged['field_net_index'] != row['field_net_index']
                or merged['checksum'] != row['checksum']):
            raise ValueError(f'Network.hpp runtime field disagrees with runtime mapping: {row["path"]}')

    rpc_by_path = {row['path']: row for row in network['selected_rpcs']}
    rpcs = []
    for name, layout, server, path in rpc_specs:
        owner = path.rsplit('.', 1)[0]
        merged_row = merged_runtime_fields.get((owner, path))
        header_row = rpc_by_path.get(path)
        if merged_row is None:
            raise ValueError(f'1.6.5 runtime RPC index is missing or inconsistent: {path}')
        if (header_row is not None and header_row['field_net_index'] is not None
                and header_row['field_net_index'] != merged_row['field_net_index']):
            raise ValueError(f'1.6.5 runtime RPC index disagrees with Network.hpp: {path}')
        rpcs.append([name, layout, merged_row['field_net_index'], server, path, merged_row['checksum']])

    by_key = {row['layout_key']: row for row in expanded['layouts']}
    field_specs = {}
    missing_layouts = set()
    for spec in expanded['layouts']:
        key, owner = spec['layout_key'], spec['class_path']
        current = layouts.get(owner)
        if current is None:
            missing_layouts.add(key)
            continue
        for field in spec['fields']:
            try:
                command = match_command(current, field)
            except ValueError:
                continue
            parent = current['parents'][command['parent_index']]
            previous_parent = field['parent_record']
            # In 1.6.5 new properties shifted cmd_start/cmd_end and expanded AppearanceData span,
            # while parent path, array_index and lifetime_condition remain invariant.
            if any(parent[name] != previous_parent[name] for name in ('path', 'array_index', 'lifetime_condition')):
                continue
            custom_index = 0
            delta = field.get('custom_field_evidence')
            if delta:
                runtime_row = merged_runtime_fields.get((command['parent_path'].rsplit('.', 1)[0], command['parent_path']))
                if runtime_row is None or runtime_row['checksum'] != delta['checksum']:
                    continue
                custom_index = runtime_row['field_net_index']
            field_specs[(key, field['field'])] = (command, custom_index)

    for spec, name in ((combat['hidden_fields'], 'hidden'),
                       (formation_display['controlled_fields'], 'is_controlled_character')):
        for field in spec:
            key = field['layout']
            layout_spec = by_key.get(key)
            current = layouts.get(layout_spec['class_path']) if layout_spec else None
            if current is None:
                missing_layouts.add(key)
                continue
            try:
                command = match_command(current, field['command'])
            except ValueError:
                continue
            field_specs[(key, name)] = (command, 0)

    additional_set = {(k, n): (oc, pp, kd) for k, n, oc, pp, kd in ADDITIONAL_FIELDS_1514}
    fields = []
    missing_fields = []
    for field_row in previous['fields']:
        key, name, _, kind, *_ = field_row
        if (key, name) in additional_set:
            owner_class, prop_path, add_kind = additional_set[(key, name)]
            current = layouts.get(owner_class)
            if current is None:
                missing_fields.append((key, name))
                continue
            matches = [c for c in current['commands'] if c.get('path') == prop_path]
            if len(matches) != 1:
                missing_fields.append((key, name))
                continue
            command = matches[0]
            fields.append([key, name, command['relative_handle'], add_kind, 0, command['cmd_index'], command['offset']])
            continue
        resolved = field_specs.get((key, name))
        if resolved is None:
            missing_fields.append((key, name))
            continue
        command, custom_index = resolved
        # 1.6.5 official live ASCs report DeltaFlags=7 (IsUsingDeltaSerialization), matching
        # FastArrayDeltaSerialize (0x1450a6270) -> sub_1450A9060 when bSupportsFastArrayDelta=true.
        if (key, name) == ('AbilitySystemComponent', 'activatable_abilities'):
            kind = 'FastArraySerializer<GameplayAbilitySpec>'
        fields.append([key, name, 0 if custom_index else command['relative_handle'],
                       kind, custom_index, command['cmd_index'], command['offset']])

    bounds = []
    missing_bounds = []
    for key in sorted(projected_bounds(previous)):
        spec = by_key.get(key)
        if spec is None:
            missing_bounds.append(key)
            continue
        try:
            anchor = verified_cache_owner(spec['class_path'], caches, classes, net_functions, excluded)
        except ValueError:
            missing_bounds.append(key)
            continue
        bound = caches[anchor]['fields_base'] + len(caches[anchor]['entries'])
        bounds.append([key, bound, anchor])

    asc_layout = layouts.get('/Script/HTGame.HTAbilitySystemComponent')
    if asc_layout is not None:
        scoped = {row[5] for row in fields if row[0] == 'GameplayAbilitySpec'}
        commands = [c for c in asc_layout['commands'] if c['cmd_index'] in scoped]
        if (len(scoped) != 7 or len(commands) != 7 or {c['scope_cmd_index'] for c in commands} != {13}
                or sorted(c['relative_handle'] for c in commands) != list(range(1, 8))):
            raise ValueError('The seven nested ability handles are not present under the observed Items scope')

    entry_code['inventory_property_counts'] = item_shapes
    evidence = {
        'format': FORMAT,
        'release': RELEASE,
        'module_sha256': BUILD,
        'network_version': version,
        'exporter_packet_verified': packet_verified,
        'capture': capture.relative_to(reflection).as_posix(),
        'source_capture': source.relative_to(reflection).as_posix(),
        'class_net_caches': len(primary_mapping['class_net_caches']),
        'rep_layouts': len(primary_mapping['rep_layouts']),
        'supplement_captures': supplement_info,
        'source_sha256': {
            **{path.name: sha256(path) for path in
               (manifest_path, network_header, network_metadata, mapping_path, capture / 'network_version.json')},
            'types.jsonl': types_hash,
        },
        'entry_observations': entry_code,
        'reflection_comparison': {'reference_sha256': sha256(WIRE_REFERENCE), 'matches': declarations},
        'rpcs': rpcs,
        'fields': fields,
        'bounds': bounds,
        'missing_fields': missing_fields,
        'missing_layouts': sorted(missing_layouts),
        'missing_bounds': missing_bounds,
    }
    entry_verification = inspect_confirmed_entry_blocks(source, reflection)
    if entry_verification is not None:
        evidence['entry_verification'] = entry_verification
    evidence['pending_packet_reviews'] = list(PENDING_PACKET_REVIEWS_165)
    evidence['review_sha256'] = reviewed_inputs(evidence, evidence_dir)
    evidence['packet_verified'] = 'entry' in evidence['review_sha256']
    evidence['missing_evidence'] = startup_gaps(evidence, evidence_dir=evidence_dir)

    char_item_doc = {
        'format': 'mintserver-1.6.5-character-item-schema-v1',
        'release': RELEASE,
        'module_sha256': BUILD,
        'source_capture': capture.relative_to(reflection).as_posix(),
        'types_sha256': types_hash,
        'notify_type_bits': 7,
        'initial_notify_type': 3,
        'reload_notify_type': 43,
        'item_payload_header': {
            'version': 3,
            'compression_none': 0,
            'compression_lz4': 1,
            'checksum': 'FCrc::MemCrc32(bytes, byte_len, bit_count)',
            'deserializer_rva': hex(INVENTORY_PAYLOAD_DESERIALIZE_RVA),
        },
        'struct_fields': dict(sorted(struct_schemas.items())),
    }
    return evidence, char_item_doc


REVIEW_FILES = {
    'entry': ('entry-acceptance.json', 'original_client', {
        'PacketMapping', 'ActorChannel', 'PlayerState', 'GameplayAbilitySpecContainer', 'ClientRestart',
        'ServerAcknowledgePossession', 'ServerRequestActorItems', 'ClientMoveResponsePacked',
        'ClientChangeCharacter', 'CharacterCultivation', 'Gacha', 'Mail', 'Teleport',
    }),
    'wire': ('custom-wire-evidence.json', 'native_wire_review', {
        'UniqueNetIdRepl', 'GameplayTagContainer', 'GameplayAbilitySpecContainer', 'HottaPlayerProperties',
        'HottaRpcMessage', 'ParameterWrapperArray', 'HTItemNetInfo', 'CharacterItemNetInfo',
        'QuestEmptyInitialization', 'SocialAndGachaWire', 'GameSDK.1106', 'GameSDK.1120', 'GameSDK.1117', 'GameSDK.1649',
    }),
}


def projection_sha256(evidence):
    keys = ('module_sha256', 'network_version', 'source_sha256', 'supplement_captures', 'entry_observations',
            'reflection_comparison', 'rpcs', 'fields', 'bounds')
    binding = json.dumps({key: evidence[key] for key in keys}, sort_keys=True, separators=(',', ':'))
    return hashlib.sha256(binding.encode()).hexdigest()


def reviewed_inputs(evidence, directory):
    digests = {}
    projection = projection_sha256(evidence)
    for category, (filename, kind, required) in REVIEW_FILES.items():
        path = directory / filename
        if not path.exists():
            continue
        raw = path.read_bytes()
        report = json.loads(raw)
        if (not isinstance(report, dict) or report.get('release') != RELEASE or report.get('module_sha256') != BUILD
                or report.get('network_version') != evidence['network_version']
                or report.get('projection_sha256') != projection or report.get('evidence_kind') != kind):
            raise ValueError(f'Wrong build, projection or kind of 1.6.5 review: {filename}')
        checks = report.get('checks')
        if not isinstance(checks, dict) or not required.issubset(checks):
            raise ValueError(f'Incomplete 1.6.5 review: {filename}')
        for name in sorted(required):
            check = checks[name]
            if not isinstance(check, dict) or not isinstance(check.get('file'), str):
                raise ValueError(f'Invalid review reference: {name}')
            relative = Path(check['file'])
            if relative.anchor or '..' in relative.parts or relative.parts[:1] != ('review',):
                raise ValueError(f'Invalid review path: {name}')
            artifact = (directory / relative).resolve(strict=True)
            if (not artifact.is_relative_to(directory.resolve() / 'review') or not artifact.is_file()
                    or artifact.stat().st_size == 0 or sha256(artifact) != check['sha256']):
                raise ValueError(f'Review artifact mismatch: {name}')
            observation = read_json(artifact)
            if (not isinstance(observation, dict) or observation.get('module_sha256') != BUILD
                    or observation.get('evidence_kind') != kind or observation.get('projection_sha256') != projection
                    or observation.get('check') != name or observation.get('result') != 'verified'
                    or not isinstance(observation.get('observations'), dict) or not observation['observations']):
                raise ValueError(f'Missing reviewed observations: {name}')
        digests[category] = hashlib.sha256(raw).hexdigest()
    return digests


def verified_entry_acceptance(evidence, evidence_dir):
    entry = evidence.get('entry_verification')
    if (not isinstance(entry, dict)
            or entry.get('status') not in ('real_client_world_entry_confirmed', 'code_evidence_verified_pending_real_client')
            or entry.get('code_source_sha256') != ENTRY_CODE_SOURCE_SHA256):
        return False
    for key, (rva, size, digest) in ENTRY_CODE_BLOCKS.items():
        block = entry.get(key)
        if not isinstance(block, dict) or block.get('rva') != hex(rva) or block.get('size') != size or block.get('sha256') != digest:
            return False
    return True


def startup_gaps(evidence, *, evidence_dir=EVIDENCE.parent):
    gaps = []
    if evidence['network_version'] is None:
        gaps.append('The effective 1.6.5 NetworkVersion is unavailable; this SDK capture reports disabled.')
    if evidence['missing_fields'] or evidence['missing_bounds'] or evidence['missing_layouts']:
        previous = read_json(PREVIOUS)
        gaps.append(f'1.6.5 replication projection is incomplete: {len(evidence["missing_fields"])} of '
                    f'{len(previous["fields"])} fields and {len(evidence["missing_bounds"])} of '
                    f'{len(projected_bounds(previous))} layout bounds are unobserved.')
    reviews = evidence['review_sha256']
    if not verified_entry_acceptance(evidence, evidence_dir) and ('entry' not in reviews or 'wire' not in reviews):
        gaps.append('1.6.5 startup code blocks have not been verified.')
    return gaps


def load_saved_evidence(evidence_bytes, *, evidence_dir=EVIDENCE.parent):
    evidence = json.loads(evidence_bytes)
    if (evidence.get('format') != FORMAT or evidence.get('release') != RELEASE
            or evidence.get('module_sha256') != BUILD):
        raise ValueError('Unexpected 1.6.5 SDK evidence identity')
    version = evidence.get('network_version')
    if version is not None and (not isinstance(version, int) or isinstance(version, bool) or not 0 <= version <= 0xffffffff):
        raise ValueError('Invalid 1.6.5 NetworkVersion')
    reviews = reviewed_inputs(evidence, evidence_dir)
    packet_verified = 'entry' in reviews
    if (evidence.get('packet_verified') is not packet_verified
            or evidence.get('review_sha256') != reviews
            or evidence.get('missing_evidence') != startup_gaps(evidence, evidence_dir=evidence_dir)):
        raise ValueError('1.6.5 startup gates disagree with reviewed evidence')
    if (evidence['reflection_comparison']['reference_sha256'] != sha256(WIRE_REFERENCE)
            or set(evidence['entry_observations']['struct_ops']) != WIRE_STRUCTS):
        raise ValueError('1.6.5 reflection comparison is stale or incomplete')
    previous = read_json(PREVIOUS)
    required_rpcs = [(name, layout, server, path) for name, layout, _, server, path, _ in previous['rpcs']]
    if [(name, layout, server, path) for name, layout, _, server, path, _ in evidence['rpcs']] != required_rpcs:
        raise ValueError('Incomplete or changed 1.6.5 RPC projection')
    fields = [(layout, name) for layout, name, *_ in evidence['fields']]
    fields.extend(tuple(row) for row in evidence['missing_fields'])
    bounds = [key for key, *_ in evidence['bounds']] + evidence['missing_bounds']
    expected_fields = [(layout, name) for layout, name, *_ in previous['fields']]
    required_bounds = set(projected_bounds(previous))
    if (sorted(fields) != sorted(expected_fields)
            or not required_bounds.issubset(bounds)
            or len(bounds) != len(set(bounds))):
        raise ValueError('Incomplete or changed 1.6.5 field/bound projection')
    gameplay_data = gameplay.read(gameplay.EVIDENCE)
    gameplay.project(gameplay_data, evidence)
    import generate_nte_165_replication as replication
    replication.project(read_json(replication.EVIDENCE), evidence)
    ability_rows = [row for row in evidence['fields'] if row[:2] == ['AbilitySystemComponent', 'activatable_abilities']]
    if len(ability_rows) != 1 or ability_rows[0][3] != 'FastArraySerializer<GameplayAbilitySpec>':
        raise ValueError('1.6.5 ActivatableAbilities must use FastArraySerializer<GameplayAbilitySpec> (bSupportsFastArrayDelta=true)')
    return evidence


def generate(evidence, evidence_sha256, *, evidence_dir=EVIDENCE.parent):
    gameplay_data = gameplay.read(gameplay.EVIDENCE)
    gameplay.project(gameplay_data, evidence)
    import generate_nte_165_replication as replication
    replication_data = replication.project(read_json(replication.EVIDENCE), evidence)
    quote = json.dumps
    missing = startup_gaps(evidence, evidence_dir=evidence_dir)
    version = 'null' if evidence['network_version'] is None else f"{evidence['network_version']}U"
    lines = [
        '// Generated by tools/generate_nte_165_profile.py; do not edit.',
        f'// Client build SHA-256: {BUILD}',
        f'// Evidence SHA-256: {evidence_sha256}',
        '// SDK manifest, Network.hpp, network_metadata.json, runtime_mapping.json and network_version.json SHA-256: '
        + ', '.join(evidence['source_sha256'][name] for name in (
            'sdk_manifest.json', 'Network.hpp', 'network_metadata.json', 'runtime_mapping.json', 'network_version.json')),
        '// types.jsonl SHA-256: ' + evidence['source_sha256']['types.jsonl'],
        'namespace MintServer.NteProtocol;', '',
        'public static partial class MintServerProtocolProfiles', '{',
        '    public const int InventoryNotifyTypeBits = 7;',
        '    public const int AppearanceMsgCToSBits = 4;',
        '    public const int AppearanceMsgSToCBits = 3;',
        '    public const int WeaponHoldStateBits = 3;',
        '    public const int WeaponHoldStateMax = 5;',
        '    public const int GaitBits = 3;',
        '    public const int GaitMax = 5;',
        '    public const int GaitRequestModeBits = 2;',
        '    public const int GaitRequestModeMax = 3;',
        '    public static MintServerProtocolProfile Client165 { get; } = new(',
        f'        "native-{BUILD[:12]}", "{BUILD}", {version}, false,',
        '    [',
    ]
    extra_action_fields, extra_gait_rpcs = replication.project_player_state_extras(replication_data)
    extra_by_rpc = {}
    for name, layout, index, server in gameplay.project(gameplay_data, evidence):
        extra_by_rpc[name] = (name, layout, index, server)
    for row in replication_data['rpcs']:
        binding = (row['name'], row['layout'], row['field_net_index'], False)
        previous = extra_by_rpc.get(row['name'])
        if previous is not None and previous != binding:
            raise ValueError(f'Conflicting generated RPC binding for {row["name"]}: {previous} vs {binding}')
        extra_by_rpc[row['name']] = binding
    for binding in extra_gait_rpcs:
        previous = extra_by_rpc.get(binding[0])
        if previous is not None and previous != binding:
            raise ValueError(f'Conflicting generated RPC binding for {binding[0]}: {previous} vs {binding}')
        extra_by_rpc[binding[0]] = binding
    for binding in EXTRA_CONFIRMED_RPCS_165:
        previous = extra_by_rpc.get(binding[0])
        if previous is not None and previous != binding:
            raise ValueError(f'Conflicting generated RPC binding for {binding[0]}')
        extra_by_rpc[binding[0]] = binding
    extra_rpcs = list(extra_by_rpc.values())
    rpc_bindings = {}
    for row in evidence['rpcs'] + extra_rpcs:
        name, layout, index, server = row[:4]
        binding = (name, layout, index, server)
        previous = rpc_bindings.get(name)
        if previous is not None and previous != binding:
            raise ValueError(f'Conflicting generated RPC binding for {name}: {previous} vs {binding}')
        rpc_bindings.setdefault(name, binding)
    lines.extend(f'        new(MintServerRpc.{name}, {quote(layout)}, {index}, {str(server).lower()}),'
                 for name, layout, index, server in rpc_bindings.values())
    lines.extend(['    ],', '    ['])
    base_fields = [row[:5] for row in evidence['fields'] if row[0] != 'HTAttributeSet']
    attribute_handles = [[row['layout'], row['field'], row['rep_layout_handle'], row['kind'], 0,
                          row.get('derived', False)] for row in replication_data['attribute_fields']]
    raw_handles = (base_fields
                   + [row[:5] for row in gameplay_data['fields']]
                   + attribute_handles
                   + [[row['layout'], row['field'], row['rep_layout_handle'], row['kind'], 0,
                       row.get('derived', False)] for row in replication_data['field_bindings']]
                   + extra_action_fields)
    by_handle = {}
    for row in raw_handles:
        layout, name, handle, kind, custom = row[:5]
        derived = row[5] if len(row) > 5 else False
        key = layout, name
        value = (handle, kind, custom, derived)
        if key in by_handle and by_handle[key] != value:
            raise ValueError(f'Conflicting replicated-field projection: {layout}.{name}')
        by_handle[key] = value
    handles = [(layout, name, *binding) for (layout, name), binding in by_handle.items()]
    handles.sort(key=lambda row: (row[0], row[2], row[1]))
    lines.extend(
        f'        new({quote(layout)}, {quote(name)}, {handle}, {"null" if kind is None else quote(kind)}, '
        f'{custom_index}{", true" if derived else ""}),'
        for layout, name, handle, kind, custom_index, derived in handles)
    lines.extend(['    ],', '    ['])
    lines.extend(f'        new({quote(layout)}, {maximum}),' for layout, maximum, _ in evidence['bounds'])
    lines.extend(['    ],', '    ['])
    lines.extend(f'        {quote(item)},' for item in missing)
    lines.extend(['    ],', '    classNetCaches: ['])
    lines.extend(
        f'        new({quote(row["class"])}, {row["fields_base"]}U, {row["own_field_count"]}U, '
        f'{row["exclusive_end"]}U, {row["class_checksum"]}U, '
        + ('null' if row['super_class'] is None else quote(row['super_class'])) + '),'
        for row in replication_data['class_net_caches'])
    lines.extend(['    ],', '    fieldNetIndices: ['])
    lines.extend(
        f'        new({quote(row["class"])}, {quote(field["path"].rsplit(".", 1)[-1])}, '
        f'{field["field_net_index"]}U, {field["checksum"]}U),'
        for row in replication_data['class_net_caches'] for field in row['entries'])
    lines.extend(
        f'        new({quote(row["class"])}, {quote(row["field"])}, {row["field_net_index"]}U, null, true),'
        for row in replication_data.get('derived_field_net_indices', []))
    lines.extend(['    ],', '    replicationLayouts: ['])
    lines.extend(
        f'        new({quote(row["class"])}, {len(row["parents"])}U, {len(row["commands"])}U'
        f'{", true" if str(row.get("evidence_kind", "")).startswith("derived") else ""}),'
        for row in replication_data['rep_layouts'])
    lines.extend([
        '    ], clientVersion: "1.6.5");',
        f'    public static MintServerProtocolProfile CurrentClient {{ get; }} = new(',
        f'        "{BUILD[:12]}", 0, Client165);',
        '    public static MintServerProtocolProfile NativeClient => Client165;',
        '}', '',
    ])
    return '\n'.join(lines)


def update_gameplay_rpc_enum(gameplay_data, *, check_only):
    text = RPC_ENUM_SOURCE.read_text(encoding='utf-8')
    match = re.search(r'(public enum MintServerRpc\s*\{)(.*?)(\n\})', text, re.S)
    if match is None:
        raise ValueError('MintServerRpc enum is missing')
    body = match.group(2)
    values = re.findall(r'^\s*(\w+)\s*,?\s*$', body, re.M)
    if len(values) != len(set(values)):
        raise ValueError('MintServerRpc enum contains duplicate values')
    names = [row['path'].rsplit('.', 1)[1] for row in gameplay_data['rpcs']]
    if len(names) != 71 or len(set(names)) != len(names):
        raise ValueError('The reviewed 1.6.5 gameplay API enum set changed')
    missing = [name for name in names if name not in values]
    if check_only:
        if missing:
            raise ValueError('MintServerRpc is missing gameplay declarations: ' + ', '.join(missing))
    elif missing:
        new_body = ''.join(f'\n    {name},' for name in missing) + body
        RPC_ENUM_SOURCE.write_text(text[:match.start(2)] + new_body + text[match.end(2):],
                                  encoding='utf-8', newline='\n')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dumper-out', type=Path,
                        help='Dumper output directory containing sdk/CppSDK and reflection/')
    parser.add_argument('--supplement-capture', type=Path, action='append',
                        help='Optional same-build reflection capture directory to cross-validate and merge')
    parser.add_argument('--evidence', type=Path, default=EVIDENCE,
                        help='Checked-in 1.6.5 SDK evidence JSON path')
    parser.add_argument('--check', action='store_true', help='verify the checked-in profile without writing it')
    args = parser.parse_args()
    try:
        if args.dumper_out:
            evidence, char_item_doc = project(
                args.dumper_out.resolve(strict=True), args.supplement_capture, evidence_dir=args.evidence.parent)
            evidence_bytes = evidence_text(evidence).encode('utf-8')
            char_bytes = (json.dumps(char_item_doc, indent=2, ensure_ascii=False) + '\n').encode('utf-8')
            load_saved_evidence(evidence_bytes, evidence_dir=args.evidence.parent)
            if args.check:
                if not args.evidence.is_file() or args.evidence.read_bytes() != evidence_bytes:
                    raise ValueError(f'Checked-in 1.6.5 evidence differs from supplied SDK: {args.evidence}')
                if not CHARACTER_ITEM_EVIDENCE.is_file() or CHARACTER_ITEM_EVIDENCE.read_bytes() != char_bytes:
                    raise ValueError(f'Checked-in 1.6.5 character item schema differs: {CHARACTER_ITEM_EVIDENCE}')
            else:
                args.evidence.parent.mkdir(parents=True, exist_ok=True)
                args.evidence.write_bytes(evidence_bytes)
                CHARACTER_ITEM_EVIDENCE.write_bytes(char_bytes)
        else:
            evidence_bytes = args.evidence.read_bytes()
            evidence = load_saved_evidence(evidence_bytes, evidence_dir=args.evidence.parent)

        gameplay_data = gameplay.read(gameplay.EVIDENCE)
        gameplay.project(gameplay_data, evidence)
        update_gameplay_rpc_enum(gameplay_data, check_only=args.check)
        content = generate(evidence, hashlib.sha256(evidence_bytes).hexdigest(), evidence_dir=args.evidence.parent)
        if args.check:
            if not OUTPUT.is_file() or OUTPUT.read_text(encoding='utf-8') != content:
                raise ValueError(f'Generated protocol profile is stale: {OUTPUT.name}')
        else:
            OUTPUT.write_text(content, encoding='utf-8', newline='\n')
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(1, f'[FAIL] {error}\n')
    rpc_count = len(re.findall(r'^\s*new\(MintServerRpc\.', content, re.M))
    field_count = len(re.findall(
        r'^\s*new\("[^"\n]+", "[^"\n]+", \d+, (?:null|"[^"\n]+"), \d+(?:, (?:true|false))?\),$',
        content, re.M))
    print(f'[PASS] Bound {len(evidence["rpcs"])} base RPCs into {rpc_count} unique direct RPC bindings '
          f'and {field_count} replication fields for client build {BUILD[:12]} '
          f'(NetworkVersion={evidence["network_version"]})')
    status = 'disabled' if evidence['missing_evidence'] else 'ready'
    print(f'[PROFILE] Startup {status}: {len(evidence["missing_evidence"])} evidence gates; '
          f'{len(evidence["missing_fields"])} fields and {len(evidence["missing_bounds"])} bounds missing')
    print(f'[REVIEW] projection_sha256={projection_sha256(evidence)}')
    print(f'[OUTPUT] {OUTPUT}')


if __name__ == '__main__':
    main()
