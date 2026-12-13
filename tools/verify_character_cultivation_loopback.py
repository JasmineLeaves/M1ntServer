"""Temporary captured-shape fixtures exercise cultivation over real SDK/UDP and SQLite."""
import hashlib
import json
from pathlib import Path
import shutil
import socket
import sqlite3
import struct
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT, UdpClient, flat_string, sdk_frame, sdk_read
from verify_character_items import read_struct
from verify_mintserver import Server, assert_released


def fixture(directory):
    data = directory / 'data'
    data.mkdir()
    def table(name, rows, path=None):
        header = {'kind': 'DataTable', 'object': path or f'/Game/{name}.{name}'}
        (data / (name + '.jsonl')).write_text('\n'.join(json.dumps(row) for row in [header] + rows), encoding='utf8')
    def row(key, **values):
        return {'row': key, 'values': values}
    key = 'Player_019_Mint'
    inactive = 'player_090_elyms'
    table('DT_Character', [row(character_id, ElementData={'_type': '/Script/HTGame.CharacterItemData', 'value': {
        'CharacterActorClass': {'asset_path': f'/Game/Blueprints/Character/Player/{actor}.{actor}_C'},
        'PropModifyID': 'Mint_base', 'UpgradeModifyPackId': 'Mint_lv', 'BreakthroughPackId': 'Mint_Breakthrough',
        'UpgradePackId': 'character_Upgrade', 'AwakenCostItem': 'shard:1', 'MaxAwakenLevel': 2,
        'MaxAwakenAwardDropId': 'None'}}) for character_id, actor in [('1019', key), ('1090', inactive)]])
    (directory / 'StarterRoster.json').write_text(json.dumps([inactive]), encoding='utf8')
    shutil.copyfile(ROOT / 'Resources/CharacterAppearances.json', directory / 'CharacterAppearances.json')
    (data / 'actor.jsonl').write_text(json.dumps({'kind': 'ClassDefaults', 'object': f'/Game/Blueprints/Character/Player/{key}.Default__{key}_C',
        'class': f'/Game/Blueprints/Character/Player/{key}.{key}_C', 'is_default': True,
        'values': {'DefaultCharacterID': '1019', 'GrantedAbilities': [], 'PassiveAbilities': [], 'DefaultWeaponList': []}}), encoding='utf8')
    table('FunctionUnlockDataTable', [row('Menu', ID='Menu')])
    table('DT_PlayerPackData', [row('Mint_base', HPMaxBase=1000, AtkBase=100, DefBase=50, ChargeMax=100, SatietyMax=100)])
    table('DT_PlayerModifyPackData', [row('Mint_lv_' + str(level), ModifyData=[{'PropName': 'HPMaxBase', 'PropValue': (level-1)*100, 'ModifierOp': 'MODIFY_MODOP_ADDITIVE'}]) for level in range(1, 5)])
    table('DT_CharacterBreakthroughDataTable', [row('Mint_Breakthrough_0', MaxCharacterLevel=2, NeedMaxWorldLevel=0,
        NeedItems='', NeedGolds='', ModifyPackID='None', RewardItems=[]), row('Mint_Breakthrough_1', MaxCharacterLevel=4,
        NeedMaxWorldLevel=0, NeedItems='material:5', NeedGolds='gold:50', ModifyPackID='None', RewardItems=[{'ItemID':'DiceNormal','Amount':1}])])
    table('DT_CharacterUpgradeDataTable', [row('character_Upgrade_' + str(level), NeedExp=amount) for level,amount in [(2,300),(3,500),(4,700)]])
    table('DT_Items', [row('ExpCard', ElementData={'_type':'/Script/HTGame.ConsumableItemData','value':{'EXP':1000,'CostGold':'gold:200'}})])
    def step(level, gold, stage):
        return {'Level':level,'RequireTupoLevel':stage,'RequireAwakenLevel':0,'CostItems':[{'ID':'gold','Number':gold}]}
    table('DT_CharacterAbilityConfig', [row('1019', CharacterAbilityList=[{'key':'test-skill','value':{'AbilityType':{'value':2},'LevelsCostItems':[step(1,100,0),step(2,200,1)]}}], PassiveAbilityList=[], CityList=[])])
    table('DT_CharacterAbilityEffectConfig', [row('test-skill', AbilityGameplayTag={'TagName':'Ability.Skill'})])
    table('TestAwaken', [row('1019', AwakenEffectStructList=[{'EffectID':'Effect2','AwakenUnlockQuest':'None','AwakenType':{'value':0},'GEIdArray':[],
        'ModifyDataList':[{'_type':'/Script/HTGame.AwakenModifyStructSkill','value':{'SkillName':'test-skill','SkillLevel':2}}]}])], '/Game/DataTable/Character/Awaken/TestAwaken.TestAwaken')
    module_sha256 = active_module_sha256()
    (directory / 'CharacterExperienceRules.json').write_text(json.dumps({'ModuleSha256':module_sha256,
        'Source':'loopback fixture only, not captured original economy','UsesTargetLevelRow':True,'CurrencyId':'gold',
        'CurrencyNumerator':1,'CurrencyDenominator':5,'RetainOverflow':True}), encoding='utf8')
    rules = json.loads((ROOT / 'Resources/Activities.json').read_bytes())
    rewards = {'gold': 1000, 'ExpCard': 2, 'material': 5, 'shard': 1}
    rules['SignInRewards'] = [[{'TemplateId': name, 'Quantity': amount} for name, amount in rewards.items()]]
    for name in ('Commissions', 'Activities', 'StaminaActions', 'MailTemplates'):
        rules[name] = []
    (directory / 'Activities.json').write_text(json.dumps(rules), encoding='utf8')
    # The economy and item names in this regression are local fixture rules.
    items = {name: {'Type': 'FixtureStack', 'MaxAmount': 10000, 'Ordinary': True}
             for name in (*rewards, 'DiceNormal')}
    catalog = {'Format': 'MintServerInventory-v1', 'ModuleSha256': module_sha256,
               'Sources': [{'File': 'DT_Items.jsonl', 'Package': '/Game/DT_Items.DT_Items', 'Rows': 1,
                            'Sha256': hashlib.sha256((data / 'DT_Items.jsonl').read_bytes()).hexdigest()}],
               'Items': items, 'Containers': {'CONSUMABLE': {'Capacity': 100, 'CanRepeat': False, 'Types': ['FixtureStack']}},
               'Compose': {'ExpCard': []}, 'Decompose': {'ExpCard': []}}
    (directory / 'InventoryCatalog.json').write_text(json.dumps(catalog), encoding='utf8')


def active_module_sha256():
    return json.loads((ROOT / 'docs/protocol-update/2026-12-05/sdk-network-evidence.json').read_bytes())['module_sha256']


def wire_profile():
    return json.loads((ROOT / 'docs/protocol-update/2026-11-22/character-cultivation/protocol.spec.json').read_bytes())


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_bytes())
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {field['relative_handle']:(field['field'],field['current_kind'])
                for field in row['fields'] if not field['reference_custom_index']})
    display = json.loads((ROOT / 'docs/protocol-update/2026-11-22/formation-display/protocol.spec.json').read_bytes())
    for field in display['controlled_fields']:
        if 'Player_019_Mint' in field['layout']:
            wire.LAYOUTS['HTPlayerCharacter'][1][field['command']['relative_handle']] = ('is_controlled_character','PropertyBool')
    server=Server()
    directory=server.directory/'reference-assets'
    fixture(directory)
    server.config.update(ProtocolProfile='current', PlayerCharacter='Player_019_Mint', DatabaseEnabled=True, DatabasePath=str(server.directory/'players.sqlite3'))
    indices={row['name']:row['index'] for row in wire_profile()['rpc_bindings']}
    client=None
    checks=0
    def check(value,name):
        nonlocal checks
        assert value,name
        checks+=1
        print('[PASS] Cultivation UDP '+name,flush=True)
    def query(sql,args=()):
        with sqlite3.connect(server.config['DatabasePath'],timeout=5) as db:return db.execute(sql,args).fetchall()
    def character():
        rows = query('SELECT data_json FROM characters WHERE account_id=? AND character_key=?', (account, 'Player_019_Mint'))
        return json.loads(rows[0][0])
    def quantities():
        return dict(query('SELECT template_id,quantity FROM inventory WHERE account_id=?',(account,)))
    def enter():
        with socket.create_connection(('127.0.0.1',server.sdk),timeout=3) as sdk:
            assert sdk_read(sdk)[0]==1120
            login=struct.pack('<IHH',44,40,20)+bytes(28)+struct.pack('<4H',4,8,12,16)
            login+=struct.pack('<5I',40,1,2,3,4)+struct.pack('<I',9)+b'extension\0'
            sdk.sendall(sdk_frame(1106,login));message,travel=sdk_read(sdk);assert message==1117
        candidate=UdpClient(server.udp,network_version=0,player_state_channel_open=True)
        candidate.handshake()
        candidate.control(0,Bits().write(8,1).write(32,0).string('').write(16,0))
        candidate.control(5,Bits().string('response').string('/Game/test').write(8,0).string(flat_string(travel,1)).string('Windows'))
        candidate.control(4,Bits().write(32,100000));candidate.control(9)
        candidate.rpc(3,69,Bits().packed(candidate.actors[4][0]));candidate.rpc(3,208)
        return candidate
    def rpc(name,extra=None):
        before=len(client.rpcs)
        client.rpc(5,indices[name],Bits().write(32,1).write(32,1).append(extra or Bits()))
        return client.rpcs[before:]
    def owned_details(messages, notify_type):
        for channel,layout,index,bits in messages:
            if channel!=3 or index!=133:continue
            bits=Bits(bits.data,bits.length)
            assert bits.read(1)==1
            bits.packed()
            assert bits.read(1)==1
            if bits.read(7)!=notify_type:continue
            assert bits.read(1) == 1
            result = {}
            for _ in range(bits.read(16)):
                item_id = bits.name()
                slot, serial = bits.read(32), bits.read(32)
                assert item_id not in result and slot != 0 and serial != 0
                assert (bits.read(64), bits.read(32), bits.read(64), bits.read(64)) == (1, 0, 0, 0)
                assert bits.read(16) == 1
                result[item_id] = (slot, serial, read_struct(bits, 'CharacterItemNetInfo'))
                assert [bits.read(16) for _ in range(5)] == [0] * 5
                assert (bits.read(64), bits.read(64), bits.read(1), bits.read(32), bits.string()) == (0, 0, 0, 0, '')
            assert bits.read(1)==0 and bits.pos==bits.length
            return result
        raise AssertionError(f'No character details with notification type {notify_type}')

    def details(messages):
        update = owned_details(messages, 43)
        assert list(update) == ['1019'] and update['1019'][:2] == (1, 1)
        return update['1019'][2]
    try:
        server.start();client=enter()
        account=query("SELECT user_id FROM accounts WHERE kind='sandbox'")[0][0]
        initial = owned_details(client.rpcs, 3)
        check(set(initial) == {'1019', '1090'} and initial['1090'][:2] == (2, 1)
              and initial['1090'][2]['FashionDyeDataArray'] == [{'FashionID': 'Fashion_1090_0', 'CurrentDyeID': -1}],
              'first snapshot registers the owned character outside the formation with its default appearance')
        server.process.stdin.write(f'/activity signin @{account}\n'.encode());server.process.stdin.flush()
        deadline=time.monotonic()+5
        while quantities().get('ExpCard')!=2 and time.monotonic()<deadline:time.sleep(0.025)
        client.drain()
        check(quantities().get('ExpCard')==2,'world-thread fixture rewards create material identities')
        card=query("SELECT instance_id FROM inventory WHERE account_id=? AND template_id='ExpCard'",(account,))[0][0]
        materials=Bits().write(1,1).write(16,1).write(32,card&0xffffffff).write(32,(card>>32)|0x80000000).write(64,1)
        updated=details(rpc('ServerCharacterUpgrade',materials))
        check(updated['CharacterLevel']==2 and updated['Exp']==700 and updated['SaveHPMax']==1100 and quantities()['gold']==800,
              'upgrade commits costs and refreshes level, experience and health in the existing item')
        before = len(client.rpcs)
        client.rpc(3, 208)
        replay = client.rpcs[before:]
        registered, reloaded = owned_details(replay, 3), owned_details(replay, 43)
        check(registered == reloaded and reloaded['1019'] == (1, 1, updated) and reloaded['1090'] == initial['1090'],
              'repeat request includes a full reload for existing identities after upgrading')
        before=character();balance=quantities();rpc('ServerCharacterUpgrade',materials)
        check(character()==before and quantities()==balance,'level cap rejection leaves character and costs unchanged')
        updated=details(rpc('ServerCharacterBreakthrough'))
        check(updated['BreakthroughLevel']==1 and 'material' not in quantities() and quantities()['gold']==750,'breakthrough consumes exact materials and synchronizes stage')
        updated=details(rpc('ServerCharacterUpgradeWithFullExps'))
        check(updated['CharacterLevel']==3 and updated['Exp']==200 and quantities()['gold']==750,'previously paid experience advances after breakthrough without second charge')
        updated=details(rpc('ServerCharacterUpgrade',materials))
        check(updated['CharacterLevel']==4 and updated['Exp']==500 and 'ExpCard' not in quantities(),'second upgrade drains card stack and preserves overflow')
        skill=Bits().write(1,1).name('TEST-SKILL').write(1,1).write(32,3)
        updated=details(rpc('ServerUpgradeCharacterAbilityToLevel',skill))
        check(updated['SkillLevelData'][0]['SkillLevel']==3 and quantities()['gold']==250,'multi-step skill upgrade charges source-level rows')
        before=character();balance=quantities();rpc('ServerUpgradeCharacterAbilityToLevel',skill)
        check(character()==before and quantities()==balance,'same target level is idempotent')
        updated=details(rpc('ServerCharacterAwaken',Bits().write(1,1).name('Effect2')))
        check(updated['AwakenLevel']==1 and updated['SkillLevelData'][0]['SkillLevel']==5 and updated['AwakenEffectDataLists'][0]['Unlocked'],'nonempty awaken and final skill structures decode fully')
        updated=details(rpc('ServerCharacterBreakthroughRewardGet',Bits().write(1,1).write(32,1)))
        check(updated['BreakRewardGetLevels']==[1] and quantities()['DiceNormal']==1,'breakthrough reward is committed and projected')
        before=character();rpc('ServerCharacterBreakthroughRewardGet',Bits().write(1,1).write(32,1))
        check(character()==before and quantities()['DiceNormal']==1,'reward replay grants nothing')
        client.close();client=None;server.stop();assert_released(server)
        server.start();client=enter();check(character()['level']==4 and character()['skillLevels']['test-skill']==3,'cold restart restores base progression')
        restored_items = owned_details(client.rpcs, 3)
        restored = restored_items['1019'][2]
        check(restored['CharacterLevel']==4 and restored['Exp']==500 and restored['BreakthroughLevel']==1
              and restored['SkillLevelData'][0]['SkillLevel']==5 and restored['AwakenEffectDataLists'][0]['Unlocked']
              and restored['BreakRewardGetLevels']==[1] and restored_items['1090']==initial['1090'],
              'cold initialization retains progression and the inactive owned identity')
        server.stop();assert_released(server)
        check(server.process is None,'normal stop releases SDK, UDP and HTTP listeners')
        print(f'[RESULT] Cultivation UDP {checks} passed; fixture rules, not original-client acceptance; artifacts: {server.directory}')
    finally:
        if client is not None:client.close()
        if server.process is not None:server.stop()


if __name__=='__main__':main()
