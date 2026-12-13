"""Generate a source-bound, startup-gated 1.5.14 profile from the supplied SDK."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import struct

from generate_nte_profile import validate_native_network_version
from nte_sdk_network import inspect_network, inspect_runtime_mapping, validate_and_normalize_rep_layout
from nte_sdk_update import blueprint_network_members, evidence_text, match_command, verified_cache_owner

ROOT = Path(__file__).resolve().parents[1]
RELEASE = '1.5.14'
BUILD = '8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657'
FORMAT = 'mintserver-1.5.14-sdk-evidence-v1'
PREVIOUS = ROOT / 'docs/protocol-update/2026-11-29/sdk-network-evidence.json'
EVIDENCE = ROOT / 'docs/protocol-update/2026-12-05/sdk-network-evidence.json'
EXPANDED = ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json'
COMBAT = ROOT / 'docs/protocol-update/2026-11-21/combat/protocol.spec.json'
FORMATION_DISPLAY = ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json'
OUTPUT = ROOT / 'NteProtocol/MintServer1514.Generated.cs'
WIRE_REFERENCE = ROOT / 'docs/protocol-update/2026-11-15/out/custom-wire-evidence.json'
WIRE_STRUCTS = {
    '/Script/GameplayAbilities.GameplayAbilitySpecContainer', '/Script/Engine.UniqueNetIdRepl',
    '/Script/GameplayTags.GameplayTagContainer', '/Script/HottaFramework.ParameterWrapperArray',
    '/Script/HottaFramework.HottaRpcMessage', '/Script/HottaFramework.HottaReplicatedObjectPropertyContainer',
    '/Script/HTGame.HTItemNetInfo', '/Script/HTGame.CharacterItemNetInfo',
}


PLAYER_STATE_OPEN_SHA256 = 'c12162d7e00ce697a00155616d8822b4066eafc8ac8e764e38726d70ba282b7a'
ACTOR_CHANNEL_DISPATCH_RVA = 0x4223bd2
ACTOR_CHANNEL_DISPATCH_SHA256 = 'f4f2992b19725a6b667d7835c11e0e4bc6a10a482affa09e1c059d12dc889336'
ABILITY_DELTA_DISPATCH_SHA256 = '7aac03c39f7e5775e5a23f5aacdeca61899c377d0584448579777602e9864723'
ENTRY_CODE_SOURCE_SHA256 = '6dc0e3f94b9e1905221020ffe160e281deab0bf67e6077a666f266c8bb40051c'
ENTRY_CODE_BLOCKS = {
    'player_state_slot_0x490': (0x81f3c30, 2464, 'e36f7235cb54ed3fd5db5eb6f704d4c8358bb3027633c90e01e7bfb781ef7602'),
    'ability_net_delta_serialize': (0x5010610, 2048, 'bb0879f731e042f1b9bdca47099f560084763b304c935b99a6d21733c5c73c64'),
}
PENDING_PACKET_REVIEWS_1514 = [
    '1.5.14 full gameplay wire capture beyond initial world entry (gacha, cultivation, teleport, character switch, combat, social/mail)',
    '1.5.14 DT_Character blueprint actor layouts beyond Mint fallback template',
]

ADDITIONAL_RPCS_1514 = (
    ('ServerGashaponLotteryRpc', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerGashaponLotteryRpc'),
    ('ClientGashaponLotteryRpc', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientGashaponLotteryRpc'),
    ('ServerGashaponRPC', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerGashaponRPC'),
    ('ClientGashaponRPC', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientGashaponRPC'),
    ('ServerMonopolyRpc', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerMonopolyRpc'),
    ('ClientMonopolyRpc', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientMonopolyRpc'),
    ('ClientInitAndReliableLotteryInfo', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientInitAndReliableLotteryInfo'),
    ('ClientSyncMonopolyLotteryGiftDatas', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientSyncMonopolyLotteryGiftDatas'),
    ('Server_Friend_RPC', 'PlayerState', True, '/Script/HTGame.HTPlayerState.Server_Friend_RPC'),
    ('Client_Friend_RPC', 'PlayerState', False, '/Script/HTGame.HTPlayerState.Client_Friend_RPC'),
    ('ServerSendChatEmojiMessage', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerSendChatEmojiMessage'),
    ('ClientSendChatEmojiMessage', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientSendChatEmojiMessage'),
    ('ServerReCreateChatChannel', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerReCreateChatChannel'),
    ('ClientUpdateChatChannelId', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientUpdateChatChannelId'),
    ('ServerUpdateSaveChatEmojis', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerUpdateSaveChatEmojis'),
    ('ClientUpdateSaveChatEmojis', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientUpdateSaveChatEmojis'),
    ('ClientActivateAbilitySucceedWithEventData', 'AbilitySystemComponent', False, '/Script/GameplayAbilities.AbilitySystemComponent.ClientActivateAbilitySucceedWithEventData'),
    ('ClientCancelAbility', 'AbilitySystemComponent', False, '/Script/GameplayAbilities.AbilitySystemComponent.ClientCancelAbility'),
    ('ClientEndAbility', 'AbilitySystemComponent', False, '/Script/GameplayAbilities.AbilitySystemComponent.ClientEndAbility'),
    ('ClientSetReplicatedEvent', 'AbilitySystemComponent', False, '/Script/GameplayAbilities.AbilitySystemComponent.ClientSetReplicatedEvent'),
    ('ServerCurrentMontageJumpToSectionName', 'AbilitySystemComponent', True, '/Script/GameplayAbilities.AbilitySystemComponent.ServerCurrentMontageJumpToSectionName'),
    ('ServerCurrentMontageSetNextSectionName', 'AbilitySystemComponent', True, '/Script/GameplayAbilities.AbilitySystemComponent.ServerCurrentMontageSetNextSectionName'),
    ('ServerCurrentMontageSetPlayRate', 'AbilitySystemComponent', True, '/Script/GameplayAbilities.AbilitySystemComponent.ServerCurrentMontageSetPlayRate'),
    ('ServerSetReplicatedTargetData', 'AbilitySystemComponent', True, '/Script/GameplayAbilities.AbilitySystemComponent.ServerSetReplicatedTargetData'),
    ('ServerSetReplicatedTargetDataCancelled', 'AbilitySystemComponent', True, '/Script/GameplayAbilities.AbilitySystemComponent.ServerSetReplicatedTargetDataCancelled'),
    ('ServerAbilityFunction_HybridMode', 'AbilitySystemComponent', True, '/Script/HTGame.HTAbilitySystemComponent.ServerAbilityFunction_HybridMode'),
    ('ServerFinishAutoFire', 'AbilitySystemComponent', True, '/Script/HTGame.HTAbilitySystemComponent.ServerFinishAutoFire'),
    ('ServerTriggerRootMotionNotifyArgs', 'AbilitySystemComponent', True, '/Script/HTGame.HTAbilitySystemComponent.ServerTriggerRootMotionNotifyArgs'),
    ('ServerMontage_JumpToSection', 'HTPlayerCharacter', True, '/Script/HTGame.HTCharacter.ServerMontage_JumpToSection'),
    ('ServerMulticastMontage', 'HTPlayerCharacter', True, '/Script/HTGame.HTCharacter.ServerMulticastMontage'),
    ('ServerStopAnimMontage', 'HTPlayerCharacter', True, '/Script/HTGame.HTCharacter.ServerStopAnimMontage'),
    ('ServerCheckEquipWeapon', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerCheckEquipWeapon'),
    ('ServerOnSkillEffectEnd', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerOnSkillEffectEnd'),
    ('ServerPlayJumpoutLoopMontage', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerPlayJumpoutLoopMontage'),
    ('ServerSetCurrentWeaponHoldState', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerSetCurrentWeaponHoldState'),
    ('ServerRemoveGameEffectsWithClass', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerRemoveGameEffectsWithClass'),
    ('ServerActivateGameEffectsWithClassByActor', 'HTPlayerCharacter', True, '/Script/HTGame.HTAbilityCharacter.ServerActivateGameEffectsWithClassByActor'),
    ('ServerAbilityFunction', 'HTPlayerCharacter', True, '/Script/HTGame.HTPlayerCharacter.ServerAbilityFunction'),
    ('ServerEditPlayerInfoRPC', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerEditPlayerInfoRPC'),
    ('ClientEditPlayerInfoRPC', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientEditPlayerInfoRPC'),
    ('ServerAppearanceRpc', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerAppearanceRpc'),
    ('ClientAppearanceRpc', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientAppearanceRpc'),
    ('ServerComposeRPC', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerComposeRPC'),
    ('ClientComposeRPC', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientComposeRPC'),
    ('ServerAddMiniMapCustomMarkIcon', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerAddMiniMapCustomMarkIcon'),
    ('ServerModifyMiniMapCustomMarkIcon', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerModifyMiniMapCustomMarkIcon'),
    ('ServerDeleteMiniMapCustomMarkIcon', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerDeleteMiniMapCustomMarkIcon'),
    ('ServerDeleteAllMiniMapCustomMarkIcons', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerDeleteAllMiniMapCustomMarkIcons'),
    ('ClientDeleteMiniMapCustomMarkIcon', 'PlayerState', False, '/Script/HTGame.HTPlayerState.ClientDeleteMiniMapCustomMarkIcon'),
    ('ServerCharacterForkChange', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerCharacterForkChange'),
    ('ServerCharacterForkUnequiped', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerCharacterForkUnequiped'),
    ('ServerEquipmentItemLocked', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerEquipmentItemLocked'),
    ('ServerForkItemLocked', 'PlayerState', True, '/Script/HTGame.HTPlayerState.ServerForkItemLocked'),
)

ADDITIONAL_FIELDS_1514 = (
    ('AbilitySystemComponent', 'spawned_attributes', '/Script/HTGame.HTAbilitySystemComponent',
     '/Script/GameplayAbilities.AbilitySystemComponent.SpawnedAttributes', 'PropertyArray<PropertyObject>'),
    ('HTPlayerCharacter@/Game/Blueprints/Character/Player/player_046_male.player_046_male_C', 'weapon_hold_state',
     '/Game/Blueprints/Character/Player/player_046_male.player_046_male_C',
     '/Script/HTGame.HTAbilityCharacter.WeaponHoldState', 'PropertyWeaponHoldState'),
    ('HTPlayerCharacter@/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C', 'weapon_hold_state',
     '/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C',
     '/Script/HTGame.HTAbilityCharacter.WeaponHoldState', 'PropertyWeaponHoldState'),
    ('HTPlayerCharacter@/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C', 'weapon_hold_state',
     '/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C',
     '/Script/HTGame.HTAbilityCharacter.WeaponHoldState', 'PropertyWeaponHoldState'),
    ('HTPlayerCharacter@/Game/Blueprints/Character/Player/Player_020_Haniel.Player_020_Haniel_C', 'weapon_hold_state',
     '/Game/Blueprints/Character/Player/Player_020_Haniel.Player_020_Haniel_C',
     '/Script/HTGame.HTAbilityCharacter.WeaponHoldState', 'PropertyWeaponHoldState'),
)


def read_json(path):
    return json.loads(path.read_bytes())


def sha256(path):
    digest = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            digest.update(block)
    return digest.hexdigest()


def projected_bounds(previous):
    fields = {row[0] for row in previous['fields']}
    variants = {key.split('@', 1)[0] for key in fields if '@' in key}
    fields.update(row[1] for row in previous['rpcs'] if row[1] not in variants)
    fields.discard('GameplayAbilitySpec')
    return fields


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


def read_code_region(code, rva, size):
    for block in code['code_blocks']:
        start = int(block['rva'], 16)
        offset = rva - start
        if block['executable'] and 0 <= offset and offset + size <= block['size']:
            raw = bytes.fromhex(block['bytes'])
            if hashlib.sha256(raw).hexdigest() != block['sha256']:
                raise ValueError(f'Executable block digest mismatch at {block["rva"]}')
            return raw[offset:offset + size]
    raise ValueError(f'Entry code region is missing at {rva:#x}')


def compare_reflection(types_file):
    # Only compare declarations. Neither field order nor a matching callback proves wire compatibility.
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


def inspect_entry_code(capture):
    source = capture / 'network_code_evidence.json'
    if not source.is_file():
        raise ValueError(f'Missing network_code_evidence.json in {capture.name}')
    code = json.loads(source.read_bytes())
    if code.get('module_sha256') != BUILD:
        raise ValueError(f'Entry code evidence comes from a different build in {capture.name}')
    ops = {op['path']: {key: op[key] for key in ('struct_flags', 'ops_size', 'ops_align',
            'net_serialize_rva', 'net_delta_serialize_rva')} for op in code['struct_ops'] if op['path'] in WIRE_STRUCTS}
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
    return {
        'code_source_sha256': hashlib.sha256(source.read_bytes()).hexdigest(),
        'struct_ops': dict(sorted(ops.items())),
        'player_state_open': {'rva': hex(ps_rva), 'size': 77, 'sha256': ps_sha},
        'actor_channel_dispatch': {'rva': hex(ACTOR_CHANNEL_DISPATCH_RVA), 'size': 20, 'sha256': ac_sha},
        'ability_delta_entry': {'rva': hex(ab_entry_rva), 'size': 8, 'sha256': hashlib.sha256(ab_entry_bytes).hexdigest()},
        'ability_delta_dispatch': {'rva': hex(ab_dispatch_rva), 'size': 15, 'sha256': ab_dispatch_sha},
    }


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
        'status': 'real_client_world_entry_confirmed',
        'confirmed_date': '2026-12-13',
        'code_capture': source.relative_to(reflection).as_posix(),
        'code_source_sha256': code_sha,
        **blocks,
    }


def cache_signature(cache):
    return (
        cache['fields_base'],
        cache['class_checksum'],
        [(row['path'], row['field_net_index'], row['checksum']) for row in cache['entries']],
    )


def layout_signature(layout):
    return (
        [(p['path'], p['array_index'], p['cmd_start'], p['cmd_end'], p['lifetime_condition'])
         for p in layout['parents']],
        [(c['cmd_index'], c.get('path'), c.get('parent_path'), c.get('relative_handle'),
          c.get('parent_index'), c.get('scope_cmd_index'), c.get('offset'), c.get('type'), c.get('return_'))
         for c in layout['commands']],
    )


def blueprint_class_signature(row):
    return (
        row.get('super'),
        row.get('complete'),
        row.get('size'),
        [
            (f.get('name', '').casefold(), f.get('kind'), f.get('type'), f.get('offset'), f.get('flags'))
            for f in row.get('fields', [])
        ],
    )


def resolve_capture(dumper_out, recorded):
    """Rebase a recorded Windows path while retaining the entire reflection subpath."""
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
        raise ValueError(f'Unverified or different 1.5.14 capture: {target}')
    return target, state


def discover_supplement_captures(dumper_out, primary_capture):
    reflection = dumper_out / 'reflection'
    if not reflection.is_dir():
        return []
    candidates = []
    for entry in sorted(reflection.iterdir(), key=lambda p: p.name):
        if not entry.is_dir() or entry.resolve() == primary_capture.resolve():
            continue
        state_file = entry / 'dump_state.json'
        mapping_file = entry / 'runtime_mapping.json'
        types_file = entry / 'types.jsonl'
        if not (state_file.is_file() and mapping_file.is_file() and types_file.is_file()):
            continue
        state = read_json(state_file)
        if state.get('build') == {'module': 'HTGame.exe', 'sha256': BUILD} and state.get('sdk_validated_subset'):
            candidates.append(entry)
    return candidates


def project(dumper_out, supplement_captures=None, *, evidence_dir=EVIDENCE.parent):
    sdk = dumper_out / 'sdk/CppSDK'
    manifest_path = sdk / 'sdk_manifest.json'
    network_header = sdk / 'Network.hpp'
    network_metadata = sdk / 'network_metadata.json'
    manifest = read_json(manifest_path)
    build = manifest.get('source_build', {})
    if build != {'module': 'HTGame.exe', 'sha256': BUILD}:
        raise ValueError('The supplied SDK does not match the reviewed 1.5.14 client build')
    if (manifest.get('sdk_validated_subset') is not True
            or manifest.get('network_source', {}).get('reflection_capture_success') is not True):
        raise ValueError('The supplied SDK is missing its validated same-build reflection capture')
    reflection = (dumper_out / 'reflection').resolve(strict=True)
    source, state = resolve_capture(dumper_out, manifest['source_capture'])
    capture, _ = resolve_capture(dumper_out, manifest['network_source']['capture'])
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
    if previous.get('release') != '1.5.13' or len(previous.get('rpcs', [])) != 66:
        raise ValueError('The reviewed server RPC projection changed; update its explicit mapping first')

    rpc_specs = [(name, layout, server, path) for name, layout, _, server, path, _ in previous['rpcs']]
    rpc_specs.extend(ADDITIONAL_RPCS_1514)
    selected = [{'path': path, 'direction': 'server' if server else 'client'}
                for _, _, server, path in rpc_specs]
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
    primary_classes, primary_net_fns, types_hash, item_shapes = blueprint_network_members(capture / 'types.jsonl')
    entry_code = inspect_entry_code(capture)
    declarations = compare_reflection(source / 'types.jsonl')

    caches = {row['class']: row for row in primary_mapping['class_net_caches']}
    layouts = {row['class']: row for row in primary_mapping['rep_layouts']}
    classes = dict(primary_classes)
    net_functions = set(primary_net_fns)
    excluded = list(manifest.get('excluded_types', []))
    packet_verified = runtime['packet_verified_by_exporter'] is True
    supplement_info = []

    supplements = ([p.resolve(strict=True) for p in supplement_captures]
                   if supplement_captures is not None else discover_supplement_captures(dumper_out, capture))
    # A split SDK uses the network session for Network.hpp and the reflection
    # session for generated C++ types. Always cross-check both, even with explicit supplements.
    if source != capture:
        supplements = [source, *supplements]
    for sup_dir in dict.fromkeys(supplements):
        if sup_dir.resolve() == capture.resolve():
            continue
        sup_state = read_json(sup_dir / 'dump_state.json')
        if (sup_state.get('build') != build or sup_state.get('success') is not True
                or sup_state.get('sdk_validated_subset') is not True):
            raise ValueError(f'Supplemental capture {sup_dir.name} does not match verified 1.5.14 build')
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
            sup_code = inspect_entry_code(sup_dir)
            for key in ('player_state_open', 'actor_channel_dispatch', 'ability_delta_entry', 'ability_delta_dispatch', 'struct_ops'):
                if sup_code[key] != entry_code[key]:
                    raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on entry code {key}')
        sup_classes, sup_net_fns, sup_types_sha, sup_shapes = blueprint_network_members(sup_dir / 'types.jsonl')
        if sup_shapes != item_shapes:
            raise ValueError(f'Supplemental capture {sup_dir.name} disagrees on inventory schema shapes')

        for cache in sup_mapping['class_net_caches']:
            owner = cache['class']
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

    # Verify primary Network.hpp runtime records match the merged caches/layouts.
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
            raise ValueError(f'1.5.14 runtime RPC index is missing or inconsistent: {path}')
        if (header_row is not None and header_row['field_net_index'] is not None
                and header_row['field_net_index'] != merged_row['field_net_index']):
            raise ValueError(f'1.5.14 runtime RPC index disagrees with Network.hpp: {path}')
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
            if any(parent[name] != previous_parent[name] for name in
                   ('path', 'array_index', 'cmd_start', 'cmd_end', 'lifetime_condition')):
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

    fields = []
    missing_fields = []
    for field_row in previous['fields']:
        key, name, _, kind, *_ = field_row
        resolved = field_specs.get((key, name))
        if resolved is None:
            missing_fields.append((key, name))
            continue
        command, custom_index = resolved
        fields.append([key, name, 0 if custom_index else command['relative_handle'],
                       kind, custom_index, command['cmd_index'], command['offset']])
    for key, name, owner_class, prop_path, kind in ADDITIONAL_FIELDS_1514:
        current = layouts.get(owner_class)
        if current is None:
            missing_fields.append((key, name))
            continue
        matches = [c for c in current['commands'] if c.get('path') == prop_path]
        if len(matches) != 1:
            missing_fields.append((key, name))
            continue
        command = matches[0]
        fields.append([key, name, command['relative_handle'], kind, 0, command['cmd_index'], command['offset']])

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

    # Confirm the seven nested GameplayAbilitySpec handles under the observed Items scope.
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
    evidence['pending_packet_reviews'] = list(PENDING_PACKET_REVIEWS_1514)
    evidence['review_sha256'] = reviewed_inputs(evidence, evidence_dir)
    evidence['packet_verified'] = 'entry' in evidence['review_sha256']
    evidence['missing_evidence'] = startup_gaps(evidence, evidence_dir=evidence_dir)
    return evidence


# These are independent, reviewed artifacts. SDK metadata and server loopback output
# are insufficient to prove either native serialization or real-client entry.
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
    # Bind each reviewed report to the projection and to its sanitized observation files.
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
            raise ValueError(f'Wrong build, projection or kind of 1.5.14 review: {filename}')
        checks = report.get('checks')
        if not isinstance(checks, dict) or not required.issubset(checks):
            raise ValueError(f'Incomplete 1.5.14 review: {filename}')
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
            if name == 'PacketMapping':
                mapping = observation['observations']
                indices = {row[0]: row[2] for row in evidence['rpcs']}
                observed = mapping.get('rpc_indices', {})
                fields = {f'{layout}.{field}': custom or handle
                          for layout, field, handle, _, custom, *_ in evidence['fields']}
                expected = ('ClientRestart', 'ServerAcknowledgePossession', 'ServerRequestActorItems',
                            'ClientInventoryNotifyMessage', 'ServerMovePacked', 'ClientMoveResponsePacked')
                if (not isinstance(observed, dict) or any(observed.get(key) != indices[key] for key in expected)
                        or mapping.get('PlayerState.role_id') != fields['PlayerState.role_id']
                        or mapping.get('AbilitySystemComponent.activatable_abilities') != fields['AbilitySystemComponent.activatable_abilities']):
                    raise ValueError('Observed packet fields or RPC indices differ from the 1.5.14 projection')
        if category == 'entry':
            if (report.get('packet_verified') is not True or report.get('ability_count') != 8
                    or report.get('inventory_notify_types') != [3, 43]
                    or report.get('gamesdk_messages') != [1120, 1106, 1117, 1649]):
                raise ValueError('Entry review lacks the original-client packet and inventory sequence')
        elif report.get('inventory_property_counts') != evidence['entry_observations']['inventory_property_counts']:
            raise ValueError('Wire review disagrees with captured inventory fields')
        digests[category] = hashlib.sha256(raw).hexdigest()
    return digests


def verified_entry_acceptance(evidence, evidence_dir):
    entry = evidence.get('entry_verification')
    if (not isinstance(entry, dict) or entry.get('status') != 'real_client_world_entry_confirmed'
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
        gaps.append('The effective 1.5.14 NetworkVersion is unavailable; this SDK capture reports disabled.')
    if evidence['missing_fields'] or evidence['missing_bounds'] or evidence['missing_layouts']:
        previous = read_json(PREVIOUS)
        gaps.append(f'1.5.14 replication projection is incomplete: {len(evidence["missing_fields"])} of '
                    f'{len(previous["fields"])} fields and {len(evidence["missing_bounds"])} of '
                    f'{len(projected_bounds(previous))} layout bounds are unobserved.')
    reviews = evidence['review_sha256']
    if not verified_entry_acceptance(evidence, evidence_dir) and ('entry' not in reviews or 'wire' not in reviews):
        gaps.append('1.5.14 real-client world entry and startup code blocks have not been verified.')
    return gaps


def load_saved_evidence(evidence_bytes, *, evidence_dir=EVIDENCE.parent):
    evidence = json.loads(evidence_bytes)
    if (evidence.get('format') != FORMAT or evidence.get('release') != RELEASE
            or evidence.get('module_sha256') != BUILD):
        raise ValueError('Unexpected 1.5.14 SDK evidence identity')
    version = evidence.get('network_version')
    if version is not None and (not isinstance(version, int) or isinstance(version, bool) or not 0 <= version <= 0xffffffff):
        raise ValueError('Invalid 1.5.14 NetworkVersion')
    reviews = reviewed_inputs(evidence, evidence_dir)
    packet_verified = 'entry' in reviews
    if (evidence.get('packet_verified') is not packet_verified
            or evidence.get('review_sha256') != reviews
            or evidence.get('missing_evidence') != startup_gaps(evidence, evidence_dir=evidence_dir)):
        raise ValueError('1.5.14 startup gates disagree with reviewed evidence')
    if (evidence['reflection_comparison']['reference_sha256'] != sha256(WIRE_REFERENCE)
            or set(evidence['entry_observations']['struct_ops']) != WIRE_STRUCTS):
        raise ValueError('1.5.14 reflection comparison is stale or incomplete')
    previous = read_json(PREVIOUS)
    required_rpcs = [(name, layout, server, path) for name, layout, _, server, path, _ in previous['rpcs']]
    required_rpcs.extend(ADDITIONAL_RPCS_1514)
    if [(name, layout, server, path) for name, layout, _, server, path, _ in evidence['rpcs']] != required_rpcs:
        raise ValueError('Incomplete or changed 1.5.14 RPC projection')
    fields = [(layout, name) for layout, name, *_ in evidence['fields']]
    fields.extend(tuple(row) for row in evidence['missing_fields'])
    bounds = [key for key, *_ in evidence['bounds']] + evidence['missing_bounds']
    expected_fields = [(layout, name) for layout, name, *_ in previous['fields']]
    expected_fields.extend((layout, name) for layout, name, *_ in ADDITIONAL_FIELDS_1514)
    if (sorted(fields) != sorted(expected_fields)
            or sorted(bounds) != sorted(projected_bounds(previous))):
        raise ValueError('Incomplete or changed 1.5.14 field/bound projection')
    return evidence


def generate(evidence, evidence_sha256, *, evidence_dir=EVIDENCE.parent):
    quote = json.dumps
    missing = startup_gaps(evidence, evidence_dir=evidence_dir)
    version = 'null' if evidence['network_version'] is None else f"{evidence['network_version']}U"
    lines = [
        '// Generated by tools/generate_nte_1514_profile.py; do not edit.',
        f'// Client build SHA-256: {BUILD}',
        f'// Evidence SHA-256: {evidence_sha256}',
        '// SDK manifest, Network.hpp, network_metadata.json, runtime_mapping.json and network_version.json SHA-256: '
        + ', '.join(evidence['source_sha256'][name] for name in (
            'sdk_manifest.json', 'Network.hpp', 'network_metadata.json', 'runtime_mapping.json', 'network_version.json')),
        '// types.jsonl SHA-256: ' + evidence['source_sha256']['types.jsonl'],
        'namespace MintServer.NteProtocol;', '',
        'public static partial class MintServerProtocolProfiles', '{',
        '    public const int InventoryNotifyTypeBits = 7;',
        '    public static MintServerProtocolProfile Client1514 { get; } = new(',
        f'        "native-{BUILD[:12]}", "{BUILD}", {version}, false,',
        '    [',
    ]
    lines.extend(f'        new(MintServerRpc.{name}, {quote(layout)}, {index}, {str(server).lower()}),'
                 for name, layout, index, server, _, _ in evidence['rpcs'])
    lines.extend(['    ],', '    ['])
    lines.extend(f'        new({quote(layout)}, {quote(name)}, {handle}, {quote(kind)}, {custom_index}),'
                 for layout, name, handle, kind, custom_index, _, _ in evidence['fields'])
    lines.extend(['    ],', '    ['])
    lines.extend(f'        new({quote(layout)}, {maximum}),' for layout, maximum, _ in evidence['bounds'])
    lines.extend(['    ],', '    ['])
    lines.extend(f'        {quote(item)},' for item in missing)
    lines.extend([
        '    ], clientVersion: "1.5.14");',
        f'    public static MintServerProtocolProfile CurrentClient {{ get; }} = new(',
        f'        "{BUILD[:12]}", 0, Client1514);',
        '    public static MintServerProtocolProfile NativeClient => Client1514;',
        '}', '',
    ])
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dumper-out', type=Path,
                        help='Dumper output directory containing sdk/CppSDK and reflection/')
    parser.add_argument('--supplement-capture', type=Path, action='append',
                        help='Optional same-build reflection capture directory to cross-validate and merge')
    parser.add_argument('--evidence', type=Path, default=EVIDENCE,
                        help='Checked-in 1.5.14 SDK evidence JSON path')
    parser.add_argument('--check', action='store_true', help='verify the checked-in profile without writing it')
    args = parser.parse_args()
    try:
        if args.dumper_out:
            evidence = project(args.dumper_out.resolve(strict=True), args.supplement_capture, evidence_dir=args.evidence.parent)
            evidence_bytes = evidence_text(evidence).encode('utf-8')
            load_saved_evidence(evidence_bytes, evidence_dir=args.evidence.parent)
            if args.check:
                if not args.evidence.is_file() or args.evidence.read_bytes() != evidence_bytes:
                    raise ValueError(f'Checked-in 1.5.14 evidence differs from supplied SDK: {args.evidence}')
            else:
                args.evidence.parent.mkdir(parents=True, exist_ok=True)
                args.evidence.write_bytes(evidence_bytes)
        else:
            evidence_bytes = args.evidence.read_bytes()
            evidence = load_saved_evidence(evidence_bytes, evidence_dir=args.evidence.parent)

        content = generate(evidence, hashlib.sha256(evidence_bytes).hexdigest(), evidence_dir=args.evidence.parent)
        if args.check:
            if not OUTPUT.is_file() or OUTPUT.read_text(encoding='utf-8') != content:
                raise ValueError(f'Generated protocol profile is stale: {OUTPUT.name}')
        else:
            OUTPUT.write_text(content, encoding='utf-8', newline='\n')
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(1, f'[FAIL] {error}\n')
    print(f'[PASS] Bound {len(evidence["rpcs"])} RPCs and {len(evidence["fields"])} replication fields '
          f'to client build {BUILD[:12]} (NetworkVersion={evidence["network_version"]})')
    status = 'disabled' if evidence['missing_evidence'] else 'ready'
    print(f'[PROFILE] Startup {status}: {len(evidence["missing_evidence"])} evidence gates; '
          f'{len(evidence["missing_fields"])} fields and {len(evidence["missing_bounds"])} bounds missing')
    print(f'[REVIEW] projection_sha256={projection_sha256(evidence)}')
    print(f'[OUTPUT] {OUTPUT}')


if __name__ == '__main__':
    main()
