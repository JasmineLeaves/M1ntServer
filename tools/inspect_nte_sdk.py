"""Import reflected C++ SDK declarations as evidence, without executing the SDK.

Memory offsets, ProcessEvent slots and generated parameter sizes are not wire
indices, replication handles or serialized lengths. This report never activates
a runtime profile. Inputs are the supplied SDK and native registration evidence.
"""
import argparse
import bisect
import hashlib
import json
from pathlib import Path
import re

from nte_sdk_network import inspect_network, inspect_runtime_mapping

ROOT = Path(__file__).resolve().parents[1]
DEFAULT_EVIDENCE = ROOT / 'docs/protocol-update/2026-11-14/out/native-registration-evidence.json'
STRUCT = re.compile(
    r'^// (?P<path>/[^\r\n]+?) \| size 0x(?P<size>[0-9A-Fa-f]+)\n'
    r'struct (?P<symbol>\w+)(?: : public (?P<parent>\w+))? \{\n'
    r'(?P<body>.*?)^};', re.M | re.S)
MEMBER = re.compile(
    r'^    (?P<type>[^;\n]+?) (?P<name>\w+); // '
    r'0x(?P<offset>[0-9A-Fa-f]+) \(0x(?P<size>[0-9A-Fa-f]+)\)$', re.M)


def declarations(text, filename):
    result = {}
    symbols = set()
    newlines = [match.start() for match in re.finditer('\n', text)]
    for match in STRUCT.finditer(text):
        path = match['path']
        symbol = match['symbol']
        if path in result or symbol in symbols:
            raise ValueError(f'{filename}: duplicate reflected path or C++ symbol: {path}')
        size = int(match['size'], 16)
        body = match['body']
        fields = []
        for member in MEMBER.finditer(body):
            offset = int(member['offset'], 16)
            field_size = int(member['size'], 16)
            if offset + field_size > size:
                raise ValueError(f'{path}.{member["name"]}: member exceeds declared size')
            fields.append({'name': member['name'], 'cpp_type': member['type'],
                           'memory_offset': offset, 'memory_size': field_size})
        if symbol.startswith('Params_'):
            # Parameter buffers in this exporter use direct members and padding.
            # Reject new syntax rather than silently dropping an RPC argument.
            for line in body.splitlines():
                if line.strip() and not MEMBER.fullmatch(line) and not re.fullmatch(
                        r'    std::byte Pad_[0-9A-Fa-f]+\[0x[0-9A-Fa-f]+\];', line):
                    raise ValueError(f'{path}: unsupported parameter declaration: {line.strip()}')
            end = 0
            for field in fields:
                if field['memory_offset'] < end:
                    raise ValueError(f'{path}: overlapping parameter members')
                end = field['memory_offset'] + field['memory_size']
        next_comment = text.find('\n// ', match.end())
        assertions = text[match.end():next_comment if next_comment >= 0 else len(text)]
        assertion = re.search(r'static_assert\(sizeof\(' + re.escape(symbol)
                              + r'\) == 0x([0-9A-Fa-f]+)\);', assertions)
        if size and (not assertion or int(assertion[1], 16) != size):
            raise ValueError(f'{path}: missing or inconsistent sizeof assertion')
        for field in fields:
            assertion = re.search(
                r'static_assert\(offsetof\(' + re.escape(symbol) + ', '
                + re.escape(field['name']) + r'\) == 0x([0-9A-Fa-f]+)\);',
                assertions)
            if not assertion or int(assertion[1], 16) != field['memory_offset']:
                raise ValueError(f'{path}.{field["name"]}: inconsistent offsetof assertion')
        result[path] = {'path': path, 'symbol': symbol, 'parent': match['parent'],
                        'memory_size': size, 'fields': fields, 'source_file': filename,
                        'source_line': bisect.bisect_left(newlines, match.start()) + 1,
                        'declaration': match.group(0)}
        symbols.add(symbol)
    return result


def inspect(sdk, native_evidence, runtime_mapping=None):
    names = ('sdk_manifest.json', 'type_map.json', 'Parameters.hpp', 'Types.hpp',
             'Functions.hpp', 'Basic.hpp', 'Enums.hpp', 'unresolved.json')
    sources = {name: (sdk / name).read_bytes() for name in names}
    if (sdk / 'Network.hpp').is_file():
        sources['Network.hpp'] = (sdk / 'Network.hpp').read_bytes()
    manifest = json.loads(sources['sdk_manifest.json'])
    native_bytes = native_evidence.read_bytes()
    native = json.loads(native_bytes)
    build = manifest.get('source_build', {})
    if manifest.get('format') != 2 or build.get('module') != 'HTGame.exe':
        raise ValueError('Expected an HTGame.exe C++ SDK format-2 manifest')
    if not re.fullmatch('[0-9a-fA-F]{64}', build.get('sha256', '')):
        raise ValueError('SDK manifest does not identify a SHA-256 build')
    if build['sha256'].lower() != native['sha256'].lower():
        raise ValueError('SDK build differs from the selected native registration evidence')
    if native.get('format') != 'nte-static-registration-evidence-v1':
        raise ValueError('Unsupported native registration evidence format')
    types = declarations(sources['Types.hpp'].decode('utf-8-sig').replace('\r\n', '\n'), 'Types.hpp')
    params = declarations(sources['Parameters.hpp'].decode('utf-8-sig').replace('\r\n', '\n'), 'Parameters.hpp')
    type_map = json.loads(sources['type_map.json'])
    by_symbol = {row['symbol']: row for row in types.values()}
    paths = {symbol: path for path, symbol in type_map.items() if path in types}
    functions = sources['Functions.hpp'].decode('utf-8-sig')
    rpcs = []
    dependencies = set()
    differences = []
    visited_rpcs = set()
    for owner in native['classes']:
        owner_name = owner['registration']['name']
        owner_path = paths.get(owner_name)
        if owner_path is None:
            raise ValueError(f'Class not found in SDK type map: {owner_name}')
        if types[owner_path]['symbol'] != owner_name:
            raise ValueError(f'Type map and class declaration disagree: {owner_name}')
        for function in owner['selected_functions']:
            path = owner_path + '.' + function['name']
            if path in visited_rpcs:
                raise ValueError(f'Duplicate native RPC declaration: {path}')
            visited_rpcs.add(path)
            if path not in params:
                raise ValueError(f'RPC parameter declaration missing from SDK: {path}')
            row = dict(params[path])
            if not re.search(r'Runtime::Invoke\([^\n]*, "' + re.escape(path) + r'", ', functions):
                raise ValueError(f'RPC wrapper missing from SDK: {path}')
            sdk_names = [field['name'] for field in row['fields']]
            native_names = [field['name'] for field in function['registered_properties']
                            if field['is_parameter']]
            if sdk_names != native_names:
                differences.append({'path': path, 'kind': 'parameter_names_or_order',
                                    'native': native_names, 'sdk': sdk_names})
            if row['memory_size'] != function['parameter_size']:
                differences.append({'path': path, 'kind': 'parameter_memory_size',
                                    'native_registration_size': function['parameter_size'],
                                    'sdk_generated_size': row['memory_size'],
                                    'interpretation': 'Distinct metadata sizes; neither is a serialized byte length.'})
            row.update(direction=function['direction'], rpc_index=None,
                       native_registration_size=function['parameter_size'], wire_encoding=None)
            rpcs.append(row)
            dependencies.update(related_symbols(row))
    if not rpcs:
        raise ValueError('Native evidence contains no selected RPCs')
    network = None
    if 'Network.hpp' in sources:
        network = inspect_network(sources['Network.hpp'], manifest, sorted(rpcs, key=lambda row: row['path']))
    elif 'network' in manifest:
        raise ValueError('SDK manifest declares network metadata but Network.hpp is missing')
    runtime = None
    if runtime_mapping is not None:
        if network is None:
            raise ValueError('Runtime mapping requires Network.hpp')
        runtime = inspect_runtime_mapping(runtime_mapping, build, network)
        by_path = {row['path']: row for row in network['selected_rpcs']}
        for row in rpcs:
            row['rpc_index'] = by_path[row['path']]['field_net_index']
            row['index_evidence'] = 'supplied_runtime_records_cross_checked_with_header'
    related = {}
    unresolved_types = set()
    while dependencies:
        symbol = min(dependencies)
        dependencies.remove(symbol)
        if symbol in related:
            continue
        if symbol not in by_symbol:
            if symbol not in ('FName', 'FString', 'FUtf8String'):
                unresolved_types.add(symbol)
            continue
        row = by_symbol[symbol]
        related[symbol] = row
        dependencies.update(name for name in related_symbols(row)
                            if name not in related)
    return {
        'format': 'nte-cpp-sdk-evidence-v1', 'source_build': build,
        'sdk_statistics': {name: manifest[name] for name in (
            'generated_layouts', 'generated_parameter_structs', 'unresolved_fields',
            'alignment_unknown_layouts') if name in manifest},
        'source_files': {name: {'sha256': hashlib.sha256(data).hexdigest(), 'size': len(data)}
                         for name, data in sources.items()},
        'native_evidence_sha256': hashlib.sha256(native_bytes).hexdigest(),
        'rpc_declarations': sorted(rpcs, key=lambda row: row['path']),
        'related_structures': sorted(related.values(), key=lambda row: row['path']),
        'metadata_differences': differences,
        'unresolved_related_types': sorted(unresolved_types),
        'network_metadata': network,
        'runtime_mapping_evidence': runtime,
        'runtime_profile_ready': False,
        'unresolved': [
            'Missing class-specific RPC bounds and layouts must not fall back to the reference profile.',
            'Member offsets and sizeof/offsetof assertions do not supply replication handles.',
            'ProcessEvent parameter buffers do not define RPC presence bits or custom NetSerialize.',
            'Exporter padding and unknown alignment are retained, not reconstructed as semantic fields.',
            'GameSDK FlatBuffers field IDs and the active network version are not supplied.',
            'A matching source_build hash binds the supplied evidence, not real-client acceptance.',
        ],
    }


def related_symbols(row):
    # Reflection paths can contain unprefixed names beginning with F, such as
    # FormationItemInfo. Only declared C++ member/base types are dependencies.
    text = ' '.join(field['cpp_type'] for field in row['fields'])
    return set(re.findall(r'\bF\w+\b', text)) | ({row['parent']} if row['parent'] else set())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('sdk', type=Path)
    parser.add_argument('--native-evidence', type=Path, default=DEFAULT_EVIDENCE)
    parser.add_argument('--runtime-mapping', type=Path, help='Optional existing offline runtime_mapping.json to cross-check')
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    sdk = args.sdk.resolve(strict=True)
    output = args.output.resolve()
    if (output.is_relative_to(sdk) or output == args.native_evidence.resolve()
            or args.runtime_mapping is not None and output == args.runtime_mapping.resolve()):
        parser.error('Output must not overwrite SDK inputs or native evidence')
    try:
        report = inspect(sdk, args.native_evidence, args.runtime_mapping)
        content = json.dumps(report, ensure_ascii=False, indent=2) + '\n'
        if args.check:
            if output.read_text(encoding='utf-8') != content:
                raise ValueError('SDK evidence changed; review before regenerating')
        else:
            output.parent.mkdir(parents=True, exist_ok=True)
            output.write_text(content, encoding='utf-8', newline='\n')
    except (OSError, ValueError, KeyError) as error:
        parser.exit(1, f'[FAIL] {error}\n')
    print(f'[PASS] Matched client {report["source_build"]["sha256"][:12]}: '
          f'{len(report["rpc_declarations"])} RPC signatures, '
          f'{len(report["related_structures"])} related structures')
    print(f'[EVIDENCE] {output}')
    if report['network_metadata'] is not None:
        statistics = report['network_metadata']['statistics']
        print(f'[NETWORK] {statistics["rpc_count"]} RPC declarations, '
              f'{statistics["replicated_property_count"]} replicated properties; '
              f'{statistics["field_net_indices_observed"]} supplied FieldNetIndex values, '
              f'{statistics["rep_layout_handles_observed"]} supplied RepLayoutHandle values')
    print('[PROFILE] Not activated: partial mapping, serialization and handshake coverage require review')


if __name__ == '__main__':
    main()
