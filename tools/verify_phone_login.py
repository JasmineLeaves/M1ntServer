"""Temporary phone password registration -> SDK -> UDP regression; no game or SMS requests."""
import base64
import json
import socket
import sqlite3
import time
import urllib.error
import urllib.parse
import urllib.request

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding
from cryptography.hazmat.primitives.ciphers import Cipher, algorithms, modes
from cryptography.hazmat.primitives import padding as symmetric_padding

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released
from verify_native_login import login_payload


def opaque_query(value):
    # Synthetic bridge key only. The server intentionally does not need this key.
    pad = symmetric_padding.PKCS7(128).padder()
    raw = pad.update(value.encode()) + pad.finalize()
    encryptor = Cipher(algorithms.AES(b'Local-test-key16'), modes.ECB()).encryptor()
    return base64.b64encode(encryptor.update(raw) + encryptor.finalize()).decode()


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] not in (None, 'player_033_adler'):
            continue
        wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
            field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
            if not field['reference_custom_index']})
    server = Server()
    account_file = server.directory / 'phones.json'
    unused_sso = server.directory / 'unused-sso.json'
    template = server.directory / 'list.json'
    template.write_text(json.dumps([{'IP': '192.0.2.1', 'Port': 30031, 'SessionName': 'fixture', 'opaque': 42}]), encoding='utf-8')
    original_template = template.read_bytes()
    server.config.update(ProtocolProfile='native-current', PlayerCharacter='player_033_adler', NativeLoginEnabled=True,
                         NativePhoneLoginEnabled=True, NativePhoneAutoRegister=True, NativePhoneAccountsPath=str(account_file),
                         NativeAccountsPath=str(unused_sso), NativeServerListPath=str(template),
                         NativeSdkCredentialsPath=str(server.directory / 'unused-sdk-bindings'),
                         DatabaseEnabled=True, DatabasePath=str(server.directory / 'players.sqlite3'))
    http = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    count = 0
    sdk = udp = slow = None
    password = 'Local-phone-password-123'

    def passed(message):
        nonlocal count
        count += 1
        print('[PASS] Phone login ' + message, flush=True)

    def post(path, fields):
        request = urllib.request.Request(f'http://127.0.0.1:{server.http}' + path,
            data=urllib.parse.urlencode(fields).encode(), headers={'Content-Type': 'application/x-www-form-urlencoded'})
        with http.open(request, timeout=5) as response:
            assert response.headers.get_content_type() == 'application/json' and response.headers.get('Cache-Control') == 'no-store'
            return json.loads(response.read())

    def new_key():
        result = post('/c/api/config/getV2', {'appId': 'synthetic'})
        assert result['code'] == 0 and result['result']['loginTypes'] == [7]
        return serialization.load_der_public_key(base64.b64decode(result['result']['clientPublicKey']))

    def login(phone, plain, key, country='086'):
        encoded = base64.b64encode(key.encrypt(plain.encode(), padding.PKCS1v15())).decode()
        return post('/c/api/phone/login/password', {'countryCode': country, 'phoneNumber': phone, 'password': encoded})

    def rejects_sdk(uid, token):
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as candidate:
            candidate.settimeout(2); assert sdk_read(candidate)[0] == 1120
            candidate.sendall(sdk_frame(1106, login_payload(uid, token)))
            try: sdk_read(candidate)
            except (EOFError, ConnectionResetError): return
            raise AssertionError('Invalid local token was accepted')

    def account_rows():
        with sqlite3.connect(server.config['DatabasePath']) as database:
            return database.execute("SELECT user_id,identity,salt,password_hash,iterations FROM accounts WHERE kind='phone' ORDER BY user_id").fetchall()

    try:
        server.start()
        config_bytes = server.path.read_bytes()
        assert not account_file.exists() and not unused_sso.exists()
        passed('starts without pre-created SSO or phone accounts')
        key = new_key()
        hint = post('/c/api/phone/password/exist', {'countryCode': opaque_query('086'), 'phoneNumber': opaque_query('13000000000')})
        assert hint == {'code': 0, 'message': '', 'result': {'exist': 1}} and type(hint['result']['exist']) is int
        assert not account_file.exists()
        passed('encrypted Next query returns integer 1 without registering or issuing credentials')
        first = login('13000000000', password, key)
        assert first['code'] == 0 and first['result']['isNewCreate'] == 1 and first['result']['loginType'] == 7
        uid, token = first['result']['uid'], first['result']['token']
        assert isinstance(uid, str) and isinstance(token, str) and not account_file.exists()
        created_rows = account_rows()
        assert len(created_rows) == 1 and password not in str(created_rows) and token not in str(created_rows)
        passed('first valid phone password registers a salted hash and returns Global uid/token')
        wrong = login('13000000000', 'wrong-password', key, '86')
        assert wrong['code'] != 0 and account_rows() == created_rows
        known = login('13000000000', password, key, '86')
        assert known['code'] == 0 and known['result']['uid'] == uid and known['result']['isNewCreate'] == 0
        assert account_rows() == created_rows
        token = known['result']['token']
        passed('existing phone validates the original password and preserves its SQLite password hash')
        invalid = post('/c/api/phone/login/password', {'countryCode': '86', 'phoneNumber': '13000000001', 'password': 'invalid'})
        assert invalid['code'] != 0 and len(account_rows()) == 1
        passed('malformed password cannot create another phone')
        rejects_sdk(uid, 'invalid-token')
        sdk = socket.create_connection(('127.0.0.1', server.sdk), timeout=2); sdk.settimeout(2)
        assert sdk_read(sdk)[0] == 1120
        frame = sdk_frame(1106, login_payload(uid, token)); sdk.sendall(frame[:9]); sdk.sendall(frame[9:])
        message, travel = sdk_read(sdk)
        assert message == 1117 and flat_string(travel, 4) == server.config['AdvertisedGameAddress']
        passed('phone-issued token passes SDK type-2 login and fragmented TCP Travel')
        udp = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True); udp.handshake()
        assert udp.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))[0][0] == 3
        assert udp.control(5, Bits().string('response').string('/Game/test').write(8, 0).string(flat_string(travel, 1)).string('Windows'))[0][0] == 1
        udp.control(4, Bits().write(32, 100000)); udp.control(9)
        udp.rpc(3, 69, Bits().packed(udp.actors[4][0]))
        assert udp.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
        passed('phone login reaches UDP actors and possession in the independent decoder')
        sdk.close(); sdk = None; udp.sock.close(); udp = None
        server.stop(); assert_released(server)
        server.start()
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as restored_sdk:
            assert sdk_read(restored_sdk)[0] == 1120
            restored_sdk.sendall(sdk_frame(1106, login_payload(uid, token)))
            assert sdk_read(restored_sdk)[0] == 1117
        restored = login('13000000000', password, new_key())
        assert restored['code'] == 0 and restored['result']['uid'] == uid and restored['result']['isNewCreate'] == 0
        assert account_rows() == created_rows and not account_file.exists()
        rejects_sdk(uid, token)
        passed('restart keeps the phone/password identity and permanent token; fresh login rotates the token')
        try:
            post('/c/api/phone/get/sms/captcha', {'phoneNumber': '13000000000'})
            raise AssertionError('SMS endpoint unexpectedly succeeded')
        except urllib.error.HTTPError as error: assert error.code == 404
        passed('SMS remains unsupported and is never sent')
        slow = socket.create_connection(('127.0.0.1', server.http), timeout=2)
        slow.sendall((f'POST /c/api/phone/login/password HTTP/1.1\r\nHost: 127.0.0.1:{server.http}\r\n'
                      'Content-Type: application/x-www-form-urlencoded\r\nContent-Length: 999\r\n\r\nphoneNumber=slow').encode())
        time.sleep(0.05); server.stop(); assert_released(server); slow.close(); slow = None
        assert server.path.read_bytes() == config_bytes and template.read_bytes() == original_template
        log = (server.directory / 'server.log').read_text(encoding='utf-8')
        assert password not in log and token not in log and '13000000000' not in log
        passed('normal stop cancels incomplete phone bodies and preserves configuration/template/privacy')
        print(f'[RESULT] Phone login {count} checks passed; no Fiddler/game/SMS service used; artifacts: {server.directory}')
    finally:
        if sdk is not None: sdk.close()
        if udp is not None: udp.sock.close()
        if slow is not None: slow.close()
        server.stop()


if __name__ == '__main__':
    main()
