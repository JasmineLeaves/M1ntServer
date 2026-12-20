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
    _, _, rpc = wire.load_current_profile('Player_019_Mint')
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
        ignore_rpcs = [args for ch, owner, opcode, args in client.rpcs
                       if ch == 4 and owner == 'AbilitySystemComponent' and opcode == 71]
        check(len(ignore_rpcs) == 1 and ignore_rpcs[0].length == 2
              and ignore_rpcs[0].read(1) == 1 and ignore_rpcs[0].read(1) == 1,
              'AbilitySystemComponent sends ClientIgnoreCooldownsAndCosts(true, true) over UDP')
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
        ps = client.properties[(5, 'PlayerState')]
        check(ps['strength_max'] == 100.0 and ps['strength_current'] == 100.0
              and abs(ps['dodge_consume_coe'] - (-0.9)) < 1e-6
              and ps['gait'] == 2 and ps['desired_gait'] == 2,
              'PlayerState replicates full stamina, max reduction coefficients and default running gait over UDP')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10001, 12))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1
              and client.properties[(5, 'PlayerState')]['strength_current'] == 100.0,
              'evade keeps infinite strength_current full over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10001, 12))
        # Verify ServerSetGaitRPC (827) -> NetMulticastSetGaitRPC (493) and replicated gait/desired_gait.
        rep_evidence = json.loads((ROOT / 'docs/protocol-update/2026-12-19/replication-layout-evidence.json').read_bytes())
        ps_cache = next(c for c in rep_evidence['class_net_caches'] if c['class'] == '/Script/HTGame.HTPlayerState')
        ps_rpcs = {e['path'].rsplit('.', 1)[-1]: e['field_net_index'] for e in ps_cache['entries']}
        def set_gait(new_gait, mode, source, priority):
            before = len(client.rpcs)
            args = (Bits().write(3, new_gait).write(1, 1).write(2, mode)
                    .write(1, 1).name(source).write(1, 1).write(32, priority & 0xFFFFFFFF))
            client.rpc(5, ps_rpcs['ServerSetGaitRPC'], args)
            return [bits for ch, owner, opcode, bits in client.rpcs[before:]
                    if ch == 5 and owner == 'PlayerState' and opcode == ps_rpcs['NetMulticastSetGaitRPC']]
        gait_replies = set_gait(3, 0, 'Sprint', 0)
        check(len(gait_replies) == 1
              and gait_replies[0].read(1) == 1 and gait_replies[0].read(3) == 3
              and gait_replies[0].read(1) == 1 and gait_replies[0].read(3) == 3
              and gait_replies[0].pos == gait_replies[0].length
              and client.properties[(5, 'PlayerState')]['gait'] == 3
              and client.properties[(5, 'PlayerState')]['desired_gait'] == 3,
              'ServerSetGaitRPC enables sprint (3) and returns NetMulticastSetGaitRPC(3, 3) over UDP')
        hold_replies = set_gait(1, 1, 'Aim', 10)
        check(len(hold_replies) == 1
              and hold_replies[0].read(1) == 1 and hold_replies[0].read(3) == 1
              and hold_replies[0].read(1) == 1 and hold_replies[0].read(3) == 3
              and client.properties[(5, 'PlayerState')]['gait'] == 1
              and client.properties[(5, 'PlayerState')]['desired_gait'] == 3,
              'ServerSetGaitRPC Hold overrides effective gait while preserving desired sprint')
        release_replies = set_gait(0, 2, 'Aim', 0)
        check(len(release_replies) == 1
              and release_replies[0].read(1) == 1 and release_replies[0].read(3) == 3
              and release_replies[0].read(1) == 1 and release_replies[0].read(3) == 3
              and client.properties[(5, 'PlayerState')]['gait'] == 3
              and client.properties[(5, 'PlayerState')]['desired_gait'] == 3,
              'ServerSetGaitRPC ReleaseHold restores sprint gait over UDP')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10002, 13))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1,
              'skill activation succeeds immediately without cooldown')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10002, 13))
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10003, 14))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1
              and client.properties[(4, 'AbilitySystemComponent')]['charge_current'] == 100.0,
              'ultimate keeps charge_current full over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10003, 14))
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10003, 15))
        check(len(response(rows, 'AbilitySystemComponent', 18)) == 1
              and client.properties[(4, 'AbilitySystemComponent')]['charge_current'] == 100.0,
              'ultimate can be activated again immediately with full charge')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10003, 15))
        # Verify ServerTryActivateAbilityWithEventData (50) returns ClientActivateAbilitySucceedWithEventData (19)
        with_event = (Bits().write(1, 1).write(32, 10000).write(1, 1).write(1, 1).append(prediction(16))
                      .write(1, 1).write(1, 0).write(1, 0).name('Event.Ability.Trigger')
                      .packed(0).packed(0).packed(0).packed(0)
                      .write(1, 0).write(1, 1).write(1, 1).append(Bits(struct.pack('<f', 1.0)))
                      .write(8, 1).write(8, 0))
        rows = component_rpc(client, 'AbilitySystemComponent', 50, with_event)
        check(len(response(rows, 'AbilitySystemComponent', 19)) == 1,
              'ServerTryActivateAbilityWithEventData returns ClientActivateAbilitySucceedWithEventData over UDP')
        # Verify ServerAbilityFunction_HybridMode and ServerSetCurrentWeaponHoldState
        hybrid = Bits().write(1, 1).write(32, 1).write(8, 6).write(32, 4).write(32, 7)
        component_rpc(client, 'AbilitySystemComponent', rpc['ServerAbilityFunction_HybridMode'], hybrid)
        client.rpc(4, rpc['ServerSetCurrentWeaponHoldState'], Bits().write(3, 2))
        check(client.properties[(4, 'HTPlayerCharacter')]['weapon_hold_state'] == 2,
              'ServerSetCurrentWeaponHoldState updates and replicates weapon_hold_state over UDP')
        client.rpc(4, rpc['ServerSetCurrentWeaponHoldState'], Bits().write(3, 4))
        check(client.properties[(4, 'HTPlayerCharacter')]['weapon_hold_state'] == 4,
              'ServerSetCurrentWeaponHoldState accepts 1.6.5 HoldWeapon_BackByMontage (4) over UDP')
        component_rpc(client, 'AbilitySystemComponent', 40, end(10000, 16))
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
