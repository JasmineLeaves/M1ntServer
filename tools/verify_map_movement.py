"""Independent, synthetic UDP checks for configured scenes, movement bases and collision.

Uses a temporary server, fixture-only layer/base names and loopback ports.
No installed game, client keys, runtime configuration or player saves are read.
"""
import json
import struct
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient
from verify_map_teleport import move
from verify_mintserver import Server, assert_released, NETWORK_VERSION


def based_move(timestamp, location, basis, bone=None):
    payload = Bits().write(3, 0).write(7, 64).append(Bits(struct.pack('<ddd', 0, 0, 0)))
    payload.append(Bits(struct.pack('<f', timestamp)))
    payload.write(7, 64).append(Bits(struct.pack('<ddd', 0, 0, 0)))
    payload.write(7, 64).append(Bits(struct.pack('<ddd', *location)))
    payload.write(3, 0).write(1, 0)  # Rotation and default compressed flags.
    payload.write(1, 1).packed(basis).write(1, bone is not None)
    if bone is not None:
        payload.name(bone)
    payload.write(1, 0).write(1, 0).write(1, 0).write(1, 0)  # Mode, pending, old and combine.
    return Bits().packed(payload.length).append(payload)


class ObservedClient(UdpClient):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, **kwargs)
        self.events = []

    def actor_payload(self, channel, reader, mapped):
        previous = len(self.rpcs)
        super().actor_payload(channel, reader, mapped)
        if channel == 7:
            layers = self.properties.get((7, 'WorldDataLayers'), {}).get('rep_active_data_layer_names', [])
            self.events.append(('layers', tuple(layers)))
        for _, _, index, _ in self.rpcs[previous:]:
            if index == 13:
                self.events.append(('location',))


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})
    server = Server()
    catalog_path = server.directory / 'reference-assets/Maps/Worlds.json'
    catalog = json.loads(catalog_path.read_text(encoding='utf-8'))
    world = catalog['Maps'][0]
    component = world['Path'] + '.XL_map_bigworld_test.PersistentLevel.FixturePlatform.Root'
    world['MovementBases'] = [{'Path': component, 'Position': [0, 0, 100], 'Rotation': [0, 90, 0], 'Relative': True}]
    world['Movement'] = {'HalfExtents': [10, 10, 20], 'CollisionBoxes': [
        {'Minimum': [40, -100, -1000], 'Maximum': [60, 100, 1000]}]}
    target = (1000, -2000, 3000)
    world['Scenes'] = [{'Id': 'fixture-room', 'Spawn': target, 'ActiveDataLayers': ['FixtureRoom'],
                        'LoadedDataLayers': [], 'Teleports': {'FixtureEntrance': target}}]
    catalog_path.write_text(json.dumps(catalog), encoding='utf-8')
    client = None
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] Map/movement UDP ' + message, flush=True)

    def command(text):
        server.process.stdin.write((text + '\n').encode())
        server.process.stdin.flush()

    def wait_log(text, timeout=4):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if text in (server.directory / 'server.log').read_text(encoding='utf-8', errors='replace'):
                return True
            client.drain()
        return False

    def where():
        command('/where @1204')

    try:
        server.start()
        client = ObservedClient(server.udp, network_version=NETWORK_VERSION, player_state_channel_open=True)
        client.handshake()
        client.control(0, Bits().write(8, 1).write(32, NETWORK_VERSION).string('').write(16, 0))
        controls = client.control(5, Bits().string('response').string('/Game/test').write(8, 0).string('9_1337').string('Windows'))
        check(controls[0][1].string() == world['Path'], 'scene configuration retains the actual persistent world in Welcome')
        client.control(4, Bits().write(32, 100000))
        client.control(9)
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        bases = [guid for guid, (path, _) in client.exports.items() if path == component]
        check(len(bases) == 1, 'the owning session exports the full movement component path')
        basis = bases[0]
        before = len(client.rpcs)
        client.rpc(4, 42, based_move(1, (10, 20, 30), 987654))
        check(not any(index == 33 for _, _, index, _ in client.rpcs[before:]), 'an unregistered base cannot obtain a move acknowledgement')
        client.rpc(4, 42, based_move(1, (10, 20, 30), basis))
        where()
        check(wait_log('X = -20, Y = 10.000000000000002, Z = 130')
              or wait_log('X = -20, Y = 10, Z = 130'), 'relative location is transformed using the server base pose')
        check(any(index == 33 for _, _, index, _ in client.rpcs[before:]), 'the accepted based sample receives the existing packed move acknowledgement')
        before = len(client.rpcs)
        client.rpc(4, 42, based_move(2, (10, 20, 30), basis, 'MissingBone'))
        check(not any(index == 33 for _, _, index, _ in client.rpcs[before:]), 'an unknown base bone is not silently replaced with the component origin')
        client.rpc(4, 42, move(2, (100, 0, 130)))
        check(any(index == 13 for _, _, index, _ in client.rpcs[before:]), 'swept collision sends a correction instead of accepting a point across a wall')
        client.rpc(4, 42, move(3, (-20, 10, 130)))
        start = len(client.events)
        command('/scene fixture-room @1204')
        check(wait_log('Teleport queued to UnrealVector { X = 1000, Y = -2000, Z = 3000 }'), 'the scene command runs on the UDP owner and queues a transition')
        client.drain()
        events = client.events[start:]
        layer_index = next(i for i, event in enumerate(events) if event[0] == 'layers' and 'FixtureRoom' in event[1])
        location_index = next(i for i, event in enumerate(events) if event[0] == 'location')
        check(layer_index < location_index, 'target data layers are on the wire before the location RPC')
        client.rpc(4, 42, move(4, (-20, 10, 130)))
        where()
        check(wait_log('scene=world; UnrealVector { X = -20, Y = 10, Z = 130 }; ready=True; pending=UnrealVector { X = 1000'),
              'source location cannot complete the scene transition')
        client.rpc(4, 42, move(5, target))
        where()
        check(wait_log('scene=fixture-room; UnrealVector { X = 1000, Y = -2000, Z = 3000 }; ready=True; pending=none'),
              'the target scene becomes current only after a matching move')
        client.drain()
        check(client.properties[7, 'WorldDataLayers']['rep_active_data_layer_names'] == ['FixtureRoom'],
              'the final scene layer set drops the old world layers')
        command('/scene world @1204')
        check(wait_log('Teleport queued to UnrealVector { X = -79551.5'),
              'the same command supports returning to the root scene')
        client.rpc(4, 42, move(6, tuple(world['Spawn'])))
        where()
        check(wait_log('scene=world; UnrealVector { X = -79551.5, Y = 158422.4, Z = 4939.1 }; ready=True; pending=none'),
              'root scene return completes without replacing channels or GUIDs')
        before = len(client.rpcs)
        command('/scene fixture-room @1204')
        client.drain()
        check(wait_log('Teleport was not confirmed within 10 seconds', timeout=12),
              'the receive-thread maintenance expires an unconfirmed transition without new packets')
        client.drain()
        locations = [data for _, _, index, data in client.rpcs[before:] if index == 13]
        check(len(locations) == 2, 'timeout emits a location rollback after the original request')
        rollback = locations[-1]
        check(rollback.read(1) == 1 and rollback.vector() == tuple(world['Spawn'])
              and client.properties[7, 'WorldDataLayers']['rep_active_data_layer_names'] == world['ActiveDataLayers'],
              'idle rollback restores the source layers and last accepted coordinates')
        client.rpc(4, 42, move(7, target))
        where()
        check(wait_log('scene=world; UnrealVector { X = -79551.5, Y = 158422.4, Z = 4939.1 }; ready=True; pending=UnrealVector { X = -79551.5'),
              'a late target move cannot confirm the strict scene rollback')
        server.stop()
        assert_released(server)
        check(not list(server.directory.rglob('*.sqlite3')), 'the isolated test leaves user saves untouched and releases listener ports')
        print(f'[RESULT] Map/movement UDP {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
