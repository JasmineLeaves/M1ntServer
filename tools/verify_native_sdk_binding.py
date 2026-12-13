"""Exercise owner-approved SDK credential binding with synthetic tokens on isolated ports."""
import json
import os
from pathlib import Path
import socket
import subprocess

from mintserver_wire import sdk_frame, sdk_read
from manage_native_accounts import add_account
from verify_mintserver import Server, assert_released
from verify_native_login import login_payload


class BindingServer(Server):
    enroll = True

    def launch(self):
        self.path.write_text(json.dumps(self.config), encoding='utf-8')
        self.output = (self.directory / 'server.log').open('ab')
        args = [str(self.binary), '--native-login', '--mintserver-config', str(self.path)]
        if self.enroll:
            args += ['--enroll-native-account', '179774990']
        self.process = subprocess.Popen(args, cwd=self.directory, stdin=subprocess.PIPE,
                                        stdout=self.output, stderr=subprocess.STDOUT,
                                        creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))


def main():
    server = BindingServer()
    accounts = server.directory / 'accounts.json'
    template = server.directory / 'template.json'
    credentials = server.directory / 'sdk-credentials'
    add_account(accounts, 'synthetic-local', 'Synthetic-password-123', 10001)
    template.write_text('[{"IP":"127.0.0.1","Port":30031,"SessionName":"synthetic"}]', encoding='utf-8')
    server.config.update(NativeLoginEnabled=True, ProtocolProfile='native-current', PlayerCharacter='player_033_adler',
                         NativeAccountsPath=str(accounts), NativeServerListPath=str(template), NativeSdkCredentialsPath=str(credentials))
    original_accounts = accounts.read_bytes()
    token = 'synthetic-approved-token-' + 'x' * 48
    wrong = 'synthetic-unapproved-token-' + 'y' * 48
    path = credentials / '179774990.json'
    count = 0

    def check(name):
        nonlocal count
        count += 1
        print('[PASS] SDK binding ' + name, flush=True)

    def login(user_id, value, expected=True):
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as connection:
            connection.settimeout(2)
            assert sdk_read(connection)[0] == 1120
            connection.sendall(sdk_frame(1106, login_payload(user_id, value)))
            if expected:
                assert sdk_read(connection)[0] == 1117
            else:
                try:
                    sdk_read(connection)
                except (EOFError, ConnectionResetError):
                    return
                raise AssertionError('Unapproved credential received a response')

    try:
        server.start()
        login('179774991', token, False)
        assert not path.exists()
        check('another user is rejected before enrollment')
        login('179774990', token)
        assert path.exists()
        saved = path.read_bytes()
        assert token.encode() not in saved
        check('requested user binds once and only its hash is saved')
        login('179774990', wrong, False)
        assert path.read_bytes() == saved
        login('179774990', token)
        check('later requests cannot silently replace the selected token')
        server.stop(); assert_released(server)
        server.enroll = False
        server.start()
        login('179774990', token)
        login('179774990', wrong, False)
        check('saved credential survives restart without enrolling new tokens')
        server.stop(); assert_released(server)
        assert accounts.read_bytes() == original_accounts
        log = (server.directory / 'server.log').read_text(encoding='utf-8')
        assert token not in log and wrong not in log
        check('normal shutdown, unchanged local accounts and no plaintext token logging')
        print(f'[RESULT] SDK binding {count} checks passed; synthetic clients only; artifacts: {server.directory}')
    finally:
        server.stop()


if __name__ == '__main__':
    main()
