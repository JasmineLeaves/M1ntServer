"""Temporary SDK/UDP account -> world-thread activity commands -> SQLite -> restart regression."""
from datetime import datetime, timedelta, timezone
import json
import shutil
import socket
import sqlite3
import struct
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released

MATERIAL = 'SkillUpMaterial_01_lv1'


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'player_033_adler'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})
    display = json.loads((ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json').read_text(encoding='utf-8'))
    for field in display['controlled_fields']:
        if 'player_033_adler' in field['layout']:
            wire.LAYOUTS['HTPlayerCharacter'][1][field['command']['relative_handle']] = ('is_controlled_character', 'PropertyBool')

    server = Server()
    server.config.update(ProtocolProfile='current', PlayerCharacter='player_033_adler', DatabaseEnabled=True,
                         DatabasePath=str(server.directory / 'players.sqlite3'))
    rules = json.loads((ROOT / 'Resources/Activities.json').read_text(encoding='utf-8'))
    now = datetime.now(timezone.utc)
    rules.update(UtcOffsetMinutes=0, ResetHour=(now.hour + 1) % 24, StaminaRecoverySeconds=86400)
    rules['Activities'][0].update(StartsUtc=(now - timedelta(days=1)).isoformat(), EndsUtc=(now + timedelta(days=1)).isoformat())
    (server.directory / 'reference-assets' / 'Activities.json').write_text(json.dumps(rules), encoding='utf-8')
    shutil.copyfile(ROOT / 'Resources/InventoryCatalog.json', server.directory / 'reference-assets/InventoryCatalog.json')
    client = None
    checks = 0
    account_id = None

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] Activities ' + message, flush=True)

    def query(sql, args=()):
        with sqlite3.connect(server.config['DatabasePath'], timeout=5) as database:
            return database.execute(sql, args).fetchall()

    def state():
        rows = query("SELECT data_json FROM player_features WHERE account_id=? AND feature_key='activities.v1'", (account_id,))
        return json.loads(rows[0][0]) if rows else None

    def quantity():
        rows = query('SELECT template_id, quantity FROM inventory WHERE account_id=?', (account_id,))
        assert all(item == MATERIAL for item, _ in rows)
        return sum(amount for _, amount in rows)

    def log():
        return (server.directory / 'server.log').read_text(encoding='utf-8')

    def command(text):
        marker = f'UDP {server.config["UdpAddress"]};'
        previous = log().count(marker)
        server.process.stdin.write((text + '\n/status\n').encode('utf-8'))
        server.process.stdin.flush()
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline:
            if log().count(marker) > previous:
                return
            if server.process.poll() is not None:
                raise AssertionError('Server exited during activity command')
            time.sleep(0.025)
        raise AssertionError('Activity command did not reach the world thread')

    def connect():
        def wait_for(condition, drain, message):
            deadline = time.monotonic() + 3
            while not condition():
                if time.monotonic() >= deadline:
                    raise AssertionError(message)
                drain()

        with socket.create_connection(('127.0.0.1', server.sdk), timeout=3) as sdk:
            assert sdk_read(sdk)[0] == 1120
            # Reviewed current GameSDK login: absent account identity selects the stable sandbox account.
            login = struct.pack('<IHH', 44, 40, 20) + bytes(28) + struct.pack('<4H', 4, 8, 12, 16)
            login += struct.pack('<5I', 40, 1, 2, 3, 4) + struct.pack('<I', 9) + b'extension\0'
            sdk.sendall(sdk_frame(1106, login))
            message, travel = sdk_read(sdk)
            assert message == 1117
        candidate = UdpClient(server.udp, network_version=0, player_state_channel_open=True)
        try:
            candidate.handshake()
            controls = candidate.control(0, Bits().write(8, 1).write(32, 0).string('').write(16, 0))
            wait_for(lambda: any(opcode == 3 for opcode, _ in controls),
                     lambda: controls.extend(candidate.drain()), 'Missing UDP challenge')
            controls = candidate.control(5, Bits().string('response').string('/Game/test').write(8, 0)
                                         .string(flat_string(travel, 1)).string('Windows'))
            wait_for(lambda: any(opcode == 1 for opcode, _ in controls),
                     lambda: controls.extend(candidate.drain()), 'Missing UDP welcome')
            candidate.control(4, Bits().write(32, 100000))
            candidate.control(9)
            wait_for(lambda: 4 in candidate.actors, candidate.drain, 'Missing owned pawn')
            candidate.rpc(3, 69, Bits().packed(candidate.actors[4][0]))
            wait_for(lambda: candidate.properties.get((4, 'HTPlayerCharacter'), {}).get('server_ready_flag'),
                     candidate.drain, 'Missing possession acknowledgement')
            return candidate
        except BaseException:
            candidate.close()
            raise

    try:
        server.start()
        client = connect()
        account_id = query("SELECT user_id FROM accounts WHERE kind='sandbox'")[0][0]
        check(state()['DailyProgress']['local-daily-login'] == 1, 'SDK and UDP login initialize persistent activity progress')
        command(f'/activity signin @{account_id}')
        command(f'/activity signin @{account_id}')
        check(quantity() == 1 and state()['SignInCount'] == 1, 'console retries grant one sign-in reward')
        period = state()['DailyPeriod']
        command(f'/activity commission local-daily-login {period} @{account_id}')
        command(f'/activity commission local-daily-login {period} @{account_id}')
        command(f'/activity claim local-signin-2026 first @{account_id}')
        check(quantity() == 3, 'commission and activity claims use durable completion state')
        command(f'/activity settle local-practice battle-1 @{account_id}')
        command(f'/activity settle local-practice battle-1 @{account_id}')
        check(quantity() == 4 and state()['Stamina'] == 100
              and state()['DailyProgress']['local-daily-stamina'] == 20,
              'one settlement atomically debits stamina, grants items and advances progress')
        command(f'/activity mail-send local-welcome mail-1 @{account_id}')
        command(f'/activity mail-send local-welcome mail-1 @{account_id}')
        command(f'/activity mail-all @{account_id}')
        command(f'/activity mail-delete mail-1 @{account_id}')
        check(quantity() == 9 and state()['Mail']['mail-1']['Deleted'], 'mail delivery, all-claim and deletion preserve a receipt')
        command(f'/activity status @{account_id}')
        check('"Stamina": 100' in log() and 'Server command rejected:' not in log(), 'status is available through the live console queue')
        saved_receipts = state()['Receipts']
        server.stop()
        assert_released(server)
        client.close()
        client = None
        server.start()
        client = connect()
        command(f'/activity signin @{account_id}')
        command(f'/activity settle local-practice battle-1 @{account_id}')
        command(f'/activity mail-send local-welcome mail-1 @{account_id}')
        command(f'/activity mail-claim mail-1 @{account_id}')
        check(quantity() == 9 and state()['Receipts'] == saved_receipts and state()['Stamina'] == 100,
              'cold restart and new admission cannot replay rewards or stamina debits')
        check(state()['DailyProgress']['local-daily-login'] == 1, 'reconnection does not add another daily login')
        server.stop()
        assert_released(server)
        print(f'[RESULT] Activities SDK/UDP {checks} passed; native activity UI not exercised; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
