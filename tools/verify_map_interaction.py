"""Independent TCP archive decode and UDP LevelTransfer checks; temporary accounts, data and ports."""
import json
import socket
import sqlite3
import struct
import shutil
import sys
from pathlib import Path

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, flat_field, sdk_frame, sdk_read
from verify_mintserver import Server, assert_released
from verify_map_teleport import move
from verify_character_actions import component_rpc, state
from verify_native_login import login_payload


def decode_records(payload):
    decoded_size = struct.unpack_from('<I', payload, len(payload)-4)[0]
    assert payload[0] & 15 == 0
    literal, cursor = payload[0] >> 4, 1
    if literal == 15:
        while True:
            extension = payload[cursor]; cursor += 1; literal += extension
            if extension != 255:
                break
    assert cursor + literal + 4 == len(payload) and literal == decoded_size
    flat = payload[cursor:cursor+literal]
    role = struct.unpack_from('<Q', flat, flat_field(flat, 0))[0]
    field = flat_field(flat, 1); vector = field + struct.unpack_from('<I', flat, field)[0]
    size = struct.unpack_from('<I', flat, vector)[0]
    archive = flat[vector+4:vector+4+size]; cursor = 0
    def number():
        nonlocal cursor
        result = struct.unpack_from('<i', archive, cursor)[0]; cursor += 4; return result
    def text(encoding):
        nonlocal cursor
        length = number(); result = archive[cursor:cursor+length]; cursor += length
        assert result.endswith(bytes(2 if encoding == 'utf-16-le' else 1))
        return result.decode(encoding).rstrip(chr(0))
    assert number() == 0
    record_count = number(); assert record_count in (2, 3)
    records = {}
    declarations = [('TeleportRecord', [8,2]), ('MiniMapFogRecord', [8])]
    if record_count == 3:
        declarations.append(('MailRecord', [8,2,2,8,8,8,8,8,8,8,3,3,2,2,2,2,2,2,8]))
    for expected_name, expected_types in declarations:
        assert text('utf-8') == expected_name
        capacity, rows, columns = number(), number(), number()
        assert capacity >= rows and columns == len(expected_types) and archive[cursor] == 0
        cursor += 1
        assert list(archive[cursor:cursor+columns]) == expected_types; cursor += columns
        values = []
        for _ in range(rows):
            cells = []
            for kind in expected_types:
                if kind == 8: cells.append(text('utf-16-le'))
                elif kind == 2: cells.append(number())
                elif kind == 3:
                    cells.append(struct.unpack_from('<q', archive, cursor)[0]); cursor += 8
                else: raise AssertionError('Unknown native record type')
            if expected_name == 'MailRecord': values.append(cells)
            else:
                values.append(cells[0])
                if columns == 2: assert cells[1] == 1
        records[expected_name] = values
    assert cursor == len(archive)
    return role, records


def verify_custom_marks(client, server, role, passed):
    evidence = json.loads(wire.CURRENT_EVIDENCE.read_bytes())
    rpc = {name: index for name, layout, index, *_ in evidence['rpcs'] if layout == 'PlayerState'}

    def marks():
        with sqlite3.connect(server.config['DatabasePath']) as database:
            row = database.execute('SELECT data_json FROM player_features WHERE account_id=? AND feature_key=?',
                                   (role, 'map.custom_marks.v1')).fetchone()
        return json.loads(row[0]) if row else []

    def add(level, label):
        # UdpClient.rpc supplies the presence bit for the first parameter.
        data = Bits().string(level).write(1, 1).name('AreaA').write(1, 0).write(1, 1).write(32, 2).write(1, 1)
        for coordinate in (20.5, -12.25, 4.0):
            data.write(64, int.from_bytes(struct.pack('<d', coordinate), 'little'))
        data.write(1, 1).write(32, 3).write(1, 1).string(label)
        client.rpc(5, rpc['ServerAddMiniMapCustomMarkIcon'], data)

    def delete(name, data, expected):
        before = len(client.rpcs)
        client.rpc(5, rpc[name], data)
        replies = [bits for channel, layout, index, bits in client.rpcs[before:]
                   if channel == 5 and layout == 'PlayerState' and index == rpc['ClientDeleteMiniMapCustomMarkIcon']]
        ids = []
        for bits in replies:
            assert bits.read(1) and bits.read(1)
            ids.append(bits.string())
            assert bits.read(2) == 0 and bits.pos == bits.length
        assert sorted(ids) == sorted(expected), (ids, expected)

    add('OtherMap', 'wrong level')
    assert not marks()
    add('XL_map_bigworld_test', 'first')
    first, = marks()
    assert first['LevelName'] == 'bigworld' and first['Location'] == [20.5, -12.25, 4.0]
    assert first['Floor'] == 2 and first['GameplayAreaId'] == 'AreaA'
    key = first['UniqueId']
    data = Bits().string(key).write(1, 1).write(32, 5).write(1, 1).string('changed')
    client.rpc(5, rpc['ServerModifyMiniMapCustomMarkIcon'], data)
    assert marks() == [dict(first, IconIndex=5, Description='changed')]
    passed('custom mark add and modify preserve map, area, floor and position and reject another map')
    delete('ServerDeleteMiniMapCustomMarkIcon', Bits().string(key), [key])
    assert not marks()
    delete('ServerDeleteMiniMapCustomMarkIcon', Bits().string(key), [])
    add('bigworld', 'second')
    add('/Game/Maps/Map_bigworld/XL_map_bigworld_test', 'third')
    ids = [mark['UniqueId'] for mark in marks()]
    assert len(set(ids)) == 2
    delete('ServerDeleteAllMiniMapCustomMarkIcons', None, ids)
    assert not marks()
    passed('single and bulk deletes notify each committed ID once, including duplicate delete rejection')


def main():
    _, _, rpc = wire.load_current_profile('Player_019_Mint')
    server = Server(); client = None; sdk = None; other_sdk = None; checks = 0
    def passed(label):
        nonlocal checks
        checks += 1; print('[PASS] Map interaction ' + label, flush=True)
    resources = server.directory/'map-assets'; (resources/'data').mkdir(parents=True); (resources/'Maps').mkdir()
    shutil.copytree(ROOT/'Resources/patchersdk', resources/'patchersdk')
    (resources/'Maps/Worlds.json').write_bytes((ROOT/'Resources/Maps/Worlds.json').read_bytes())
    def dump(name, *rows):
        (resources/'data'/name).write_text(''.join(json.dumps(row)+chr(10) for row in rows), encoding='utf-8')
    character_class = '/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C'
    dump('player.jsonl', {'kind':'ClassDefaults','object':'/Game/Blueprints/Character/Player/Player_019_Mint.Default__Player_019_Mint_C',
         'class':character_class,'is_default':True,'values':{'DefaultCharacterID':'1019','GrantedAbilities':[], 'PassiveAbilities':[], 'DefaultWeaponList':[]}})
    dump('ui.jsonl', {'kind':'DataTable','object':'/Game/FunctionUnlockDataTable.FunctionUnlockDataTable'}, {'row':'ditu','values':{'ID':'ditu'}})
    dump('fog.jsonl', {'kind':'DataTable','object':'/Game/DT_MiniMapFogBlock.DT_MiniMapFogBlock'},
         {'row':'fog','values':{'BelongsLevel':'XL_map_bigworld_test','DefaultUnlock':True}},
         {'row':'other','values':{'BelongsLevel':'other','DefaultUnlock':True}})
    destination = [1000, 2000, 300]
    dump('points.jsonl', {'kind':'DataTable','object':'/Game/DT_TeleportPoint.DT_TeleportPoint'}, {'row':'point','values':{
        'BelongsLevel':'XL_map_bigworld_test','UnlockFogID':'fog','bCanTeleport':True,'bOverrideTeleportTransform':False,
        'Transform':{'Translation':dict(zip('XYZ',destination)),'Rotation':dict(X=0,Y=0,Z=0,W=1),'Scale3D':dict(X=1,Y=1,Z=1)},
        'CameraRotation':dict(Pitch=0,Yaw=90,Roll=0)}})
    server.config.update(ProtocolProfile='current', PlayerCharacter='Player_019_Mint', AssetsPath=str(resources),
                         DatabaseEnabled=True, DatabasePath=str(server.directory/'players.sqlite3'), UnlockAllMapRecords=True)
    actual_resources = '--actual-resources' in sys.argv[1:]
    if actual_resources:
        server.config['AssetsPath'] = str(ROOT/'Resources')
    try:
        server.start()
        sdk = socket.create_connection(('127.0.0.1',server.sdk),timeout=3); sdk.settimeout(4)
        assert sdk_read(sdk)[0] == 1120
        sdk.sendall(sdk_frame(1106, login_payload('map-test', '')))
        command, travel = sdk_read(sdk); assert command == 1117
        role = struct.unpack_from('<Q',travel,flat_field(travel,7))[0]
        other_sdk = socket.create_connection(('127.0.0.1',server.sdk),timeout=3)
        assert sdk_read(other_sdk)[0] == 1120
        other_sdk.sendall(sdk_frame(1106, login_payload('different-map-account','')))
        assert sdk_read(other_sdk)[0] == 1117
        client = UdpClient(server.udp,network_version=0,player_state_channel_open=True)
        client.handshake(); client.control(0,Bits().write(8,1).write(32,0).string('').write(16,0))
        client.control(5,Bits().string('response').string('/Game/test').write(8,0).string(flat_string(travel,1)).string('Windows'))
        client.control(4,Bits().write(32,100000));client.control(9)
        client.rpc(3,rpc['ServerAcknowledgePossession'],Bits().packed(client.actors[4][0]));client.rpc(3,rpc['ServerRequestActorItems'])
        message,payload = sdk_read(sdk); assert message == 1649
        actual_role, records = decode_records(payload)
        other_sdk.settimeout(0.25)
        try:
            sdk_read(other_sdk)
            raise AssertionError('Map records leaked to a different TCP identity')
        except socket.timeout:
            pass
        other_sdk.close(); other_sdk = None
        verify_custom_marks(client, server, role, passed)
        if actual_resources:
            fog_rows = [json.loads(line) for line in (ROOT/'Resources/data/DataTable/MiniMap/DT_MiniMapFogBlock.jsonl').read_text(encoding='utf-8-sig').splitlines() if line.strip()][1:]
            expected_fog = [row['row'] for row in fog_rows if row['values']['BelongsLevel'] == 'XL_map_bigworld_test']
            tp_rows = [json.loads(line) for line in (ROOT/'Resources/data/DataTable/DT_TeleportPoint.jsonl').read_text(encoding='utf-8-sig').splitlines() if line.strip()][1:]
            expected_tp = [row['row'] for row in tp_rows if row['values']['BelongsLevel'] == 'XL_map_bigworld_test']
            assert actual_role == role and sorted(records['MiniMapFogRecord']) == sorted(expected_fog) and len(expected_fog) == 10
            assert sorted(records['TeleportRecord']) == sorted(expected_tp) and len(expected_tp) >= 60
            passed(f'actual resources deliver ten bigworld fog IDs and {len(expected_tp)} native teleport destinations')
            before = len(client.rpcs)
            client.rpc(5, rpc['ServerMapIconTransfer'], Bits().string('WertheimerTower_001').write(1, 0))
            requests = [(name, index, data) for _, name, index, data in client.rpcs[before:] if name == 'StateManagerComponent' and index == 5]
            assert len(requests) == 1
            data = requests[0][2]; assert data.read(1) == 1 and data.read(7) == 24 and data.read(32) == 5
            assert data.read(8) == 12 and data.string() == 'XL_map_bigworld_test' and data.read(8) == 12
            parts = [[float(value) for value in part.split(',')] for part in data.string().split('|')]
            assert abs(parts[0][0] - (-94186.603897)) < 1e-4 and abs(parts[0][1] - 164739.603897) < 1e-4 and abs(parts[0][2] - 4185.551478) < 1e-4
            passed('actual resources resolve native teleport destination override over UDP')
            server.stop(); assert_released(server); passed('actual-resource smoke stops cleanly with temporary player data')
            print(f'[RESULT] Actual map resources {checks} passed; synthetic client only; artifacts: {server.directory}')
            return
        assert actual_role == role and records == {'TeleportRecord':['point'],'MiniMapFogRecord':['fog']}
        passed('UDP initialization delivers role-scoped map records over the authenticated TCP connection')
        before = len(client.rpcs)
        client.rpc(5,rpc['ServerMapIconTransfer'],Bits().string('point').write(1,0))
        requests = [(name,index,data) for _,name,index,data in client.rpcs[before:] if name == 'StateManagerComponent' and index == 5]
        locations = [(name,index,data) for _,name,index,data in client.rpcs[before:] if name == 'PlayerControllerBase' and index == 13]
        assert len(requests) == 1 and len(locations) == 1, (
            server.directory, [(channel,name,index,data.length) for channel,name,index,data in client.rpcs[before:]])
        loc_data = locations[0][2]
        assert loc_data.read(1) == 1
        assert [struct.unpack('<d',loc_data.read(64).to_bytes(8,'little'))[0] for _ in range(3)] == destination
        data = requests[0][2];assert data.read(1) == 1 and data.read(7) == 24 and data.read(32) == 5
        def argument_string():
            assert data.read(8) == 12
            return data.string()
        assert argument_string() == 'XL_map_bigworld_test'
        assert [[float(value) for value in part.split(',')] for part in argument_string().split('|')] == [[1000,2000,300],[0,0,0],[1,1,1]]
        assert data.read(8) == 4 and data.read(32) == 1 and argument_string() == ''
        assert data.read(8) == 16
        assert [struct.unpack('<d',data.read(64).to_bytes(8,'little'))[0] for _ in range(3)] == [0,90,0]
        assert data.read(32) == 0 and data.read(32) == 0 and data.read(2) == 2
        assert data.read(2) == 0 and data.read(1) == 0 and data.pos == data.length
        passed('map click emits native LevelTransfer with exact arguments and current empty wrapper encoding')
        client.rpc(4,42,move(1,destination))
        def saved():
            with sqlite3.connect(server.config['DatabasePath']) as database:
                player=json.loads(database.execute('SELECT data_json FROM players WHERE account_id=?',(role,)).fetchone()[0])
                feature=json.loads(database.execute('SELECT data_json FROM player_features WHERE account_id=? AND feature_key=?',(role,'mapRecords:bigworld')).fetchone()[0])
                return player,feature
        assert saved()[0]['position'] != destination
        component_rpc(client,'StateManagerComponent',4,state(24,False,1,applied=True))
        player,feature = saved();assert player['position'] == destination and feature['LastTeleport'] == 'point'
        passed('destination movement alone cannot commit; owned state exit atomically persists map arrival')
        message,payload = sdk_read(sdk); assert message == 1649 and decode_records(payload)[0] == role
        passed('completed travel publishes a new bounded TCP snapshot without concurrent frame corruption')
        before=len(client.rpcs);client.rpc(5,rpc['ServerMapIconTransfer'],Bits().string('missing').write(1,0))
        assert not any(name=='StateManagerComponent' and index==5 for _,name,index,_ in client.rpcs[before:])
        passed('unknown map destinations remain rejected')
        sdk.close();sdk=None;client.close();client=None
        server.stop();assert_released(server);passed('normal stop releases TCP and UDP resources')
        print(f'[RESULT] Map interaction {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client:client.close()
        if sdk:sdk.close()
        if other_sdk:other_sdk.close()
        server.stop()

if __name__ == '__main__':
    main()
