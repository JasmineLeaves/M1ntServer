"""Verify administrator commands, persistence and live SSO login using isolated local servers."""
import base64
import json
import sqlite3
import time
import urllib.parse
import urllib.request

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import padding

from manage_native_accounts import add_account, add_sqlite_account
from verify_mintserver import Server, assert_released


def main():
    server = Server()
    account_file = server.directory / 'accounts.json'
    template_file = server.directory / 'serverlist.json'
    database = server.directory / 'players.sqlite3'
    add_account(account_file, 'bootstrap', 'test-bootstrap', 10001)
    template_file.write_text(json.dumps([{'IP': '127.0.0.1', 'Port': 1, 'SessionName': 'test'}]), encoding='utf-8')
    server.config.update(DatabaseEnabled=True, DatabasePath=str(database), NativeLoginEnabled=True,
                         NativeAccountsPath=str(account_file), NativeServerListPath=str(template_file),
                         NativeSdkCredentialsPath=str(server.directory / 'sdk-credentials'))
    http = urllib.request.build_opener(urllib.request.ProxyHandler({}))
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] ' + message, flush=True)

    def query(sql, args=()):
        with sqlite3.connect(database, timeout=5) as connection:
            return connection.execute(sql, args).fetchall()

    def command(text):
        server.process.stdin.write((text + '\n').encode('utf-8'))
        server.process.stdin.flush()

    def wait(predicate):
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            if predicate():
                return
            if server.process.poll() is not None:
                raise AssertionError('Server exited while executing command')
            time.sleep(0.025)
        raise AssertionError('Command did not reach expected persisted state')

    def log():
        return (server.directory / 'server.log').read_text(encoding='utf-8')

    def post(path, fields):
        request = urllib.request.Request(f'http://127.0.0.1:{server.http}' + path,
                                         data=urllib.parse.urlencode(fields).encode(), method='POST')
        with http.open(request, timeout=5) as response:
            return json.loads(response.read())

    def fence():
        marker = f'UDP {server.config["UdpAddress"]};'
        before = log().count(marker)
        command('/status')
        wait(lambda: log().count(marker) > before)

    try:
        server.start()
        command('/help')
        wait(lambda: '/bind-sdk <身份SHA256> @UID' in log())
        check('/account create <账号名> <密码> @UID' in log() and '/chat history' in log()
              and '/shutdown' in log(), 'terminal /help lists commands, usage and descriptions')
        command('/account create "Missing UID" "Not-a-real-secret"')
        command('/account create "Duplicate target" "Not-a-real-secret" @10002 @10003')
        fence()
        check(query('SELECT count(*) FROM accounts')[0][0] == 1,
              'missing and repeated target selectors cannot create an account')
        secret = 'MiXeD-测试-Password'
        command(f'/account create "Live Alice" "{secret}" @10002')
        wait(lambda: query('SELECT user_id FROM accounts WHERE user_id=10002'))
        check(query('SELECT identity FROM accounts WHERE user_id=10002') == [('LIVE ALICE',)],
              'administrator command reaches the live server database')
        initialized = post('/sso/api/getLoginData', {'service': 'passport', 'username': 'Live Alice'})
        key = serialization.load_der_public_key(base64.b64decode(initialized['result']['publicKey']))
        encrypted = base64.b64encode(key.encrypt(secret.encode(), padding.PKCS1v15())).decode()
        authenticated = post('/sso/api/login', {'service': 'passport', 'username': 'Live Alice', 'password': encrypted})
        check(authenticated['code'] == 0 and authenticated['result']['userId'] == 10002,
              'UTF-8 console password authenticates through running HTTP SSO without restart')
        check(secret not in log(), 'administrator password is absent from redirected server logs')
        command('/account create "LIVE ALICE" "Wrong replacement" @10002')
        wait(lambda: 'Account name already exists' in log())
        check(post('/sso/api/login', {'service': 'passport', 'username': 'Live Alice', 'password': encrypted})['code'] == 0,
              'duplicate creation does not change the original password')
        check(add_sqlite_account(database, 'Python account', 'Test-password', 10003) == 10003,
              'existing hidden-input account tool supports schema 2')
        command('/friend list @10002')
        wait(lambda: 'GM bot (server-side)' in log())
        command('/friend request 10003 @10002')
        wait(lambda: query('SELECT * FROM social_requests'))
        command('/friend accept 10002 @10003')
        wait(lambda: len(query('SELECT * FROM social_friends')) == 2)
        check(not query('SELECT * FROM social_requests'), 'queued acceptance persists a reciprocal friendship')
        command('/chat send 10003 "你好，离线朋友" @10002')
        wait(lambda: query('SELECT text FROM social_messages WHERE recipient_id=10003'))
        check(query('SELECT text FROM social_messages WHERE recipient_id=10003') == [('你好，离线朋友',)],
              'queued Unicode private message persists for an offline recipient')
        command('/chat send gm /help @10002')
        wait(lambda: query('SELECT text FROM social_messages WHERE sender_id IS NULL'))
        check(len(query('SELECT * FROM social_messages WHERE sender_id IS NULL OR recipient_id IS NULL')) == 2,
              'virtual GM request and reply commit to the sender conversation')
        command('/chat send gm "@10003" @10002')
        fence()
        check(query("SELECT text FROM social_messages WHERE sender_id=10002 AND text='@10003'") == [('@10003',)],
              'quoted mentions remain message text rather than another target selector')
        command('/friend block 10002 @10003')
        wait(lambda: query('SELECT * FROM social_blocks'))
        command('/chat send 10003 blocked @10002')
        wait(lambda: 'A block prevents this action' in log())
        check(not query('SELECT * FROM social_friends') and len(query('SELECT * FROM social_messages')) == 5,
              'blocking removes both friend links and prevents additional messages')
        server.stop()
        assert_released(server)
        server.start()
        command('/chat history 10002 @10003')
        wait(lambda: '10002->10003: 你好，离线朋友' in log())
        check(len(query('SELECT * FROM social_blocks')) == 1 and len(query('SELECT * FROM social_messages')) == 5,
              'restart preserves blocks, Unicode history and GM replies')
        server.stop()
        assert_released(server)
        check(secret not in log(), 'password remains absent from logs after restart and history queries')
        print(f'[RESULT] Social/admin {checks} passed; native friend/chat UI not exercised; artifacts: {server.directory}')
    finally:
        server.stop()


if __name__ == '__main__':
    main()
