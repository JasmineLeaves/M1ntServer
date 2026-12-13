"""Recheck saved cultivation registrations against an offline analysis image."""
import argparse
import hashlib
import json
from pathlib import Path

from inspect_nte_client import PeImage

ROOT = Path(__file__).resolve().parents[1]
SPEC = ROOT / 'docs/protocol-update/2026-11-22/character-cultivation/protocol.spec.json'


def verify(image_path, spec_path=SPEC):
    spec = json.loads(spec_path.read_bytes())
    data = image_path.read_bytes()
    if hashlib.sha256(data).hexdigest() != spec['analysis_sha256']:
        raise ValueError('Different offline analysis image')
    image = PeImage(data)
    for row in spec['native_regions']:
        offset = image.offset(int(row['va'], 0), row['size'])
        if hashlib.sha256(data[offset:offset + row['size']]).hexdigest() != row['sha256']:
            raise ValueError('Native cultivation bytes differ: ' + row['meaning'])
    evidence = json.loads((ROOT / 'docs/protocol-update/2026-11-14/out/cpp-sdk-evidence.json').read_bytes())
    indices = {row['path']: row for row in evidence['network_metadata']['runtime_field_indices']}
    for rpc in spec['rpc_bindings']:
        actual = indices[rpc['path']]
        if actual['field_net_index'] != rpc['index'] or actual['checksum'] != rpc['checksum']:
            raise ValueError('Different cultivation RPC mapping: ' + rpc['name'])
    return len(spec['native_regions'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', type=Path, required=True)
    args = parser.parse_args()
    print(f'[PASS] Cultivation {verify(args.image)} native regions; current owner/index/checksums; no client execution')
