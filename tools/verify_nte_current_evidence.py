"""Recheck selected native code and runtime cache headers using saved files only."""
import argparse
import hashlib
import json
from pathlib import Path

from inspect_nte_client import PeImage

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / 'docs/protocol-update/2026-11-14/out'


def verify_native(image, evidence):
    data = image.read_bytes()
    if hashlib.sha256(data).hexdigest() != evidence['analysis_sha256']:
        raise ValueError('Native analysis image SHA-256 differs from the reviewed code snapshot')
    pe = PeImage(data)
    for row in evidence['regions']:
        start = pe.offset(int(row['va'], 0), row['length'])
        code = data[start:start + row['length']]
        if hashlib.sha256(code).hexdigest() != row['sha256'] or not code.startswith(bytes.fromhex(row['prefix'])):
            raise ValueError('Native code region differs: ' + row['name'])
    return len(evidence['regions'])


def verify_layouts(capture, evidence):
    for name, record in evidence['source_files'].items():
        path = capture / name
        if path.stat().st_size != record['size'] or hashlib.sha256(path.read_bytes()).hexdigest() != record['sha256']:
            raise ValueError('Runtime input fingerprint differs: ' + name)
    blocks = json.loads((capture / 'network_memory.json').read_text(encoding='utf-8'))['blocks']
    memory = (capture / 'network_memory.bin').read_bytes()
    records = [(row['address'], row['header_bytes'], row['class']) for row in evidence['class_bounds']]
    records.extend((row['record_address'], row['record_bytes'], row['layout'] + '.' + row['field'])
                   for row in evidence['field_commands'])
    for location, record_bytes, label in records:
        address = int(location, 0)
        raw = bytes.fromhex(record_bytes)
        candidates = [block for block in blocks if int(block['address'], 0) <= address
                      and address + len(raw) <= int(block['address'], 0) + block['size']]
        if not candidates:
            raise ValueError('Runtime record was not captured: ' + label)
        if not any(memory[block['offset'] + address - int(block['address'], 0):
                          block['offset'] + address - int(block['address'], 0) + len(raw)] == raw for block in candidates):
            raise ValueError('Runtime record bytes differ: ' + label)
    return len(records)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--image', type=Path, required=True, help='Existing offline code snapshot; never executed')
    parser.add_argument('--capture', type=Path, required=True, help='Existing saved network memory capture')
    parser.add_argument('--custom-evidence', type=Path,
                        default=ROOT / 'docs/protocol-update/2026-11-15/out/custom-wire-evidence.json')
    args = parser.parse_args()
    native = json.loads((EVIDENCE / 'current-native-evidence.json').read_text(encoding='utf-8'))
    layouts = json.loads((EVIDENCE / 'current-layout-evidence.json').read_text(encoding='utf-8'))
    regions = verify_native(args.image, native)
    custom = json.loads(args.custom_evidence.read_text(encoding='utf-8'))
    regions += verify_native(args.image, dict(custom, analysis_sha256=custom['analysis_image_sha256']))
    caches = verify_layouts(args.capture, layouts)
    print(f'[PASS] {regions} native code regions and {caches} runtime records match their saved inputs; no client execution')


if __name__ == '__main__':
    main()
