"""Independent startup and loopback regression for the release profiles."""
import json
import socket
import struct
import subprocess

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] not in (None, 'Player_019_Mint'):
            continue
        wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
            field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
            if not field['reference_custom_index']})
    server = Server()
    client = None
    count = 0

    def passed(name):
        nonlocal count
        count += 1
        print('[PASS] Client version ' + name, flush=True)

    try:
        checked = subprocess.run([str(server.binary), '--check-profile'],
                                 cwd=server.directory, capture_output=True, encoding='utf-8', timeout=15)
        assert checked.returncode == 0, checked.stdout + checked.stderr
        assert 'client version: 1.5.14' in checked.stdout
        assert 'Protocol profile: native-8cc26492f4d7' in checked.stdout
        assert not server.path.exists(), 'check-profile must not create a runtime configuration'
        for removed_args in (['--protocol-profile', '1.3.10'], ['--entry-test', '1.5.14']):
            rejected = subprocess.run([str(server.binary), *removed_args],
                                      cwd=server.directory, capture_output=True, encoding='utf-8', timeout=15)
            assert rejected.returncode != 0 and removed_args[0] in rejected.stdout + rejected.stderr
            assert not (server.directory / 'Config').exists()
        passed('the diagnostic reports 1.5.14 and the removed CLI switches cannot start the server')

        checked14 = subprocess.run([str(server.binary), '--check-profile', '1.5.14'],
                                   cwd=server.directory, capture_output=True, encoding='utf-8', timeout=15)
        assert checked14.returncode == 0, checked14.stdout + checked14.stderr
        assert 'client version: 1.5.14' in checked14.stdout
        assert 'native-8cc26492f4d7' in checked14.stdout
        assert ('Observed weapon class:' in checked14.stdout
                and 'Weapon_Player_Mint_2_C' in checked14.stdout
                and 'Profile codecs are available' in checked14.stdout
                and not server.path.exists()), checked14.stdout
        passed('1.5.14 explicit check-profile diagnostic reports ready cleanly')

        for retired in ('1.3.10', '1.5.6', 'native-64ed3cae0b5f', '1.5.13', 'native-c3d9eecfb185'):
            legacy = json.dumps(dict(server.config, ProtocolProfile=retired)).encode()
            server.path.write_bytes(legacy)
            for preset in ([], ['--symphonic'], ['--native-login'], ['--phone-login']):
                rejected = subprocess.run([str(server.binary), '--mintserver-config', str(server.path), *preset],
                                          cwd=server.directory, capture_output=True, encoding='utf-8', timeout=15)
                output = rejected.stdout + rejected.stderr
                assert rejected.returncode != 0 and f'Protocol {retired} is no longer supported' in output, output
                assert 'listening' not in output and server.path.read_bytes() == legacy
                assert_released(server)
        passed('saved retired settings (1.3.10/1.5.6/1.5.13) are rejected before any preset or listener, without rewriting the file')

        server.path.unlink()
        server.start()
        original_config = server.path.read_bytes()
        log = (server.directory / 'server.log').read_text(encoding='utf-8')
        assert 'Game profile: Neverness to Everness 1.5.14;' in log
        assert 'protocol profile: native-8cc26492f4d7' in log
        assert '1.3.10' not in log and '1.5.6' not in log
        passed('new defaults start three services with 1.5.14 natively')

        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as sdk:
            opcode, version = sdk_read(sdk)
            assert opcode == 1120 and flat_string(version, 0) == '20200704'
            sdk.sendall(sdk_frame(1106, bytes.fromhex('080000000400040004000000')))
            opcode, travel = sdk_read(sdk)
            assert opcode == 1117 and flat_string(travel, 8).endswith('Player_019_Mint_C')
        passed('GameSDK wire version tag stays distinct and Travel uses observed Mint')

        client = UdpClient(server.udp, network_version=1039291632, player_state_channel_open=True)
        client.handshake()
        controls = client.control(0, Bits().write(8, 1).write(32, 1039291632).string('').write(16, 0))
        assert controls[0][0] == 3
        login = Bits().string('response').string('/Game/test').write(8, 0).string('9_1337').string('Windows')
        assert client.control(5, login)[0][0] == 1
        client.control(4, Bits().write(32, 100000))
        client.control(9)
        assert set(client.actors) == {3, 4, 5, 6, 7, 11}
        pawn = client.properties[4, 'HTPlayerCharacter']
        state = client.properties[5, 'PlayerState']
        assert (pawn['item_net_id_solt'], pawn['item_net_id_serial']) == (1, 1)
        assert (state['curr_character_net_id_solt'], state['curr_character_net_id_serial']) == (1, 1)
        assert client.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is False
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        assert client.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
        passed('default current checksum, actor layouts and possession round trip in the decoder')

        client.rpc(3, 208)
        inventory = next(args for _, name, index, args in client.rpcs if name == 'InventoryComponent' and index == 6)
        assert inventory.read(1) == 1 and inventory.read(16) == 4 and inventory.name() == '1019'
        assert (inventory.read(32), inventory.read(32)) == (pawn['item_net_id_solt'], pawn['item_net_id_serial'])
        for _ in range(3):
            assert (inventory.name(), inventory.read(32), inventory.read(32)) == ('None', 0, 0)
        assert inventory.pos == inventory.length
        passed('Mint pawn, current selection and inventory share the same nonzero item identity')

        server.stop()
        assert_released(server)
        assert server.path.read_bytes() == original_config
        passed('shutdown releases listeners without rewriting the test configuration')
        print(f'[RESULT] Client version {count} passed; real-client acceptance is separate; artifacts: {server.directory}')
    finally:
        if client:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
