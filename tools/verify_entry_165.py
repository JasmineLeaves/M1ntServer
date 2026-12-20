"""1.6.5 default native entry round trip on loopback using a temporary account, SQLite file and ports."""
import json
import socket
import struct
import time
import urllib.parse
import urllib.request

import mintserver_wire as wire
from manage_native_accounts import add_account
from mintserver_wire import Bits, ROOT, UdpClient, flat_field, flat_string, sdk_frame, sdk_read
from verify_character_items import read_struct
from verify_map_interaction import decode_records
from verify_mintserver import Server, assert_released
from verify_native_login import authorize_local_account, login_payload


def read_abilities(client, bits):
    assert bits.read(1) == 1
    key, base, deleted, count = [bits.read(32) for _ in range(4)]
    assert key == count == 8 and base == deleted == 0
    for i in range(count):
        assert bits.read(32) == i + 1 and bits.read(1) == 1
        item = client.read_layout(bits, 'GameplayAbilitySpec')
        assert item['handle'] == 10000 + i and item['source_object'] == client.actors[4][0]
        assert item['ability'] in client.exports and item['level'] >= 1
        assert not item['replicated_instances'] and item['gameplay_tags'] == 1
    assert bits.pos == bits.length


def read_inventory(bits, notify_type=3):
    assert bits.read(1) == 1 and bits.packed()
    assert bits.read(1) == 1 and bits.read(7) == notify_type and bits.read(1) == 1
    payload = wire.decode_inventory_payload(bits)
    assert bits.read(1) == 0 and bits.pos == bits.length
    owned = {}
    for _ in range(payload.read(16)):
        key, slot, serial = payload.name(), payload.read(32), payload.read(32)
        assert key not in owned and slot and serial
        assert (payload.read(64), payload.read(32), payload.read(64), payload.read(64)) == (1, 0, 0, 0)
        assert payload.read(16) == 1
        owned[key] = (slot, serial, read_struct(payload, 'CharacterItemNetInfo'))
        assert [payload.read(16) for _ in range(5)] == [0] * 5
        assert (payload.read(64), payload.read(64), payload.read(1), payload.read(32), payload.string()) == (0, 0, 0, 0, '')
    assert payload.pos == payload.length
    return owned


def verify_roster_switch(client, rpc, owned):
    pawns = {}
    weapons = {}
    for channel, (guid, _) in client.actors.items():
        layout = client.actor_layout(channel)
        if layout == 'HTPlayerCharacter':
            props = client.properties[channel, layout]
            pawns[props['item_net_id_solt'], props['item_net_id_serial']] = channel
        elif layout == 'WeaponBase':
            weapons[guid] = client.properties[channel, layout]
    active = 4
    for key in ('1090', '1019'):
        slot, serial, _ = owned[key]
        target = pawns[slot, serial]
        pawn = client.properties[target, 'HTPlayerCharacter']
        guid, archetype = client.actors[target]
        if key == '1090':
            assert client.exports[archetype][0].casefold() == 'default__player_090_elyms_c'
        assert target != active and pawn['hidden'] and not pawn['is_controlled_character']
        weapon = weapons[pawn['current_weapon']]
        assert weapon['hidden'] and weapon['owner_character'] == guid
        before = len(client.rpcs)
        client.rpc(active, rpc['ServerChangeCharacter'], Bits().write(32, slot).write(32, serial).write(1, 1).name(key))
        restart, = [bits for channel, _, index, bits in client.rpcs[before:]
                    if channel == 3 and index == rpc['ClientRestart']]
        assert restart.read(1) == 1 and restart.packed() == guid and restart.pos == restart.length
        assert not pawn['hidden'] and pawn['is_controlled_character'] and not weapon['hidden']
        client.rpc(3, rpc['ServerAcknowledgePossession'], Bits().packed(guid))
        assert pawn['server_ready_flag']
        assert client.properties[active, 'HTPlayerCharacter']['hidden']
        active = target
    assert active == 4


def verify_entry_165():
    release, version, rpc = wire.load_current_profile('Player_019_Mint')
    assert release == '1.6.5'
    server = Server(arguments=('--native-login',))
    accounts = server.directory / 'accounts.json'
    username, password = 'entry-fixture', 'temporary-entry-fixture'
    account = add_account(accounts, username, password, 10001)
    server.config.update(
        ProtocolProfile='native-current', AssetsPath='Resources', DatabaseEnabled=True,
        DatabasePath=str(server.directory / 'players.sqlite3'), NativeAccountsPath=str(accounts),
        NativeAccountAcceptAnyPassword=False, SpawnPosition=[-79551.5, 158422.4, 4939.1])
    http = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    def post(path, fields):
        with http.open(f'http://127.0.0.1:{server.http}' + path, urllib.parse.urlencode(fields).encode(), timeout=5) as response:
            return json.loads(response.read())

    def message(client, name, index):
        return next(data for _, layout, opcode, data in client.rpcs if layout == name and opcode == index)

    def request_inventory(client, expected):
        # First-time serialization of all characters can outlast a single UDP drain under load.
        before = len(client.rpcs)
        client.rpc(3, rpc['ServerRequestActorItems'])
        deadline = time.monotonic() + 2
        while True:
            replies = [bits for ch, layout, index, bits in client.rpcs[before:]
                       if ch == 3 and layout == 'PlayerControllerBase' and index == rpc['ClientInventoryNotifyMessage']]
            if len(replies) >= expected:
                return replies
            if time.monotonic() >= deadline:
                raise AssertionError(f'Expected {expected} character inventory notifications, received {len(replies)}')
            client.drain()

    try:
        server.start()
        saved = server.path.read_bytes()
        for list_path in ('/serverlist_hhtest.json', '/clientRes/CCB1-ServerList/serverlist_hhtest.json', '/clientRes/OBServerList/YHob.json'):
            with http.open(f'http://127.0.0.1:{server.http}{list_path}', timeout=5) as response:
                gateway, = json.loads(response.read())
            assert (gateway['IP'], gateway['Port']) == ('127.0.0.1', server.sdk)
        _, token, _ = authorize_local_account(post, username, password, account)
        print(f'[PASS] {release} HTTP server list and native local account login')
        with socket.create_connection((gateway['IP'], gateway['Port']), timeout=5) as rejected:
            assert sdk_read(rejected)[0] == 1120
            rejected.sendall(sdk_frame(1106, login_payload(account, 'invalid-local-test-token')))
            try:
                sdk_read(rejected)
            except (EOFError, ConnectionResetError):
                pass
            else:
                raise AssertionError('Unauthenticated request received a GameSDK response')
        with socket.create_connection((gateway['IP'], gateway['Port']), timeout=5) as embedded:
            assert sdk_read(embedded)[0] == 1120
            embedded.sendall(sdk_frame(1106, login_payload('embedded-entry-fixture', password, 3, client_version=release)))
            assert sdk_read(embedded)[0] == 1117
        with socket.create_connection((gateway['IP'], gateway['Port']), timeout=5) as sdk:
            opcode, notice = sdk_read(sdk)
            assert opcode == 1120 and flat_string(notice, 0) == '20200704'
            sdk.sendall(sdk_frame(1106, login_payload(account, token, client_version=release)))
            opcode, travel = sdk_read(sdk)
            assert opcode == 1117 and flat_string(travel, 8).endswith('.Player_019_Mint_C')
            assert flat_string(travel, 4) == server.config['AdvertisedGameAddress']
            assert struct.unpack_from('<Q', travel, flat_field(travel, 7))[0] == account
            print(f'[PASS] {release} GameSDK version, authenticated Travel and selected Mint archetype')
            client = UdpClient(server.udp, version, player_state_channel_open=True)
            try:
                client.handshake()
                assert client.control(0, Bits().write(8, 1).write(32, version).string('').write(16, 0))[0][0] == 3
                login = Bits().string('response').string('/Game/test').write(8, 0).string(flat_string(travel, 1)).string('Windows')
                welcome, = client.control(5, login)
                assert welcome[0] == 1 and welcome[1].string() == '/Game/Maps/Map_bigworld/XL_map_bigworld_test'
                client.control(4, Bits().write(32, 100000))
                client.control(9)
                assert set(client.actors) >= {3, 4, 5, 6, 7, 11}
                pawn = client.properties[4, 'HTPlayerCharacter']
                assert not pawn['server_ready_flag'] and client.properties[5, 'PlayerState']['role_id'] == account
                print(f'[PASS] {release} UDP handshake, Welcome, Join and first PlayerState channel')
                read_abilities(client, message(client, 'AbilitySystemComponent', 7))
                ignore_rpc = message(client, 'AbilitySystemComponent', 71)
                assert ignore_rpc.length == 2 and ignore_rpc.read(1) == 1 and ignore_rpc.read(1) == 1
                restart = message(client, 'PlayerControllerBase', rpc['ClientRestart'])
                assert restart.read(1) == 1 and restart.packed() == client.actors[4][0] and restart.pos == restart.length
                client.rpc(3, rpc['ServerAcknowledgePossession'], Bits().packed(client.actors[4][0]))
                assert pawn['server_ready_flag']
                print(f'[PASS] {release} eight ability specs, ClientRestart and acknowledged Mint possession')
                owned = read_inventory(request_inventory(client, 1)[0])
                assert len(owned) == 27 and {'1019', '1090', '1003', '1004'} <= owned.keys()
                assert not ({'1056', '1091', '1999'} & owned.keys())
                assert all(detail['CharacterLevel'] == 1 for _, _, detail in owned.values())
                assert owned['1019'][:2] == (pawn['item_net_id_solt'], pawn['item_net_id_serial'])
                assert owned['1019'][2]['CharacterLevel'] == 1
                opcode, archive = sdk_read(sdk)
                assert opcode == 1649
                role, records = decode_records(archive)
                assert role == account and {'TeleportRecord', 'MiniMapFogRecord'} <= records.keys()
                print(f'[PASS] {release} GameSDK 1649 map records match the Travel role')
                replay = request_inventory(client, 2)
                assert read_inventory(replay[0]) == owned == read_inventory(replay[1], 43)
                state_calls = [index for _, name, index, _ in client.rpcs if name == 'PlayerState']
                assert state_calls.index(rpc['ClientPlayerProperties']) < state_calls.index(rpc['ClientInitialRpcsFinished'])
                props_bits = message(client, 'PlayerState', rpc['ClientPlayerProperties'])
                assert props_bits.read(1) == 1 and props_bits.read(16) == 1 and props_bits.read(2) == 0
                assert props_bits.read(32) == 0 and props_bits.packed() == client.actors[5][0]
                hotta = {}
                for _ in range(props_bits.read(32)):
                    prop_name = props_bits.name()
                    prop_bytes = bytes(props_bits.read(8) for _ in range(props_bits.read(32)))
                    assert props_bits.read(32) == 0
                    hotta[prop_name] = prop_bytes
                assert props_bits.pos == props_bits.length
                finished_bits = Bits(hotta['FinishedGuide'])
                finished_guides = [finished_bits.name() for _ in range(finished_bits.read(16))]
                assert finished_bits.length - finished_bits.pos < 8 and finished_bits.read(finished_bits.length - finished_bits.pos) == 0
                assert {'Guide10041', 'Guide10032'} <= set(finished_guides) and not any(g.startswith(('//', '---')) for g in finished_guides)
                assert 'TeachTest' not in finished_guides
                trig_bits = Bits(hotta['TrigGuide'])
                assert trig_bits.read(16) == 0 and trig_bits.pos == trig_bits.length
                print(f'[PASS] {release} inventory registration (3), reload (43) and PlayerState initialization (FinishedGuide={len(finished_guides)})')
                move = Bits().write(3, 0).write(7, 1).write(3, 0)
                move.write(32, struct.unpack('<I', struct.pack('<f', 1.0))[0])
                move.write(7, 1).write(3, 0).write(7, 0)
                x, y, z = client.spawn_positions[4]
                for component in (x + 1, y, z):
                    move.write(32, struct.unpack('<I', struct.pack('<f', component))[0])
                move.write(3, 0).write(3, 0).write(1, 0).write(3, 0)
                client.rpc(4, rpc['ServerMovePacked'], Bits().packed(move.length).append(move))
                ack = message(client, 'HTPlayerCharacter', rpc['ClientMoveResponsePacked'])
                assert ack.read(1) == 1 and ack.packed() == 33 and ack.read(1) == 1
                assert ack.read(32) == 0x3f800000 and ack.pos == ack.length
                print(f'[PASS] {release} first movement acknowledged after possession')
                verify_roster_switch(client, rpc, owned)
                print(f'[PASS] {release} Mint -> Elyms -> Mint, weapon ownership and possession')
            finally:
                client.close()
        server.stop()
        assert_released(server)
        assert server.path.read_bytes() == saved
        print('[PASS] graceful stop and original configuration preserved')
    finally:
        server.stop()


def main():
    verify_entry_165()


if __name__ == '__main__':
    main()
