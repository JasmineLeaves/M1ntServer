"""Plan a source-bound migration without combining partial mappings with old wire data."""
import hashlib
import json
import re


# Explicit semantic bindings reviewed against the C# projection and SDK paths.
# Values in the output come from the imported runtime records, never list order.
RPC_BINDINGS = {
    '/Script/Engine.Character.ServerMovePacked': ('HTPlayerCharacter', 42),
    '/Script/Engine.PlayerController.ClientRestart': ('PlayerControllerBase', 42),
    '/Script/Engine.PlayerController.ClientRetryClientRestart': ('PlayerControllerBase', 43),
    '/Script/Engine.PlayerController.ClientSetHUD': ('PlayerControllerBase', 50),
    '/Script/Engine.PlayerController.ServerAcknowledgePossession': ('PlayerControllerBase', 69),
    '/Script/HTGame.HTPlayerController.ServerRequestActorItems': ('PlayerControllerBase', 197),
    '/Script/HTGame.HTPlayerController.ServerSetLockDirectionType': ('PlayerControllerBase', 203),
    '/Script/HTGame.HTInventoryComponent.Client_SetCharacterItems': ('InventoryComponent', 6),
    '/Script/HTGame.HTPlayerState.ClientDataLayerRPC': ('PlayerState', 262),
    '/Script/HTGame.HTPlayerState.ClientReliableQuestInfo': ('PlayerState', 368),
    '/Script/HTGame.HTPlayerState.ClientReliableSubmittedQuest': ('PlayerState', 369),
    '/Script/HTGame.HTPlayerState.Client_HeartbeatResponse': ('PlayerState', 167),
    '/Script/HTGame.HTPlayerState.Client_InitialRPCsFinished': ('PlayerState', 168),
    '/Script/HTGame.HTPlayerState.SendReplicatedObjectPropertyArrayToClient': ('PlayerState', 470),
    '/Script/HTGame.HTPlayerState.Server_Heartbeat': ('PlayerState', 479),
    '/Script/HTGame.HTPlayerState.ServerPlayerRename': ('PlayerState', 676),
}
CONTROLLER = '/Game/Blueprints/Share/Character/Player/BP_PlayerControllerBase.BP_PlayerControllerBase_C'
ATTRIBUTE_SET = '/Script/HTGame.GameplayAttributeSet'
EXPERIENCE = '/Script/HTGame.GameExperienceComponent'
LAYOUT_CLASSES = {'PlayerControllerBase': CONTROLLER, 'HTAttributeSet': ATTRIBUTE_SET,
                  'GameExperienceComponent': EXPERIENCE,
                  'InventoryComponent': '/Script/HTGame.HTInventoryComponent'}
FIELDS = {
    'PlayerControllerBase': {
        'remote_role': '/Script/Engine.Actor.RemoteRole', 'role': '/Script/Engine.Actor.Role',
        'player_state': '/Script/Engine.Controller.PlayerState',
        'pawn': '/Script/Engine.Controller.Pawn', 'spawn_location': '/Script/Engine.PlayerController.SpawnLocation'},
    'GameExperienceComponent': {'current_game_experience': EXPERIENCE + '.CurrentGameExperience'},
}
ATTRIBUTE_PARENTS = {
    'hp_max': 'HPMaxBase', 'atk': 'AtkBase', 'crit': 'CritBase', 'crit_damage': 'CritDamageBase',
    'charge_get_efficiency': 'ChargeGetEfficiencyBase', 'charge_max': 'ChargeMax', 'def': 'DefBase',
    'unbal_accrue_efficiency': 'UnbalAccrueEfficiencyBase', 'unbal_reduce_natur': 'UnbalReduceNatur',
    'tenacity_recover_speed': 'TenacityRecoverSpeed', 'tenacity_reset_time': 'TenacityResetTime',
    'satiety_max': 'SatietyMax',
}


def migration_plan(evidence, baseline_text):
    network = evidence.get('network_metadata')
    runtime = evidence.get('runtime_mapping_evidence')
    if not network or not runtime:
        raise ValueError('Migration planning requires Network.hpp and cross-checked runtime_mapping.json')
    rpc_rows = {row['path']: row for row in network['selected_rpcs']}
    if set(rpc_rows) != set(RPC_BINDINGS):
        raise ValueError('Selected RPCs differ from reviewed migration bindings')
    rpcs = []
    for path, (layout, old_index) in RPC_BINDINGS.items():
        row = rpc_rows[path]
        rpcs.append({'layout': layout, 'path': path, 'reference_index': old_index,
                     'observed_index': row['field_net_index'], 'direction': row['direction'],
                     'changed': row['field_net_index'] != old_index})
    handles = network['runtime_rep_handles']
    candidates = []
    missing = []
    for match in re.finditer(r'"(\w+)" => new\(name, (\d+),\s*\[(.*?)\]\)', baseline_text, re.S):
        name, maximum, body = match.groups()
        if name == 'NullLayout':
            continue
        if name not in LAYOUT_CLASSES:
            missing.append(name)
            continue
        owner = LAYOUT_CLASSES[name]
        available = [row for row in handles if row['class'] == owner and row['scope_cmd_index'] == -1]
        if not available:
            missing.append(name)
            continue
        fields = []
        for field, kind, old_handle, old_index in re.findall(r'new\("([^"]+)", "([^"]+)", (\d+), (\d+)\)', body):
            if int(old_index):
                raise ValueError(f'Custom field cannot be converted using a replication handle: {name}.{field}')
            if name == 'HTAttributeSet':
                stem, suffix = field.rsplit('_', 1)
                if stem not in ATTRIBUTE_PARENTS or suffix not in ('base', 'cur'):
                    raise ValueError(f'Attribute binding not reviewed: {field}')
                parent = ATTRIBUTE_SET + '.' + ATTRIBUTE_PARENTS[stem]
                path = '/Script/GameplayAbilities.GameplayAttributeData.' + ('BaseValue' if suffix == 'base' else 'CurrentValue')
            else:
                path = FIELDS[name][field]
                parent = path
            matches = [row for row in available if row['path'] == path and row['parent_path'] == parent]
            if len(matches) != 1:
                raise ValueError(f'Exact scoped leaf not found: {name}.{field}')
            row = matches[0]
            fields.append({'field': field, 'reference_kind': kind, 'path': path, 'parent_path': parent,
                           'scope_cmd_index': -1, 'reference_handle': int(old_handle),
                           'observed_handle': row['relative_handle'], 'cmd_index': row['cmd_index'],
                           'changed': int(old_handle) != row['relative_handle'],
                           'encoding_review': 'Required before activation; handle evidence alone does not define serialization.'})
        candidates.append({'layout': name, 'observed_class': owner, 'reference_maximum_index': int(maximum),
                           'fields': fields, 'complete_for_selected_fields': True})
    return {
        'format': 'nte-runtime-profile-migration-v1', 'source_build': evidence['source_build'],
        'network_header_sha256': evidence['source_files']['Network.hpp']['sha256'],
        'runtime_mapping_sha256': runtime['sha256'],
        'baseline_layout_sha256': hashlib.sha256(baseline_text.encode()).hexdigest(),
        'reviewed_rpc_bindings': rpcs, 'layout_candidates': candidates,
        'unmapped_reference_layouts': missing, 'observed_native_class_bounds': runtime['class_net_caches'],
        'runtime_profile_ready': False, 'runtime_profile_activated': False,
        'unresolved': [
            'PlayerState, player character, ability system, game state and data-layer layouts are missing.',
            'Nested GameplayAbilitySpec layout and custom NetSerialize encodings still require evidence.',
            'Observed native cache bounds do not establish bounds for unobserved derived blueprint caches.',
            'The effective NetworkVersion and current GameSDK schema are not supplied.',
            'Runtime mappings have not been verified against packets or accepted by the real client.',
        ],
    }


def write_plan(evidence_path, baseline, output, check):
    evidence = json.loads(evidence_path.read_text(encoding='utf-8'))
    plan = migration_plan(evidence, baseline)
    content = json.dumps(plan, ensure_ascii=False, indent=2) + '\n'
    if check:
        if output.read_text(encoding='utf-8') != content:
            raise ValueError('Runtime migration plan is stale')
    else:
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(content, encoding='utf-8', newline='\n')
    fields = [field for row in plan['layout_candidates'] for field in row['fields']]
    print(f'[MIGRATION] {len(plan["reviewed_rpc_bindings"])} RPCs, {len(fields)} scoped field handles; '
          f'{sum(row["changed"] for row in fields)} handle changes. Profile not activated.')
