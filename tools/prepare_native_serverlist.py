"""Select one public native server-list record without inventing client metadata."""
import argparse
import hashlib
import json
from pathlib import Path


def prepare(source, output, index=0):
    source = Path(source).resolve()
    output = Path(output).resolve()
    data = source.read_bytes()
    listing = json.loads(data)
    if not isinstance(listing, list) or not 0 <= index < len(listing):
        raise ValueError('Select a record from a native JSON server-list array.')
    record = listing[index]
    if not isinstance(record, dict) or not isinstance(record.get('IP'), str) or not record['IP']:
        raise ValueError('Selected native record does not contain an IP string.')
    if not isinstance(record.get('Port'), int) or isinstance(record['Port'], bool) or not 1 <= record['Port'] <= 65535:
        raise ValueError('Selected native record does not contain a valid numeric Port.')
    if output == source or output.exists():
        raise ValueError('Choose a new output file; existing files and the source are never overwritten.')
    output.parent.mkdir(parents=True, exist_ok=True)
    with output.open('x', encoding='utf-8', newline='\n') as target:
        json.dump([record], target, ensure_ascii=False, indent=2)
        target.write('\n')
    return {'source': str(source), 'sha256': hashlib.sha256(data).hexdigest(), 'selected_index': index,
            'output': str(output), 'modified_metadata_fields': []}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, required=True)
    parser.add_argument('--output', type=Path, default=Path('Config/NativeServerList.json'))
    parser.add_argument('--index', type=int, default=0)
    args = parser.parse_args()
    try:
        result = prepare(args.source, args.output, args.index)
    except (OSError, ValueError, TypeError) as error:
        parser.error(str(error))
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
