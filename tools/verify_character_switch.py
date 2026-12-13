"""Verify captured Mint/Adler associations and switch packets on isolated SDK/UDP listeners."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import socket
import struct

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released


def configure_decoder():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_bytes())
    for row in evidence['layouts']:
        if row['variant'] not in (None, 'Player_019_Mint'):
            continue
        wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
            field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
            if not field['reference_custom_index']})
    visibility = json.loads((ROOT / 'docs/protocol-update/2026-11-21/combat/protocol.spec.json').read_bytes())
    for field in visibility['hidden_fields']:
        layout = field['layout'].split('@', 1)[0]
        wire.LAYOUTS[layout][1][field['command']['relative_handle']] = ('hidden', 'PropertyBool')
    controlled = json.loads((ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json').read_bytes())
    for field in controlled['controlled_fields']:
        wire.LAYOUTS['HTPlayerCharacter'][1][field['command']['relative_handle']] = ('is_controlled_character', 'PropertyBool')


class SwitchClient(UdpClient):
    def actor_payload(self, channel, reader, mapped):
        super().actor_payload(channel, reader, mapped)
        if channel == 3:
            # Capture what an independent receiver knows when the controller packet arrives.
            self.controller_snapshot = {key: dict(value) for key, value in self.properties.items()
                                        if isinstance(key, tuple) and len(key) == 2}


def captured_fixture(source, target):
    manifest = source / 'resource_manifest.jsonl'
    if not manifest.is_file():
        raise ValueError('Supply imported Dumper resources with resource_manifest.jsonl')
    # A merged catalog can contain several snapshots of the same party. Use one
    # complete world from the same capture as the unlock table, preserving GUID relationships.
    required = {'Player_019_Mint_C', 'player_033_adler_C', 'Player_020_Haniel_C', 'player_046_male_C',
                'Weapon_Player_Mint_2_C', 'Weapon_Player_Adler_C', 'Weapon_Player_Haniel_2_C', 'Weapon_Female051_Player_C'}
    actors, tables = [], []
    with manifest.open(encoding='utf-8') as stream:
        for row in map(json.loads, stream):
            if row['object'].endswith('.FunctionUnlockDataTable'):
                tables.append(row)
            elif (row['kind'] == 'RuntimeActor' and row['class'] in required
                  and '.PersistentLevel.' in row['object']
                  and row['object'].rsplit('.', 1)[-1].startswith(row['class'] + '_')):
                actors.append(row)
    table, = tables

    def capture(row):
        origin = Path(row['source_capture'])
        return origin.parents[len(Path(row['file']).parts) - 1] if origin.suffix == '.jsonl' else origin

    party = [row for row in actors if capture(row) == capture(table)]
    if len(party) != len(required) or {row['class'] for row in party} != required:
        raise ValueError(f'Expected exactly four character actors and their weapons in {capture(table)}, found {len(party)}')
    selected = [*party, table]
    target.mkdir()
    for row in selected:
        relative = Path(row['file'])
        if relative.is_absolute() or '..' in relative.parts or relative.parts[0] != 'data':
            raise ValueError('Resource path escapes data directory')
        content = (source / relative).read_bytes()
        if hashlib.sha256(content).hexdigest() != row['sha256']:
            raise ValueError('Resource differs from imported source fingerprint: ' + str(relative))
        destination = target / relative
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(content)
    (target / 'StarterRoster.json').write_text(json.dumps([
        'player_033_adler', 'Player_020_Haniel', 'player_046_male']), encoding='utf-8')
    shutil.copytree(source / 'Maps', target / 'Maps')
    shutil.copytree(source / 'patchersdk', target / 'patchersdk')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assets', type=Path, default=ROOT / 'Resources')
    args = parser.parse_args()
    configure_decoder()
    server = Server()
    fixture = server.directory / 'captured-switch-assets'
    captured_fixture(args.assets.resolve(), fixture)
    server.config.update(ProtocolProfile='current', PlayerCharacter='Player_019_Mint', AssetsPath=str(fixture))
    client = None
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] Character switch UDP ' + message, flush=True)

    try:
        server.start()
        with socket.create_connection(('127.0.0.1', server.sdk), timeout=3) as sdk:
            assert sdk_read(sdk)[0] == 1120
            login = struct.pack('<IHH', 44, 40, 20) + bytes(28) + struct.pack('<4H', 4, 8, 12, 16)
            login += struct.pack('<5I', 40, 1, 2, 3, 4) + struct.pack('<I', 9) + b'extension\0'
            sdk.sendall(sdk_frame(1106, login))
            message, travel = sdk_read(sdk)
            check(message == 1117 and flat_string(travel, 8).endswith('Player_019_Mint_C'),
                  'SDK identifies the captured initial character')
        client = SwitchClient(server.udp, network_version=0, player_state_channel_open=True)
        client.handshake()
        client.control(0, Bits().write(8, 1).write(32, 0).string('').write(16, 0))
        client.control(5, Bits().string('response').string('/Game/test').write(8, 0)
                       .string(flat_string(travel, 1)).string('Windows'))
        client.control(4, Bits().write(32, 100000))
        client.control(9)
        pawns = {channel: row[0] for channel, row in client.actors.items()
                 if client.actor_layout(channel) == 'HTPlayerCharacter'}
        weapons = {row[0]: channel for channel, row in client.actors.items()
                   if client.actor_layout(channel) == 'WeaponBase'}
        check(len(pawns) == len(weapons) == 4, 'four captured characters own four separately decoded weapon actors')
        actor_count = len(client.actors)
        state = dict(client.properties[5, 'PlayerState'])
        by_slot = {client.properties[channel, 'HTPlayerCharacter']['item_net_id_solt']: channel for channel in pawns}

        def visibility(selected, snapshot=None):
            view = client.properties if snapshot is None else snapshot
            for channel, pawn in pawns.items():
                properties = view[channel, 'HTPlayerCharacter']
                check(properties['hidden'] == (channel != selected)
                      and properties['is_controlled_character'] == (channel == selected)
                      and properties['role'] == 3
                      and properties['remote_role'] == (2 if channel == selected else 1)
                      and properties['controller'] == (client.actors[3][0] if channel == selected else 0),
                      f'pawn channel {channel} visibility and control follow the selected character')
                weapon = view[weapons[properties['current_weapon']], 'WeaponBase']
                check(weapon['hidden'] == (channel != selected) and weapon['owner'] == pawn
                      and weapon['owner_character'] == pawn and weapon['attach_parent'] == pawn,
                      f'weapon channel {weapons[properties["current_weapon"]]} remains attached to its owning pawn')

        visibility(4)
        client.rpc(3, 69, Bits().packed(pawns[4]))
        check(client.properties[4, 'HTPlayerCharacter']['server_ready_flag'], 'initial possession becomes ready only after acknowledgement')
        current = 4
        ids = {1: '1019', 2: '1033', 3: '1020', 4: '1046'}
        for slot in (2, 1, 3, 1, 4, 1):
            target = by_slot[slot]
            before = len(client.rpcs)
            change = Bits().write(32, slot).write(32, 1).write(1, 1).name(ids[slot])
            client.rpc(current, 188, change)
            messages = [(index, data) for channel, _, index, data in client.rpcs[before:]
                        if channel == 3 and index in (119, 42, 13)]
            check([index for index, _ in messages] == [42, 13, 119], 'restart, location and change packets arrive in order')
            restart, location, changed = [Bits(data.data, data.length) for _, data in messages]
            check(restart.read(1) == 1 and restart.packed() == pawns[target] and restart.pos == restart.length,
                  'restart targets the selected existing pawn')
            check(location.read(1) == 1 and location.vector() == client.expected_spawn and location.read(1) == 0
                  and location.pos == location.length, 'verified location payload follows restart for the reused actor')
            check(changed.read(1) == 1 and changed.name() == ids[slot]
                  and changed.read(1) == 1 and changed.name() == ids[state['curr_character_net_id_solt']]
                  and changed.pos == changed.length, 'old and new character IDs decode completely')
            visibility(target, client.controller_snapshot)
            check(not client.properties[target, 'HTPlayerCharacter']['server_ready_flag'], 'new pawn remains unready during handoff')
            client.rpc(3, 69, Bits().packed(pawns[current]))
            check(not client.properties[target, 'HTPlayerCharacter']['server_ready_flag'], 'late old-pawn acknowledgement is ignored')
            client.rpc(3, 69, Bits().packed(pawns[target]))
            check(client.properties[target, 'HTPlayerCharacter']['server_ready_flag'], 'matching pawn acknowledgement completes handoff')
            current = target
            state = dict(client.properties[5, 'PlayerState'])
        check(len(client.actors) == actor_count, 'repeated Mint/Adler/Haniel/male switches reuse all actors and channels')
        server.stop()
        assert_released(server)
        check(server.process is None, 'normal stop releases SDK, UDP and HTTP listeners')
        print(f'[RESULT] Character switch UDP {checks} passed; original client not run; artifacts: {server.directory}', flush=True)
    finally:
        if client is not None:
            client.close()
        if server.process is not None:
            server.stop()


if __name__ == '__main__':
    main()
