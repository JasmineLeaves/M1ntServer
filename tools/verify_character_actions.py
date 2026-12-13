"""Independent character-action packets over isolated UDP sockets; never opens a game client."""
import json
import struct

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT
from verify_mintserver import Server, enter, assert_released


def prediction(value):
    bits = Bits().write(1, value > 0).write(1, 0)
    return bits.write(16, value) if value > 0 else bits


def activation(handle, key, trailing=False):
    bits = Bits().write(1, 1).write(32, handle).write(1, 1).write(1, 1).append(prediction(key))
    return bits.write(1, 0) if trailing else bits


def end(handle, key):
    return (Bits().write(1, 1).write(32, handle).write(1, 1).write(3, 2).write(1, 0)
            .append(prediction(key)).write(1, 1).append(prediction(key)))


def state(value, enter_state, time, applied=False, wrappers=None):
    bits = Bits().write(1, 1).write(7, value).write(32, 0)
    if enter_state:
        if wrappers:
            bits.append(wrappers)
        else:
            bits.write(32, 0)
    else:
        bits.write(7, 0)
    return bits.append(Bits(struct.pack('<f', time))).write(2, 1).append(prediction(0)).write(1, applied)


def component_rpc(client, name, index, arguments, channel=4):
    guid = next(guid for guid, entry in client.exports.items() if entry[0] == name)
    maximum = wire.LAYOUTS[name][0]
    payload = Bits().compressed(maximum + 1, index).packed(arguments.length).append(arguments)
    block = Bits().write(1, 0).write(1, 0).packed(guid).packed(payload.length).append(payload)
    mark = len(client.rpcs)
    client.send(channel, block)
    return client.rpcs[mark:]


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})
    server = Server()
    server.config['AssetsPath'] = str(ROOT / 'Resources')
    client = None
    checks = 0

    def check(value, message):
        nonlocal checks
        assert value, message
        checks += 1
        print('[PASS] ' + message, flush=True)

    def response(rows, name, index):
        return [args for channel, owner, opcode, args in rows if channel == 4 and owner == name and opcode == index]

    try:
        server.start()
        client = enter(server, allow_formation_members=True)
        check(client.properties[(4, 'HTPlayerCharacter')]['role'] == 3
              and client.properties[(4, 'HTPlayerCharacter')]['remote_role'] == 2
              and client.properties[(4, 'HTPlayerCharacter')]['weapon_hold_state'] == 0,
              'controlled HTPlayerCharacter replicates server Authority role, AutonomousProxy remote role and WeaponHoldState over UDP')
        check(len(client.properties[(4, 'AbilitySystemComponent')]['spawned_attributes']) == 1,
              'AbilitySystemComponent replicates SpawnedAttributes with the pawn AttributeSet over UDP')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10000, 7))
        check(not response(rows, 'AbilitySystemComponent', 18), 'unpossessed pawn cannot activate abilities over UDP')
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        # Current FServerAbilityRPCBatch: one struct presence bit, handle, prediction key,
        # TargetData.UniqueId and Count, InputPressed, Ended; Started is RepSkip.
        batch = (Bits().write(1, 1).write(32, 10000).append(prediction(6))
                 .write(8, 1).write(8, 0).write(1, 1).write(1, 1))
        rows = component_rpc(client, 'AbilitySystemComponent', 35, batch)
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1,
              'current resource Mint accepts a batched attack and ends the same prediction')
        rows = component_rpc(client, 'StateManagerComponent', 6, state(7, True, 1))
        check(len(response(rows, 'StateManagerComponent', 5)) == 1, 'state enter is returned on the owned component channel')
        non_empty_wrappers = Bits().write(32, 1).write(8, 6).write(32, 4).write(32, 123)
        rows = component_rpc(client, 'StateManagerComponent', 6, state(12, True, 1.5, wrappers=non_empty_wrappers))
        check(len(response(rows, 'StateManagerComponent', 5)) == 1, 'UseAbilities state enter with native ParameterWrapperArray succeeds over UDP')
        rows = component_rpc(client, 'StateManagerComponent', 4, state(12, False, 1.8))
        check(len(response(rows, 'StateManagerComponent', 3)) == 1, 'UseAbilities state exit completes over UDP')
        rows = component_rpc(client, 'StateManagerComponent', 4, state(7, False, 2))
        check(len(response(rows, 'StateManagerComponent', 3)) == 1, 'state exit completes over UDP')
        for handle, key, label in [(10000, 7, 'basic attack'), (10002, 8, 'skill')]:
            rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(handle, key))
            packets = response(rows, 'AbilitySystemComponent', 18)
            check(len(packets) == 1, label + ' activation has a confirmed response')
            args = packets[0]
            check(args.read(1) == 1 and args.read(32) == handle and args.read(1) == 1
                  and args.read(1) == 1 and args.read(1) == 0 and args.read(16) == key and args.pos == args.length,
                  label + ' acknowledgement contains the exact handle and prediction key')
            component_rpc(client, 'AbilitySystemComponent', 40, end(handle, key))
            rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(handle, key))
            check(len(response(rows, 'AbilitySystemComponent', 17)) == 1, label + ' completed prediction key cannot replay')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(99999, 10))
        check(len(response(rows, 'AbilitySystemComponent', 17)) == 1, 'unknown handle receives failure rather than success')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10000, 11, trailing=True))
        check(not response(rows, 'AbilitySystemComponent', 18), 'malformed action does not receive a success response')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10000, 11))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1, 'valid action after malformed input proves UDP remains usable')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10000, 11))
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10001, 12))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1
              and client.properties[(5, 'PlayerState')]['strength_current'] == 85.0,
              'evade deducts table strength cost and replicates strength_current over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10001, 12))
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10003, 13))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1
              and client.properties[(4, 'AbilitySystemComponent')]['charge_current'] == 0.0,
              'ultimate deducts table charge cost and replicates charge_current over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10003, 13))
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10003, 14))
        check(len(response(rows, 'AbilitySystemComponent', 17)) == 1,
              'ultimate activation fails when charge is insufficient')
        # Verify ServerTryActivateAbilityWithEventData (50) returns ClientActivateAbilitySucceedWithEventData (19)
        with_event = (Bits().write(1, 1).write(32, 10000).write(1, 1).write(1, 1).append(prediction(15))
                      .write(1, 1).write(1, 0).write(1, 0).name('Event.Ability.Trigger')
                      .packed(0).packed(0).packed(0).packed(0)
                      .write(1, 0).write(1, 1).write(1, 1).append(Bits(struct.pack('<f', 1.0)))
                      .write(8, 1).write(8, 0))
        rows = component_rpc(client, 'AbilitySystemComponent', 50, with_event)
        check(len(response(rows, 'AbilitySystemComponent', 19)) == 1,
              'ServerTryActivateAbilityWithEventData returns ClientActivateAbilitySucceedWithEventData over UDP')
        # Verify ServerAbilityFunction_HybridMode (78) and ServerSetCurrentWeaponHoldState (85 on HTPlayerCharacter)
        hybrid = Bits().write(1, 1).write(32, 1).write(8, 6).write(32, 4).write(32, 7)
        component_rpc(client, 'AbilitySystemComponent', 78, hybrid)
        client.rpc(4, 85, Bits().write(2, 2))
        check(client.properties[(4, 'HTPlayerCharacter')]['weapon_hold_state'] == 2,
              'ServerSetCurrentWeaponHoldState updates and replicates weapon_hold_state over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10000, 15))
        server.stop()
        assert_released(server)
        check(not list(server.directory.rglob('*.sqlite3')), 'regression leaves user saves untouched and releases ports')
        print(f'[RESULT] Character action UDP {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
