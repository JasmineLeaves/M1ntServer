"""Independent, temporary HTTP -> native SDK -> UDP regression; never runs a game client."""
import base64
import json
from pathlib import Path
import socket
import sqlite3
import subprocess
import struct
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from manage_native_accounts import add_account, add_sqlite_account
from verify_mintserver import Server, assert_released


def login_payload(user_id, token, login_type=2, *, client_version='native-test'):
    fields = [client_version, str(user_id), token, login_type, '', '', '', '', '', '', '', '', '', 'Windows', 0, 0, 0, '']
    data = bytearray(struct.pack('<IHH18HI', 44, 40, 76, *range(4, 76, 4), 40) + bytes(72))
    for index, value in enumerate(fields):
        position = 48 + index * 4
        if isinstance(value, int):
            struct.pack_into('<I', data, position, value)
        else:
            data += bytes((-len(data)) % 4)
            struct.pack_into('<I', data, position, len(data) - position)
            encoded = value.encode('utf-8')
            data += struct.pack('<I', len(encoded)) + encoded + b'\0'
    return bytes(data)


def authorize_local_account(post, account_name, password, account_id):
    initialized = post('/sso/api/getLoginData', {'service': 'passport', 'username': account_name, 'timestamp': '0', 'sign': 'synthetic'})
    assert initialized['code'] == 0 and 'result' in initialized
    key = serialization.load_der_public_key(base64.b64decode(initialized['result']['publicKey']))
    encoded = base64.b64encode(key.encrypt(password.encode(), padding.PKCS1v15())).decode()
    logged_in = post('/sso/api/login', {'service': 'passport', 'username': account_name, 'password': encoded,
                                       'clientId': 'synthetic', 'timestamp': '0', 'sign': 'synthetic'})
    assert logged_in['code'] == 0 and logged_in['result']['userId'] == account_id
    assert isinstance(logged_in['result']['userId'], int)
    code = logged_in['result']['authCode']
    exchanged = post('/openApi/third/pwNativeLogin', {'thirdId': str(account_id), 'code': code, 'sign': 'synthetic'})
    assert exchanged['code'] == 0 and exchanged['result']['userId'] == account_id
    return code, exchanged['result']['token'], key


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] not in (None, 'player_033_adler'):
            continue
        wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
            field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
            if not field['reference_custom_index']})
    server = Server()
    account_path = server.directory / 'accounts.json'
    template_path = server.directory / 'native-server-list.json'
    username, password = 'native-regression', 'Native-test-password-123'
    user_id = add_account(account_path, username, password, 10001)
    add_account(account_path, 'second-regression', password, 10002)
    template = [{'IP': '192.0.2.30', 'Port': 45231, 'SessionName': 'Source fixture', 'ClusterId': 'fixture',
                 'BuildId': 0, 'MinorBuildId': 100, 'DistrictId': '42', 'PerserveDetail': '', 'TestMode': 0,
                 'opaque_metadata': {'preserve': [1, 2, 3]}}]
    template_path.write_text(json.dumps(template), encoding='utf-8')
    account_bytes, template_bytes = account_path.read_bytes(), template_path.read_bytes()
    server.config.update(ProtocolProfile='current', PlayerCharacter='player_033_adler', NativeLoginEnabled=True, NativeAccountLoginEnabled=False,
                         NativeAccountsPath=str(account_path), NativeServerListPath=str(template_path),
                         DatabaseEnabled=True, DatabasePath=str(server.directory / 'players.sqlite3'))
    http = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    count = 0
    sdk = udp = pending_body = None
    other_clients = []

    def passed(name):
        nonlocal count
        count += 1
        print('[PASS] Native login ' + name, flush=True)

    def post(path, fields, content_type='application/x-www-form-urlencoded'):
        data = urllib.parse.urlencode(fields).encode() if content_type == 'application/x-www-form-urlencoded' else json.dumps(fields).encode()
        request = urllib.request.Request(f'http://127.0.0.1:{server.http}' + path, data=data,
                                         headers={'Content-Type': content_type}, method='POST')
        with http.open(request, timeout=5) as response:
            assert response.headers.get_content_type() == 'application/json'
            assert response.headers.get('Cache-Control') == 'no-store'
            return json.loads(response.read())

    def authorize(account_name=username, account_id=user_id):
        return authorize_local_account(post, account_name, password, account_id)

    def rejected_sdk(identity, token, login_type=2):
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as candidate:
            candidate.settimeout(2)
            assert sdk_read(candidate)[0] == 1120
            candidate.sendall(sdk_frame(1106, login_payload(identity, token, login_type)))
            try:
                sdk_read(candidate)
            except (EOFError, ConnectionResetError):
                return
            raise AssertionError('Unauthenticated SDK login received a packet instead of closing')

    try:
        server.start()
        runtime_config = server.path.read_bytes()
        passed('starts all services using synthetic credentials, a native template and independent ports')
        with http.open(f'http://127.0.0.1:{server.http}/serverlist_hhtest.json?source=native', timeout=2) as response:
            listing = json.loads(response.read())
        expected = json.loads(template_bytes)
        expected[0].update(IP='127.0.0.1', Port=server.sdk, SessionName='MintServer')
        assert listing == expected
        passed('native template changes only IP, Port and SessionName; opaque metadata is preserved')
        code, token, key = authorize()
        passed('form-urlencoded initialization, RSA password login and authorization-code exchange produce a local user/token')
        assert post('/openApi/third/pwNativeLogin', {'thirdId': str(user_id), 'code': code})['code'] != 0
        wrong = base64.b64encode(key.encrypt(b'wrong-password', padding.PKCS1v15())).decode()
        assert post('/sso/api/login', {'service': 'passport', 'username': username, 'password': wrong})['code'] != 0
        assert post('/sso/api/login', {'service': 'passport', 'username': username, 'password': 'bad-base64'})['code'] != 0
        passed('incorrect passwords/ciphertexts and reused codes do not issue successful credentials')
        rejected_sdk(user_id, 'bad-token')
        rejected_sdk(10002, token)
        rejected_sdk(user_id, token, 3)
        passed('SSO-only GameSDK rejects unknown tokens, another user and embedded account login')
        sdk = socket.create_connection((listing[0]['IP'], listing[0]['Port']), timeout=2)
        sdk.settimeout(2)
        assert sdk_read(sdk)[0] == 1120
        frame = sdk_frame(1106, login_payload(user_id, token))
        sdk.sendall(frame[:7]); sdk.sendall(frame[7:])
        opcode, travel = sdk_read(sdk)
        assert opcode == 1117 and flat_string(travel, 4) == server.config['AdvertisedGameAddress']
        assert flat_string(travel, 8).endswith('player_033_adler_C')
        passed('authenticated type-2 login survives TCP fragmentation and returns the configured UDP Travel')
        # Observed Local NetworkVersion input; this is still an independent test client.
        udp = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True)
        udp.handshake()
        controls = udp.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))
        assert controls[0][0] == 3
        controls = udp.control(5, Bits().string('response').string('/Game/test').write(8, 0).string(flat_string(travel, 1)).string('Windows'))
        assert controls[0][0] == 1
        udp.control(4, Bits().write(32, 100000)); udp.control(9)
        assert set(udp.actors) == {3, 4, 5, 6, 7, 11}
        udp.rpc(3, 69, Bits().packed(udp.actors[4][0]))
        assert udp.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
        passed('Travel reaches UDP handshake, Welcome, current actor initialization and possession in the decoder')
        assert udp.properties[5, 'PlayerState']['role_id'] == user_id
        udp.rpc(5, 711, Bits().string('Durable-native-player'))
        with sqlite3.connect(server.config['DatabasePath']) as database:
            saved = json.loads(database.execute('SELECT data_json FROM players WHERE account_id=?', (user_id,)).fetchone()[0])
            assert saved['name'] == 'Durable-native-player'
            assert database.execute('SELECT count(*) FROM characters WHERE account_id=?', (user_id,)).fetchone()[0] == 1
            assert database.execute('SELECT count(*) FROM weapons WHERE account_id=?', (user_id,)).fetchone()[0] == 1
        passed('UDP rename commits immediately to the correct account with durable character and weapon records')
        def enter_uid(unique):
            candidate = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True)
            other_clients.append(candidate)
            candidate.handshake()
            assert candidate.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))[0][0] == 3
            accepted = candidate.control(5, Bits().string('response').string('/Game/test').write(8, 0).string(unique).string('Windows'))
            return candidate, accepted
        _, rejected = enter_uid('9_1337')
        assert rejected == []
        _, reused = enter_uid(flat_string(travel, 1))
        assert reused == []
        _, second_token, _ = authorize('second-regression', 10002)
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as second_sdk:
            assert sdk_read(second_sdk)[0] == 1120
            second_sdk.sendall(sdk_frame(1106, login_payload(10002, second_token)))
            opcode, second_travel = sdk_read(second_sdk)
            assert opcode == 1117
        second_player, accepted = enter_uid(flat_string(second_travel, 1))
        assert accepted[0][0] == 1
        second_player.control(4, Bits().write(32, 100000)); second_player.control(9)
        assert second_player.properties[5, 'PlayerState']['role_id'] == 10002
        with sqlite3.connect(server.config['DatabasePath']) as database:
            second_name = json.loads(database.execute('SELECT data_json FROM players WHERE account_id=?', (10002,)).fetchone()[0])['name']
        assert second_name != 'Durable-native-player'
        assert second_player.properties[5, 'PlayerState']['str_role_name'] == second_name
        assert udp.properties[5, 'PlayerState']['str_role_name'] == 'Durable-native-player'
        passed('unapproved or reused UDP identities cannot load saves, and two authenticated accounts stay isolated')
        added_id = add_sqlite_account(server.config['DatabasePath'], 'tool-created', password, 10003)
        _, added_token, _ = authorize('tool-created', added_id)
        def database_tool(*arguments):
            return subprocess.run([sys.executable, str(ROOT / 'tools/manage_database.py'), '--database', server.config['DatabasePath'], *arguments],
                                  capture_output=True, text=True, timeout=15)
        assert database_tool('check').returncode == 0
        backup = server.directory / 'online-backup.sqlite3'
        assert database_tool('backup', str(backup)).returncode == 0
        with sqlite3.connect(backup) as copy:
            assert json.loads(copy.execute('SELECT data_json FROM players WHERE account_id=?', (user_id,)).fetchone()[0])['name'] == 'Durable-native-player'
        backup_bytes = backup.read_bytes()
        assert database_tool('backup', str(backup)).returncode != 0 and backup.read_bytes() == backup_bytes
        assert database_tool('revoke-session', str(added_id)).returncode == 0
        rejected_sdk(added_id, added_token)
        passed('account tool is live, online backup includes WAL and refuses overwrite, and explicit revocation is effective')
        for path, method, expected_status in [('/sso/api/getLoginData', 'GET', 405), ('/sso/api/register', 'POST', 404)]:
            try:
                http.open(urllib.request.Request(f'http://127.0.0.1:{server.http}' + path, method=method), timeout=2)
                raise AssertionError('Unsupported native route returned success')
            except urllib.error.HTTPError as error:
                assert error.code == expected_status
        duplicate = urllib.request.Request(f'http://127.0.0.1:{server.http}/sso/api/login',
                                            data=b'username=a&username=b&service=passport',
                                            headers={'Content-Type': 'application/x-www-form-urlencoded'})
        try:
            http.open(duplicate, timeout=2)
            raise AssertionError('Duplicate identity field accepted')
        except urllib.error.HTTPError as error:
            assert error.code == 400
        passed('unsupported methods/routes and duplicated identity fields fail closed')
        sdk.close(); sdk = None
        udp.sock.close(); udp = None
        server.stop(); assert_released(server)
        server.start()
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as restored_sdk:
            assert sdk_read(restored_sdk)[0] == 1120
            restored_sdk.sendall(sdk_frame(1106, login_payload(user_id, token)))
            opcode, restored_travel = sdk_read(restored_sdk)
            assert opcode == 1117
        udp = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True)
        udp.handshake()
        assert udp.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))[0][0] == 3
        assert udp.control(5, Bits().string('response').string('/Game/test').write(8, 0).string(flat_string(restored_travel, 1)).string('Windows'))[0][0] == 1
        udp.control(4, Bits().write(32, 100000)); udp.control(9)
        assert udp.properties[5, 'PlayerState']['str_role_name'] == 'Durable-native-player'
        _, fresh_token, _ = authorize()
        assert fresh_token != token
        rejected_sdk(user_id, token)
        passed('cold restart preserves the permanent token and saved name; fresh login explicitly rotates the token')
        pending_body = socket.create_connection(('127.0.0.1', server.http), timeout=2)
        pending_body.sendall((f'POST /sso/api/login HTTP/1.1\r\nHost: 127.0.0.1:{server.http}\r\n'
                              'Content-Type: application/x-www-form-urlencoded\r\nContent-Length: 999\r\n\r\nusername=slow').encode())
        time.sleep(0.05)
        server.stop(); assert_released(server)
        pending_body.close(); pending_body = None
        assert account_path.read_bytes() == account_bytes and template_path.read_bytes() == template_bytes
        assert server.path.read_bytes() == runtime_config
        log = (server.directory / 'server.log').read_text(encoding='utf-8')
        assert password not in log and token not in log and code not in log
        passed('normal stop cancels an incomplete authentication body; credentials/templates remain unchanged and unlogged')
        print(f'[RESULT] Native login {count} checks passed; no Fiddler or game client was used; artifacts: {server.directory}')
    finally:
        if sdk is not None:
            sdk.close()
        if udp is not None:
            udp.sock.close()
        if pending_body is not None:
            pending_body.close()
        for candidate in other_clients:
            candidate.sock.close()
        server.stop()


if __name__ == '__main__':
    main()
