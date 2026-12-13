"""Check the C# protocol contracts against the pinned 1.3.10 baseline."""
import argparse
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
BASELINE = ROOT / 'tests/MintServer.Tests/Fixtures/mintserver-protocols.json'


def tables(text):
    return dict(re.findall(r'table\s+(\w+)\s*\{([^}]*)\}', text))


def values(text):
    return {name: int(value) for name, value in re.findall(r'^\s*(\w+)\s*=\s*(\d+)\s*,?\s*$', text, re.M)}


def extract_protocols(reference):
    expected = (reference / 'servers/gamesdk-server/fbs/data.fbs').read_text(encoding='utf-8')
    sdk = (reference / 'servers/gamesdk-server/src/packet.rs').read_text(encoding='utf-8')
    control = (reference / 'servers/game-server/src/net/channel/control_channel.rs').read_text(encoding='utf-8')
    handshake = (reference / 'servers/game-server/src/net/stateless_connect_handler.rs').read_text(encoding='utf-8')
    return {'sdk_tables': tables(expected), 'sdk_ids': values(sdk),
            'control_ids': {name.lower(): int(value) for name, value in re.findall(r'^\s*(\w+),\s*(\d+)', control, re.M)},
            'network_version': int(re.search(r'LOCAL_NETWORK_VERSION: u32 = (\d+)', handshake)[1])}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--reference', type=Path, help='Also compare against a separate fadia-rs source snapshot')
    args = parser.parse_args()
    baseline = json.loads(BASELINE.read_text(encoding='utf-8'))
    if args.reference is not None and extract_protocols(args.reference) != baseline:
        raise SystemExit('MintServer protocol baseline differs from the supplied source')
    schema = (ROOT / 'NteProtocol/Schemas/GameSdk.fbs').read_text(encoding='utf-8')
    actual_tables, expected_tables = tables(schema), baseline['sdk_tables']
    assert all(actual_tables.get(name) == body for name, body in expected_tables.items()), 'Reference GameSDK tables differ'
    assert set(actual_tables) == set(expected_tables) | {'CurrentServerVersionCmd', 'CurrentClientLoginReq', 'CurrentGameDataFirstSync'}, 'Unexpected GameSDK schema table'
    assert actual_tables['CurrentGameDataFirstSync'].split() == ['role_id:', 'ulong;', 'data:', '[ubyte];'], 'Current map snapshot slots differ'
    actual = (ROOT / 'NteProtocol/GameSdk/GameSdkMessageId.cs').read_text(encoding='utf-8')
    assert values(actual) == baseline['sdk_ids'], 'GameSDK message IDs differ from reference'
    actual_controls = values((ROOT / 'NteProtocol/Unreal/ControlMessageId.cs').read_text(encoding='utf-8'))
    # Current-client diagnostics include the observed FString close reason.
    # The Rust reference's six control IDs must still match exactly.
    assert actual_controls.pop('CloseReason', None) == 23, 'Current close-reason control ID differs from observed traffic'
    assert {name.lower(): value for name, value in actual_controls.items()} == baseline['control_ids'], 'Control message IDs differ from reference'
    reference_fixture = (ROOT / 'tests/MintServer.Tests/ReferenceProtocol.cs').read_text(encoding='utf-8')
    assert int(re.search(r'\bNetworkVersion = (\d+)', reference_fixture)[1]) == baseline['network_version'], 'Offline fixture checksum differs from reference'
    print('[PASS] NTE schema, 7 SDK IDs, 6 reference control IDs and reference version match; observed CloseReason=23 retained')


if __name__ == '__main__':
    main()
