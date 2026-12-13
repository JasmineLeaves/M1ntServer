"""Validate native mail, inventory, recipe and SDK archive evidence using the retained offline image."""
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
    spec = json.loads((ROOT/'docs/protocol-update/2026-11-22/mail/protocol.spec.json').read_bytes())
    recipes = json.loads((ROOT/'docs/protocol-update/2026-11-28/inventory-recipes/evidence.json').read_bytes())
    if any(recipes[key] != spec[key] for key in ('module_sha256', 'analysis_sha256')):
        raise ValueError('Mail and inventory recipe evidence belong to different images')
    data = args.image.read_bytes()
    if hashlib.sha256(data).hexdigest() != spec['analysis_sha256']:
        raise ValueError('Offline mail image identity differs')
    image = PeImage(data)
    regions = spec['native_regions'] + json.loads((ROOT/spec['shared_archive']).read_bytes())['native_regions']
    regions += recipes['native_regions']
    for region in regions:
        offset = image.offset(int(region['va'], 0), region['size'])
        if hashlib.sha256(data[offset:offset+region['size']]).hexdigest() != region['sha256']:
            raise ValueError('Native evidence region changed: ' + region['va'])
    source = ROOT/'docs/protocol-update/2026-11-14/out/cpp-sdk-evidence.json'
    source_bytes = source.read_bytes()
    if hashlib.sha256(source_bytes).hexdigest() != spec['source_report_sha256']:
        raise ValueError('Current RPC source changed')
    indices = {row['path']: row for row in json.loads(source_bytes)['network_metadata']['runtime_field_indices']}
    for binding in recipes['rpc_bindings']:
        source_row = indices[binding['path']]
        if (binding['index'], binding['checksum']) != (source_row['field_net_index'], source_row['checksum']):
            raise ValueError('Recipe RPC source changed: ' + binding['path'])
    print(f'[PASS] {len(regions)} native regions and RPC source identity; client not executed')


if __name__ == '__main__':
    main()
