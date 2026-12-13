"""Recheck retained native map decoder regions without accessing a running client."""
import argparse
import hashlib
import json
from pathlib import Path

from inspect_nte_client import PeImage

ROOT = Path(__file__).resolve().parents[1]

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', type=Path, required=True)
    args = parser.parse_args()
    spec = json.loads((ROOT/'docs/protocol-update/2026-11-22/map-interaction/protocol.spec.json').read_bytes())
    data = args.image.read_bytes()
    if hashlib.sha256(data).hexdigest() != spec['analysis_sha256']:
        raise ValueError('Offline map decoder image identity differs')
    image = PeImage(data)
    for region in spec['native_regions']:
        offset = image.offset(int(region['va'],0), region['size'])
        if hashlib.sha256(data[offset:offset+region['size']]).hexdigest() != region['sha256']:
            raise ValueError('Native map region changed: ' + region['va'])
    report = (ROOT/'docs/protocol-update/2026-11-14/out/cpp-sdk-evidence.json').read_bytes()
    if hashlib.sha256(report).hexdigest() != spec['source_report_sha256']:
        raise ValueError('Current RPC source report changed')
    print(f'[PASS] {len(spec["native_regions"])} native map decoder regions and current RPC source; no client execution')

if __name__ == '__main__':
    main()
