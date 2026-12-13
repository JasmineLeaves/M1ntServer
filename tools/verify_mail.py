"""Native mail RPC -> transactional player state -> authenticated TCP records and UDP inventory; loopback only."""
import json
import select
import socket
import sqlite3
import struct
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_map_interaction import decode_records
from verify_native_login import login_payload
from verify_mintserver import Server, assert_released

MATERIAL = 'SkillUpMaterial_01_lv1'
INGREDIENT = 'food_material_0001'
CRAFTED = 'SkillUpMaterial_01_lv2'
FILLER = 'SkillUpMaterial_02_lv1'


def main():
    evidence = json.loads((ROOT/'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_bytes())
    for row in evidence['layouts']:
        if row['variant'] in (None, 'player_033_adler'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields'] if not field['reference_custom_index']})
    display = json.loads((ROOT/'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json').read_bytes())
    for field in display['controlled_fields']:
        if 'player_033_adler' in field['layout']:
            wire.LAYOUTS['HTPlayerCharacter'][1][field['command']['relative_handle']] = ('is_controlled_character', 'PropertyBool')
    server = Server(); client = sdk = other_sdk = None; checks = 0
    server.config.update(ProtocolProfile='current', PlayerCharacter='player_033_adler', DatabaseEnabled=True,
                         DatabasePath=str(server.directory/'players.sqlite3'))
    rules = {'Enabled': True, 'MailTemplates': [
        {'Id':'gift','Title':'邮件标题','Body':'中文正文','Sender':'Mail fixture','LifetimeSeconds':3600,
         'Rewards':[{'TemplateId':MATERIAL,'Quantity':11}]},
        {'Id':'info','Title':'Info','Body':'Body','LifetimeSeconds':3600,'Rewards':[]},
        {'Id':'bundle','Title':'Bundle','Body':'Body','LifetimeSeconds':3600,
         'Rewards':[{'TemplateId':MATERIAL,'Quantity':7},{'TemplateId':INGREDIENT,'Quantity':3,'Container':'STORE'}]},
        {'Id':'recipe','Title':'Recipe','Body':'Body','LifetimeSeconds':3600,
         'Rewards':[{'TemplateId':CRAFTED,'Quantity':1}]},
        {'Id':'expires','Title':'Expires','Body':'Body','LifetimeSeconds':3,'Rewards':[]}]}
    (server.directory/'reference-assets/Activities.json').write_text(json.dumps(rules), encoding='utf8')
    catalog = json.loads((ROOT/'Resources/InventoryCatalog.json').read_bytes())
    catalog['Containers']['CONSUMABLE']['Capacity'] = 2
    (server.directory/'reference-assets/InventoryCatalog.json').write_text(json.dumps(catalog), encoding='utf8')

    def passed(label):
        nonlocal checks
        checks += 1; print('[PASS] Mail loopback ' + label, flush=True)

    def query(sql, args=()):
        with sqlite3.connect(server.config['DatabasePath']) as database:
            return database.execute(sql, args).fetchall()

    def saved():
        return json.loads(query("SELECT data_json FROM player_features WHERE account_id=? AND feature_key='activities.v1'", (account,))[0][0])

    def quantity():
        return query('SELECT COALESCE(SUM(quantity),0) FROM inventory WHERE account_id=?', (account,))[0][0]

    def command(text):
        path = server.directory/'server.log'; marker = f'UDP {server.config["UdpAddress"]};'
        before = path.read_text(encoding='utf8').count(marker)
        server.process.stdin.write((text+'\n/status\n').encode()); server.process.stdin.flush()
        deadline = time.monotonic()+5
        while time.monotonic()<deadline:
            if path.read_text(encoding='utf8').count(marker)>before: return
            if server.process.poll() is not None: raise AssertionError('Server exited during mail command')
            time.sleep(.025)
        raise AssertionError('Mail command did not reach world thread')

    def connect():
        sock = socket.create_connection(('127.0.0.1', server.sdk), timeout=3); sock.settimeout(4)
        assert sdk_read(sock)[0] == 1120
        sock.sendall(sdk_frame(1106, login_payload('mail-fixture', '')))
        message, travel = sdk_read(sock); assert message == 1117
        candidate = UdpClient(server.udp, network_version=0, player_state_channel_open=True)
        try:
            candidate.handshake(); candidate.control(0, Bits().write(8,1).write(32,0).string('').write(16,0))
            candidate.control(5, Bits().string('response').string('/Game/test').write(8,0).string(flat_string(travel,1)).string('Windows'))
            candidate.control(4, Bits().write(32,100000)); candidate.control(9)
            candidate.rpc(3,69,Bits().packed(candidate.actors[4][0])); candidate.rpc(3,208)
            return sock, candidate
        except BaseException:
            sock.close(); candidate.close(); raise

    def receive(predicate):
        deadline=time.monotonic()+5
        while time.monotonic()<deadline:
            message, payload=sdk_read(sdk); assert message==1649
            role, records=decode_records(payload)
            assert role==account
            if predicate(records['MailRecord']): return records
        raise AssertionError('Expected mail record snapshot not received')

    def request(op, id='mail-1', extra=False, channel=5):
        body=Bits().write(16,int(op<=6))
        if op<=6:
            blob=struct.pack('<i',len(id)+1)+id.encode()+b'\0'
            body.write(6,14).write(1,1).packed(0).write(16,len(blob))
            for value in blob: body.write(8,value)
        body.write(32,0).write(32,op)
        if extra: body.write(1,1)
        client.rpc(channel,679,body)

    def notify_types(start):
        result=[]
        for channel, name, index, payload in client.rpcs[start:]:
            if channel==3 and index==133:
                r=Bits(payload.data,payload.length); assert r.read(1)==1; r.packed(); assert r.read(1)==1
                result.append(r.read(7))
        return result

    def stack_updates(start):
        updates={}
        for channel, name, index, payload in client.rpcs[start:]:
            if channel!=3 or index!=133: continue
            r=Bits(payload.data,payload.length); assert r.read(1)==1
            inventory=r.packed(); assert inventory and r.read(1)==1
            kind=r.read(7)
            if kind not in (1,8): continue
            assert r.read(1)==1 and r.read(16)==1
            template=r.name(); slot=r.read(32); serial=r.read(32); amount=r.read(64)
            assert slot and serial==0x80000000
            assert r.read(32)==0 and r.read(64)==0 and r.read(64)==0
            assert all(r.read(16)==0 for _ in range(6))
            assert r.f64()==0 and r.read(64)==0 and r.read(1)==0 and r.read(32)==0 and r.string()==''
            assert r.read(1)==1 and r.read(16)==1 and r.read(6)==(7 if kind==8 else 6)
            assert r.name()==0 and r.read(16)==(8 if kind==8 else 4)
            assert r.read(64 if kind==8 else 32)==(amount if kind==8 else 0)
            assert r.read(32)==0 and r.pos==r.length
            assert template not in updates
            updates[template]=(kind,slot,serial,amount)
        return updates

    try:
        server.start(); sdk, client=connect()
        account=query("SELECT user_id FROM accounts WHERE kind='sandbox'")[0][0]
        initial=receive(lambda rows:not rows)
        passed('empty inbox initializes on a map without map records')
        other_sdk=socket.create_connection(('127.0.0.1',server.sdk),timeout=3); assert sdk_read(other_sdk)[0]==1120
        other_sdk.sendall(sdk_frame(1106,login_payload('mail-other',''))); assert sdk_read(other_sdk)[0]==1117
        command(f'/activity mail-send gift mail-1 @{account}')
        row=receive(lambda rows:len(rows)==1)['MailRecord'][0]
        assert row[0]=='mail-1' and row[3]=='邮件标题' and row[5]=='中文正文' and row[8]==f'{MATERIAL},11' and row[14:16]==[0,0]
        passed('delivery emits native 19-column UTF16 mail and immutable attachments')
        before=saved(); request(6,extra=True); assert saved()==before and quantity()==0
        passed('trailing request data is rejected before rewards or receipt writes')
        request(5); assert receive(lambda rows:rows[0][14]==1)['MailRecord'][0][15]==0
        request(3); receive(lambda rows:rows[0][13]==1)
        request(2); assert not saved()['Mail']['mail-1']['Deleted']
        request(4); receive(lambda rows:rows[0][13]==0)
        passed('read, star, blocked deletion and unstar use observed operations')
        start=len(client.rpcs); request(6); receive(lambda rows:rows[0][15]==1)
        assert quantity()==11 and 1 in notify_types(start)
        before=saved()['Receipts']; start=len(client.rpcs); request(6)
        assert quantity()==11 and saved()['Receipts']==before and not notify_types(start)
        passed('single claim adds inventory after save; replay emits no duplicate inventory')
        command(f'/activity mail-send gift mail-2 @{account}')
        receive(lambda rows:len(rows)==2)
        before=saved()
        with sqlite3.connect(server.config['DatabasePath']) as db:
            db.execute("CREATE TRIGGER reject_mail BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture'); END")
        request(7); assert saved()==before and quantity()==11
        with sqlite3.connect(server.config['DatabasePath']) as db: db.execute('DROP TRIGGER reject_mail')
        start=len(client.rpcs); request(7); receive(lambda rows:all(row[15]==1 for row in rows))
        assert quantity()==22 and 8 in notify_types(start)
        passed('claim-all database failure rolls back; retry sends absolute stack quantity')
        request(8); receive(lambda rows:not rows)
        assert all(mail['Deleted'] for mail in saved()['Mail'].values())
        passed('delete-read removes eligible mail while preserving durable delivery tombstones')
        other_sdk.settimeout(.25)
        try: other_sdk.recv(1); raise AssertionError('Mail leaked to another authenticated identity')
        except socket.timeout: pass
        passed('other authenticated SDK identity receives no player mail')
        client.close(); client=None; sdk.close(); sdk=None; other_sdk.close(); other_sdk=None
        server.stop(); assert_released(server); server.start(); sdk,client=connect()
        receive(lambda rows:not rows)
        command(f'/activity mail-send gift mail-1 @{account}'); request(6)
        assert quantity()==22 and saved()['Mail']['mail-1']['Deleted']
        passed('cold restart and fresh admission retain claimed/deleted deduplication')
        command(f'/activity mail-send expires expires @{account}')
        expires = receive(lambda rows:len(rows)==1 and rows[0][0]=='expires')['MailRecord'][0][11]
        with sqlite3.connect(server.config['DatabasePath']) as db:
            db.execute("CREATE TRIGGER reject_expiry BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture'); END")
        time.sleep(max(0, expires - time.time()) + .5)
        client.rpc(3,208)
        assert server.process.poll() is None and not saved()['Mail']['expires']['Expired']
        if select.select([sdk], [], [], .2)[0]:
            message, payload = sdk_read(sdk)
            assert message == 1649 and decode_records(payload)[1]['MailRecord'][0][0] == 'expires'
        with sqlite3.connect(server.config['DatabasePath']) as db:
            db.execute('DROP TRIGGER reject_expiry')
        receive(lambda rows:not rows)
        assert saved()['Mail']['expires']['Expired'] and not saved()['Mail']['expires']['Deleted']
        passed('expiry retries a failed save and removes the inbox row after commit without another UDP request')
        command(f'/activity mail-send bundle bundle-1 @{account}')
        row=receive(lambda rows:len(rows)==1 and rows[0][0]=='bundle-1')['MailRecord'][0]
        assert row[8]==f'{MATERIAL},7;{INGREDIENT},3'
        start=len(client.rpcs); request(6,'bundle-1'); receive(lambda rows:rows[0][15]==1)
        updates=stack_updates(start)
        assert set(updates)=={MATERIAL,INGREDIENT} and updates[MATERIAL][0]==8 and updates[INGREDIENT][0]==1
        assert updates[MATERIAL][3]==29 and updates[INGREDIENT][3]==3 and quantity()==32
        before=saved()['Receipts']; start=len(client.rpcs); request(6,'bundle-1')
        assert not stack_updates(start) and saved()['Receipts']==before and quantity()==32
        passed('multiple attachments merge an existing stack and add a distinct item without replay rewards')
        client.control(23,Bits().string('mail fixture reconnect'))
        client.close(); client=None; sdk.close(); sdk=None; sdk,client=connect()
        receive(lambda rows:len(rows)==1 and rows[0][15]==1)
        reloaded=stack_updates(0)
        assert set(reloaded)==set(updates)
        for template, update in updates.items():
            assert reloaded[template]==(1,*update[1:])
        request(8); receive(lambda rows:not rows)
        assert quantity()==32 and saved()['Mail']['bundle-1']['Deleted']
        passed('reconnect reloads committed stack identities and deleting claimed mail preserves inventory')
        command(f'/activity mail-send recipe recipe-mail @{account}')
        receive(lambda rows:len(rows)==1 and rows[0][0]=='recipe-mail')
        start=len(client.rpcs); request(6,'recipe-mail'); receive(lambda rows:rows[0][15]==1)
        crafted=stack_updates(start)[CRAFTED]
        assert crafted[0]==1 and crafted[3]==1
        start=len(client.rpcs)
        command(f'/inventory decompose {CRAFTED} 1 recipe-1 @{account}')
        client.rpc(3,208)
        recipe_updates=stack_updates(start)
        assert recipe_updates=={MATERIAL:(8,*updates[MATERIAL][1:3],32), CRAFTED:(8,*crafted[1:3],0)}
        assert quantity()==35
        start=len(client.rpcs)
        command(f'/inventory decompose {CRAFTED} 1 recipe-1 @{account}')
        client.rpc(3,208)
        assert not stack_updates(start) and quantity()==35
        passed('recipe command consumes the mailed item and synchronizes both absolute quantities once')

        start=len(client.rpcs)
        command(f'/inventory grant {MATERIAL} 1 grant-material @{account}')
        command(f'/inventory grant {FILLER} 1 grant-filler @{account}')
        command(f'/inventory grant gold 1100 grant-gold @{account}')
        command(f'/inventory grant gold 1100 grant-gold @{account}')
        client.drain()
        before_compose=stack_updates(start)
        assert set(before_compose)=={MATERIAL,FILLER} and before_compose[MATERIAL][3]==33
        assert query("SELECT quantity FROM inventory WHERE account_id=? AND template_id='gold'", (account,))==[(1100,)]
        start=len(client.rpcs)
        command(f'/inventory compose {CRAFTED} 11 compose-11 @{account}')
        client.drain()
        composed=stack_updates(start)
        assert list(composed)==[MATERIAL,CRAFTED]
        assert composed[MATERIAL]==(8,*before_compose[MATERIAL][1:3],0) and composed[CRAFTED][3]==11
        assert not query("SELECT quantity FROM inventory WHERE account_id=? AND template_id='gold'", (account,))
        start=len(client.rpcs)
        command(f'/inventory decompose {CRAFTED} 11 decompose-11 @{account}')
        client.drain()
        decomposed=stack_updates(start)
        assert list(decomposed)==[CRAFTED,MATERIAL] and decomposed[CRAFTED]==(8,*composed[CRAFTED][1:3],0)
        assert decomposed[MATERIAL][0]==1 and decomposed[MATERIAL][1]!=before_compose[MATERIAL][1] and decomposed[MATERIAL][3]==33
        client.control(23,Bits().string('recipe fixture reconnect'))
        client.close(); client=None; sdk.close(); sdk=None; sdk,client=connect()
        receive(lambda rows:len(rows)==1 and rows[0][15]==1)
        reloaded=stack_updates(0)
        assert set(reloaded)=={MATERIAL,FILLER,INGREDIENT}
        assert reloaded[MATERIAL]==decomposed[MATERIAL] and reloaded[FILLER]==before_compose[FILLER]
        passed('grants and full-container recipes are atomic, free space before ADD and reload the replacement identity')
        client.close(); client=None; sdk.close(); sdk=None; server.stop(); assert_released(server)
        print(f'[RESULT] Mail loopback {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None: client.close()
        if sdk is not None: sdk.close()
        if other_sdk is not None: other_sdk.close()
        server.stop()


if __name__=='__main__':
    main()
