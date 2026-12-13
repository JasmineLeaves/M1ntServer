"""Exercise map/teleport commands over isolated real UDP sockets, without a game client."""
import json
import struct
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT
from verify_mintserver import Server, enter, assert_released


def move(timestamp, location):
    # FHTCharacterNetworkMoveData::Serialize prepends saved rotation (0,0,0 -> 3 bits)
    # and quantized saved velocity (PackedVector(10) -> header 64 + 3 doubles).
    payload = Bits().write(3, 0).write(7, 64).append(Bits(struct.pack('<ddd', 0, 0, 0)))
    payload.append(Bits(struct.pack('<f', timestamp)))
    # Absolute position, no acceleration, no rotation/base/bone, default movement mode.
    payload.write(7, 64).append(Bits(struct.pack('<ddd', 0, 0, 0)))
    payload.write(7, 64).append(Bits(struct.pack('<ddd', *location)))
    payload.write(3, 0).write(1, 0).write(1, 0).write(1, 0).write(1, 0)
    payload.write(1, 0).write(1, 0).write(1, 0)  # no pending/old move; no-combine false
    return Bits().packed(payload.length).append(payload)


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})
    server = Server()
    server.config['Map'] = 'bigworld'
    client = None
    reset_client = None
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] ' + message, flush=True)

    def command(text):
        server.process.stdin.write((text + '\n').encode())
        server.process.stdin.flush()

    def wait_log(text):
        deadline = time.monotonic() + 4
        while time.monotonic() < deadline:
            if text in (server.directory / 'server.log').read_text(encoding='utf-8', errors='replace'):
                return True
            time.sleep(0.025)
        return False

    try:
        server.start()
        client = enter(server)
        check('map /Game/Maps/Map_bigworld/XL_map_bigworld_test' in (server.directory / 'server.log').read_text(encoding='utf-8'),
              'map alias resolves before welcome and actor initialization')
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        client.rpc(3, 177, Bits().name('unobserved-teleport-id'))
        check(not any(index == 13 for _, _, index, _ in client.rpcs), 'unknown map-button destination sends no fake successful teleport')
        command('/players')
        check(wait_log('UID 1204:'), 'player list exposes the role UID instead of the temporary admission identifier')
        command('/tp 1000 -2000 3000')
        check(wait_log('请在末尾指定有效的 @UID'), 'a single online player still requires an explicit terminal target')
        command('/tp 1000 -2000 3000 @99999')
        check(wait_log('No joined player has UID 99999'), 'an unknown UID cannot target another player implicitly')
        command('/tp 1000 -2000 3000 @1204')
        deadline = time.monotonic() + 4
        while time.monotonic() < deadline and not any(index == 13 for _, _, index, _ in client.rpcs):
            client.drain()
        packets = [(channel, data) for channel, _, index, data in client.rpcs if index == 13]
        check(len(packets) == 1 and packets[0][0] == 3, 'console request is projected on the owning controller UDP channel')
        data = packets[0][1]
        check(data.read(1) == 1 and data.vector() == (1000, -2000, 3000)
              and data.read(1) == 0 and data.pos == data.length,
              'independent decoder consumes all ClientSetLocation arguments')
        client.rpc(4, 42, move(1, (-79551.5, 158422.4, 4939.1)))
        command('/where @1204')
        check(wait_log('pending=UnrealVector { X = 1000, Y = -2000, Z = 3000 }'), 'old movement cannot confirm the destination')
        client.rpc(4, 42, move(2, (1000, -2000, 3000)))
        check(wait_log('Teleport confirmed on bigworld'), 'matching client movement completes the teleport')
        command('/tp NaN 0 0 @1204')
        check(wait_log('Coordinates must be finite'), 'invalid console coordinates are rejected without stopping UDP')
        reset_client = enter(server)
        reset_client.rpc(3, 69, Bits().packed(reset_client.actors[4][0]))

        def move_responses(timestamp):
            before = len(reset_client.rpcs)
            reset_client.rpc(4, 42, move(timestamp, (1000, -2000, 3000)))
            return [data for channel, name, index, data in reset_client.rpcs[before:]
                    if (channel, name, index) == (4, 'HTPlayerCharacter', 33)]

        for timestamp in (239.9, 0.1):
            responses = move_responses(timestamp)
            check(len(responses) == 1, f'first samples around timestamp {timestamp} obtain an acknowledgement')
            response = responses[0]
            check(response.read(1) == 1 and response.packed() == 33 and response.read(1) == 1
                  and response.read(32) == struct.unpack('<I', struct.pack('<f', timestamp))[0]
                  and response.pos == response.length, f'acknowledgement preserves timestamp {timestamp} and the existing wire format')
        check(not move_responses(239.95), 'a delayed pre-reset move cannot overwrite the accepted reset sample')
        check(not move_responses(0.1), 'a duplicate reset sample cannot obtain a second acknowledgement')
        server.stop()
        assert_released(server)
        check(not list(server.directory.rglob('*.sqlite3')), 'isolated verification does not create or modify user saves')
        print(f'[RESULT] Map/teleport UDP {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        if reset_client is not None:
            reset_client.close()
        server.stop()


if __name__ == '__main__':
    main()
