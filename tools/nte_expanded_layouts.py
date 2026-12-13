"""Bind current NTE layouts to exact saved runtime records, without client access.

The newer capture supplies complete replication commands; the older, same-build
capture supplies the missing class caches. This tool validates both against their
own memory files before combining semantic evidence. Handles, field indices and
reflection offsets stay separate.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import sys

from nte_profile_migration import ATTRIBUTE_PARENTS, CONTROLLER, ATTRIBUTE_SET, EXPERIENCE

ROOT = Path(__file__).resolve().parents[1]
MODULE_SHA256 = '64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec'
DEFAULT_DUMPER = Path(os.environ.get('EBONCORE_DUMPER_DIR', str(ROOT.parent / 'EbonCore-Dumper')))
DEFAULT_CAPTURE = DEFAULT_DUMPER / 'out/reflection/network_layouts_20261115_004927/network_snapshot_1'
DEFAULT_CACHE_CAPTURE = DEFAULT_DUMPER / 'out/reflection/focused_live_f10_32768_20261114_231312/network_snapshot_1'
DEFAULT_CACHE_MAPPING = ROOT / '.local/current-client-adaptation/replication/latest_runtime_mapping.json'
DEFAULT_EMPTY_CACHES = ROOT / '.local/current-client-adaptation/replication/empty_cache_bounds.json'
DEFAULT_OUTPUT = ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json'

CHARACTERS = (
    'player_046_male', 'player_033_adler', 'Player_019_Mint', 'Player_020_Haniel')
WEAPONS = {
    'player_046_male': '/Game/Blueprints/Weapon/Player/Weapon_Female051_Player.Weapon_Female051_Player_C',
    'player_033_adler': '/Game/Blueprints/Weapon/Player/Weapon_Player_Adler.Weapon_Player_Adler_C',
    'Player_019_Mint': '/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C',
    'Player_020_Haniel': '/Game/sequence_pack/SkillsAnimation_Live/haniel/Weapon_Player_Haniel_2.Weapon_Player_Haniel_2_C',
}
CLASS_BINDINGS = {
    'InventoryComponent': '/Script/HTGame.HTInventoryComponent',
    'HTAttributeSet': ATTRIBUTE_SET,
    'PlayerControllerBase': CONTROLLER,
    'PlayerState': '/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase.BP_PlayerStateBase_C',
    'GameExperienceComponent': EXPERIENCE,
    'AbilitySystemComponent': '/Script/HTGame.HTAbilitySystemComponent',
    'StateManagerComponent': '/Script/HTGame.HTCharacterStateManagerComponent',
    'HTGameState': '/Game/Blueprints/GameMode/BP_GameStateBase.BP_GameStateBase_C',
    'WorldDataLayers': '/Script/Engine.WorldDataLayers',
}
ACTOR = '/Script/Engine.Actor.'
ABILITY = '/Script/GameplayAbilities.AbilitySystemComponent.'
ATTRIBUTES = '/Script/HTGame.HTAttributeComponent.'
PLAYER = '/Script/HTGame.HTPlayerState.'
CHARACTER = '/Script/HTGame.HTPlayerCharacter.'
SPEC = '/Script/GameplayAbilities.GameplayAbilitySpec.'


def direct(path):
    return path, path


COMMON = {name: direct(ACTOR + member) for name, member in {
    'remote_role': 'RemoteRole', 'role': 'Role', 'owner': 'Owner',
    'instigator': 'Instigator', 'group_id': 'GroupId'}.items()}
FIELDS = {
    'PlayerControllerBase': dict(COMMON, **{name: direct(path) for name, path in {
        'player_state': '/Script/Engine.Controller.PlayerState',
        'pawn': '/Script/Engine.Controller.Pawn',
        'spawn_location': '/Script/Engine.PlayerController.SpawnLocation'}.items()}),
    'GameExperienceComponent': {'current_game_experience': direct(EXPERIENCE + '.CurrentGameExperience')},
    'HTPlayerCharacter': dict(COMMON, **{
        'player_state': direct('/Script/Engine.Pawn.PlayerState'),
        'controller': direct('/Script/Engine.Pawn.Controller'),
        'self_ht_player_controller': direct('/Script/HTGame.HTCharacter.SelfHTPlayerController'),
        'current_weapon': direct('/Script/HTGame.HTAbilityCharacter.CurrentWeapon'),
        'server_ready_flag': direct(CHARACTER + 'ServerReadyFlag'),
        'fashion_id': ('/Script/HTGame.PlayerFashionDyeData.FashionID', CHARACTER + 'FashionDyeData'),
        'dye_id': ('/Script/HTGame.PlayerFashionDyeData.DyeID', CHARACTER + 'FashionDyeData'),
        'appearance_option_mask': ('/Script/HTGame.PlayerFashionDyeData.AppearanceOptionMask', CHARACTER + 'FashionDyeData'),
        'saved_player_state': direct(CHARACTER + 'SavedPlayerState'),
        'item_net_id_solt': ('/Script/HTGame.HTItemNetID.solt', CHARACTER + 'UniqueID'),
        'item_net_id_serial': ('/Script/HTGame.HTItemNetID.serial', CHARACTER + 'UniqueID'),
    }),
    'PlayerState': dict(COMMON, **{
        'player_id': direct('/Script/Engine.PlayerState.PlayerId'),
        'start_time': direct('/Script/Engine.PlayerState.StartTime'),
        'unique_id': direct('/Script/Engine.PlayerState.UniqueID'),
        'player_name_private': direct('/Script/Engine.PlayerState.PlayerNamePrivate'),
        'str_role_name': direct('/Script/HottaFramework.HottaPlayerState.m_strRoleName'),
        'role_id': direct('/Script/HottaFramework.HottaPlayerState.m_nRoleId'),
        'server_ready_flag': direct(PLAYER + 'ServerReadyFlag'),
        'sign_content': direct(PLAYER + 'SignContent'),
        'birthday_month': ('/Script/HTGame.Birthday.Month', PLAYER + 'Birthday'),
        'birthday_day': ('/Script/HTGame.Birthday.Day', PLAYER + 'Birthday'),
        'play_time_seconds': direct(PLAYER + 'PlayTimeSeconds'),
        'player_world_time_seconds_delta': direct(PLAYER + 'PlayerWorldTimeSecondsDelta'),
        'rand_bean': ('/Script/HTGame.EvadeBeanParam.RandBean', PLAYER + 'CurSkillEvadeBeanInfo'),
        'cur_bean_count': ('/Script/HTGame.EvadeBeanParam.CurBeanCount', PLAYER + 'CurSkillEvadeBeanInfo'),
        'strength_current': direct(PLAYER + 'StrengthCurrent'),
        'role_level': direct(PLAYER + 'RoleLevel'), 'role_exp': direct(PLAYER + 'RoleExp'),
        'equipped_players': direct(PLAYER + 'EquippedPlayers'),
        'curr_character_net_id_solt': ('/Script/HTGame.HTItemNetID.solt', PLAYER + 'CurrCharacterNetID'),
        'curr_character_net_id_serial': ('/Script/HTGame.HTItemNetID.serial', PLAYER + 'CurrCharacterNetID'),
        'avatar_id': ('/Script/HTGame.Avatar.ID', PLAYER + 'CurAvatar'),
    }),
    'AbilitySystemComponent': {
        'owner_actor': direct(ABILITY + 'OwnerActor'), 'avatar_actor': direct(ABILITY + 'AvatarActor'),
        **{name: direct(ATTRIBUTES + actual) for name, actual in {
            'hp_current': 'HPCurrent', 'max_hp': 'MaxHP', 'max_hp_temp': 'MaxHPTemp',
            'satiety_change_time': 'SatietyChangeTime', 'atk': 'Atk', 'charge_current': 'ChargeCurrent',
            'unbal_speed': 'UnbalSpeed'}.items()},
        'activatable_abilities': ('/Script/GameplayAbilities.GameplayAbilitySpecContainer.Items', ABILITY + 'ActivatableAbilities'),
    },
    'GameplayAbilitySpec': {
        'handle': ('/Script/GameplayAbilities.GameplayAbilitySpecHandle.Handle', ABILITY + 'ActivatableAbilities'),
        'ability': (SPEC + 'Ability', ABILITY + 'ActivatableAbilities'),
        'level': (SPEC + 'Level', ABILITY + 'ActivatableAbilities'),
        'input_id': (SPEC + 'InputID', ABILITY + 'ActivatableAbilities'),
        'source_object': (SPEC + 'SourceObject', ABILITY + 'ActivatableAbilities'),
        'gameplay_tags': (SPEC + 'DynamicAbilityTags', ABILITY + 'ActivatableAbilities'),
        'replicated_instances': (SPEC + 'ReplicatedInstances', ABILITY + 'ActivatableAbilities'),
    },
    'WeaponBase': dict(COMMON, **{
        'attach_parent': ('/Script/Engine.RepAttachment.AttachParent', ACTOR + 'AttachmentReplication'),
        'relative_scale_3d': ('/Script/Engine.RepAttachment.RelativeScale3D', ACTOR + 'AttachmentReplication'),
        'attach_component': ('/Script/Engine.RepAttachment.AttachComponent', ACTOR + 'AttachmentReplication'),
        'owner_character': direct('/Script/HTGame.WeaponBase.OwnerCharacter'),
    }),
    'WorldDataLayers': dict(COMMON, **{name: direct('/Script/Engine.WorldDataLayers.' + member) for name, member in {
        'rep_active_data_layer_names': 'RepActiveDataLayerNames', 'rep_loaded_data_layer_names': 'RepLoadedDataLayerNames',
        'rep_effective_active_data_layer_names': 'RepEffectiveActiveDataLayerNames',
        'rep_effective_loaded_data_layer_names': 'RepEffectiveLoadedDataLayerNames'}.items()}),
    'HTGameState': dict(COMMON, **{
        'game_mode_class': direct('/Script/Engine.GameStateBase.GameModeClass'),
        'spectator_class': direct('/Script/Engine.GameStateBase.SpectatorClass'),
        'replicated_has_begun_play': direct('/Script/Engine.GameStateBase.bReplicatedHasBegunPlay'),
        'replicated_world_time_seconds_double': direct('/Script/Engine.GameStateBase.ReplicatedWorldTimeSecondsDouble'),
        'match_state': direct('/Script/Engine.GameState.MatchState'),
        'elapsed_time': direct('/Script/Engine.GameState.ElapsedTime'),
        'hotta_server_date_time_now': ('/Script/HTGame.HottaServerDateTime.Now', '/Script/HTGame.HTGameState.ReplicatedServerDateTime'),
        'hotta_server_date_time_utc_now': ('/Script/HTGame.HottaServerDateTime.UtcNow', '/Script/HTGame.HTGameState.ReplicatedServerDateTime'),
    }),
}


def fingerprint(path):
    data = path.read_bytes()
    return {'path': str(path.resolve()), 'size': len(data), 'sha256': hashlib.sha256(data).hexdigest()}


def read_capture(capture, mapping_path, checked_runtime_mapping):
    owners = [json.loads(line) for line in (capture / 'types.jsonl').open(encoding='utf-8')]
    state = json.loads((capture / 'dump_state.json').read_text(encoding='utf-8'))
    if state['build']['sha256'] != MODULE_SHA256:
        raise ValueError('Captured build differs from the reviewed client')
    raw = json.loads(mapping_path.read_text(encoding='utf-8'))
    active = json.loads((capture / 'network_metadata.json').read_text(encoding='utf-8'))['active_network_objects']
    verified = checked_runtime_mapping(capture, owners, MODULE_SHA256, active, raw_mapping=raw)
    return owners, verified


def baseline_layouts(text):
    return {name: {'reference_maximum_index': int(maximum), 'fields': [
        {'field': field, 'reference_kind': kind, 'reference_handle': int(handle), 'reference_custom_index': int(index)}
        for field, kind, handle, index in re.findall(r'new\("([^"]+)", "([^"]+)", (\d+), (\d+)\)', body)]}
        for name, maximum, body in re.findall(r'"(\w+)" => new\(name, (\d+),\s*\[(.*?)\]\)', text, re.S)}


def current_kind(reference_kind, metadata, command_type):
    kind = metadata['type']
    if command_type == 6 and reference_kind == 'PropertyNetRole':
        return reference_kind, 'primitive_layout_confirmed'
    scalar = {'FloatProperty': 'PropertyF32', 'DoubleProperty': 'PropertyF64',
              'IntProperty': 'PropertyI32', 'UInt32Property': 'PropertyU32',
              'Int64Property': 'PropertyI64', 'UInt64Property': 'PropertyU64',
              'StrProperty': 'PropertyString', 'NameProperty': 'PropertyName',
              'ObjectProperty': 'PropertyObject', 'ClassProperty': 'PropertyObject'}
    if kind in scalar:
        return scalar[kind], 'primitive_layout_confirmed'
    if kind == 'BoolProperty':
        return 'PropertyBool', 'native_bool_wire_code_required' if command_type == 21 else 'primitive_layout_confirmed'
    if kind == 'WeakObjectProperty':
        return 'PropertyWeakObject', 'weak_object_wire_code_required'
    if kind == 'ArrayProperty':
        return reference_kind, 'array_layout_confirmed_wire_sequence_required'
    if kind == 'StructProperty' and metadata.get('target') == '/Script/CoreUObject.Vector':
        return 'PropertyVector', 'primitive_layout_confirmed'
    if kind == 'StructProperty' and metadata.get('target') == '/Script/Engine.Vector_NetQuantize100':
        return 'PropertyVectorQuantize100', 'primitive_layout_confirmed'
    return reference_kind, 'custom_serializer_required'


def build_report(dumper, capture, cache_capture, cache_mapping, empty_path):
    sys.path.insert(0, str(dumper.resolve()))
    from tools.ebon.runtime_mapping import checked_runtime_mapping
    from tools.ebon.runtime_network import CapturedMemory
    from tools.ebon.network_fields import network_fields

    baseline_path = ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs'
    baseline = baseline_layouts(baseline_path.read_text(encoding='utf-8'))
    owners, verified = read_capture(capture, capture / 'runtime_mapping.json', checked_runtime_mapping)
    _, metadata = network_fields(owners)
    classes = {row['path']: row for row in owners if row['kind'] == 'class'}
    layout_map = {row['class']: row for row in verified['layouts']}
    # The earlier capture is consulted only for its caches. Revalidate every cache
    # against its own older memory and reflected weak-class identity.
    old_owners = [json.loads(line) for line in (cache_capture / 'types.jsonl').open(encoding='utf-8')]
    old_state = json.loads((cache_capture / 'dump_state.json').read_text(encoding='utf-8'))
    if old_state['build']['sha256'] != MODULE_SHA256:
        raise ValueError('Cache capture belongs to a different module')
    raw = json.loads(cache_mapping.read_text(encoding='utf-8'))
    raw['rep_layouts'] = []
    empty = json.loads(empty_path.read_text(encoding='utf-8'))
    if Path(empty['source']).resolve() != cache_capture.resolve():
        raise ValueError('Empty cache evidence refers to a different capture')
    for row in empty['validated_empty_caches']:
        raw['class_net_caches'].append(dict(
            kind='class_net_cache', **{'class': row['cls']}, address=row['address'],
            header_bytes=row['header_bytes'], fields_base=row['base'],
            weak_class_index=row['weak_index'], weak_class_serial=row['weak_serial'],
            super_address=row['super_address'], entries=[], field_stride=24,
            validation='runtime_cross_checked'))
    active = json.loads((cache_capture / 'network_metadata.json').read_text(encoding='utf-8'))['active_network_objects']
    old = checked_runtime_mapping(cache_capture, old_owners, MODULE_SHA256, active, raw_mapping=raw)
    old_classes = {row['path']: row for row in old_owners if row['kind'] == 'class'}
    old_memory = CapturedMemory(cache_capture)
    new_memory = CapturedMemory(capture)
    caches = {}
    cache_fields = {}
    for source, memory, records in ((cache_capture, old_memory, old['caches']), (capture, new_memory, verified['caches'])):
        with (source / 'objects.jsonl').open(encoding='utf-8') as stream:
            object_indices = {row['index']: row['path'] for row in map(json.loads, stream)}
        for row in records:
            header = bytes.fromhex(row['header_bytes'])
            count = struct.unpack_from('<I', header, 40)[0]
            end = row['fields_base'] + count
            if row['class'] in caches and caches[row['class']]['maximum_index'] != end:
                raise ValueError('Same-build cache boundary differs across captures: ' + row['class'])
            super_address = int(row['super_address'], 0)
            if super_address:
                if memory.u32(super_address) + memory.u32(super_address + 40) != row['fields_base']:
                    raise ValueError('Captured cache superclass boundary disagrees')
                reflected_classes = classes if source == capture else old_classes
                expected_super = reflected_classes.get(row['class'], {}).get('super')
                super_index = memory.i32(super_address + 16)
                if object_indices.get(super_index) != expected_super:
                    raise ValueError('Cache superclass differs from its captured reflected superclass')
            caches[row['class']] = dict(class_path=row['class'], maximum_index=end,
                fields_base=row['fields_base'], field_count=count, source_capture=str(source.resolve()),
                address=row['address'], header_bytes=row['header_bytes'], super_address=row['super_address'])
            for entry in row['entries']:
                path = entry['path']
                if path in cache_fields and cache_fields[path]['field_net_index'] != entry['field_net_index']:
                    raise ValueError('Same-build field index differs across captures: ' + path)
                if path in cache_fields and cache_fields[path]['checksum'] != entry['checksum']:
                    raise ValueError('Same-build field checksum differs across captures: ' + path)
                cache_fields[path] = dict(entry, source_capture=str(source.resolve()))

    def source_metadata(path):
        field = metadata[path]
        return {key: value for key, value in field.items() if key not in ('rpc', 'role')}

    def bind(layout_name, owner, variant=None, nested=False):
        actual = layout_map[owner]
        if actual.get('partial') or actual.get('skipped_cmd_indices'):
            raise ValueError('Cannot bind a partial replication layout')
        if (len(actual['parents']) != actual['declared_parent_count']
                or len(actual['commands']) != actual['declared_command_count']):
            raise ValueError('Captured layout is not complete')
        spec = baseline[layout_name]
        nested_scope = -1
        if nested:
            item_arrays = [command for command in actual['commands'] if not command.get('return_')
                           and command['scope_cmd_index'] == -1 and command['type'] == 0
                           and command['path'] == '/Script/GameplayAbilities.GameplayAbilitySpecContainer.Items'
                           and command['parent_path'] == ABILITY + 'ActivatableAbilities']
            if len(item_arrays) != 1:
                raise ValueError('GameplayAbilitySpec has no unique captured Items scope')
            nested_scope = item_arrays[0]['cmd_index']
        result = dict(layout=layout_name, variant=variant, class_path=owner,
            layout_key=layout_name + '@' + owner if variant else layout_name,
            parents=len(actual['parents']), commands=len(actual['commands']),
            layout_address=actual['address'], array_header_bytes=actual.get('array_header_bytes'),
            parent_stride=actual['parent_stride'], command_stride=actual['command_stride'],
            parent_ranges_offset=actual['parent_ranges_offset'], owner_pointer_address=actual['owner_pointer_address'],
            reference_maximum_index=spec['reference_maximum_index'], fields=[], missing=[],
            class_bound=caches.get(owner))
        result['projection_maximum_index'] = 1 if nested else (result['class_bound']['maximum_index'] if result['class_bound'] else None)
        selected_fields = list(spec['fields'])
        if layout_name == 'HTPlayerCharacter':
            selected_fields.extend(dict(field=name, reference_kind=None, reference_handle=None,
                                        reference_custom_index=0, current_only=True)
                                   for name in ('item_net_id_solt', 'item_net_id_serial'))
        for field in selected_fields:
            name = field['field']
            if layout_name == 'HTAttributeSet':
                stem, suffix = name.rsplit('_', 1)
                parent_path = ATTRIBUTE_SET + '.' + ATTRIBUTE_PARENTS[stem]
                path = '/Script/GameplayAbilities.GameplayAttributeData.' + ('BaseValue' if suffix == 'base' else 'CurrentValue')
            else:
                path, parent_path = FIELDS[layout_name][name]
            candidates = [command for command in actual['commands'] if not command.get('return_')
                          and command['path'] == path and command['parent_path'] == parent_path
                          and command['scope_cmd_index'] == nested_scope]
            if len(candidates) != 1:
                result['missing'].append(dict(field=field, path=path, parent_path=parent_path,
                                              reason='missing_or_ambiguous_exact_scoped_command'))
                continue
            command = candidates[0]
            parent = actual['parents'][command['parent_index']]
            info = source_metadata(path)
            kind, status = current_kind(field['reference_kind'], info, command['type'])
            if field['reference_custom_index']:
                kind = field['reference_kind']
                status = 'custom_delta_payload_serializer_required'
            row = dict(field, **command, current_kind=kind, codec_status=status,
                reflected_property=info, parent_record=parent,
                reference_handle_changed=field['reference_handle'] != command['relative_handle'])
            custom = cache_fields.get(parent_path)
            if field['reference_custom_index']:
                row['custom_field_index'] = custom['field_net_index'] if custom else None
                row['custom_field_evidence'] = custom
                row['relative_handle_is_custom_field_index'] = False
            if command['type'] == 0:
                row['array_children'] = [dict(child, reflected_property=source_metadata(child['path']))
                    for child in actual['commands'] if not child.get('return_') and child.get('scope_cmd_index') == command['cmd_index']]
            result['fields'].append(row)
        return result

    rows = []
    for name, owner in CLASS_BINDINGS.items():
        rows.append(bind(name, owner))
    for character in CHARACTERS:
        owner = '/Game/Blueprints/Character/Player/' + character + '.' + character + '_C'
        rows.append(bind('HTPlayerCharacter', owner, character))
        rows.append(bind('WeaponBase', WEAPONS[character], character))
    rows.append(bind('GameplayAbilitySpec', CLASS_BINDINGS['AbilitySystemComponent'], nested=True))
    custom_candidates = []
    for layout in verified['layouts']:
        for parent in layout['parents']:
            raw_parent = bytes.fromhex(parent['record_bytes'])
            flags = struct.unpack_from('<I', raw_parent, 44)[0]
            if flags & 8:
                custom_candidates.append(dict(class_path=layout['class'], **parent,
                    parent_flags_candidate=flags, parent_flags_offset=44,
                    flag_semantics='IsCustomDelta bit3 from engine reference; native offset proof remains separate',
                    field_cache=cache_fields.get(parent['path'])))
    hashes = {}
    for label, source in (('layout_capture', capture), ('cache_capture', cache_capture)):
        hashes[label] = {name: fingerprint(source / name) for name in (
            'dump_state.json', 'types.jsonl', 'objects.jsonl', 'network_metadata.json',
            'network_memory.json', 'network_memory.bin')}
    return dict(format='nte-expanded-layout-evidence-v1', module_sha256=MODULE_SHA256,
        evidence_type='saved_runtime_memory_revalidated', packet_verified=False,
        source_files=hashes, baseline_source=fingerprint(baseline_path),
        mapping_sources={'new': fingerprint(capture / 'runtime_mapping.json'), 'old': fingerprint(cache_mapping),
                         'empty_caches': fingerprint(empty_path)},
        validated_rep_layouts=len(verified['layouts']), validated_rep_handles=len(verified['handles']),
        layouts=rows, class_bounds=sorted(caches.values(), key=lambda c: c['class_path']),
        custom_delta_candidates=custom_candidates,
        unresolved=[
            'Native NetSerialize/NetDeltaSerialize payloads still require code or packet evidence.',
            'Player_039_Fadia is not one of the four separately validated character owners.',
            'A bound and complete command table do not establish packet compatibility or game entry.',
        ])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dumper', type=Path, default=DEFAULT_DUMPER)
    parser.add_argument('--capture', type=Path, default=DEFAULT_CAPTURE)
    parser.add_argument('--cache-capture', type=Path, default=DEFAULT_CACHE_CAPTURE)
    parser.add_argument('--cache-mapping', type=Path, default=DEFAULT_CACHE_MAPPING)
    parser.add_argument('--empty-caches', type=Path, default=DEFAULT_EMPTY_CACHES)
    parser.add_argument('--out', type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    if (args.out.resolve().is_relative_to(args.dumper.resolve())
            or args.out.resolve().is_relative_to(args.capture.resolve())
            or args.out.resolve().is_relative_to(args.cache_capture.resolve())):
        parser.error('Report must not overwrite or write inside supplied dump inputs')
    report = build_report(args.dumper, args.capture, args.cache_capture, args.cache_mapping, args.empty_caches)
    content = json.dumps(report, ensure_ascii=False, indent=2) + '\n'
    if args.check:
        if args.out.read_text(encoding='utf-8') != content:
            raise SystemExit('Expanded layout evidence is stale')
    else:
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(content, encoding='utf-8', newline='\n')
    fields = sum(len(row['fields']) for row in report['layouts'])
    missing = sum(len(row['missing']) for row in report['layouts'])
    print(f'[PASS] {report["validated_rep_layouts"]} raw-memory layouts; {len(report["layouts"])} exact projections, '
          f'{fields} bound fields, {missing} missing; packet compatibility not verified')


if __name__ == '__main__':
    main()
