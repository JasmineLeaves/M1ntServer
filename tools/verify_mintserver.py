"""Loopback-only integration regression for MintServer's C# fadia-rs port."""
import json
import os
import re
from pathlib import Path
import shutil
import socket
import struct
import subprocess
import tempfile
import time
import urllib.error
import urllib.request

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_field, flat_string, sdk_frame, sdk_read

ASSETS = ROOT / 'Resources'
NETWORK_VERSION = 665400085


def port(kind=socket.SOCK_STREAM):
    with socket.socket(socket.AF_INET, kind) as probe:
        probe.bind(('127.0.0.1', 0))
        return probe.getsockname()[1]


class Server:
    def __init__(self, *, arguments=()):
        self.arguments = tuple(arguments)
        self.directory = Path(tempfile.mkdtemp(prefix='mintserver-mintserver-'))
        self.udp, self.sdk, self.http = port(socket.SOCK_DGRAM), port(), port()
        self.chat_sdk, self.chat_http = port(), port()
        assert len({self.udp, self.sdk, self.http, self.chat_sdk, self.chat_http}) == 5
        self.config = {'UdpAddress': f'127.0.0.1:{self.udp}', 'GameSdkAddress': f'127.0.0.1:{self.sdk}',
                       'PatcherAddress': f'127.0.0.1:{self.http}', 'AdvertisedGameAddress': f'127.0.0.1:{self.udp}',
                       'ChatSdkAddress': f'127.0.0.1:{self.chat_sdk}', 'ChatSdkHttpAddress': f'127.0.0.1:{self.chat_http}',
                       'DatabaseEnabled': False}
        # Byte-level regressions retain their original reference catalog even
        # when the user's runtime Resources contains newer local Dumper data.
        reference_assets = self.directory / 'reference-assets'
        for name in ('Blueprints', 'DataAssets', 'DataTable', 'Maps', 'patchersdk'):
            if (ASSETS / name).is_dir():
                shutil.copytree(ASSETS / name, reference_assets / name)
        self.config['AssetsPath'] = str(reference_assets)
        self.path = self.directory / 'mintserver.json'
        default_binary = ROOT / 'Program/bin/Debug/net10.0' / ('MintServer.exe' if os.name == 'nt' else 'MintServer')
        self.binary = Path(os.environ.get('MINTSERVER_TEST_BINARY', str(default_binary))).resolve()
        self.process = None
        self.output = None

    def launch(self):
        self.path.write_text(json.dumps(self.config), encoding='utf-8')
        self.output = (self.directory / 'server.log').open('ab')
        self.process = subprocess.Popen([str(self.binary), '--mintserver-config', str(self.path), *self.arguments], cwd=self.directory,
                                        stdin=subprocess.PIPE, stdout=self.output, stderr=subprocess.STDOUT,
                                        creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))

    def start(self):
        # Full imports can take longer on a cold disk than the small reference fixtures.
        assets = self.binary.parent / self.config['AssetsPath']
        timeout = 90 if (assets / 'resource_manifest.jsonl').is_file() else 25
        self.launch()
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if self.process.poll() is not None:
                self.process.stdin.close(); self.output.close(); self.process = None
                raise AssertionError(f'MintServer startup failed: {self.directory}\n{(self.directory / "server.log").read_text(errors="replace")}')
            try:
                with urllib.request.urlopen(f'http://127.0.0.1:{self.http}/serverlist_hhtest.json', timeout=0.2) as response:
                    assert response.status == 200
                return
            except (OSError, urllib.error.URLError):
                time.sleep(0.05)
        raise TimeoutError(f'MintServer start timed out: {self.directory}')

    def stop(self):
        if self.process is None:
            return
        try:
            if self.process.poll() is None:
                self.process.stdin.write(b'stop\n'); self.process.stdin.flush()
                try:
                    self.process.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    self.process.kill(); self.process.wait(timeout=5)
                    raise AssertionError(f'Graceful MintServer stop timed out: {self.directory}')
            assert self.process.returncode == 0, self.directory
        finally:
            self.process.stdin.close(); self.output.close(); self.process = None

    def failed_start(self):
        self.launch()
        try:
            self.process.wait(timeout=25)
            assert self.process.returncode != 0, 'invalid startup unexpectedly succeeded'
        finally:
            if self.process.poll() is None:
                self.process.kill(); self.process.wait(timeout=5)
            self.process.stdin.close(); self.output.close(); self.process = None


def enter(server, allow_formation_members=False):
    client = UdpClient(server.udp, network_version=NETWORK_VERSION, player_state_channel_open=True)
    client.handshake()
    hello = Bits().write(8, 1).write(32, NETWORK_VERSION).string('').write(16, 0)
    controls = client.control(0, hello)
    assert len(controls) == 1 and controls[0][0] == 3 and controls[0][1].string() == '8B69DF87'
    login = Bits().string('response').string('/Game/test').write(8, 0).string('9_1337').string('Windows')
    controls = client.control(5, login)
    assert len(controls) == 1 and controls[0][0] == 1
    assert controls[0][1].string() == '/Game/Maps/Map_bigworld/XL_map_bigworld_test'
    client.control(4, Bits().write(32, 100000))
    client.control(9)
    if allow_formation_members:
        assert {3, 4, 5, 6, 7, 11}.issubset(client.actors), client.actors
    else:
        assert set(client.actors) == {3, 4, 5, 6, 7, 11}, client.actors
    return client


def assert_released(server):
    for kind, value in ((socket.SOCK_DGRAM, server.udp), (socket.SOCK_STREAM, server.sdk),
                        (socket.SOCK_STREAM, server.chat_sdk), (socket.SOCK_STREAM, server.chat_http)):
        with socket.socket(socket.AF_INET, kind) as probe:
            if os.name == 'nt':
                probe.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            probe.bind(('127.0.0.1', value))


def main():
    release, version, rpc = wire.load_current_profile('Player_019_Mint')
    assert version == NETWORK_VERSION
    count = 0

    def passed(name):
        nonlocal count
        count += 1
        print(f'[PASS] {name}', flush=True)

    server = Server()
    clients = []
    pending_sdk = None
    try:
        server.start()
        passed(f'the default {release} entry starts game, SDK, ChatSDK and HTTP services using isolated configuration')
        startup = (server.directory / 'server.log').read_text(encoding='utf-8')
        deadline = time.monotonic() + 2
        while 'Type stop to shut down.' not in startup and time.monotonic() < deadline:
            time.sleep(0.01)
            startup = (server.directory / 'server.log').read_text(encoding='utf-8')
        assert '\x1b' not in startup, 'redirected output must not contain interactive escape codes'
        modules = re.findall(r'^\[\d{2}:\d{2}:\d{2}\] \[(\w+)\] \[INFO\]', startup, re.M)
        assert modules == ['Program', 'Program', 'Program', 'Program', 'Resources', 'Resources', 'GameServer', 'GameSDK', 'ChatSDK', 'WebServer', 'Program'], startup
        assert '[Program] [INFO] Log file: ' in startup and any((server.directory / 'Logs').glob('mintserver-*.log'))
        assert 'MintServer starting...' in startup and f'Game profile: Neverness to Everness {release}' in startup
        assert f'Game server listening on {server.config["UdpAddress"]} (UDP)' in startup
        assert f'GameSDK server listening on {server.config["GameSdkAddress"]} (TCP)' in startup
        assert f'ChatSDK server listening on {server.config["ChatSdkAddress"]} (TCP)' in startup
        assert f'HTTP server listening on http://{server.config["PatcherAddress"]}/' in startup
        passed('original-style startup logs show ordered resource/listener stages and clean redirected output')
        with urllib.request.urlopen(f'http://127.0.0.1:{server.http}/serverlist_hhtest.json') as response:
            data = response.read()
            expected = json.loads((ASSETS / 'patchersdk/serverlist_hhtest.json').read_bytes())
            expected[0].update(IP='127.0.0.1', Port=server.sdk, SessionName='MintServer')
            assert json.loads(data) == expected
        try:
            urllib.request.urlopen(f'http://127.0.0.1:{server.http}/missing.json')
            raise AssertionError('unknown asset returned success')
        except urllib.error.HTTPError as error:
            assert error.code == 404
        passed('patcher projects the configured GameSDK endpoint and returns 404 for missing files')

        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as sdk:
            opcode, payload = sdk_read(sdk)
            assert opcode == 1120 and flat_string(payload, 0) == '20200704'
            assert struct.unpack_from('<I', payload, flat_field(payload, 5))[0] == 0xFFFFFFFF
            # Empty ClientLoginReq: valid FlatBuffers root, vtable, object.
            empty_login = bytes.fromhex('080000000400040004000000')
            frame = sdk_frame(1106, empty_login)
            for byte in frame[:7]:
                sdk.sendall(bytes([byte]))
            sdk.sendall(frame[7:])
            opcode, payload = sdk_read(sdk)
            assert opcode == 1117 and flat_string(payload, 1) == 'Molly'
            assert flat_string(payload, 4) == server.config['AdvertisedGameAddress']
            assert flat_string(payload, 8).endswith('Player_019_Mint_C')
            sdk.sendall(sdk_frame(1121, empty_login) + frame)
            assert sdk_read(sdk)[0] == 1117
        passed('GameSDK sends version/travel FlatBuffers with TCP fragmentation and coalescing')
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=2) as bad:
            sdk_read(bad)
            bad.sendall(struct.pack('<I', 0xFFFFFFFF))
            assert not bad.recv(1)
        passed('oversized GameSDK frames close only the offending connection')

        client = enter(server); clients.append(client)
        state = client.properties[5, 'PlayerState']
        character = client.properties[4, 'HTPlayerCharacter']
        assert state['role_level'] == 60 and state['str_role_name'] == 'Molly'
        assert state['curr_character_net_id_solt'] == state['curr_character_net_id_serial'] == 1
        assert state['equipped_players'] == [client.actors[4][0]]
        assert character['fashion_id'] == 'DefaultFashion' and character['dye_id'] == -1
        assert character['server_ready_flag'] is False
        assert any(index == rpc['ClientRestart'] for channel, _, index, _ in client.rpcs if channel == 3)
        passed('UDP cookie handshake, control login/join, spawn, exports and all six actor channels decode')

        abilities = next(data for _, name, index, data in client.rpcs if name == 'AbilitySystemComponent' and index == 7)
        assert abilities.read(1) == 1
        key, base, deleted, changed = [abilities.read(32) for _ in range(4)]
        assert key == changed and base == deleted == 0 and changed > 0
        for i in range(changed):
            assert abilities.read(32) == i + 1 and abilities.read(1) == 1
            entry = client.read_layout(abilities, 'GameplayAbilitySpec')
            assert entry['handle'] == 10000 + i and entry['level'] == 1
            assert entry['source_object'] == client.actors[4][0]
        assert abilities.pos == abilities.length
        passed('profile-adjusted attributes and custom FastArray ability replication decode completely')

        client.rpc(3, rpc['ServerAcknowledgePossession'], Bits().packed(client.actors[4][0]))
        assert client.properties[4, 'HTPlayerCharacter']['server_ready_flag'] is True
        passed('character readiness transitions only after possession acknowledgment')
        before = len(client.rpcs)
        client.rpc(3, rpc['ServerRequestActorItems'])
        initial = client.rpcs[before:]
        function_table = json.loads((ASSETS / 'DataAssets/DataAssetSet/FunctionUnlock/FunctionUnlockDataTable.json')
                                    .read_text(encoding='utf-8'))[0]['Rows']
        expected_functions = list(dict.fromkeys(row['ID'] for row in function_table.values()
                                               if row['ID'].casefold() != 'none'))
        indices = [index for _, name, index, _ in initial if name == 'PlayerState']
        expected_init = [
            rpc['ClientPlayerProperties'], rpc['ClientDataLayer'], rpc['ClientSubmittedQuest'], rpc['ClientQuestInfo']
        ] + [rpc['ClientFunctionUnlock']] * len(expected_functions) + [rpc['ClientInitialRpcsFinished']]
        assert indices[:len(expected_init)] == expected_init, indices
        post_init_allowed = {
            rpc['ClientInitAndReliableLotteryInfo'], rpc['ClientSyncMonopolyLotteryGiftDatas'],
            rpc['Client_Friend_RPC'], rpc['ClientUpdateChatChannelId'], rpc['ClientUpdateSaveChatEmojis']
        }
        assert set(indices[len(expected_init):]) <= post_init_allowed, indices[len(expected_init):]
        activated = []
        for channel, name, index, argument in initial:
            if name != 'PlayerState' or index != rpc['ClientFunctionUnlock']:
                continue
            assert channel == 5 and argument.read(1) == 1
            activated.append(argument.name())
            assert argument.pos == argument.length
        assert activated == expected_functions
        inventory = next(data for _, name, index, data in initial
                         if name == 'InventoryComponent' and index == rpc['ClientSetCharacterItems'])
        assert inventory.read(1) == 1 and inventory.read(16) == 4
        character_id = inventory.name()
        blueprint = json.loads((ASSETS / 'Blueprints/Character/Player/Player_019_Mint.json').read_text(encoding='utf-8'))
        expected_id = next(entry for entry in blueprint if entry.get('Type') == 'Player_019_Mint_C')['Properties'].get('DefaultCharacterID', '')
        assert character_id == expected_id and inventory.read(32) == inventory.read(32) == 1
        for _ in range(3):
            assert inventory.name() == 'None' and inventory.read(32) == inventory.read(32) == 0
        assert inventory.pos == inventory.length
        ready = next(data for _, _, index, data in initial if index == rpc['ClientDataLayer'])
        assert ready.read(1) == 1 and ready.read(16) == ready.read(32) == 0 and ready.read(32) == 0x2B
        properties = next(data for _, _, index, data in initial if index == rpc['ClientPlayerProperties'])
        assert properties.read(1) == 1 and properties.read(16) == 1 and properties.read(2) == 0
        assert properties.read(32) == 0 and properties.packed() == client.actors[5][0]
        property_count = properties.read(32)
        values = {}
        for _ in range(property_count):
            name = properties.name()
            value = bytes(properties.read(8) for _ in range(properties.read(32)))
            assert properties.read(32) == 0
            values[name] = value
        assert values['HasNamed'] == b'\x01' and struct.unpack('<I', values['WorldLevel'])[0] == 5
        assert len(values) == property_count and 'FunctionUnlockArray' in values and 'UnlockAvartaIds' in values
        assert properties.pos == properties.length
        unlocks = Bits(values['FunctionUnlockArray'])
        unlock_count = unlocks.read(16)
        assert [unlocks.name() for _ in range(unlock_count)] == [row['ID'] for row in function_table.values()]
        assert unlocks.length - unlocks.pos < 8 and unlocks.read(unlocks.length - unlocks.pos) == 0
        passed(f'fragmented inventory/Hotta property arrays and readiness RPC order match {release}')
        passed('UI unlock property decodes as uint16 count and FNames, including the number suffix and final bit padding')
        passed('every unique non-None function receives its native activation event on the owning PlayerState')

        client.rpc(5, rpc['ServerPlayerRename'], Bits().string('CSharp-loopback'))
        assert client.properties[5, 'PlayerState']['str_role_name'] == 'CSharp-loopback'
        before = len(client.rpcs)
        client.rpc(5, rpc['ServerHeartbeat'])
        assert any(channel == 5 and index == rpc['ClientHeartbeatResponse'] for channel, _, index, _ in client.rpcs[before:])
        client.rpc(3, rpc['ServerSetLockDirectionType'])
        assert client.properties[5, 'PlayerState']['server_ready_flag'] is True
        passed('rename, heartbeat response and state readiness RPCs update the owning session')

        second = enter(server); clients.append(second)
        assert second.properties[5, 'PlayerState']['str_role_name'] == 'Molly'
        assert client.properties[5, 'PlayerState']['str_role_name'] == 'CSharp-loopback'
        passed('two independent UDP sessions keep separate mutable worlds')
        # A malformed datagram cannot terminate the world receive loop.
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as malformed:
            for data in (b'\0', b'\xff' * 14, b'\0' * 1201):
                malformed.sendto(data, ('127.0.0.1', server.udp))
        before = len(client.rpcs); client.rpc(5, rpc['ServerHeartbeat'])
        assert any(index == rpc['ClientHeartbeatResponse'] for _, _, index, _ in client.rpcs[before:])
        passed('malformed UDP packets do not stop other sessions')

        pending_sdk = socket.create_connection(('127.0.0.1', server.sdk), timeout=2)
        sdk_read(pending_sdk); pending_sdk.sendall(b'\x30\0')
        server.stop(); assert_released(server)
        assert not list(server.directory.rglob('*.db')) and not (server.directory / 'Config.json').exists()
        passed('graceful stop joins sessions, releases listeners and writes no unrelated config/database')
        server.start()
        restarted = enter(server); clients.append(restarted)
        assert restarted.properties[5, 'PlayerState']['str_role_name'] == 'Molly'
        server.stop(); assert_released(server)
        passed('cold restart creates a fresh world when persistence is disabled')
    finally:
        if pending_sdk:
            pending_sdk.close()
        for client in clients:
            client.close()
        server.stop()

    conflict = Server()
    with socket.socket() as held:
        held.bind(('127.0.0.1', conflict.sdk)); held.listen()
        conflict.failed_start()
    assert_released(conflict)
    passed('partial startup failure releases previously started UDP service')
    corrupt = Server()
    assets = corrupt.directory / 'assets'
    shutil.copytree(Path(corrupt.config['AssetsPath']), assets)
    broken = assets / 'Blueprints/Character/Player/Player_039_Fadia.json'
    broken.write_text('{"truncated":', encoding='utf-8')
    corrupt.config['AssetsPath'] = str(assets)
    corrupt.failed_start(); assert_released(corrupt)
    assert 'Player_039_Fadia.json' in (corrupt.directory / 'server.log').read_text(errors='replace')
    passed('corrupt assets fail before network startup and identify the asset')
    print(f'[RESULT] {count} passed, 0 failed; artifacts: {server.directory}', flush=True)


if __name__ == '__main__':
    main()
