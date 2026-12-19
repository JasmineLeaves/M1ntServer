"""Independent loopback decoder for the observed current-client wire profile.

Uses isolated configuration and ports. It never starts, modifies or captures the
game client; passing establishes server byte compatibility with this decoder.
"""
import json
from pathlib import Path
import shutil

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released
from verify_character_items import read_struct
import socket
import struct


def main():
    release, version, rpc = wire.load_current_profile('player_033_adler')
    server = Server()
    server.config.update(ProtocolProfile='current', PlayerCharacter='player_033_adler')
    shutil.copyfile(ROOT / 'Resources/CharacterAppearances.json', Path(server.config['AssetsPath']) / 'CharacterAppearances.json')
    client = None
    count = 0
    def passed(name):
        nonlocal count
        count += 1
        print('[PASS] Current profile ' + name, flush=True)
    try:
        server.start()
        passed('starts with an observed character and unchanged modular architecture')
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as sdk:
            assert sdk_read(sdk)[0] == 1120
            # An independent 18-slot table: first 14 absent, then uint32 1/2/3
            # and an optional string. Root=44, vtable=4, object=44, string=64.
            login = struct.pack('<IHH', 44, 40, 20) + bytes(28) + struct.pack('<4H', 4, 8, 12, 16)
            login += struct.pack('<5I', 40, 1, 2, 3, 4) + struct.pack('<I', 9) + b'extension\0'
            sdk.sendall(sdk_frame(1106, login))
            message, payload = sdk_read(sdk)
            assert message == 1117 and flat_string(payload, 8).endswith('player_033_adler_C')
        passed('GameSDK accepts current login extension and returns the selected character')
        client = UdpClient(server.udp, network_version=0, player_state_channel_open=True)
        client.handshake()
        hello = Bits().write(8, 1).write(32, 0).string('').write(16, 0)
        controls = client.control(0, hello)
        assert controls[0][0] == 3
        login = Bits().string('response').string('/Game/test').write(8, 0).string('9_1337').string('Windows')
        assert client.control(5, login)[0][0] == 1
        client.control(4, Bits().write(32, 100000)); client.control(9)
        assert set(client.actors) == {3, 4, 5, 6, 7, 11}
        assert client.properties[5, 'PlayerState']['avatar_id'] == '1019'
        assert client.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is False
        assert (client.properties[4, 'HTPlayerCharacter']['item_net_id_solt'],
                client.properties[4, 'HTPlayerCharacter']['item_net_id_serial']) == (1, 1)
        assert isinstance(client.properties[5, 'PlayerState']['play_time_seconds'], float)
        passed('version-zero handshake, control login and all current actor layouts decode')
        abilities = next(data for _, name, index, data in client.rpcs if name == 'AbilitySystemComponent' and index == 7)
        assert abilities.read(1) == 1  # bSupportsFastArrayDelta=true selects DeltaSerializeStructs (DeltaFlags=7).
        key, base, deleted, changed = [abilities.read(32) for _ in range(4)]
        assert key == changed and changed > 0 and base == deleted == 0
        for i in range(changed):
            assert abilities.read(32) == i + 1 and abilities.read(1) == 1
            spec = client.read_layout(abilities, 'GameplayAbilitySpec')
            assert spec['handle'] == 10000 + i and spec['source_object'] == client.actors[4][0]
            assert spec['replicated_instances'] == [] and spec['gameplay_tags'] == 1
        assert abilities.pos == abilities.length
        passed('classic ability FastArray, weak object and scoped element handles decode completely')
        def move_sample(timestamp, z, mode):
            # 1.5.14 FHTCharacterNetworkMoveData prefixes saved rotation and velocity.
            body = Bits().write(3, 0).write(7, 1).write(3, 0)
            body.write(32, struct.unpack('<I', struct.pack('<f', timestamp))[0])
            body.write(7, 1).write(3, 0)  # Three zero components, one bit each.
            body.write(7, 16).write(16, 10).write(16, 20).write(16, z & 0xffff)
            body.write(3, 0).write(3, 0)  # Rotation, flags, movement base and bone absent.
            body.write(1, mode != 1)
            if mode != 1:
                body.write(8, mode)
            return body.write(3, 0)  # No pending or old move; combine allowed.

        def send_move(body, count=None):
            before = len(client.rpcs)
            client.rpc(4, rpc['ServerMovePacked'], Bits().packed(body.length if count is None else count).append(body))
            return [data for channel, name, index, data in client.rpcs[before:]
                    if (channel, name, index) == (4, 'HTPlayerCharacter', rpc['ClientMoveResponsePacked'])]

        assert not send_move(move_sample(1, 300, 1))
        client.rpc(3, rpc['ServerAcknowledgePossession'], Bits().packed(client.actors[4][0]))
        assert client.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
        passed('possession updates the new character-ready handle')
        for timestamp, z, mode in [(1, 300, 1), (2, 150, 3)]:
            sample = move_sample(timestamp, z, mode)
            assert not send_move(sample, sample.length + 1)
            response, = send_move(sample)
            assert response.read(1) == 1 and response.packed() == 33 and response.read(1) == 1
            assert struct.unpack('<f', struct.pack('<I', response.read(32)))[0] == timestamp
            assert response.pos == response.length
        assert not send_move(move_sample(1, 300, 1))
        passed('packed walking and falling samples are acknowledged after possession; malformed and stale samples are ignored')
        before = len(client.rpcs); client.rpc(3, rpc['ServerRequestActorItems'])
        initialized = client.rpcs[before:]
        inventory = next(data for channel, name, index, data in initialized
                         if channel == 3 and index == rpc['ClientInventoryNotifyMessage'])
        assert inventory.read(1) == 1
        inventory_guid = inventory.packed()
        assert client.exports[inventory_guid][0] == 'InventoryComponent'
        assert inventory.read(1) == 1 and inventory.read(7) == 3
        assert inventory.read(1) == 1
        payload = wire.decode_inventory_payload(inventory)
        assert inventory.read(1) == 0 and inventory.pos == inventory.length
        assert payload.read(16) == 1
        assert payload.name() == '1033' and payload.read(32) == 1 and payload.read(32) == 1
        assert payload.read(64) == 1 and payload.read(32) == 0
        assert payload.read(64) == 0 and payload.read(64) == 0
        assert payload.read(16) == 1
        character = read_struct(payload, 'CharacterItemNetInfo')
        assert character['CharacterLevel'] == 1 and character['EXP'] == 0
        assert character['AppearanceEquipData'] == ['DefaultFashion']
        assert character['FashionDyeDataArray'] == [{'FashionID': 'Fashion_1033_0', 'CurrentDyeID': -1}]
        assert character['DecorationEmojiEquipData'] == []
        assert (client.properties[4, 'HTPlayerCharacter']['fashion_id'],
                client.properties[4, 'HTPlayerCharacter']['dye_id']) == ('DefaultFashion', -1)
        assert character['ForkItemNetId'] == {'solt': 0, 'serial': 0}
        assert character['SaveSatietyMaxValue'] == 100 and character['SaveIsDead'] is False
        assert character['SaveHPPercent'] == 1 and character['SaveHPMax'] == 1000
        assert character['SaveCharge'] == 100 and character['SaveSatiety'] == 100
        ability_state = client.properties[4, 'AbilitySystemComponent']
        attribute_state = client.properties[4, 'HTAttributeSet']
        assert character['SaveHPMax'] == ability_state['max_hp'] == attribute_state['hp_max_cur']
        assert character['SaveCharge'] == ability_state['charge_current'] == attribute_state['charge_max_cur']
        assert character['StolenAbility'] == {
            'AbilityClass': '',
            'TargetAvatarClass': '',
            'TargetAtk': 0.0,
        }
        assert [payload.read(16) for _ in range(5)] == [0] * 5
        assert payload.read(64) == 0 and payload.read(64) == 0
        assert payload.read(1) == 0 and payload.read(32) == 0 and payload.string() == ''
        assert payload.pos == payload.length
        passed('inventory identity and all character-detail fields decode using saved native field order')
        function_table = json.loads((ROOT / 'Resources/DataAssets/DataAssetSet/FunctionUnlock/FunctionUnlockDataTable.json')
                                    .read_text(encoding='utf-8'))[0]['Rows']
        expected_functions = list(dict.fromkeys(row['ID'] for row in function_table.values()
                                               if row['ID'].casefold() != 'none'))
        player_state_rpcs = [index for _, name, index, _ in initialized if name == 'PlayerState']
        expected_init = [
            rpc['ClientPlayerProperties'], rpc['ClientDataLayer'], rpc['ClientSubmittedQuest'], rpc['ClientQuestInfo']
        ] + [rpc['ClientFunctionUnlock']] * len(expected_functions) + [rpc['ClientInitialRpcsFinished']]
        assert player_state_rpcs[:len(expected_init)] == expected_init, player_state_rpcs
        post_init_allowed = {
            rpc['ClientInitAndReliableLotteryInfo'], rpc['ClientSyncMonopolyLotteryGiftDatas'],
            rpc['Client_Friend_RPC'], rpc['ClientUpdateChatChannelId'], rpc['ClientUpdateSaveChatEmojis']
        }
        assert set(player_state_rpcs[len(expected_init):]) <= post_init_allowed, player_state_rpcs[len(expected_init):]
        activated = []
        for channel, name, index, unlocked in initialized:
            if name != 'PlayerState' or index != rpc['ClientFunctionUnlock']:
                continue
            assert channel == 5 and unlocked.read(1) == 1
            function_id = unlocked.name()
            activated.append(function_id)
            assert unlocked.pos == unlocked.length
            if function_id == 'ditu':
                assert unlocked.length == 106 and unlocked.data.hex() == '1500000090a5d1d5010000000000'
        assert activated == expected_functions
        passed('all native function unlocks, including the exact map vector, precede initialization completion')
        def read_formations(data):
            assert data.read(1) == 1
            formations = []
            for _ in range(data.read(16)):
                name, ugc_id = data.string(), data.string()
                assert data.read(1) == 0 and data.read(64) == 0  # 1.6.5 Persistent and PersistentOrder.
                members = [(data.name(), data.read(32), data.read(32)) for _ in range(data.read(16))]
                formations.append((name, ugc_id, members))
            assert data.pos == data.length
            return formations

        initial_formations = read_formations(next(data for _, name, index, data in initialized
                                                  if name == 'InventoryComponent' and index == rpc['ClientSetCharacterFormations']))
        assert len(initial_formations) == 6
        assert [len(members) for _, _, members in initial_formations] == [4] * 6
        owned_rpc = next(data for _, name, index, data in initialized
                         if name == 'InventoryComponent' and index == rpc['ClientSetCharacterItems'])
        assert owned_rpc.read(1) == 1
        owned = [(owned_rpc.name(), owned_rpc.read(32), owned_rpc.read(32))
                 for _ in range(owned_rpc.read(16))]
        assert owned and initial_formations[0][2][0] == owned[0]
        assert len(owned) == 4 and owned == initial_formations[0][2]
        assert client.properties[4, 'HTPlayerCharacter']['is_controlled_character'] is True
        assert all(item == ('None', 0, 0) for _, _, members in initial_formations[1:]
                   for item in members)
        passed('initial formation state includes six teams, four member slots and matching owned item identities')
        client.rpc(5, rpc['ServerPlayerRename'], Bits().string('Formation-route'))
        assert client.properties[5, 'PlayerState']['str_role_name'] == 'Formation-route'
        before = len(client.rpcs)
        client.rpc(5, rpc['ServerActiveCharacterFormation'], Bits().write(32, 1))
        assert not any(name == 'InventoryComponent' for _, name, _, _ in client.rpcs[before:])
        before = len(client.rpcs)
        slot, serial = owned[0][1:]
        change = Bits().write(32, slot).write(32, serial)
        change.write(1, 1).write(32, 1).write(1, 1).write(32, 0)
        client.rpc(5, rpc['ServerCharacterChangeFormation'], change)
        changed = client.rpcs[before:]
        formation_update = next(data for _, name, index, data in changed
                                if name == 'InventoryComponent' and index == rpc['ClientSetCharacterFormations'])
        updated_formations = read_formations(formation_update)
        assert updated_formations[0][2][0] == owned[0]
        assert updated_formations[1][2][0] == owned[0]
        before = len(client.rpcs)
        client.rpc(5, rpc['ServerActiveCharacterFormation'], Bits().write(32, 1))
        switched = client.rpcs[before:]
        current_index = next(data for _, name, index, data in switched
                             if name == 'InventoryComponent' and index == rpc['ClientSetCurrCharacterFormationIndex'])
        assert current_index.read(1) == 1 and current_index.read(32) == 0
        assert current_index.read(1) == 1 and current_index.read(32) == 1
        assert current_index.pos == current_index.length == 66
        active_items = next(data for _, name, index, data in switched
                            if name == 'InventoryComponent' and index == rpc['ClientSetCharacterItems'])
        assert active_items.read(1) == 1 and active_items.read(16) == 4
        active = [(active_items.name(), active_items.read(32), active_items.read(32)) for _ in range(4)]
        assert active == updated_formations[1][2] and active_items.pos == active_items.length
        equipped_event = next(data for _, name, index, data in switched
                              if name == 'InventoryComponent' and index == rpc['ClientSetCharacterEquipedFormation'])
        assert equipped_event.read(1) == 1 and equipped_event.name() == owned[0][0]
        assert equipped_event.read(1) == 1 and equipped_event.read(32) == 1
        before = len(client.rpcs)
        # Zero is represented by a cleared parameter-presence bit, with no uint32 body.
        client.rpc(5, rpc['ServerActiveCharacterFormation'], Bits(), present=False)
        restored = next(data for _, name, index, data in client.rpcs[before:]
                        if name == 'InventoryComponent' and index == rpc['ClientSetCurrCharacterFormationIndex'])
        assert restored.read(1) == 1 and restored.read(32) == 1
        assert restored.read(1) == 1 and restored.read(32) == 0 and restored.pos == restored.length == 66
        passed('four current slots, equipped events, nonempty activation and cross-team reuse traverse UDP routing')
        container = next(data for _, _, index, data in initialized if index == rpc['ClientPlayerProperties'])
        assert container.read(1) == 1 and container.read(16) == 1 and container.read(2) == 0
        assert container.read(32) == 0 and container.packed() == client.actors[5][0]
        quest = next(data for _, _, index, data in initialized if index == rpc['ClientQuestInfo'])
        assert quest.read(1) == 1 and quest.read(16) == 0
        assert [quest.read(1) for _ in range(5)] == [0] * 5 and quest.pos == quest.length
        passed('initialization uses current RPCs, two Hotta flags and the added quest bool')
        client.rpc(5, rpc['ServerPlayerRename'], Bits().string('Current-profile'))
        assert client.properties[5, 'PlayerState']['str_role_name'] == 'Current-profile'
        before = len(client.rpcs); client.rpc(5, rpc['ServerHeartbeat'])
        assert any(index == rpc['ClientHeartbeatResponse'] for _, _, index, _ in client.rpcs[before:])
        passed('current rename and heartbeat indices update the owning session')
        server.stop(); assert_released(server)
        passed('normal stop releases every listener')
        print(f'[RESULT] Current profile {count} passed; real-client acceptance remains separate; artifacts: {server.directory}')
    finally:
        if client:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
