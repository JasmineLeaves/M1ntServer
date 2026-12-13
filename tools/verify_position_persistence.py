"""Synthetic SDK/UDP movement -> SQLite -> reconnect checks with temporary accounts and ports."""
import base64
import json
import socket
import sqlite3
import time
import urllib.parse
import urllib.request

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from manage_native_accounts import add_account
from verify_map_teleport import move
from verify_mintserver import Server, assert_released
from verify_native_login import login_payload


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'player_033_adler'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})
    server = Server()
    account_path = server.directory / 'accounts.json'
    template_path = server.directory / 'server-list.json'
    password = 'Position-test-password-123'
    account_id = add_account(account_path, 'position-regression', password, 10001)
    template_path.write_text(json.dumps([{'IP': '192.0.2.1', 'Port': 30031, 'SessionName': 'fixture'}]), encoding='utf-8')
    server.config.update(ProtocolProfile='current', PlayerCharacter='player_033_adler', NativeLoginEnabled=True,
                         NativeAccountsPath=str(account_path), NativeServerListPath=str(template_path),
                         NativeSdkCredentialsPath=str(server.directory / 'unused-sdk-bindings'),
                         DatabaseEnabled=True, DatabasePath=str(server.directory / 'players.sqlite3'),
                         SessionIdleSeconds=8)
    http = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    client = None
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] Position ' + message, flush=True)

    def post(path, fields):
        request = urllib.request.Request(f'http://127.0.0.1:{server.http}' + path,
                                         data=urllib.parse.urlencode(fields).encode())
        with http.open(request, timeout=5) as response:
            return json.loads(response.read())

    def authorize():
        initialized = post('/sso/api/getLoginData', {'username': 'position-regression', 'service': 'passport'})
        key = serialization.load_der_public_key(base64.b64decode(initialized['result']['publicKey']))
        encrypted = base64.b64encode(key.encrypt(password.encode(), padding.PKCS1v15())).decode()
        logged_in = post('/sso/api/login', {'username': 'position-regression', 'password': encrypted, 'service': 'passport'})
        exchanged = post('/openApi/third/pwNativeLogin', {'thirdId': str(account_id), 'code': logged_in['result']['authCode']})
        return exchanged['result']['token']

    def connect(token, expected_spawn):
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=3) as sdk:
            assert sdk_read(sdk)[0] == 1120
            sdk.sendall(sdk_frame(1106, login_payload(account_id, token)))
            message, travel = sdk_read(sdk)
            assert message == 1117
        candidate = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True,
                              expected_spawn=expected_spawn)
        try:
            candidate.handshake()
            assert candidate.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))[0][0] == 3
            assert candidate.control(5, Bits().string('response').string('/Game/test').write(8, 0)
                                     .string(flat_string(travel, 1)).string('Windows'))[0][0] == 1
            candidate.control(4, Bits().write(32, 100000))
            candidate.control(9)
            candidate.rpc(3, 69, Bits().packed(candidate.actors[4][0]))
            assert candidate.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
            assert candidate.spawn_positions[3] == candidate.spawn_positions[4]
            return candidate
        except BaseException:
            candidate.close()
            raise

    def saved():
        with sqlite3.connect(server.config['DatabasePath']) as database:
            row = database.execute('SELECT data_json FROM players WHERE account_id=?', (account_id,)).fetchone()
            return json.loads(row[0])

    def wait_for(predicate, seconds):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            if predicate():
                return True
            time.sleep(0.05)
        return False

    try:
        server.start()
        token = authorize()
        client = connect(token, (-79551.5, 158422.4, 4939.1))
        first = (1234.25, -2345.5, 3456.75)
        client.rpc(4, 42, move(1, first))
        client.rpc(4, 42, move(0.5, (1, 2, 3)))
        check(wait_for(lambda: tuple(saved()['position']) == first, 6),
              'periodic checkpoint saves the final accepted move while no further packets arrive')
        check(saved()['positionMap'] == '/Game/Maps/Map_bigworld/XL_map_bigworld_test',
              'map and coordinates are saved together')
        second = (4567.25, -5678.5, 6789.75)
        client.rpc(4, 42, move(2, second))
        check(tuple(saved()['position']) == first, 'moves within the checkpoint interval do not write every packet')
        disconnected_at = time.monotonic()
        client.close()
        client = None
        check(wait_for(lambda: tuple(saved()['position']) == second, 6), 'walking after the first checkpoint saves the newest position')
        # The last UDP packet predates the checkpoint by up to five seconds; wait until
        # the full configured idle interval has elapsed before requesting another admission.
        time.sleep(max(0, disconnected_at + server.config['SessionIdleSeconds'] + 0.25 - time.monotonic()))
        client = connect(token, second)
        check(all(abs(actual - expected) <= 0.050001 for actual, expected in zip(client.spawn_positions[4], second)),
              'reconnecting the same account restores the walking position within spawn quantization')
        final = (7890.25, -8901.5, 9012.75)
        client.rpc(4, 42, move(1, final))
        check(tuple(saved()['position']) == second, 'last movement is still pending before normal shutdown')
        server.stop()
        assert_released(server)
        client.close()
        client = None
        check(tuple(saved()['position']) == final, 'normal server shutdown flushes movement before the interval elapses')
        server.start()
        client = connect(token, final)
        check(all(abs(actual - expected) <= 0.050001 for actual, expected in zip(client.spawn_positions[4], final)),
              'a cold server restart restores the controller and pawn position within spawn quantization')
        departed = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True)
        try:
            departed.handshake()
        finally:
            departed.close()
        server.process.stdin.write(b'/maps\n')
        server.process.stdin.flush()
        time.sleep(0.2)
        client.rpc(4, 42, move(1, final))
        check(any(channel == 4 and index == 33 for channel, _, index, _ in client.rpcs),
              'a departed UDP peer cannot stop movement acknowledgements for another session')
        server.stop()
        assert_released(server)
        print(f'[RESULT] Position SDK/UDP {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
