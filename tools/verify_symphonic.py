"""Verify the supplied Symphonic source contract and isolated C# HTTP/SDK flow.

Reads patch sources, never compiles or installs the patch, and never uses the
game client. All listening services use temporary configuration and ports.
"""
import json
import socket
import struct
import subprocess
import urllib.error
import urllib.request

from mintserver_wire import ROOT, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released

CONTRACT = ROOT / 'docs/protocol-update/2026-11-15/out/symphonic-contract.json'


def load_contract():
    contract = json.loads(CONTRACT.read_text(encoding='utf-8'))
    historical = (ROOT / 'tests/MintServer.Tests/HistoricalClients.Generated.cs').read_text(encoding='utf-8')
    if contract['client_sha256'] not in historical:
        raise ValueError('Symphonic contract historical 1.5.6 fingerprint is not preserved in test history.')
    active = (ROOT / 'NteProtocol/MintServer1514.Generated.cs').read_text(encoding='utf-8')
    if '8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657' not in active:
        raise ValueError('Current 1.5.14 fingerprint is missing from active profile.')
    return contract


def login_payload(account):
    # FlatBuffers built independently: vtable at 4, object at 44, 18 slots.
    fields = ['current', account, 'local', 3, '', '', '', '', '', '', '', '', '', 'Windows', 0, 0, 0, '']
    data = bytearray(struct.pack('<IHH18HI', 44, 40, 76, *range(4, 76, 4), 40) + bytes(72))
    for index, value in enumerate(fields):
        position = 48 + 4 * index
        if isinstance(value, int):
            struct.pack_into('<I', data, position, value)
        else:
            data += bytes((-len(data)) % 4)
            struct.pack_into('<I', data, position, len(data) - position)
            encoded = value.encode('utf-8')
            data += struct.pack('<I', len(encoded)) + encoded + b'\0'
    return bytes(data)


def main():
    contract = load_contract()
    print('[PASS] Symphonic contract snapshot and current client profile match', flush=True)
    server = Server()
    server.config.update(ProtocolProfile='current', PlayerCharacter=contract['server']['default_character'])
    config_path = server.directory / 'check-only.json'
    config_path.write_text('{"ProtocolProfile":"1.3.10","PlayerCharacter":"Player_039_Fadia"}\n', encoding='utf-8')
    original_config = config_path.read_bytes()
    checked = subprocess.run([str(server.binary), '--symphonic', '--check-profile', '--mintserver-config', str(config_path)],
                             cwd=server.directory, capture_output=True, text=True, timeout=15)
    active_sha = '8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657'
    assert checked.returncode == 0 and active_sha in checked.stdout and 'client version: 1.5.14' in checked.stdout, checked.stdout + checked.stderr
    assert config_path.read_bytes() == original_config
    absent_config = server.directory / 'must-not-be-created.json'
    rejected = subprocess.run([str(server.binary), '--symphonic', '--protocol-profile', '1.3.10',
                               '--mintserver-config', str(absent_config)], cwd=server.directory,
                              capture_output=True, text=True, timeout=15)
    assert rejected.returncode != 0 and not absent_config.exists()
    assert '--protocol-profile' in rejected.stderr + rejected.stdout
    retired_switch = subprocess.run([str(server.binary), '--entry-test', '1.5.14', '--mintserver-config', str(absent_config)],
                                    cwd=server.directory, capture_output=True, text=True, timeout=15)
    assert retired_switch.returncode != 0 and not absent_config.exists()
    print('[PASS] Symphonic CLI checks the current 1.5.14 build and rejects removed switches', flush=True)
    template_path = ROOT / 'Resources/patchersdk/serverlist_hhtest.json'
    template_bytes = template_path.read_bytes()
    template = json.loads(template_bytes)
    try:
        server.start()
        runtime_config = server.path.read_bytes()
        url = f'http://127.0.0.1:{server.http}'
        with urllib.request.urlopen(url + contract['http']['server_list_path'] + '?source=symphonic', timeout=2) as response:
            content = response.read()
            listing = json.loads(content)
            assert response.headers.get_content_type() == 'application/json'
        expected = json.loads(template_bytes)
        expected[0].update(IP='127.0.0.1', Port=server.sdk, SessionName='MintServer')
        assert listing == expected and listing[0]['Port'] != template[0]['Port']
        with urllib.request.urlopen(urllib.request.Request(url + contract['http']['server_list_path'], method='HEAD'), timeout=2) as response:
            assert not response.read() and int(response.headers['Content-Length']) == len(content)
        for path, method, status in (('/unknown-symphonic-api', 'GET', 404),
                                     (contract['http']['server_list_path'], 'POST', 405)):
            try:
                urllib.request.urlopen(urllib.request.Request(url + path, method=method), timeout=2)
                raise AssertionError('Unexpected HTTP success for ' + path)
            except urllib.error.HTTPError as error:
                assert error.code == status
        print('[PASS] Current server list advertises the configured SDK port; query, HEAD, 404 and 405 behave correctly', flush=True)
        for account in ('nte-local', 'Symphonic-test'):
            with socket.create_connection((listing[0]['IP'], listing[0]['Port']), timeout=2) as sdk:
                sdk.settimeout(2)
                assert sdk_read(sdk)[0] == contract['gamesdk']['version_opcode']
                frame = sdk_frame(contract['gamesdk']['login_opcode'], login_payload(account))
                sdk.sendall(frame[:7]); sdk.sendall(frame[7:])
                message, travel = sdk_read(sdk)
                assert message == contract['gamesdk']['travel_opcode']
                assert flat_string(travel, 4) == server.config['AdvertisedGameAddress']
                assert flat_string(travel, 8).endswith('player_033_adler_C')
        assert template_path.read_bytes() == template_bytes and server.path.read_bytes() == runtime_config
        print('[PASS] Type-3 local login accepts fallback/entered names and returns the configured UDP/character Travel', flush=True)
        server.stop()
        assert_released(server)
        print('[PASS] Normal stop releases SDK and UDP sockets; runtime configuration and reference assets are unchanged', flush=True)
        print(f'[RESULT] Symphonic 5 checks passed; real client not exercised; artifacts: {server.directory}')
    finally:
        server.stop()


if __name__ == '__main__':
    main()
