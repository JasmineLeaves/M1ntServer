"""Check per-account UI unlock delivery and persistence over isolated SDK/UDP."""
import json
import os
from pathlib import Path
import socket
import sqlite3

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import NETWORK_VERSION, Server, assert_released
from verify_symphonic import login_payload


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})

    server = Server()
    database_path = server.directory / 'players.sqlite3'
    server.config.update(DatabaseEnabled=True, DatabasePath=str(database_path))
    if assets := os.environ.get('MINTSERVER_TEST_ASSETS'):
        server.config['AssetsPath'] = str(Path(assets).resolve())
    assets = Path(server.config['AssetsPath'])
    table = Path('DataAssets/DataAssetSet/FunctionUnlock/FunctionUnlockDataTable')
    dump = assets / 'data' / table.with_suffix('.jsonl')
    if dump.is_file():
        rows = [json.loads(line)['values'] for line in dump.read_text(encoding='utf-8-sig').splitlines()[1:]]
    else:
        rows = list(json.loads((assets / table.with_suffix('.json')).read_text(encoding='utf-8'))[0]['Rows'].values())
    unlocked = [row['ID'] for row in rows]
    notifications = list(dict.fromkeys(id for id in unlocked if id.casefold() != 'none'))
    assert 'ditu' in notifications and (not dump.is_file() or 'CityTycoon' in notifications)

    def connect(identity):
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=3) as sdk:
            assert sdk_read(sdk)[0] == 1120
            sdk.sendall(sdk_frame(1106, login_payload(identity)))
            message, travel = sdk_read(sdk)
            assert message == 1117
        client = UdpClient(server.udp, NETWORK_VERSION, player_state_channel_open=True)
        try:
            client.handshake()
            hello = Bits().write(8, 1).write(32, NETWORK_VERSION).string('').write(16, 0)
            assert client.control(0, hello)[0][0] == 3
            login = Bits().string('response').string('/Game/test').write(8, 0).string(flat_string(travel, 1)).string('Windows')
            assert client.control(5, login)[0][0] == 1
            client.control(4, Bits().write(32, 100000))
            client.control(9)
            return client
        except BaseException:
            client.close()
            raise

    def initialize(client, expected_events):
        before = len(client.rpcs)
        client.rpc(3, 208)
        state = [(index, body) for channel, name, index, body in client.rpcs[before:]
                 if channel == 5 and name == 'PlayerState']
        finish = max(i for i, (index, _) in enumerate(state) if index == 167)
        assert {index for index, _ in state[finish + 1:]}.issubset({313, 450, 162, 463, 465})
        state = state[:finish + 1]
        received = []
        for index, event in state:
            if index == 300:
                assert event.read(1) == 1
                received.append(event.name())
                assert event.pos == event.length
        assert received == expected_events, received
        if dump.is_file():
            switches = next(data for index, data in state if index == 190)
            assert switches.read(1) == 1
            ids = {switches.read(32): switches.read(32) for _ in range(switches.read(16))}
            assert ids.get(33) == 1 and switches.pos == switches.length

        properties = next(data for index, data in state if index == 486)
        assert properties.read(1) == 1 and properties.read(16) == 1 and properties.read(2) == 0
        assert properties.read(32) == 0 and properties.packed() == client.actors[5][0]
        for _ in range(properties.read(32)):
            name = properties.name()
            value = Bits(bytes(properties.read(8) for _ in range(properties.read(32))))
            assert properties.read(32) == 0
            if name == 'FunctionUnlockArray':
                assert [value.name() for _ in range(value.read(16))] == unlocked
                return
        raise AssertionError('FunctionUnlockArray was missing')

    def saved_notices():
        with sqlite3.connect(database_path) as database:
            return [json.loads(row[0]) for row in database.execute(
                'SELECT data_json FROM player_features WHERE feature_key = ?', ('uiUnlockNotifications',))]

    def acknowledge_only_last_packet(client):
        packet = client.header().write(32, (client.out_seq << 18) | (client.acked << 4) | 1)
        packet.write(32, 1).write(32, 0).write(1, 0)
        client.sock.send(packet.terminated(double=True))
        client.out_seq = (client.out_seq + 1) & 16383
        client.drain()

    client = None
    try:
        server.start()
        client = connect('first-ui-account')
        initialize(client, notifications)
        assert saved_notices() == []
        acknowledge_only_last_packet(client)
        assert saved_notices() == []
        client.control(23, Bits().string('reconnect after missing ACK'))
        client.close(); client = None
        print('[PASS] First entry gets all states and notices; a missing fragment ACK does not mark them delivered.')

        client = connect('first-ui-account')
        initialize(client, notifications)
        initialize(client, [])  # The second request also acknowledges the complete first batch.
        assert saved_notices() == [sorted(notifications)]
        client.control(23, Bits().string('reconnect after delivery'))
        client.close(); client = None
        print('[PASS] Incomplete delivery retries on reconnect; complete delivery persists and same-session requests are silent.')

        client = connect('first-ui-account')
        initialize(client, [])
        client.close(); client = None
        server.stop()
        assert_released(server)
        server.start()
        client = connect('first-ui-account')
        initialize(client, [])
        client.close(); client = None
        print('[PASS] The same account receives the full unlock state and no unlock events on reconnect and cold restart.')

        client = connect('another-ui-account')
        initialize(client, notifications)
        print(f'[PASS] A different account still receives all {len(notifications)} first-entry events.')
        print(f'[RESULT] UI unlock notification regression passed. Artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
