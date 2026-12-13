"""Generate current-client RPC and scoped handle bindings from reviewed evidence.

The generated profile contains observed identifiers, not replacement serializers.
Missing startup layouts and handshake/schema evidence prevent runtime activation.
"""
import argparse
import hashlib
import json
import struct
from pathlib import Path

from nte_profile_migration import migration_plan, RPC_BINDINGS
import nte_sdk_update

ROOT = Path(__file__).resolve().parents[1]
REPORT = ROOT / 'docs/protocol-update/2026-11-14/out/cpp-sdk-evidence.json'
OUTPUT = ROOT / 'tests/MintServer.Tests/HistoricalClients.Generated.cs'
NATIVE = REPORT.with_name('current-native-evidence.json')
LAYOUTS = REPORT.with_name('current-layout-evidence.json')
EXPANDED = ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json'
CODECS = EXPANDED.with_name('custom-wire-evidence.json')
LOCAL_VERSION = EXPANDED.with_name('local-network-version-evidence.json')
INVENTORY = EXPANDED.with_name('inventory-notify-evidence.json')
ACTIONS = ROOT / 'docs/protocol-update/2026-11-21/character-actions/protocol.spec.json'
COMBAT = ROOT / 'docs/protocol-update/2026-11-21/combat/protocol.spec.json'
MAP_UNLOCK = ROOT / 'docs/protocol-update/2026-11-21/map-unlock/protocol.spec.json'
UI_SWITCHES = ROOT / 'docs/protocol-update/2026-11-21/ui-unlock/switch-sync.spec.json'
FORMATIONS = ROOT / 'docs/protocol-update/2026-11-21/formation/protocol.spec.json'
FORMATION_DISPLAY = ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json'
MAP_INTERACTION = ROOT / 'docs/protocol-update/2026-11-22/map-interaction/protocol.spec.json'
MAIL = ROOT / 'docs/protocol-update/2026-11-22/mail/protocol.spec.json'
CULTIVATION = ROOT / 'docs/protocol-update/2026-11-22/character-cultivation/protocol.spec.json'
UPDATED = ROOT / 'docs/protocol-update/2026-11-29/sdk-network-evidence.json'
SHA256 = '64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec'
RPC_NAMES = dict(zip(RPC_BINDINGS, (
    'ServerMovePacked', 'ClientRestart', 'ClientRetryClientRestart', 'ClientSetHUD',
    'ServerAcknowledgePossession', 'ServerRequestActorItems', 'ServerSetLockDirectionType',
    'ClientSetCharacterItems', 'ClientDataLayer', 'ClientQuestInfo', 'ClientSubmittedQuest',
    'ClientHeartbeatResponse', 'ClientInitialRpcsFinished', 'ClientPlayerProperties',
    'ServerHeartbeat', 'ServerPlayerRename'), strict=True))


def generate(evidence_bytes, baseline, native_bytes, layout_bytes):
    evidence = json.loads(evidence_bytes)
    if evidence['source_build']['sha256'].lower() != SHA256:
        raise ValueError('Evidence belongs to a different client build')
    plan = migration_plan(evidence, baseline)
    native, layouts = json.loads(native_bytes), json.loads(layout_bytes)
    if (native.get('format') != 'nte-current-native-evidence-v1'
            or layouts.get('format') != 'nte-current-layout-evidence-v1'
            or native.get('module_sha256') != SHA256 or layouts.get('module_sha256') != SHA256):
        raise ValueError('Native/layout evidence belongs to a different format or build')
    if native['claims']['network_version'] != 0 or native['claims']['rpc_integer_upper_bound'] != 'fields_base + field_count + 1':
        raise ValueError('Review changed native network version or RPC integer encoding')
    bounds = {}
    expected_classes = {row['layout']: row['observed_class'] for row in plan['layout_candidates']}
    for row in layouts['class_bounds']:
        raw = bytes.fromhex(row['header_bytes'])
        if len(raw) != 48 or struct.unpack_from('<I', raw)[0] + struct.unpack_from('<I', raw, 40)[0] != row['maximum_index']:
            raise ValueError('Class bound disagrees with its runtime header')
        if row['layout'] in bounds:
            raise ValueError('Duplicate class bound')
        if row['class'] != expected_classes.get(row['layout']):
            raise ValueError('Class bound belongs to a different reflected class')
        bounds[row['layout']] = row['maximum_index']
    if set(bounds) != {row['layout'] for row in plan['layout_candidates']}:
        raise ValueError('Class bounds must match the reviewed layout bindings')
    commands = {(row['layout'], row['field']): row for row in layouts['field_commands']}
    primitive_types = {'PropertyF32': 4, 'PropertyNetRole': 6, 'PropertyObject': 8, 'PropertyVector': 10}
    for layout in plan['layout_candidates']:
        for field in layout['fields']:
            command = commands.get((layout['layout'], field['field']))
            if (command is None or command['path'] != field['path'] or command['parent_path'] != field['parent_path']
                    or command['type'] != primitive_types.get(field['reference_kind'])
                    or command['relative_handle'] != field['observed_handle'] or command['scope_cmd_index'] != -1):
                raise ValueError('Primitive field type or scoped command differs from its reviewed binding')
            raw = bytes.fromhex(command['record_bytes'])
            if len(raw) != 32 or raw[28] != command['type'] or struct.unpack_from('<H', raw, 20)[0] != command['relative_handle']:
                raise ValueError('Primitive command bytes disagree with its handle or type')
    lines = [
        '// Generated by tools/generate_nte_profile.py; do not edit identifiers manually.',
        '// Evidence SHA-256: ' + hashlib.sha256(evidence_bytes).hexdigest(),
        '// Native evidence SHA-256: ' + hashlib.sha256(native_bytes).hexdigest(),
        '// Layout evidence SHA-256: ' + hashlib.sha256(layout_bytes).hexdigest(),
        'using MintServer.NteProtocol;', '',
        'namespace MintServer.Tests;', '',
        'internal static partial class HistoricalClientProfiles', '{',
        '    public static MintServerProtocolProfile CurrentClient { get; } = new(',
        '        "64ed3cae0b5f", "' + SHA256 + '", 0, false,', '    [']
    for row in plan['reviewed_rpc_bindings']:
        index = row['observed_index']
        if not isinstance(index, int) or isinstance(index, bool) or index < 0:
            raise ValueError('Unconfirmed RPC index: ' + row['path'])
        lines.append(f'        new(MintServerRpc.{RPC_NAMES[row["path"]]}, "{row["layout"]}", '
                     f'{index}, {str(row["direction"] == "server").lower()}),')
    append_map_bindings(lines, evidence_bytes, evidence)
    lines.extend(['    ],', '    ['])
    for layout in plan['layout_candidates']:
        for field in layout['fields']:
            if field['scope_cmd_index'] != -1 or field['observed_handle'] <= 0:
                raise ValueError('Only independently scoped, observed top-level handles can be projected')
            lines.append(f'        new("{layout["layout"]}", "{field["field"]}", {field["observed_handle"]}),')
    lines.extend(['    ],', '    ['])
    for name, maximum in sorted(bounds.items()):
        lines.append(f'        new("{name}", {maximum}),')
    lines.extend(['    ],', '    [',
        '        "PlayerState, player character, ability system, GameState and WorldDataLayers replication layouts",',
        '        "actual configured character blueprint cache and weapon replication layout",',
        '        "GameplayAbilitySpec, custom NetSerialize and quest bFromGM wire encoding"',
        '    ], clientVersion: "1.5.6");', '}', ''])
    return '\n'.join(lines)


def append_map_bindings(lines, evidence_bytes, evidence):
    append_cultivation_bindings(lines, evidence_bytes, evidence)
    append_mail_bindings(lines, evidence_bytes, evidence)
    map_spec = json.loads(MAP_INTERACTION.read_bytes())
    if (map_spec.get('format') != 'mintserver-map-interaction-v1' or map_spec.get('module_sha256') != SHA256
            or map_spec.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or map_spec.get('sdk', {}).get('message_id') != 1649):
        raise ValueError('Map interaction evidence differs from the reviewed current build')
    expected = {
        'ServerMapIconTransfer': ('/Script/HTGame.HTPlayerState.ServerMapIconTransfer', 'PlayerState'),
        'ServerActivateTeleport': ('/Script/HTGame.HTPlayerController.Server_ActivateTeleport', 'PlayerControllerBase'),
    }
    if {binding['name'] for binding in map_spec['rpc_bindings']} != set(expected) or len(map_spec['rpc_bindings']) != 2:
        raise ValueError('Unexpected map interaction RPC set')
    for binding in map_spec['rpc_bindings']:
        if (binding['path'], binding['layout']) != expected[binding['name']]:
            raise ValueError('Map interaction owner projection differs')
        row = next((item for item in evidence['network_metadata']['runtime_field_indices'] if item['path'] == binding['path']), None)
        if (row is None or row['class'] != binding['class'] or row['field_net_index'] != binding['field_net_index']
                or row['checksum'] != binding['checksum'] or not binding['server']):
            raise ValueError('Map interaction RPC differs from saved mapping')
        lines.append(f'        new(MintServerRpc.{binding["name"]}, "{binding["layout"]}", {binding["field_net_index"]}, true),')


def _insert_comment(lines, comment):
    anchor = 'using MintServer.NteProtocol;' if 'using MintServer.NteProtocol;' in lines else 'namespace MintServer.NteProtocol;'
    lines.insert(lines.index(anchor), comment)


def append_cultivation_bindings(lines, evidence_bytes, evidence):
    raw = CULTIVATION.read_bytes()
    spec = json.loads(raw)
    expected = {'ServerCharacterUpgrade','ServerCharacterUpgradeWithFullExps','ServerCharacterBreakthrough',
                'ServerCharacterBreakthroughRewardGet','ServerCharacterAwaken','ServerUpgradeCharacterAbility',
                'ServerUpgradeCharacterAbilityToLevel','ClientCharacterUpgrade','ClientCharacterBreakthrough','ClientCharacterAwaken'}
    if (spec.get('format') != 'mintserver-character-cultivation-v1' or spec.get('module_sha256') != SHA256
            or spec.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or {row['name'] for row in spec['rpc_bindings']} != expected or len(spec['rpc_bindings']) != len(expected)):
        raise ValueError('Cultivation RPC evidence differs from reviewed build')
    _insert_comment(lines, '// Cultivation evidence SHA-256: ' + hashlib.sha256(raw).hexdigest())
    for binding in spec['rpc_bindings']:
        owner = '/Script/HTGame.HTPlayerState'
        path = owner + '.' + binding['name']
        row = next((row for row in evidence['network_metadata']['runtime_field_indices'] if row['path'] == path), None)
        if (row is None or binding['path'] != path or binding['layout'] != 'PlayerState'
                or row['class'] != owner or row['field_net_index'] != binding['index'] or row['checksum'] != binding['checksum']
                or not binding['reliable'] or binding['server'] != binding['name'].startswith('Server')):
            raise ValueError('Cultivation RPC differs from saved owner/index/checksum')
        lines.append(f'        new(MintServerRpc.{binding["name"]}, "PlayerState", {binding["index"]}, {str(binding["server"]).lower()}),')


def append_mail_bindings(lines, evidence_bytes, evidence):
    raw = MAIL.read_bytes()
    spec = json.loads(raw)
    if (spec.get('format') != 'mintserver-mail-v1' or spec.get('module_sha256') != SHA256
            or spec.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or spec.get('operations') != {'2':'delete','3':'star','4':'unstar','5':'read','6':'claim','7':'claim_all','8':'delete_read'}
            or spec.get('record', {}).get('types') != [8,2,2,8,8,8,8,8,8,8,3,3,2,2,2,2,2,2,8]
            or spec.get('wire', {}).get('parameter_type_bits') != 6):
        raise ValueError('Mail schema evidence differs from reviewed current build')
    if {r['name'] for r in spec['rpc_bindings']} != {'ServerMailRPC','ClientMailRPC'} or len(spec['rpc_bindings']) != 2:
        raise ValueError('Unexpected mail RPC set')
    _insert_comment(lines, '// Mail evidence SHA-256: ' + hashlib.sha256(raw).hexdigest())
    for binding in spec['rpc_bindings']:
        owner = '/Script/HTGame.HTPlayerState'
        path = owner + '.' + binding['name']
        row = next((r for r in evidence['network_metadata']['runtime_field_indices'] if r['path'] == path), None)
        if (row is None or binding['path'] != path or binding['layout'] != 'PlayerState'
                or row['class'] != owner or row['field_net_index'] != binding['index']
                or row['checksum'] != binding['checksum'] or not binding['reliable']
                or binding['server'] != binding['name'].startswith('Server')):
            raise ValueError('Mail RPC differs from saved owner/index/checksum')
        lines.append(f'        new(MintServerRpc.{binding["name"]}, "PlayerState", {binding["index"]}, {str(binding["server"]).lower()}),')


def generate_expanded(evidence_bytes, baseline, native_bytes, expanded_bytes, codec_bytes=None):
    inventory_bytes = INVENTORY.read_bytes()
    inventory = json.loads(inventory_bytes)
    rpc = next(row for row in json.loads(evidence_bytes)['network_metadata']['runtime_field_indices']
               if row.get('path') == inventory['rpc_path'])
    item_fields = [('ItemID', 'NameProperty'), ('UniqueID', 'StructProperty'), ('Amount', 'Int64Property'),
                   ('Durable', 'IntProperty'), ('CreateTime', 'Int64Property'), ('ExpireTime', 'Int64Property'),
                   ('CharacterNetInfo', 'ArrayProperty'), ('ForkNetInfo', 'ArrayProperty'),
                   ('EquipmentNetInfo', 'ArrayProperty'), ('FishNetInfo', 'ArrayProperty'),
                   ('RandomModifyBaseData', 'ArrayProperty'), ('RandomModifyData', 'ArrayProperty'),
                   ('ShortcutUseTimer', 'DoubleProperty'), ('CanUseUtcTimeTicks', 'Int64Property'),
                   ('bIsTemporary', 'BoolProperty'), ('IsEquiped', 'IntProperty'), ('ExtraJsonData', 'StrProperty')]
    if (inventory.get('format') != 'nte-inventory-notify-evidence-v1'
            or inventory.get('module_sha256') != SHA256
            or inventory.get('rpc_index') != rpc['field_net_index']
            or inventory.get('notify_type') != 3 or inventory.get('notify_type_bits') != 7
            or inventory.get('item_has_netserialize') is not False
            or [(row['name'], row['kind']) for row in inventory['item_fields']] != item_fields):
        raise ValueError('Inventory notification evidence is missing or mismatched')
    from nte_expanded_layouts import current_kind
    evidence, native, expanded = map(json.loads, (evidence_bytes, native_bytes, expanded_bytes))
    if (expanded.get('format') != 'nte-expanded-layout-evidence-v1'
            or expanded.get('module_sha256') != SHA256 or evidence['source_build']['sha256'] != SHA256
            or native.get('module_sha256') != SHA256):
        raise ValueError('Expanded layout evidence belongs to a different format or client build')
    # The captured baseline predates the rename. Reverse only the known textual
    # changes so field, index, and handle changes still invalidate its digest.
    historical_baseline = (baseline.replace('tools/generate_mintserver_layouts.py', 'tools/generate_eboncore_layouts.py')
                           .replace('namespace MintServer.GameServer.Game.MintServer.State;',
                                    'namespace EbonCore.GameServer.Game.EbonCore.State;')
                           .replace('class MintServerLayouts', 'class EbonCoreLayouts')
                           .replace('Unknown MintServer layout:', 'Unknown EbonCore layout:'))
    expected_digest = expanded['baseline_source']['sha256']
    if not any(hashlib.sha256(text.encode()).hexdigest() == expected_digest for text in (baseline, historical_baseline)):
        raise ValueError('Expanded layout bindings were reviewed against a different baseline')
    if native['claims']['network_version'] != 0:
        raise ValueError('Review changed native network version')
    codec_bytes = CODECS.read_bytes() if codec_bytes is None else codec_bytes
    codecs = json.loads(codec_bytes)
    if codecs.get('format') != 'nte-custom-wire-evidence-v1' or codecs.get('module_sha256') != SHA256:
        raise ValueError('Custom codec evidence belongs to a different format or client build')
    required = ('PropertyNativeBool', 'PropertyF64', 'PropertyI64', 'PropertyClass', 'PropertyWeakObject',
                'RpcArray', 'InventoryFormationItems', 'QuestEmptyInitialization', 'HottaPlayerProperties',
                'ClientDataLayerRPC', 'EmptyGameplayTagContainer', 'PlayerUniqueID')
    missing = [name for name in required if not codecs['codec_claims'].get(name, {}).get('confirmed')]
    if not codecs['codec_claims'].get('FastArrayGameplayAbilitySpec', {}).get('confirmed'):
        missing.append('GameplayAbilitySpec FastArray item payload mode')
    elif codecs['codec_claims']['FastArrayGameplayAbilitySpec'].get('supports_fast_array_delta_struct_serialization') is not False:
        raise ValueError('Current FastArray projection requires the proven classic initialization mode')
    plan = migration_plan(evidence, baseline)
    lines = ['// Generated by tools/generate_nte_profile.py; source-bound current-client layouts.',
        '// RPC evidence SHA-256: ' + hashlib.sha256(evidence_bytes).hexdigest(),
        '// Expanded evidence SHA-256: ' + hashlib.sha256(expanded_bytes).hexdigest(),
        '// Native evidence SHA-256: ' + hashlib.sha256(native_bytes).hexdigest(),
        '// Custom codec evidence SHA-256: ' + hashlib.sha256(codec_bytes).hexdigest(),
        '// Inventory evidence SHA-256: ' + hashlib.sha256(inventory_bytes).hexdigest(),
        'using MintServer.NteProtocol;', '',
        'namespace MintServer.Tests;', '',
        'internal static partial class HistoricalClientProfiles', '{',
        f'    public const int InventoryNotifyTypeBits = {inventory["notify_type_bits"]};',
        '    public static MintServerProtocolProfile CurrentClient { get; } = new(',
        '        "64ed3cae0b5f", "' + SHA256 + '", 0, false,', '    [']
    for row in plan['reviewed_rpc_bindings']:
        lines.append(f'        new(MintServerRpc.{RPC_NAMES[row["path"]]}, "{row["layout"]}", '
                     f'{row["observed_index"]}, {str(row["direction"] == "server").lower()}),')
    lines.append(f'        new(MintServerRpc.ClientInventoryNotifyMessage, "PlayerControllerBase", {rpc["field_net_index"]}, false),')
    movement_response = next(row for row in evidence['network_metadata']['runtime_field_indices']
                             if row['path'] == '/Script/Engine.Character.ClientMoveResponsePacked')
    if movement_response['class'] != '/Script/Engine.Character':
        raise ValueError('Packed move response does not belong to Character')
    lines.append(f'        new(MintServerRpc.ClientMoveResponsePacked, "HTPlayerCharacter", '
                 f'{movement_response["field_net_index"]}, false),')
    for path, owner, name, server in (
        ('/Script/Engine.Controller.ClientSetLocation', '/Script/Engine.Controller', 'ClientSetLocation', False),
        ('/Script/HTGame.HTPlayerController.Server_TravalToTeleport', '/Script/HTGame.HTPlayerController', 'ServerTravelToTeleport', True),
    ):
        binding = next(row for row in evidence['network_metadata']['runtime_field_indices'] if row['path'] == path)
        if binding['class'] != owner:
            raise ValueError('Unexpected map/teleport RPC owner: ' + path)
        lines.append(f'        new(MintServerRpc.{name}, "PlayerControllerBase", '
                     f'{binding["field_net_index"]}, {str(server).lower()}),')
    action_bytes = ACTIONS.read_bytes()
    actions = json.loads(action_bytes)
    _insert_comment(lines,
                 '// Character action evidence SHA-256: ' + hashlib.sha256(action_bytes).hexdigest())
    if (actions.get('format') != 'mintserver-character-actions-v1'
            or actions.get('module_sha256') != SHA256
            or actions.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()):
        raise ValueError('Character action evidence belongs to a different client or source report')
    for action in actions['rpcs']:
        is_state = action['name'].startswith(('SendEnterState', 'SendBreakState'))
        expected_layout = 'StateManagerComponent' if is_state else 'AbilitySystemComponent'
        expected_server = not (action['name'].startswith('Client') or action['name'].endswith('ToClient'))
        if (action['layout'] != expected_layout or action['server'] != expected_server
                or not action['path'].endswith('.' + action['name'])):
            raise ValueError('Character action RPC direction, layout or name does not match its declaration')
        binding = next(row for row in evidence['network_metadata']['runtime_field_indices']
                       if row['path'] == action['path'])
        expected_owner = action['path'].rsplit('.', 1)[0]
        if binding['class'] != expected_owner or binding['field_net_index'] != action['index']:
            raise ValueError('Character action RPC disagrees with its observed owner/index')
        lines.append(f'        new(MintServerRpc.{action["name"]}, "{action["layout"]}", '
                     f'{action["index"]}, {str(action["server"]).lower()}),')
    combat_bytes = COMBAT.read_bytes()
    combat = json.loads(combat_bytes)
    if (combat.get('format') != 'mintserver-combat-v1' or combat['module_sha256'] != SHA256
            or combat['source_report_sha256'] != hashlib.sha256(evidence_bytes).hexdigest()):
        raise ValueError('Combat RPC evidence belongs to a different client or report')
    _insert_comment(lines,
                 '// Combat evidence SHA-256: ' + hashlib.sha256(combat_bytes).hexdigest())
    for action in combat['rpcs']:
        expected_layout = ('HTPlayerCharacter' if action['name'] == 'ServerChangeCharacter'
                           else 'PlayerControllerBase' if action['name'] == 'ClientChangeCharacter'
                           else 'AbilitySystemComponent')
        if (action['layout'] != expected_layout or action['server'] != action['name'].startswith('Server')
                or not action['path'].endswith('.' + action['name'])):
            raise ValueError('Combat RPC direction/layout disagrees with its declared operation')
        binding = next(row for row in evidence['network_metadata']['runtime_field_indices'] if row['path'] == action['path'])
        if binding['class'] != action['path'].rsplit('.', 1)[0] or binding['field_net_index'] != action['index']:
            raise ValueError('Combat RPC owner/index disagrees with saved runtime cache')
        lines.append(f'        new(MintServerRpc.{action["name"]}, "{action["layout"]}", '
                     f'{action["index"]}, {str(action["server"]).lower()}),')
    map_bytes = MAP_UNLOCK.read_bytes()
    map_unlock = json.loads(map_bytes)
    map_rpc = map_unlock['rpc']
    map_path = '/Script/HTGame.HTPlayerState.ClientFunctionUnlock'
    if (map_unlock.get('format') != 'mintserver-map-unlock-v1'
            or map_unlock.get('module_sha256') != SHA256
            or map_unlock.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or map_unlock.get('feature_id') != 'ditu'
            or map_rpc['path'] != map_path or map_rpc['name'] != 'ClientFunctionUnlock'
            or map_rpc['layout'] != 'PlayerState' or map_rpc['server'] is not False
            or map_rpc['parameters'] != [{'name': 'FunctionID', 'kind': 'NameProperty', 'offset': 0, 'size': 8}]):
        raise ValueError('Map unlock evidence belongs to a different client, report or RPC signature')
    binding = next(row for row in evidence['network_metadata']['runtime_field_indices'] if row['path'] == map_path)
    if binding['class'] != '/Script/HTGame.HTPlayerState' or binding['field_net_index'] != map_rpc['index']:
        raise ValueError('Map unlock RPC disagrees with its observed owner/index')
    _insert_comment(lines,
                 '// Map unlock evidence SHA-256: ' + hashlib.sha256(map_bytes).hexdigest())
    lines.append(f'        new(MintServerRpc.ClientFunctionUnlock, "PlayerState", {map_rpc["index"]}, false),')
    ui_switch_bytes = UI_SWITCHES.read_bytes()
    switches = json.loads(ui_switch_bytes)
    switch_rpc = switches['rpc']
    switch_owner = '/Script/HTGame.HTPlayerState'
    switch_path = switch_owner + '.Client_SyncSwitches'
    binding = next(row for row in evidence['network_metadata']['runtime_field_indices'] if row['path'] == switch_path)
    if (switches.get('format') != 'mintserver-ui-switch-sync-v1' or switches.get('module_sha256') != SHA256
            or switches.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or switch_rpc['path'] != switch_path or switch_rpc['layout'] != 'PlayerState'
            or switch_rpc['server'] is not False or switch_rpc['reliable'] is not True
            or binding['class'] != switch_owner or binding['field_net_index'] != switch_rpc['index']
            or binding['checksum'] != switch_rpc['checksum']):
        raise ValueError('UI switch RPC disagrees with the saved build or runtime field mapping')
    _insert_comment(lines,
                 '// UI switch evidence SHA-256: ' + hashlib.sha256(ui_switch_bytes).hexdigest())
    lines.append(f'        new(MintServerRpc.ClientSyncSwitches, "PlayerState", {switch_rpc["index"]}, false),')
    formation_bytes = FORMATIONS.read_bytes()
    formation_spec = json.loads(formation_bytes)
    if (formation_spec.get('format') != 'mintserver-formations-v1'
            or formation_spec.get('module_sha256') != SHA256
            or formation_spec.get('source_report_sha256') != hashlib.sha256(evidence_bytes).hexdigest()
            or formation_spec.get('character_formation_fields') != [
                {'name': 'FormationName', 'kind': 'StringProperty'},
                {'name': 'UgcId', 'kind': 'StringProperty'},
                {'name': 'FormationItems', 'kind': 'ArrayProperty<FFormationItemInfo>'},
            ]
            or formation_spec.get('formation_item_fields') != [
                {'name': 'ItemID', 'kind': 'NameProperty'},
                {'name': 'UniqueID.solt', 'kind': 'UInt32'},
                {'name': 'UniqueID.serial', 'kind': 'UInt32'},
            ]
            or formation_spec.get('rpc_signatures') != {
                'ClientSetCharacterFormations': ['TArray<FCharacterFormationData>'],
                'ClientSetCharacterEquipedFormation': ['FName CharacterID', 'int32 FormationIndex'],
                'ClientSetCurrCharacterFormationIndex': ['int32 OldFormationIndex', 'int32 NewFormationIndex'],
                'ServerActiveCharacterFormation': ['int32 FormationIndex'],
                'ServerChangeFormationAll': ['int32 FormationIndex', 'TArray<FFormationItemInfo> MultiSelectionItems'],
                'ServerCharacterChangeFormation': ['FHTItemNetID CharacterNetID', 'int32 FormationIndex', 'int32 MemberIndex'],
                'ServerCharacterEquipFormation': ['FHTItemNetID CharacterNetID', 'int32 FormationIndex'],
                'ServerCharacterUnEquipFormation': ['int32 FormationIndex', 'int32 MemberIndex'],
                'ServerFormationExchangeCharacter': ['int32 FormationIndex', 'int32 DragIndex', 'int32 ExchangeIndex'],
                'ServerSetFormationName': ['int32 FormationIndex', 'FString InFormationName'],
            }):
        raise ValueError('Formation schema evidence belongs to a different build or schema')
    _insert_comment(lines,
                 '// Formation schema evidence SHA-256: ' + hashlib.sha256(formation_bytes).hexdigest())
    for binding in formation_spec['rpc_bindings']:
        row = next((item for item in evidence['network_metadata']['runtime_field_indices']
                    if item['path'] == binding['path']), None)
        if (row is None or row['class'] != binding['owner']
                or row['field_net_index'] != binding['index'] or row['checksum'] != binding['checksum']
                or binding['server'] != binding['name'].startswith('Server')):
            raise ValueError('Formation RPC differs from the saved runtime mapping: ' + binding['path'])
        lines.append(f'        new(MintServerRpc.{binding["name"]}, "{binding["layout"]}", '
                     f'{binding["index"]}, {str(binding["server"]).lower()}),')
    append_map_bindings(lines, evidence_bytes, evidence)
    lines.extend(['    ],', '    ['])
    keys = set()
    bounds = []
    for layout in expanded['layouts']:
        key = layout['layout_key']
        expected = layout['layout'] + ('@' + layout['class_path'] if layout['variant'] else '')
        if key != expected or key in keys or layout['missing']:
            raise ValueError('Incomplete, duplicate or incorrectly scoped layout projection')
        keys.add(key)
        cache = layout['class_bound']
        if cache is None:
            raise ValueError('No observed class cache for ' + key)
        raw = bytes.fromhex(cache['header_bytes'])
        if len(raw) != 48 or struct.unpack_from('<I', raw)[0] + struct.unpack_from('<I', raw, 40)[0] != cache['maximum_index']:
            raise ValueError('Class bound disagrees with its runtime header')
        if cache['class_path'] != layout['class_path']:
            raise ValueError('Class bound belongs to a different reflected class')
        maximum = 1 if layout['layout'] == 'GameplayAbilitySpec' else cache['maximum_index']
        if layout['projection_maximum_index'] != maximum:
            raise ValueError('Projection bound cannot fall back to the old profile')
        bounds.append((key, maximum))
        fields = set()
        for field in layout['fields']:
            if field['field'] in fields:
                raise ValueError('Duplicate projected field')
            fields.add(field['field'])
            raw = bytes.fromhex(field['record_bytes'])
            if len(raw) != 32 or raw[28] != field['type'] or struct.unpack_from('<H', raw, 20)[0] != field['relative_handle']:
                raise ValueError('Command bytes disagree with its handle or type')
            actual_kind, _ = current_kind(field['reference_kind'], field['reflected_property'], field['type'])
            if not field['reference_custom_index'] and actual_kind != field['current_kind']:
                raise ValueError('Projected kind disagrees with reflected property and command')
            if layout['layout'] == 'GameplayAbilitySpec':
                if field['scope_cmd_index'] != 13:
                    raise ValueError('Ability spec field belongs to a different array scope')
            elif field['scope_cmd_index'] != -1:
                raise ValueError('Top-level projection used a nested command')
            index = field.get('custom_field_index') or 0
            handle = 0 if field['reference_custom_index'] else field['relative_handle']
            projected_kind = field['current_kind']
            if field['reference_custom_index']:
                cache_field = field.get('custom_field_evidence')
                if not index or not cache_field:
                    raise ValueError('Missing custom-delta field cache evidence')
                record = bytes.fromhex(cache_field['record_bytes'])
                if struct.unpack_from('<I', record, 8)[0] != index:
                    raise ValueError('Custom delta index disagrees with its cache bytes')
                if field['field'] == 'activatable_abilities':
                    projected_kind = 'FastArraySerializerClassic<GameplayAbilitySpec>'
            lines.append(f'        new("{key}", "{field["field"]}", {handle}, "{projected_kind}", {index}),')
    for field in combat.get('hidden_fields', []):
        command = field['command']
        raw = bytes.fromhex(command['record_bytes'])
        if (field['layout'] not in keys or command['path'] != '/Script/Engine.Actor.bHidden'
                or command['scope_cmd_index'] != -1 or command['type'] != 3 or raw[28] != 3
                or struct.unpack_from('<H', raw, 20)[0] != command['relative_handle']):
            raise ValueError('Actor visibility binding disagrees with captured replication command')
        lines.append(f'        new("{field["layout"]}", "hidden", {command["relative_handle"]}, "PropertyBool", 0),')
    display_bytes = FORMATION_DISPLAY.read_bytes()
    display = json.loads(display_bytes)
    if (display.get('format') != 'mintserver-formation-display-v1' or display.get('module_sha256') != SHA256
            or display.get('mapping_sha256') != expanded['mapping_sources']['new']['sha256']):
        raise ValueError('Formation display evidence belongs to a different build')
    expected = {key for key in keys if key.startswith('HTPlayerCharacter@')}
    if {field['layout'] for field in display['controlled_fields']} != expected or len(display['controlled_fields']) != len(expected):
        raise ValueError('Controlled-character evidence must retain each observed actor owner exactly once')
    for field in display['controlled_fields']:
        command = field['command']
        raw = bytes.fromhex(command['record_bytes'])
        if (len(raw) != 32 or field['layout'] not in expected
                or command['path'] != '/Script/HTGame.HTPlayerCharacter.bIsControlledCharacter'
                or command['parent_path'] != command['path']
                or command['scope_cmd_index'] != -1 or command['type'] != 21 or raw[28] != 21
                or struct.unpack_from('<H', raw, 20)[0] != command['relative_handle']
                or struct.unpack_from('<H', raw, 22)[0] != command['parent_index']
                or struct.unpack_from('<I', raw, 12)[0] != command['offset']):
            raise ValueError('Controlled-character binding disagrees with captured native bool command')
        lines.append(f'        new("{field["layout"]}", "is_controlled_character", {command["relative_handle"]}, "PropertyBool", 0),')
    lines.extend(['    ],', '    ['])
    for key, maximum in bounds:
        lines.append(f'        new("{key}", {maximum}),')
    lines.extend(['    ],', '    ['])
    for name in missing:
        lines.append(f'        "{name}",')
    lines.extend(['    ], clientVersion: "1.5.6");', '}', ''])
    return '\n'.join(lines)


def validate_native_network_version(local_bytes, build_sha256):
    evidence = json.loads(local_bytes)
    record = evidence['captured_record']
    if (evidence.get('format') != 'eboncore-observed-local-network-version-v1'
            or evidence.get('source_build_sha256') != build_sha256 or record.get('build_sha256') != build_sha256
            or evidence.get('verification_status') != 'verified_cached_double_read_and_sdk_cross_check'
            or record.get('verified') is not True or record.get('cache_read_twice') is not True):
        raise ValueError('Native login requires verified same-build local network version evidence')
    cache = bytes.fromhex(record['cache_bytes'])
    getter = bytes.fromhex(record['getter_bytes'])
    call = bytes.fromhex(record['hello_call_bytes'])
    getter_rva = int(record['getter_rva'], 16)
    call_rva = int(record['hello_call_rva'], 16)
    value = evidence['local_network_version']
    validation = evidence['validation_result']
    module_size = record['module_size']
    if (validation.get('verified') is not True or validation.get('value') != value
            or validation.get('source_build') != build_sha256 or not isinstance(module_size, int)
            or not 0 <= getter_rva <= module_size - len(getter)
            or not 0 <= call_rva <= module_size - len(call)
            or not 0 <= int(record['cache_flag_rva'], 16) <= module_size - 1
            or not 0 <= int(record['cache_value_rva'], 16) <= module_size - 4):
        raise ValueError('Local network version validation or module bounds disagree with the record')
    if (len(cache) != 8 or not cache[0] or record['cache_bytes_after'] != record['cache_bytes']
            or struct.unpack_from('<I', cache, 4)[0] != value or record['value'] != value
            or not isinstance(value, int) or isinstance(value, bool) or not 0 <= value <= 0xffffffff):
        raise ValueError('Local network version disagrees with stable initialized cache bytes')
    if (len(getter) != 24 or getter[:6] != bytes.fromhex('4883ec78803d')
            or getter[11:15] != bytes.fromhex('740b8b05') or getter[-5:] != bytes.fromhex('4883c478c3')
            or call[:1] != b'\xe8' or len(call) != 9
            or call_rva + 5 + struct.unpack_from('<i', call, 1)[0] != getter_rva
            or getter_rva + 11 + struct.unpack_from('<i', getter, 6)[0] != int(record['cache_flag_rva'], 16)
            or getter_rva + 19 + struct.unpack_from('<i', getter, 15)[0] != int(record['cache_value_rva'], 16)):
        raise ValueError('Local network version getter/Hello/cache locations do not match the retained code')
    return value


def generate_native_login(local_bytes):
    value = validate_native_network_version(local_bytes, SHA256)
    return '\n'.join([
        '// Generated by tools/generate_nte_profile.py; do not edit.',
        '// Local network version evidence SHA-256: ' + hashlib.sha256(local_bytes).hexdigest(),
        '// Own-server compatibility setting from the observed client cache; real-client acceptance remains unverified.',
        'using MintServer.NteProtocol;', '',
        'namespace MintServer.Tests;', '',
        'internal static partial class HistoricalClientProfiles', '{',
        '    private static readonly Lazy<MintServerProtocolProfile> NativeClientProfile = new(() => new(',
        f'        "native-{SHA256[:12]}", {value}U, CurrentClient));',
        '    public static MintServerProtocolProfile NativeClient => NativeClientProfile.Value;', '}', ''])


def sdk_rpc_paths():
    paths = {name: path for path, name in RPC_NAMES.items()}
    paths.update(
        ClientInventoryNotifyMessage=json.loads(INVENTORY.read_bytes())['rpc_path'],
        ClientMoveResponsePacked='/Script/Engine.Character.ClientMoveResponsePacked',
        ClientSetLocation='/Script/Engine.Controller.ClientSetLocation',
        ServerTravelToTeleport='/Script/HTGame.HTPlayerController.Server_TravalToTeleport',
        ClientFunctionUnlock=json.loads(MAP_UNLOCK.read_bytes())['rpc']['path'],
        ClientSyncSwitches=json.loads(UI_SWITCHES.read_bytes())['rpc']['path'])
    for file, key in ((ACTIONS, 'rpcs'), (COMBAT, 'rpcs'), (FORMATIONS, 'rpc_bindings'),
                      (MAP_INTERACTION, 'rpc_bindings'), (MAIL, 'rpc_bindings'), (CULTIVATION, 'rpc_bindings')):
        paths.update((row['name'], row['path']) for row in json.loads(file.read_bytes())[key])
    return paths


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--evidence', type=Path, default=REPORT)
    parser.add_argument('--output', type=Path, default=OUTPUT)
    parser.add_argument('--native-evidence', type=Path, default=NATIVE)
    parser.add_argument('--layout-evidence', type=Path, default=LAYOUTS)
    parser.add_argument('--expanded-evidence', type=Path, default=EXPANDED)
    parser.add_argument('--codec-evidence', type=Path, default=CODECS)
    parser.add_argument('--local-network-evidence', type=Path, default=LOCAL_VERSION)
    parser.add_argument('--native-output', type=Path)
    parser.add_argument('--dumper-out', type=Path, help='cross-check the 1.5.13 SDK and its saved capture')
    parser.add_argument('--dumper-sdk', type=Path, help='override the CppSDK directory under --dumper-out')
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    if args.dumper_sdk and not args.dumper_out:
        parser.error('--dumper-sdk requires --dumper-out')
    baseline = (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf-8')
    content = generate_expanded(args.evidence.read_bytes(), baseline, args.native_evidence.read_bytes(),
                                args.expanded_evidence.read_bytes(), args.codec_evidence.read_bytes())
    native_content = generate_native_login(args.local_network_evidence.read_bytes())
    native_output = args.native_output or args.output.with_name('HistoricalNativeLogin.Generated.cs')
    updated_output = args.output.with_name('Historical1513.Generated.cs')
    evidence_paths = {path.resolve() for path in (args.evidence, args.native_evidence, args.layout_evidence,
                      args.expanded_evidence, args.codec_evidence, args.local_network_evidence, UPDATED)}
    output_paths = {path.resolve() for path in (args.output, native_output, updated_output)}
    if len(output_paths) != 3 or evidence_paths & output_paths:
        parser.error('Profile outputs must be distinct and must not overwrite evidence')
    if args.dumper_out:
        read_json = lambda path: json.loads(path.read_bytes())
        reviewed = nte_sdk_update.project(args.dumper_out, sdk_rpc_paths(), content, read_json(args.evidence),
                    read_json(args.expanded_evidence), read_json(COMBAT), read_json(FORMATION_DISPLAY),
                    validate_native_network_version, sdk_dir=args.dumper_sdk)
        updated_data = nte_sdk_update.evidence_text(reviewed).encode()
        if args.check and UPDATED.read_bytes() != updated_data:
            raise SystemExit('The 1.5.13 evidence differs from the saved SDK')
    else:
        updated_data = UPDATED.read_bytes()
    updated_content = nte_sdk_update.generate(updated_data, content)
    if args.dumper_out and not args.check:
        UPDATED.parent.mkdir(parents=True, exist_ok=True)
        UPDATED.write_bytes(updated_data)
    for path, generated in ((args.output, content), (native_output, native_content), (updated_output, updated_content)):
        if args.check:
            if path.read_text(encoding='utf-8') != generated:
                raise SystemExit(f'Generated protocol bindings are stale: {path.name}')
        else:
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(generated, encoding='utf-8', newline='\n')
    print('[PASS] Current-client RPC and layout bindings match reviewed evidence; native payload review remains explicit')


if __name__ == '__main__':
    main()
