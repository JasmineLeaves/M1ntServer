"""Run the Mint sparring loop over an isolated console and independent UDP client."""
import json
import time

import mintserver_wire as wire
from mintserver_wire import Bits, ROOT
from verify_character_actions import activation, component_rpc
from verify_mintserver import Server, enter, assert_released


def main():
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-15/out/expanded-layout-evidence.json').read_text(encoding='utf-8'))
    for row in evidence['layouts']:
        if row['variant'] in (None, 'Player_019_Mint'):
            wire.LAYOUTS[row['layout']] = (row['projection_maximum_index'], {
                field['relative_handle']: (field['field'], field['current_kind']) for field in row['fields']
                if not field['reference_custom_index']})

    server = Server()
    server.config.update(AssetsPath=str(ROOT / 'Resources'), CombatPracticeEnabled=True)
    client = None
    checks = 0

    def check(condition, message):
        nonlocal checks
        assert condition, message
        checks += 1
        print('[PASS] ' + message, flush=True)

    def log():
        return (server.directory / 'server.log').read_text(encoding='utf-8')

    def command(verb, expected):
        offset = len(log())
        server.process.stdin.write(f'/combat {verb} @1204\n'.encode('utf-8'))
        server.process.stdin.flush()
        deadline = time.monotonic() + 4
        while time.monotonic() < deadline:
            if expected in log()[offset:]:
                return True
            time.sleep(0.025)
        return False

    def hp():
        return client.properties[(4, 'AbilitySystemComponent')]['hp_current']

    def ready():
        return client.properties[(4, 'HTPlayerCharacter')]['server_ready_flag']

    def drain_until(condition, seconds):
        deadline = time.monotonic() + seconds
        while not condition() and time.monotonic() < deadline:
            client.drain()
        return condition()

    try:
        server.start()
        client = enter(server, allow_formation_members=True)
        initial_actors = set(client.actors)
        check(command('start', '角色尚未就绪'), 'terminal cannot start sparring for an unpossessed character')
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        initial = hp()
        check(command('start', '对手 HP 360'), 'terminal starts a sparring opponent in the owned world')
        rows = component_rpc(client, 'AbilitySystemComponent', 49, activation(10000, 7))
        check(any(channel == 4 and name == 'AbilitySystemComponent' and opcode == 18
                  for channel, name, opcode, _ in rows), 'existing RPC accepts the Mint attack')
        time.sleep(0.25)
        check(command('status', '蓄势 1/3'), 'server resolves a hit from its own timer and adds Mint momentum')
        check(drain_until(lambda: 0 < hp() < initial, 5),
              'idle UDP maintenance replicates counterattack HP without an incoming packet')
        check(set(client.actors) == initial_actors, 'no unverified sparring actor layout is sent')
        check(drain_until(lambda: hp() == 0 and not ready(), 25), 'opponent attacks can independently defeat the player')
        mark = len(client.rpcs)
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        check(hp() == 0 and not ready(), 'an acknowledgement before revival cannot make the defeated pawn ready')
        check(drain_until(lambda: hp() == initial and any(channel == 3 and opcode == 42
                  for channel, _, opcode, _ in client.rpcs[mark:]), 6) and not ready(),
              'idle revival replicates restored HP and ClientRestart while waiting for possession')
        client.rpc(3, 69, Bits().packed(client.actors[4][0]))
        check(ready(), 'the revived pawn becomes ready after a new possession acknowledgement')
        check(command('stop', '演练已结束'), 'terminal can end sparring from the owning thread')
        server.stop()
        assert_released(server)
        print(f'[RESULT] Combat practice UDP {checks} passed; synthetic client only; artifacts: {server.directory}')
    finally:
        if client is not None:
            client.close()
        server.stop()


if __name__ == '__main__':
    main()
