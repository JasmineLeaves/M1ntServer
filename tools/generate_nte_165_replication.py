"""Project same-build 1.6.5 class caches and RepLayout records into immutable evidence."""
import argparse
import hashlib
import json
from pathlib import Path

import generate_nte_165_profile as profile
from generate_nte_1514_profile import cache_signature, layout_signature

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / 'docs/protocol-update/2026-12-19/replication-layout-evidence.json'
CS_OUTPUT = ROOT / 'GameServer/Game/MintServer/State/MintServer165Layouts.Generated.cs'
BUILD = profile.BUILD
CACHE_COUNTS = {
    '/Script/HTGame.HTPlayerCharacter': (87, 135),
    '/Script/HTGame.ChiiChanLogicObj': (0, 5),
    '/Script/Engine.PlayerState': (11, 11),
    '/Script/HottaFramework.HottaPlayerState': (22, 7),
    '/Script/HTGame.HTPlayerState': (29, 878),
    '/Script/HTGame.GameplayAttributeSet': (0, 198),
    '/Script/HTGame.HTAbilityCharacter': (56, 31),
    '/Script/HTGame.HTAbilitySystemComponent': (65, 21),
    '/Script/GameplayAbilities.AbilitySystemComponent': (3, 48),
    '/Script/HTGame.HTPlayerAttributeSet': (7, 1),
    '/Script/HTGame.HTGameState': (18, 23),
    '/Script/HTGame.GameExperienceComponent': (2, 1),
    '/Script/HTGame.HTInventoryComponent': (2, 10),
    '/Script/HTGame.HTLogisticsComponent': (2, 39),
    '/Script/HTGame.HTGuitarGamePlayComponent': (2, 16),
    '/Script/HTGame.HTShieldComponent': (2, 6),
    '/Script/ContextualAnimation.ContextualAnimSceneActorComponent': (18, 6),
    '/Script/HTGame.HTTimerClockComponent': (2, 3),
    '/Script/HTGame.HTCharacterStateManagerComponent': (2, 5),
    '/Script/Engine.WorldDataLayers': (11, 5),
    '/Script/HTGame.DamageTriggerActor': (16, 3),
    '/Script/HTGame.HTAbilitySpawnActor': (12, 4),
    '/Script/HTGame.HTOracleStoneActor': (16, 1),
    '/Script/HTGame.HTVehicleComponent': (2, 7),
}
LAYOUT_COUNTS = {
    '/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C': (87, 152),
    '/Game/Blueprints/Character/Player/Player_020_Haniel.Player_020_Haniel_C': (87, 152),
    '/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C': (87, 152),
    '/Game/Blueprints/Character/Player/player_046_male.player_046_male_C': (87, 152),
    '/Game/Blueprints/Character/Player/Player_073_Chiichan.Player_073_Chiichan_C': (87, 152),
    '/Game/Blueprints/Weapon/Player/Weapon_Player_Adler.Weapon_Player_Adler_C': (13, 19),
    '/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C': (13, 19),
    '/Game/sequence_pack/SkillsAnimation_Live/haniel/Weapon_Player_Haniel_2.Weapon_Player_Haniel_2_C': (13, 19),
    '/Game/Blueprints/Weapon/Player/Weapon_Female051_Player.Weapon_Female051_Player_C': (13, 19),
    '/Game/Blueprints/Weapon/Player/Weapon_Female073_Player.Weapon_Female073_Player_C': (13, 19),
    '/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase.BP_PlayerStateBase_C': (155, 355),
    '/Script/HTGame.GameplayAttributeSet': (198, 397),
    '/Script/HTGame.HTAbilitySystemComponent': (37, 108),
    '/Script/HTGame.HTPlayerAttributeSet': (8, 10),
    '/Script/HTGame.GameExperienceComponent': (3, 4),
    '/Script/HTGame.HTInventoryComponent': (3, 4),
    '/Script/HTGame.HTContextualAnimSceneActorComponent': (22, 91),
    '/Script/HTGame.HTTimerClockComponent': (3, 9),
    '/Script/HTGame.HTCharacterStateManagerComponent': (3, 6),
    '/Script/Engine.WorldDataLayers': (15, 29),
    '/Game/Blueprints/GameMode/BP_GameStateBase.BP_GameStateBase_C': (39, 158),
    '/Game/Maps/Map_bigworld/XL_map_bigworld_test.XL_map_bigworld_test_C': (11, 17),
    '/Game/Blueprints/Abilities/Player/Ability_075_Oneiroi/Actor/DamageActor_OneiroiSkill_Traction.DamageActor_OneiroiSkill_Traction_C': (19, 40),
}
DERIVED_LAYOUT_COUNTS = {
    '/Script/HTGame.HTVehicleComponent': (3, 4),
    '/Script/HTGame.HTAchievementComponent': (2, 3),
}
ACTOR_COMPONENT = '/Script/Engine.ActorComponent'
ACTOR_COMPONENT_FIELDS = (
    ('bReplicates', 0, 1),
    ('bIsActive', 1, 2),
)
UGC_FIELDS = {
    'UGCRacingTrackSaveData': ('ugcracing_track_save_data', 28),
    'RacingUGCInviteModeGameData': ('racing_ugc_invite_mode_game_data', 31),
    'CachedUGCTrackModules': ('cached_ugc_track_modules', 33),
}
PLAYER_STATE_FIELDS = {
    '/Script/Engine.PlayerState.Score': ('score', 'PropertyF32', 11, 17, 4),
    '/Script/HottaFramework.HottaPlayerState.CreateRoleUtcTime': ('create_role_utc_time', 'PropertyI64', 22, 28, 2),
    '/Script/HTGame.HTPlayerState.CurrentSpiritResource': ('current_spirit_resource', 'PropertyI32', 29, 35, 5),
    '/Script/HTGame.HTPlayerState.CampPlanNames': ('camp_plan_names', 'PropertyArray<CampPlanNameData>', 105, 138, 0),
}
PLAYER_STATE_ACTION_FIELDS = (
    ('/Script/HTGame.HTPlayerState.StrengthMax', '/Script/HTGame.HTPlayerState.StrengthMax',
     'strength_max', 'PropertyF32', 54, 64, 4),
    ('/Script/HTGame.HTPlayerState.StrengthConsumeReduceParam', '/Script/HTGame.StrengthConsumeReduceParam.DodgeConsumeCoe',
     'dodge_consume_coe', 'PropertyF32', 56, 66, 4),
    ('/Script/HTGame.HTPlayerState.StrengthConsumeReduceParam', '/Script/HTGame.StrengthConsumeReduceParam.GlideConsumeCoe',
     'glide_consume_coe', 'PropertyF32', 56, 67, 4),
    ('/Script/HTGame.HTPlayerState.StrengthConsumeReduceParam', '/Script/HTGame.StrengthConsumeReduceParam.SwimingConsumeCoe',
     'swiming_consume_coe', 'PropertyF32', 56, 68, 4),
    ('/Script/HTGame.HTPlayerState.StrengthConsumeReduceParam', '/Script/HTGame.StrengthConsumeReduceParam.VinesConsumeCoe',
     'vines_consume_coe', 'PropertyF32', 56, 69, 4),
    ('/Script/HTGame.HTPlayerState.Gait', '/Script/HTGame.HTPlayerState.Gait',
     'gait', 'PropertyGait', 116, 149, 6),
    ('/Script/HTGame.HTPlayerState.DesiredGait', '/Script/HTGame.HTPlayerState.DesiredGait',
     'desired_gait', 'PropertyGait', 117, 150, 6),
)
PLAYER_STATE_GAIT_RPCS = {
    '/Script/HTGame.HTPlayerState.ServerSetGaitRPC': ('ServerSetGaitRPC', 'PlayerState', 827, True),
    '/Script/HTGame.HTPlayerState.NetMulticastSetGaitRPC': ('NetMulticastSetGaitRPC', 'PlayerState', 493, False),
}
PLAYER_STATE_LAYOUT = '/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase.BP_PlayerStateBase_C'
EXTRA_RPCS = {
    '/Script/HTGame.HTAbilityCharacter.MulticastShowBuffReactionText': ('MulticastShowBuffReactionText', 'HTAbilityCharacter', 72, False),
    '/Script/HTGame.HTOracleStoneActor.NetMulticast_NotifyOracleStoneOpen': ('NetMulticast_NotifyOracleStoneOpen', 'HTOracleStoneActor', 16, False),
}


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def read(path):
    return json.loads(path.read_bytes())


def attr_bindings(layout):
    parents = layout['parents']
    commands = layout['commands']
    by_cache_path = {row['path']: row for row in CACHE_ROWS.values()}
    result = []
    seen = set()
    for parent_index, parent in enumerate(parents):
        owner_path = parent['path']
        name = owner_path.rsplit('.', 1)[-1]
        cache = by_cache_path.get(owner_path)
        if cache is None:
            raise ValueError(f'GameplayAttributeSet cache field is missing: {owner_path}')
        leaves = [row for row in commands if row.get('parent_index') == parent_index
                  and row.get('scope_cmd_index') == -1 and not row.get('return_')]
        by_leaf = {row['path'].rsplit('.', 1)[-1]: row for row in leaves}
        if set(by_leaf) != {'BaseValue', 'CurrentValue'} or any(row['type'] != 4 for row in leaves):
            raise ValueError(f'AttributeData is not two observed float leaves: {owner_path}')
        for member in ('BaseValue', 'CurrentValue'):
            field = f'{name}.{member}'
            if field in seen:
                raise ValueError(f'Duplicate projected attribute: {field}')
            seen.add(field)
            command = by_leaf[member]
            result.append({
                'layout': 'HTAttributeSet', 'field': field, 'kind': 'PropertyF32',
                'rep_layout_handle': command['relative_handle'], 'command_index': command['cmd_index'],
                'class_path': owner_path, 'field_net_index': cache['field_net_index'],
                'checksum': cache['checksum'], 'offset': command['offset'],
            })
    if len(parents) != 198 or len(commands) != 397 or len(result) != 396:
        raise ValueError('GameplayAttributeSet is not the complete 198 x (BaseValue, CurrentValue) layout')
    return result


def _class_replication_table(metadata, class_path):
    matches = [row for row in metadata.get('class_tables', [])
               if row.get('kind') == 'class_reps' and row.get('class') == class_path]
    if len(matches) != 1:
        raise ValueError(f'Missing or ambiguous same-build class replication table: {class_path}')
    return matches[0]['entries']


def _observed_actor_component_handles(layouts):
    for class_path in ('/Script/HTGame.GameExperienceComponent', '/Script/HTGame.HTInventoryComponent',
                       '/Script/HTGame.HTCharacterStateManagerComponent'):
        layout = next((row for row in layouts if row.get('class') == class_path), None)
        if layout is None:
            raise ValueError(f'Missing observed component layout for inherited-handle cross-check: {class_path}')
        for name, rep_index, handle in ACTOR_COMPONENT_FIELDS:
            path = f'{ACTOR_COMPONENT}.{name}'
            commands = [row for row in layout['commands']
                        if row.get('path') == path and row.get('scope_cmd_index') == -1
                        and not row.get('return_')]
            if len(commands) != 1 or commands[0].get('relative_handle') != handle \
                    or commands[0].get('type') != 3:
                raise ValueError(f'Observed ActorComponent inherited handle changed: {class_path}.{name}')
        if class_path not in CACHE_COUNTS:
            raise ValueError(f'Missing component ClassNetCache definition: {class_path}')
    return True


def derive_component_layouts(cache_rows, layouts, metadata, metadata_sha256):
    """Derive only the two explicitly reviewed component layouts; retain no invented raw command bytes."""
    actor_entries = _class_replication_table(metadata, ACTOR_COMPONENT)
    expected_actor = [
        {'rep_index': 0, 'owner': ACTOR_COMPONENT, 'property': 'bReplicates', 'array_index': 0},
        {'rep_index': 1, 'owner': ACTOR_COMPONENT, 'property': 'bIsActive', 'array_index': 0},
    ]
    if actor_entries != expected_actor:
        raise ValueError('ActorComponent inherited replication table changed')

    vehicle_table = _class_replication_table(metadata, '/Script/HTGame.HTVehicleComponent')
    expected_vehicle = expected_actor + [
        {'rep_index': 2, 'owner': '/Script/HTGame.HTVehicleComponent',
         'property': 'maintainDiscountFromCitySkill', 'array_index': 0},
    ]
    if vehicle_table != expected_vehicle:
        raise ValueError('HTVehicleComponent replication table changed')
    if any(row.get('kind') == 'class_reps' and row.get('class') == '/Script/HTGame.HTAchievementComponent'
           for row in metadata.get('class_tables', [])):
        raise ValueError('HTAchievementComponent unexpectedly acquired an own replication cache')

    _observed_actor_component_handles(layouts)
    vehicle_cache = cache_rows.get('/Script/HTGame.HTVehicleComponent.maintainDiscountFromCitySkill')
    if vehicle_cache is None or vehicle_cache.get('field_net_index') != 2:
        raise ValueError('HTVehicleComponent maintainDiscountFromCitySkill cache index is not verified')

    source = {
        'network_metadata': 'network_metadata.json',
        'network_metadata_sha256': metadata_sha256,
        'handle_rule': 'relative_handle = inherited rep_index or verified FieldNetIndex + 1',
        'cross_checks': [
            '/Script/HTGame.GameExperienceComponent observed ActorComponent handles 1/2',
            '/Script/HTGame.HTInventoryComponent observed ActorComponent handles 1/2',
            '/Script/HTGame.HTCharacterStateManagerComponent observed ActorComponent handles 1/2',
        ],
        'packet_verified': False,
    }

    def make_layout(class_path, parent_paths, evidence_kind, derivation):
        parents = [{'path': path, 'parent_index': index, 'derived': True}
                   for index, path in enumerate(parent_paths)]
        commands = []
        for index, path in enumerate(parent_paths):
            name = path.rsplit('.', 1)[-1]
            inherited = path.startswith(ACTOR_COMPONENT + '.')
            commands.append({
                'path': path, 'parent_path': path, 'cmd_index': index,
                'relative_handle': index + 1, 'parent_index': index,
                'type': 3 if inherited else None, 'scope_cmd_index': -1,
                'derived': True,
            })
        commands.append({'cmd_index': len(parent_paths), 'type': 1, 'return': True,
                         'return_': True, 'derived': True})
        return {
            'class': class_path, 'super_class': ACTOR_COMPONENT,
            'parents': parents, 'commands': commands,
            'evidence_kind': evidence_kind, 'packet_verified': False,
            'derivation': {**source, 'reason': derivation},
        }

    vehicle_class = '/Script/HTGame.HTVehicleComponent'
    achievement_class = '/Script/HTGame.HTAchievementComponent'
    vehicle_parents = [f'{ACTOR_COMPONENT}.{name}' for name, _, _ in ACTOR_COMPONENT_FIELDS]
    vehicle_parents.append(vehicle_cache['path'])
    achievement_parents = [f'{ACTOR_COMPONENT}.{name}' for name, _, _ in ACTOR_COMPONENT_FIELDS]
    derived_layouts = [
        make_layout(vehicle_class, vehicle_parents, 'derived_from_field_net_index',
                    'Own maintainDiscountFromCitySkill handle is inferred from its validated FieldNetIndex 2; '
                    'inherited ActorComponent handles are cross-checked against observed component RepLayouts.'),
        make_layout(achievement_class, achievement_parents, 'derived_from_inherited_actor_component',
                    'No own achievement cache or raw RepLayout is present; the two ActorComponent inherited '
                    'handles are cross-checked against observed component RepLayouts.'),
    ]
    derived_bindings = []
    derived_field_net_indices = []
    for name, field_net_index, handle in ACTOR_COMPONENT_FIELDS:
        derived_field_net_indices.append({
            'class': ACTOR_COMPONENT, 'field': name, 'field_net_index': field_net_index,
            'checksum': None, 'derived': True, 'evidence_kind': 'inherited_field_net_index',
            'packet_verified': False,
        })
        for layout_name, class_path in (('HTVehicleComponent', vehicle_class),
                                        ('HTAchievementComponent', achievement_class)):
            derived_bindings.append({
                'layout': layout_name, 'field': name, 'kind': 'PropertyBool',
                'rep_layout_handle': handle, 'command_index': handle - 1,
                'class_path': f'{ACTOR_COMPONENT}.{name}',
                'field_net_index': field_net_index, 'checksum': None, 'offset': None,
                'derived': True, 'evidence_kind': 'derived_inherited_actor_component_handle',
                'packet_verified': False,
            })
    derived_bindings.append({
        'layout': 'HTVehicleComponent', 'field': 'maintainDiscountFromCitySkill', 'kind': None,
        'rep_layout_handle': 3, 'command_index': 2,
        'class_path': vehicle_cache['path'], 'field_net_index': vehicle_cache['field_net_index'],
        'checksum': vehicle_cache['checksum'], 'offset': None,
        'derived': True, 'evidence_kind': 'derived_from_field_net_index',
        'packet_verified': False,
    })
    return derived_layouts, derived_bindings, derived_field_net_indices


def collect(dumper_out):
    dumper_out = dumper_out.resolve(strict=True)
    base_evidence, _ = profile.project(dumper_out)
    sdk = dumper_out / 'sdk/CppSDK'
    manifest = read(sdk / 'sdk_manifest.json')
    if manifest.get('source_build') != {'module': 'HTGame.exe', 'sha256': BUILD}:
        raise ValueError('Latest SDK belongs to another client build')
    primary_name = Path(manifest['source_capture'].replace('\\', '/')).name
    primary = dumper_out / 'reflection' / primary_name
    sources = {}
    cache_by_owner, layout_by_owner = {}, {}
    captures = [primary]
    captures.extend(dumper_out / 'reflection' / row['capture'] for row in base_evidence['supplement_captures'])
    for capture in captures:
        state = read(capture / 'dump_state.json')
        if state.get('build') != {'module': 'HTGame.exe', 'sha256': BUILD} or state.get('success') is not True:
            raise ValueError(f'Unverified same-build capture: {capture.name}')
        mapping, mapping_hash = profile.validate_runtime_mapping_standalone(capture / 'runtime_mapping.json')
        sources[f'{capture.name}/runtime_mapping.json'] = mapping_hash
        sources[f'{capture.name}/types.jsonl'] = profile.sha256(capture / 'types.jsonl')
        for cache in mapping['class_net_caches']:
            owner = cache['class']
            if owner not in CACHE_COUNTS:
                continue
            if owner in cache_by_owner and cache_signature(cache_by_owner[owner]) != cache_signature(cache):
                raise ValueError(f'Same-build captures disagree on class cache: {owner}')
            cache_by_owner.setdefault(owner, cache)
        for layout in mapping['rep_layouts']:
            owner = layout['class']
            if owner not in LAYOUT_COUNTS:
                continue
            if owner in layout_by_owner and layout_signature(layout_by_owner[owner]) != layout_signature(layout):
                raise ValueError(f'Same-build captures disagree on RepLayout: {owner}')
            layout_by_owner.setdefault(owner, layout)
    missing_caches = set(CACHE_COUNTS) - cache_by_owner.keys()
    missing_layouts = set(LAYOUT_COUNTS) - layout_by_owner.keys()
    if missing_caches or missing_layouts:
        raise ValueError(f'Missing requested runtime evidence: caches={sorted(missing_caches)}, layouts={sorted(missing_layouts)}')

    caches = []
    for owner, expected in CACHE_COUNTS.items():
        row = cache_by_owner[owner]
        actual = row['fields_base'], len(row['entries'])
        if actual != expected:
            raise ValueError(f'ClassNetCache count changed for {owner}: {actual} != {expected}')
        if [item['field_net_index'] for item in row['entries']] != list(range(expected[0], expected[0] + expected[1])):
            raise ValueError(f'ClassNetCache FieldNetIndex is not contiguous for {owner}')
        caches.append({
            'class': owner, 'super_class': row['super_class'], 'fields_base': row['fields_base'],
            'own_field_count': len(row['entries']), 'exclusive_end': row['fields_base'] + len(row['entries']),
            'class_checksum': row['class_checksum'], 'entries': [
                {key: item[key] for key in ('path', 'field_net_index', 'checksum', 'record_bytes')}
                for item in row['entries']],
        })
    layouts = []
    for owner, expected in LAYOUT_COUNTS.items():
        row = layout_by_owner[owner]
        actual = len(row['parents']), len(row['commands'])
        if actual != expected:
            raise ValueError(f'RepLayout count changed for {owner}: {actual} != {expected}')
        layouts.append({
            'class': row['class'], 'address': row['address'], 'header_bytes': row['header_bytes'],
            'parents_offset': row.get('parents_offset'), 'declared_parent_count': len(row['parents']),
            'declared_command_count': len(row['commands']), 'parents': row['parents'], 'commands': row['commands'],
        })
    cache_rows = {item['path']: item for cache in caches for item in cache['entries']}
    player_state_layout = layout_by_owner[PLAYER_STATE_LAYOUT]
    player_state_parents = {row['path']: (i, row) for i, row in enumerate(player_state_layout['parents'])}
    player_state_bindings = []
    for path, (field, kind, rep_index, handle, command_type) in PLAYER_STATE_FIELDS.items():
        if path not in player_state_parents:
            raise ValueError(f'Missing PlayerState RepLayout parent: {path}')
        parent_index, parent = player_state_parents[path]
        cache = cache_rows.get(path)
        commands = [row for row in player_state_layout['commands']
                    if row.get('parent_index') == parent_index
                    and row.get('scope_cmd_index') == -1 and not row.get('return_')]
        if (cache is None or cache['field_net_index'] != rep_index or len(commands) != 1
                or commands[0]['relative_handle'] != handle or commands[0]['type'] != command_type):
            raise ValueError(f'PlayerState RepIndex, FieldNetIndex or RepLayout changed: {path}')
        command = commands[0]
        player_state_bindings.append({
            'layout': 'PlayerState', 'field': field, 'kind': kind,
            'rep_layout_handle': command['relative_handle'], 'command_index': command['cmd_index'],
            'class_path': parent['path'], 'field_net_index': cache['field_net_index'],
            'checksum': cache['checksum'], 'offset': command['offset'], 'rep_index': rep_index,
        })

    camp_parent_index, _ = player_state_parents['/Script/HTGame.HTPlayerState.CampPlanNames']
    camp_parent_command = next(row for row in player_state_layout['commands']
                               if row.get('parent_index') == camp_parent_index and row.get('scope_cmd_index') == -1
                               and not row.get('return_'))
    nested = [row for row in player_state_layout['commands']
              if row.get('scope_cmd_index') == camp_parent_command['cmd_index'] and not row.get('return_')]
    nested_signature = [(row.get('path', '').rsplit('.', 1)[-1], row['relative_handle'], row['type'], row['offset'])
                        for row in nested]
    if nested_signature != [('RoomId', 1, 7, 0), ('PlanIndex', 2, 5, 8), ('PlanName', 3, 19, 16)]:
        raise ValueError('CampPlanNameData nested RepLayout fields changed')
    game_state_cache = cache_by_owner['/Script/HTGame.HTGameState']
    game_state_layout = layout_by_owner['/Game/Blueprints/GameMode/BP_GameStateBase.BP_GameStateBase_C']
    game_state_parents = {row['path'].rsplit('.', 1)[-1]: (i, row)
                          for i, row in enumerate(game_state_layout['parents'])}
    game_state_fields = []
    for name, (field, expected_index) in UGC_FIELDS.items():
        if name not in game_state_parents:
            raise ValueError(f'Missing UGC game-state RepLayout parent: {name}')
        parent_index, parent = game_state_parents[name]
        cache = cache_rows.get('/Script/HTGame.HTGameState.' + name)
        if cache is None or cache['field_net_index'] != expected_index:
            raise ValueError(f'HTGameState FieldNetIndex differs for {name}')
        cmds = [row for row in game_state_layout['commands'] if row.get('parent_index') == parent_index
                and row.get('scope_cmd_index') == -1 and not row.get('return_')]
        if not cmds:
            raise ValueError(f'Missing top-level RepLayout command for {name}')
        command = cmds[0]
        game_state_fields.append({
            'layout': 'HTGameState', 'field': field, 'kind': None,
            'rep_layout_handle': command['relative_handle'], 'command_index': command['cmd_index'],
            'class_path': parent['path'], 'field_net_index': cache['field_net_index'],
            'checksum': cache['checksum'], 'offset': command['offset'],
        })
    vehicle_cache = cache_by_owner['/Script/HTGame.HTVehicleComponent']
    vehicle_field = next((row for row in vehicle_cache['entries']
                          if row['path'].endswith('.maintainDiscountFromCitySkill')), None)
    if vehicle_field is None or vehicle_field['field_net_index'] != 2:
        raise ValueError('HTVehicleComponent maintainDiscountFromCitySkill cache index is not verified')
    damage_layout = layout_by_owner['/Game/Blueprints/Abilities/Player/Ability_075_Oneiroi/Actor/DamageActor_OneiroiSkill_Traction.DamageActor_OneiroiSkill_Traction_C']
    damage_field_specs = (
        ('DamageTriggerActor', 'SpawnConfigID', 'spawn_config_id', 'PropertyString'),
        ('DamageTriggerActor', 'fTriggerEffectRadius', 'f_trigger_effect_radius', 'PropertyF32'),
        ('DamageTriggerActor', 'RuntimeTriggerDuration', 'runtime_trigger_duration', 'PropertyF32'),
        ('HTAbilitySpawnActor', 'OverrideEffectContainerInfo', 'override_effect_container_info', None),
        ('HTAbilitySpawnActor', 'EventTag', 'event_tag', None),
        ('HTAbilitySpawnActor', 'EventData', 'event_data', None),
        ('HTAbilitySpawnActor', 'TriggerAbilityHandle', 'trigger_ability_handle', None),
    )
    damage_bindings = []
    for cache_name, native_field, field, kind in damage_field_specs:
        cache_owner = '/Script/HTGame.' + cache_name
        cache_field = cache_rows.get(cache_owner + '.' + native_field)
        if cache_field is None:
            raise ValueError(f'Missing damage-spawn cache entry: {cache_owner}.{native_field}')
        parents = [(i, row) for i, row in enumerate(damage_layout['parents'])
                   if row['path'].rsplit('.', 1)[-1] == native_field]
        if len(parents) != 1:
            raise ValueError(f'Missing or ambiguous damage-spawn parent: {native_field}')
        parent_index, parent = parents[0]
        commands = [row for row in damage_layout['commands'] if row.get('parent_index') == parent_index
                    and row.get('scope_cmd_index') == -1 and not row.get('return_')]
        if not commands:
            raise ValueError(f'Missing damage-spawn RepLayout command: {native_field}')
        command = commands[0]
        if kind == 'PropertyString' and command['type'] != 19 or kind == 'PropertyF32' and command['type'] != 4:
            raise ValueError(f'Damage-spawn primitive layout kind changed: {native_field}')
        damage_bindings.append({
            'layout': 'DamageActor_OneiroiSkill_Traction_C', 'field': field, 'kind': kind,
            'rep_layout_handle': command['relative_handle'], 'command_index': command['cmd_index'],
            'class_path': parent['path'], 'field_net_index': cache_field['field_net_index'],
            'checksum': cache_field['checksum'], 'offset': command['offset'],
        })
    sdk_metadata = read(sdk / 'network_metadata.json')
    rpc_rows = {row['path']: row for row in sdk_metadata['rpcs']}
    rpcs = []
    for path, (name, layout, index, reliable) in EXTRA_RPCS.items():
        row = rpc_rows.get(path)
        cache = cache_rows.get(path)
        if row is None or cache is None or row['field_net_index'] != index or cache['field_net_index'] != index:
            raise ValueError(f'RPC FieldNetIndex is not cache cross-checked: {path}')
        if row['direction'] != 'multicast' or row['reliable'] is not reliable:
            raise ValueError(f'RPC direction/reliability changed: {path}')
        rpcs.append({'path': path, 'name': name, 'layout': layout, 'field_net_index': index,
                     'reliable': reliable, 'flags': row['flags'], 'checksum': cache['checksum']})
    metadata_sha256 = profile.sha256(sdk / 'network_metadata.json')
    derived_layouts, derived_component_bindings, derived_field_net_indices = derive_component_layouts(
        cache_rows, layouts, sdk_metadata, metadata_sha256)
    layouts.extend(derived_layouts)
    attr_layout = layout_by_owner['/Script/HTGame.GameplayAttributeSet']
    global CACHE_ROWS
    CACHE_ROWS = cache_rows
    attributes = attr_bindings(attr_layout)
    legacy_attribute_sources = []
    legacy_attribute_sets = []
    for variant in ('one', 'two'):
        legacy_path = ROOT / 'client' / variant / 'rep_layouts.json'
        legacy_manifest_path = ROOT / 'client' / variant / 'manifest.json'
        legacy_data = read(legacy_path)
        legacy_layouts = legacy_data.get('layouts', legacy_data) if isinstance(legacy_data, dict) else legacy_data
        if isinstance(legacy_layouts, list):
            candidates = [row for row in legacy_layouts if row.get('class') == 'UGameplayAttributeSet']
        else:
            candidate = legacy_layouts.get('UGameplayAttributeSet')
            candidates = [candidate] if candidate else []
        if len(candidates) != 1:
            raise ValueError(f'Legacy client/{variant} has no unique UGameplayAttributeSet layout')
        names = {row['name'] for row in candidates[0]['entries']}
        legacy_attribute_sets.append(names)
        legacy_attribute_sources.append({
            'path': legacy_path.relative_to(ROOT).as_posix(),
            'sha256': profile.sha256(legacy_path),
            'client_module_sha256': read(legacy_manifest_path)['sha256'],
            'attribute_count': len(names),
        })
    if (legacy_attribute_sets[0] != legacy_attribute_sets[1]
            or len(legacy_attribute_sets[0]) != 103):
        raise ValueError('Legacy 1.6.5 comparison baseline must contain the same 103 attributes in both snapshots')
    current_attribute_names = {row['class_path'].rsplit('.', 1)[-1] for row in attributes}
    current_attribute_names.discard(None)
    new_attribute_names = sorted(current_attribute_names - legacy_attribute_sets[0])
    if len(current_attribute_names) != 198 or len(new_attribute_names) != 95:
        raise ValueError(f'Attribute delta changed: {len(legacy_attribute_sets[0])} legacy, '
                         f'{len(current_attribute_names)} current, {len(new_attribute_names)} new')
    sources['sdk_manifest.json'] = profile.sha256(sdk / 'sdk_manifest.json')
    sources['Network.hpp'] = profile.sha256(sdk / 'Network.hpp')
    sources['network_metadata.json'] = metadata_sha256
    sources['primary_types.jsonl'] = profile.sha256(primary / 'types.jsonl')
    sources['primary_network_version.json'] = profile.sha256(primary / 'network_version.json')
    network_version = read(primary / 'network_version.json')
    if network_version.get('build_sha256') != BUILD or network_version.get('value') != base_evidence['network_version']:
        raise ValueError('Latest dump NetworkVersion disagrees with the pinned 1.6.5 profile')
    return {
        'format': 'mintserver-1.6.5-replication-layout-evidence-v1',
        'release': '1.6.5', 'module_sha256': BUILD, 'network_version': network_version['value'],
        'capture': primary_name, 'supplement_captures': [path.name for path in captures[1:]],
        'packet_verified': False, 'source_sha256': dict(sorted(sources.items())),
        'class_net_caches': caches, 'rep_layouts': layouts,
        'legacy_attribute_sources': legacy_attribute_sources,
        'legacy_attribute_count': len(legacy_attribute_sets[0]),
        'attribute_count': len(current_attribute_names), 'new_attribute_count': len(new_attribute_names),
        'new_attribute_names': new_attribute_names,
        'unresolved_layout_claims': [
            {'class': '/Script/HTGame.HTVehicleComponent', 'expected_parents': 3, 'expected_commands': 4,
             'reason': 'The 20:02 supplemental runtime_mapping.json is no longer present; latest validated capture has no RepLayout record.'},
            {'class': '/Script/HTGame.HTAchievementComponent', 'expected_parents': 2, 'expected_commands': 3,
             'reason': 'The 20:02 supplemental runtime_mapping.json is no longer present; latest validated capture has no RepLayout record.'},
        ],
        'attribute_fields': attributes,
        'field_bindings': player_state_bindings + game_state_fields + damage_bindings + derived_component_bindings,
        'derived_field_net_indices': derived_field_net_indices,
        'rpcs': rpcs,
    }


def refresh_derived_evidence(data, metadata_path):
    """Rebuild projections from pinned runtime records and the same-build SDK metadata hash."""
    metadata_path = metadata_path.resolve(strict=True)
    metadata_sha256 = profile.sha256(metadata_path)
    if data.get('source_sha256', {}).get('network_metadata.json') != metadata_sha256:
        raise ValueError('SDK network_metadata.json hash differs from the pinned replication evidence')
    metadata = read(metadata_path)
    caches = {row['class']: row for row in data['class_net_caches']}
    cache_rows = {item['path']: item for cache in data['class_net_caches'] for item in cache['entries']}
    layouts = [row for row in data['rep_layouts'] if row.get('evidence_kind') != 'derived']
    layout_by_owner = {row['class']: row for row in layouts}
    attr_layout = layout_by_owner['/Script/HTGame.GameplayAttributeSet']
    global CACHE_ROWS
    CACHE_ROWS = cache_rows
    data['attribute_fields'] = attr_bindings(attr_layout)
    derived_layouts, derived_bindings, derived_field_net_indices = derive_component_layouts(
        cache_rows, layouts, metadata, metadata_sha256)
    data['rep_layouts'] = layouts + derived_layouts
    data['field_bindings'] = [row for row in data['field_bindings']
                              if row.get('layout') not in ('HTVehicleComponent', 'HTAchievementComponent')]
    data['field_bindings'].extend(derived_bindings)
    data['derived_field_net_indices'] = derived_field_net_indices
    data['unresolved_layout_claims'] = [
        {'class': '/Script/HTGame.HTVehicleComponent', 'expected_parents': 3, 'expected_commands': 4,
         'reason': 'Raw RepLayout command bytes are absent; the Profile handles are derived from the validated FieldNetIndex and observed ActorComponent layout pattern.'},
        {'class': '/Script/HTGame.HTAchievementComponent', 'expected_parents': 2, 'expected_commands': 3,
         'reason': 'No own cache or raw RepLayout command bytes are present; only the inherited ActorComponent handles are derived and registered.'},
    ]
    return data


def project(data, base_evidence):
    if (data.get('format') != 'mintserver-1.6.5-replication-layout-evidence-v1'
            or data.get('release') != '1.6.5' or data.get('module_sha256') != BUILD
            or data.get('network_version') != base_evidence.get('network_version')
            or data.get('packet_verified') is not False):
        raise ValueError('Unexpected or packet-unverified 1.6.5 replication evidence')
    caches = {row['class']: row for row in data['class_net_caches']}
    layouts = {row['class']: row for row in data['rep_layouts']}
    expected_layouts = set(LAYOUT_COUNTS) | set(DERIVED_LAYOUT_COUNTS)
    if caches.keys() != CACHE_COUNTS.keys() or layouts.keys() != expected_layouts:
        raise ValueError('The reviewed 1.6.5 cache/layout owner set changed')
    cache_rows = {}
    for owner, counts in CACHE_COUNTS.items():
        row = caches[owner]
        if (row['fields_base'], row['own_field_count'], row['exclusive_end']) != (
                counts[0], counts[1], counts[0] + counts[1]):
            raise ValueError(f'ClassNetCache counts changed for {owner}')
        indices = [item['field_net_index'] for item in row['entries']]
        if indices != list(range(counts[0], counts[0] + counts[1])):
            raise ValueError(f'ClassNetCache indices changed for {owner}')
        for item in row['entries']:
            raw = bytes.fromhex(item['record_bytes'])
            if len(raw) != 24 or int.from_bytes(raw[8:12], 'little') != item['field_net_index'] \
                    or int.from_bytes(raw[12:16], 'little') != item['checksum']:
                raise ValueError(f'ClassNetCache record bytes changed: {item["path"]}')
            cache_rows[item['path']] = item
    for owner, counts in LAYOUT_COUNTS.items():
        row = layouts[owner]
        if (len(row['parents']), len(row['commands'])) != counts:
            raise ValueError(f'RepLayout counts changed for {owner}')
        if any(len(bytes.fromhex(item['record_bytes'])) != 32 for item in row['commands']):
            raise ValueError(f'RepLayout command bytes changed for {owner}')
        if row.get('evidence_kind') == 'derived':
            raise ValueError(f'Observed RepLayout was downgraded to a derived claim: {owner}')
    derived_parent_paths = {
        '/Script/HTGame.HTVehicleComponent': [
            f'{ACTOR_COMPONENT}.bReplicates', f'{ACTOR_COMPONENT}.bIsActive',
            '/Script/HTGame.HTVehicleComponent.maintainDiscountFromCitySkill',
        ],
        '/Script/HTGame.HTAchievementComponent': [
            f'{ACTOR_COMPONENT}.bReplicates', f'{ACTOR_COMPONENT}.bIsActive',
        ],
    }
    for owner, counts in DERIVED_LAYOUT_COUNTS.items():
        row = layouts[owner]
        if (len(row['parents']), len(row['commands'])) != counts \
                or row.get('evidence_kind') not in ('derived_from_field_net_index',
                                                     'derived_from_inherited_actor_component') \
                or row.get('packet_verified') is not False \
                or [item.get('path') for item in row['parents']] != derived_parent_paths[owner] \
                or any('record_bytes' in item for item in row['parents'] + row['commands']):
            raise ValueError(f'Derived RepLayout claim changed or contains invented command bytes: {owner}')
        commands = [item for item in row['commands'] if not item.get('return_')]
        if [(item.get('cmd_index'), item.get('relative_handle'), item.get('parent_index'))
                for item in commands] != [(i, i + 1, i) for i in range(len(row['parents']))]:
            raise ValueError(f'Derived RepLayout handle rule changed: {owner}')
        returns = [item for item in row['commands'] if item.get('return_')]
        if len(returns) != 1 or returns[0].get('cmd_index') != len(row['parents']):
            raise ValueError(f'Derived RepLayout command count sentinel changed: {owner}')
    player_state_bindings = {row['field']: row for row in data['field_bindings'] if row['layout'] == 'PlayerState'}
    if set(player_state_bindings) != {row[0] for row in PLAYER_STATE_FIELDS.values()}:
        raise ValueError('The four requested PlayerState replication fields changed')
    state_layout = layouts[PLAYER_STATE_LAYOUT]
    state_parents = {row['path']: (index, row) for index, row in enumerate(state_layout['parents'])}
    for path, (field, kind, rep_index, handle, command_type) in PLAYER_STATE_FIELDS.items():
        binding = player_state_bindings[field]
        cache = cache_rows.get(path)
        if (binding['kind'] != kind or binding['field_net_index'] != rep_index
                or cache is None or cache['field_net_index'] != rep_index):
            raise ValueError(f'PlayerState replication binding differs from captured cache: {path}')
        parent_index, _ = state_parents[path]
        command, = [row for row in state_layout['commands'] if row.get('parent_index') == parent_index
                    and row.get('scope_cmd_index') == -1 and not row.get('return_')]
        if command['relative_handle'] != handle or command['type'] != command_type:
            raise ValueError(f'PlayerState replication handle/type changed: {path}')
        if (binding['rep_layout_handle'], binding['command_index'], binding['offset']) != (
                handle, command['cmd_index'], command['offset']):
            raise ValueError(f'PlayerState profile field projection differs from RepLayout: {path}')
    camp_parent = state_parents['/Script/HTGame.HTPlayerState.CampPlanNames'][0]
    camp_cmd, = [row for row in state_layout['commands'] if row.get('parent_index') == camp_parent
                 and row.get('scope_cmd_index') == -1 and not row.get('return_')]
    nested = [row for row in state_layout['commands']
              if row.get('scope_cmd_index') == camp_cmd['cmd_index'] and not row.get('return_')]
    nested_signature = [(row.get('path', '').rsplit('.', 1)[-1], row['relative_handle'], row['type'], row['offset'])
                        for row in nested]
    if nested_signature != [('RoomId', 1, 7, 0), ('PlanIndex', 2, 5, 8), ('PlanName', 3, 19, 16)]:
        raise ValueError('CampPlanNameData nested replication shape changed')
    attributes = data['attribute_fields']
    if (data.get('legacy_attribute_count') != 103 or data.get('attribute_count') != 198
            or data.get('new_attribute_count') != 95 or len(data.get('new_attribute_names', [])) != 95
            or len(attributes) != 396 or len({row['field'] for row in attributes}) != 396
            or sorted(row['rep_layout_handle'] for row in attributes) != list(range(1, 397))):
        raise ValueError('GameplayAttributeSet must bind the 95 additions and all 396 float leaves in handle order')
    attr_cache = caches['/Script/HTGame.GameplayAttributeSet']
    attr_indices = {row['path']: row['field_net_index'] for row in attr_cache['entries']}
    for field in attributes:
        native_name = field['class_path'].rsplit('.', 1)[-1]
        if field['field_net_index'] != attr_indices.get(field['class_path']) \
                or field['kind'] != 'PropertyF32':
            raise ValueError(f'GameplayAttributeSet field mapping changed: {native_name}')
        suffix = 'BaseValue' if field['command_index'] % 2 == 0 else 'CurrentValue'
        if field['field'] != f'{native_name}.{suffix}':
            raise ValueError(f'GameplayAttributeSet leaf name changed: {native_name}.{suffix}')
    derived_indices = data.get('derived_field_net_indices', [])
    expected_derived_indices = {
        (ACTOR_COMPONENT, 'bReplicates', 0),
        (ACTOR_COMPONENT, 'bIsActive', 1),
    }
    actual_derived_indices = {(row.get('class'), row.get('field'), row.get('field_net_index'))
                              for row in derived_indices}
    if (actual_derived_indices != expected_derived_indices
            or any(row.get('derived') is not True or row.get('packet_verified') is not False
                   or row.get('checksum') is not None for row in derived_indices)):
        raise ValueError('Inherited ActorComponent FieldNetIndex derivations changed')
    derived_bindings = [row for row in data['field_bindings'] if row.get('derived') is True]
    expected_derived_bindings = {
        ('HTVehicleComponent', 'bReplicates', 1),
        ('HTVehicleComponent', 'bIsActive', 2),
        ('HTVehicleComponent', 'maintainDiscountFromCitySkill', 3),
        ('HTAchievementComponent', 'bReplicates', 1),
        ('HTAchievementComponent', 'bIsActive', 2),
    }
    if ({(row.get('layout'), row.get('field'), row.get('rep_layout_handle')) for row in derived_bindings}
            != expected_derived_bindings
            or any(row.get('packet_verified') is not False for row in derived_bindings)):
        raise ValueError('Vehicle/Achievement derived profile handles changed')
    for rpc in data['rpcs']:
        expected = EXTRA_RPCS.get(rpc['path'])
        cached = cache_rows.get(rpc['path'])
        if expected is None or cached is None or rpc['field_net_index'] != expected[2] \
                or rpc['field_net_index'] != cached['field_net_index']:
            raise ValueError(f'Unverified current-client RPC: {rpc["path"]}')
    project_player_state_extras(data)
    return data


def project_player_state_extras(data):
    cache_rows = {item['path']: item for cache in data['class_net_caches'] for item in cache['entries']}
    state_layout = next(row for row in data['rep_layouts'] if row['class'] == PLAYER_STATE_LAYOUT)
    state_parents = {row['path']: index for index, row in enumerate(state_layout['parents'])}
    fields = []
    for parent_path, cmd_path, field, kind, rep_index, handle, command_type in PLAYER_STATE_ACTION_FIELDS:
        cache = cache_rows.get(parent_path)
        parent_index = state_parents.get(parent_path)
        if cache is None or cache['field_net_index'] != rep_index or parent_index is None:
            raise ValueError(f'PlayerState action cache/parent mismatch: {parent_path}')
        matches = [row for row in state_layout['commands']
                   if row.get('parent_index') == parent_index and row.get('scope_cmd_index') == -1
                   and not row.get('return_') and row.get('path') == cmd_path]
        if len(matches) != 1 or matches[0]['relative_handle'] != handle or matches[0]['type'] != command_type:
            raise ValueError(f'PlayerState action RepLayout mismatch: {cmd_path}')
        fields.append(['PlayerState', field, handle, kind, 0])
    rpcs = []
    for path, (name, layout, index, server) in PLAYER_STATE_GAIT_RPCS.items():
        cache = cache_rows.get(path)
        if cache is None or cache['field_net_index'] != index:
            raise ValueError(f'PlayerState gait RPC cache mismatch: {path}')
        rpcs.append((name, layout, index, server))
    return fields, rpcs

def generate_cs(data):
    fields = data['attribute_fields']
    lines = [
        '// Generated by tools/generate_nte_165_replication.py; do not edit.',
        '// Build: ' + BUILD,
        'using MintServer.NteProtocol;', '',
        'namespace MintServer.GameServer.Game.MintServer.State;', '',
        'public static partial class MintServerLayouts', '{',
        '    private static ReplicatedLayout Create165AttributeSetReference() => new("HTAttributeSet", 198,',
        '    [',
    ]
    lines.extend(f'        new("{row["field"]}", "{row["kind"]}", 0, 0),' for row in fields)
    lines.extend(['    ]);', '}', ''])
    return '\n'.join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dumper-out', type=Path, help='Dumper output containing the validated same-build SDK')
    parser.add_argument('--refresh-derived', type=Path,
                        help='rebuild reviewed attribute/component projections from pinned records and this SDK network_metadata.json')
    parser.add_argument('--check', action='store_true', help='check committed evidence and generated C# without writing')
    args = parser.parse_args()
    if args.refresh_derived and (args.dumper_out or args.check):
        parser.error('--refresh-derived cannot be combined with --dumper-out or --check')
    if args.dumper_out:
        data = collect(args.dumper_out)
        raw = (json.dumps(data, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
        if args.check:
            if not EVIDENCE.is_file() or EVIDENCE.read_bytes() != raw:
                parser.error(f'Latest dump differs from {EVIDENCE}')
        else:
            EVIDENCE.write_bytes(raw)
    else:
        if not EVIDENCE.is_file():
            parser.error('No pinned evidence; supply --dumper-out')
        data = json.loads(EVIDENCE.read_bytes())
        if args.refresh_derived:
            try:
                refresh_derived_evidence(data, args.refresh_derived)
                base = read(profile.EVIDENCE)
                project(data, {'network_version': base['network_version']})
            except (OSError, ValueError, KeyError) as error:
                parser.error(str(error))
            raw = (json.dumps(data, ensure_ascii=False, indent=2) + '\n').encode('utf-8')
            EVIDENCE.write_bytes(raw)
        else:
            raw = EVIDENCE.read_bytes()
    if data.get('format') != 'mintserver-1.6.5-replication-layout-evidence-v1' or data.get('module_sha256') != BUILD:
        parser.error('Unexpected 1.6.5 replication evidence identity')
    if data.get('packet_verified') is not False:
        parser.error('Runtime layout evidence is not packet verification')
    for cache in data['class_net_caches']:
        if (cache['fields_base'], cache['own_field_count'], cache['exclusive_end']) != (
                CACHE_COUNTS[cache['class']][0], CACHE_COUNTS[cache['class']][1],
                sum(CACHE_COUNTS[cache['class']])):
            parser.error(f'Invalid checked ClassNetCache counts: {cache["class"]}')
        indices = [row['field_net_index'] for row in cache['entries']]
        if indices != list(range(cache['fields_base'], cache['exclusive_end'])):
            parser.error(f'Invalid checked FieldNetIndex order: {cache["class"]}')
    for layout in data['rep_layouts']:
        expected = LAYOUT_COUNTS.get(layout['class'], DERIVED_LAYOUT_COUNTS.get(layout['class']))
        if expected is None or (len(layout['parents']), len(layout['commands'])) != expected:
            parser.error(f'Invalid checked RepLayout counts: {layout["class"]}')
    try:
        base = read(profile.EVIDENCE)
        project(data, {'network_version': base['network_version']})
    except (OSError, ValueError, KeyError) as error:
        parser.error(str(error))
    content = generate_cs(data)
    if args.check:
        if not CS_OUTPUT.is_file() or CS_OUTPUT.read_text(encoding='utf-8') != content:
            parser.error(f'Generated current-client layouts are stale: {CS_OUTPUT}')
    else:
        CS_OUTPUT.write_text(content, encoding='utf-8', newline='\n')
    print(f'[PASS] {len(data["class_net_caches"])} class caches, {len(data["rep_layouts"])} RepLayouts, '
          f'{len(data["attribute_fields"])} GameplayAttributeSet leaf handles, capture={data["capture"]}; '
          f'{len(DERIVED_LAYOUT_COUNTS)} derived component layouts, '
          f'packet_verified={str(data["packet_verified"]).lower()}')


CACHE_ROWS = {}
if __name__ == '__main__':
    main()
