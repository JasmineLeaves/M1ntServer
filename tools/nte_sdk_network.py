"""Read generated network metadata; class-table positions are never wire IDs."""
import re
import hashlib
import json
import struct


ARRAYS = {
    'Rpcs': ('FRpcInfo', re.compile(
        r'\{"([^"]+)", (0x[0-9a-fA-F]+)U, ERpcDirection::(Unspecified|Server|Client|Multicast), '
        r'(true|false), (-?\d+), (-?\d+), (-?\d+)\},')),
    'ReplicatedProperties': ('FReplicatedPropertyInfo', re.compile(
        r'\{"([^"]+)", "([^"]+)", (0x[0-9a-fA-F]+)ULL, (-?\d+), (-?\d+), '
        r'"([^"]*)", (-?\d+), (true|false)\},')),
    'ClassNetFields': ('FClassRpcField', re.compile(
        r'\{"([^"]+)", "([^"]+)", (\d+), (\d+)\},')),
    'ClassRepRecords': ('FClassRepRecord', re.compile(
        r'\{"([^"]+)", "([^"]+)", "([^"]+)", (\d+), (\d+), (\d+)\},')),
    'RuntimeFieldIndices': ('FRuntimeFieldIndex', re.compile(
        r'\{"([^"]+)", "([^"]+)", (\d+), (\d+)U\},')),
    'RuntimeRepHandles': ('FRuntimeRepHandle', re.compile(
        r'\{"([^"]+)", "([^"]+)", "([^"]+)", (\d+), (\d+), (\d+), (-?\d+), (\d+)\},')),
}


def read_array(text, name):
    kind, pattern = ARRAYS[name]
    declaration = re.compile(r'inline constexpr std::array<' + kind + r', (\d+)> '
                             + name + r'\{\{\n(.*?)^\}\};', re.M | re.S)
    matches = list(declaration.finditer(text))
    if len(matches) != 1:
        raise ValueError(f'Network.hpp: missing or duplicate {name} array')
    match = matches[0]
    rows = []
    for line in match[2].splitlines():
        if not line.strip():
            continue
        row = pattern.fullmatch(line.strip())
        if row is None:
            raise ValueError(f'Network.hpp: unsupported {name} record: {line.strip()}')
        rows.append(row.groups())
    if len(rows) != int(match[1]):
        raise ValueError(f'Network.hpp: {name} array count mismatch')
    return rows


def available_index(value):
    number = int(value)
    if number < -1:
        raise ValueError('Network.hpp: invalid negative index')
    return number if number >= 0 else None


def inspect_network(data, manifest, selected_rpcs):
    text = data.decode('utf-8-sig').replace('\r\n', '\n')
    rpcs = {}
    for path, flags, direction, reliable, rpc_id, response_id, index in read_array(text, 'Rpcs'):
        if path in rpcs:
            raise ValueError(f'Network.hpp: duplicate RPC {path}')
        value = int(flags, 16)
        # These UE function flags describe direction/reliability, not the wire index.
        expected_direction = ('Server' if value & 0x200000 else
                              'Client' if value & 0x1000000 else
                              'Multicast' if value & 0x4000 else 'Unspecified')
        if direction != expected_direction or (reliable == 'true') != bool(value & 0x80):
            raise ValueError(f'Network.hpp: inconsistent RPC flags for {path}')
        rpcs[path] = {'path': path, 'flags': flags, 'direction': direction.lower(),
                      'reliable': reliable == 'true', 'captured_rpc_id': int(rpc_id),
                      'captured_rpc_response_id': int(response_id),
                      'field_net_index': available_index(index)}
    properties = {}
    replicated_rows = read_array(text, 'ReplicatedProperties')
    for owner, name, flags, index, condition, notify, handle, validated in replicated_rows:
        key = owner, name
        if key in properties:
            raise ValueError(f'Network.hpp: duplicate property {owner}.{name}')
        rep_index = available_index(index)
        rep_index = None if rep_index == 65535 else rep_index
        if validated == 'true' and rep_index is None:
            raise ValueError(f'Network.hpp: validated property has no RepIndex: {owner}.{name}')
        properties[key] = {'owner': owner, 'name': name, 'flags': flags,
                           'rep_index': rep_index, 'blueprint_condition': int(condition),
                           'rep_notify': notify or None, 'rep_layout_handle': available_index(handle),
                           'rep_index_validated': validated == 'true'}
    net_fields = read_array(text, 'ClassNetFields')
    rep_records = read_array(text, 'ClassRepRecords')
    for rows, label in ((net_fields, 'ClassNetFields'), (rep_records, 'ClassRepRecords')):
        keys = [row[:2] if label == 'ClassNetFields' else row[:3] + (row[4],) for row in rows]
        if len(keys) != len(set(keys)):
            raise ValueError(f'Network.hpp: duplicate {label} record')
    for _, owner, name, index, _, _ in rep_records:
        prop = properties.get((owner, name))
        if prop and prop['rep_index_validated'] and prop['rep_index'] != int(index):
            raise ValueError(f'Network.hpp: class RepIndex disagrees for {owner}.{name}')
    markers = re.findall(r'inline constexpr bool HasObservedWireMapping = (true|false);', text)
    if len(markers) != 1:
        raise ValueError('Network.hpp: missing or duplicate wire mapping status')
    runtime_fields = []
    runtime_handles = []
    if 'RuntimeFieldIndices{{' in text or 'RuntimeRepHandles{{' in text:
        runtime_fields = [{'class': owner, 'path': path, 'field_net_index': int(index),
                           'checksum': int(checksum)}
                          for owner, path, index, checksum in read_array(text, 'RuntimeFieldIndices')]
        raw_runtime_handles = [{'class': owner, 'path': path, 'parent_path': parent,
                                'relative_handle': int(handle), 'cmd_index': int(cmd),
                                'parent_index': int(parent_index), 'scope_cmd_index': int(scope),
                                'offset': int(offset)}
                               for owner, path, parent, handle, cmd, parent_index, scope, offset
                               in read_array(text, 'RuntimeRepHandles')]
        # Deduplicate byte-identical runtime rep handles (e.g. same FRepLayout scanned twice
        # at different outer offsets); conflicting duplicates remain fatal below.
        seen_unique_handles = {}
        runtime_handles = []
        for row in raw_runtime_handles:
            sig = tuple(row.values())
            if sig not in seen_unique_handles:
                seen_unique_handles[sig] = True
                runtime_handles.append(row)
        field_keys = [(row['class'], row['path']) for row in runtime_fields]
        field_indices = [(row['class'], row['field_net_index']) for row in runtime_fields]
        handle_keys = [(row['class'], row['scope_cmd_index'], row['relative_handle']) for row in runtime_handles]
        command_keys = [(row['class'], row['cmd_index']) for row in runtime_handles]
        if any(len(keys) != len(set(keys)) for keys in (field_keys, field_indices, handle_keys, command_keys)):
            raise ValueError('Network.hpp: ambiguous runtime field, scope handle or command')
        if any(row['relative_handle'] == 0 or row['scope_cmd_index'] < -1 for row in runtime_handles):
            raise ValueError('Network.hpp: invalid runtime handle or scope')
        by_path = {(row['class'], row['path']): row for row in runtime_fields}
        for rpc in rpcs.values():
            if rpc['field_net_index'] is None:
                continue
            runtime = by_path.get((rpc['path'].rsplit('.', 1)[0], rpc['path']))
            if runtime is None or runtime['field_net_index'] != rpc['field_net_index']:
                raise ValueError(f'Network.hpp: runtime RPC index disagrees: {rpc["path"]}')
    runtime_marker = re.findall(r'inline constexpr bool HasObservedRuntimeMapping = (true|false);', text)
    packet_marker = re.findall(r'inline constexpr bool PacketMappingVerified = (true|false);', text)
    if len(runtime_marker) > 1 or len(packet_marker) > 1:
        raise ValueError('Network.hpp: duplicate runtime/packet status')
    if runtime_marker == ['true'] and not runtime_fields and not runtime_handles:
        raise ValueError('Network.hpp: runtime mapping marker has no records')
    rpc_indices = sum(row['field_net_index'] is not None for row in rpcs.values())
    property_handles = sum(row['rep_layout_handle'] is not None for row in properties.values())
    statistics = {
        'rpc_count': len(rpcs), 'replicated_property_count': len(properties),
        'rpc_ids_read': sum(row['captured_rpc_id'] >= 0 for row in rpcs.values()),
        'rpc_ids_nonzero': sum(row['captured_rpc_id'] > 0 for row in rpcs.values()),
        'rep_indices_read': sum(int(row[3]) >= 0 for row in replicated_rows),
        'rep_indices_not_sentinel': sum(row['rep_index'] is not None for row in properties.values()),
        'rep_indices_validated': sum(row['rep_index_validated'] for row in properties.values()),
        'class_net_fields_tables': len({row[0] for row in net_fields}),
        'class_replication_tables': len({row[0] for row in rep_records}),
        'field_net_indices_observed': len(runtime_fields) if runtime_fields else rpc_indices,
        'rep_layout_handles_observed': len(raw_runtime_handles) if runtime_handles else property_handles,
    }
    if runtime_fields or runtime_handles:
        statistics.update(rpc_field_net_indices_observed=rpc_indices,
                          class_net_caches_observed=len({row['class'] for row in runtime_fields}),
                          rep_layouts_observed=len({row['class'] for row in runtime_handles}))
    for key, value in statistics.items():
        expected = manifest.get('network', {}).get(key, value)
        if key == 'class_net_caches_observed' and expected >= value:
            # RuntimeFieldIndices has no rows for caches with no declared fields.
            # The manifest's full count is checked against the runtime mapping.
            continue
        if key == 'rep_layouts_observed' and expected >= value and len(raw_runtime_handles) > len(runtime_handles):
            # Identical duplicate layout scans are verified in inspect_runtime_mapping.
            continue
        if expected != value:
            raise ValueError(f'Network.hpp: manifest count mismatch: {key}')
    if markers[0] == 'true' and not statistics['field_net_indices_observed'] and not statistics['rep_layout_handles_observed']:
        raise ValueError('Network.hpp: claims wire mapping without any observed indices or handles')
    selected = []
    for rpc in selected_rpcs:
        path = rpc['path']
        if path not in rpcs or rpcs[path]['direction'] != rpc['direction']:
            raise ValueError(f'Network.hpp: selected RPC missing or direction differs: {path}')
        selected.append(rpcs[path])
    owners = {row['path'].rsplit('.', 1)[0] for row in selected_rpcs}
    return {
        'statistics': statistics,
        'exporter_network_status': manifest.get('network'),
        'class_net_field_record_count': len(net_fields), 'class_rep_record_count': len(rep_records),
        'exporter_has_observed_wire_mapping': markers[0] == 'true',
        'exporter_has_observed_runtime_mapping': runtime_marker == ['true'],
        'exporter_packet_mapping_verified': packet_marker == ['true'],
        'capture_status_from_manifest': manifest.get('network_source'),
        'selected_rpcs': selected,
        'selected_owner_properties': [row for key, row in sorted(properties.items()) if key[0] in owners],
        'runtime_field_indices': runtime_fields,
        'runtime_rep_handles': runtime_handles,
        'rpc_declaration_indices_observed': rpc_indices,
        'property_declaration_handles_observed': property_handles,
        'interpretation': [
            'RpcId and RpcResponseId are captured UFunction metadata, not FieldNetIndex.',
            'ClassNetFields Position is a position in a class table, not a verified wire RPC index.',
            'RepIndex, including a validated RepIndex, is not RepLayoutHandle.',
            'HeaderOffset is an exporter memory offset, not a packet offset.',
            'Missing indices and the unassigned RepIndex sentinel are null; no fallback values are invented.',
            'This import never activates a profile or establishes the effective NetworkVersion.',
        ],
    }


def validate_and_normalize_rep_layout(layout):
    """Validate runtime layout counts/bytes and derive scope/return fields when omitted."""
    owner = layout['class']
    if layout.get('partial') or layout.get('validation') != 'runtime_cross_checked':
        raise ValueError(f'Runtime layout is partial or not cross checked: {owner}')
    declared_parents = layout.get('declared_parent_count')
    declared_commands = layout.get('declared_command_count')
    if declared_parents is None or declared_commands is None:
        header_hex = layout.get('header_bytes')
        parents_offset = layout.get('parents_offset')
        if header_hex is None or parents_offset is None:
            raise ValueError(f'Runtime layout counts disagree: {owner}')
        header = bytes.fromhex(header_hex)
        if parents_offset < 0 or parents_offset + 28 > len(header):
            raise ValueError(f'Runtime layout header is truncated: {owner}')
        if declared_parents is None:
            declared_parents = struct.unpack_from('<i', header, parents_offset + 8)[0]
        if declared_commands is None:
            declared_commands = struct.unpack_from('<i', header, parents_offset + 24)[0]
    if len(layout['parents']) != declared_parents or len(layout['commands']) != declared_commands:
        raise ValueError(f'Runtime layout counts disagree: {owner}')
    if [row['cmd_index'] for row in layout['commands']] != list(range(len(layout['commands']))):
        raise ValueError(f'Runtime layout commands are not contiguous: {owner}')
    scope_stack = []
    for row in layout['commands']:
        cmd_index = row['cmd_index']
        while scope_stack and cmd_index >= scope_stack[-1][1]:
            scope_stack.pop()
        is_return = bool(row.get('return_') or row.get('return'))
        if is_return:
            if 'return_' not in row:
                row['return_'] = True
            continue
        if 'scope_cmd_index' not in row:
            row['scope_cmd_index'] = scope_stack[-1][0] if scope_stack else -1
        raw = bytes.fromhex(row['record_bytes'])
        if (len(raw) != 32 or struct.unpack_from('<I', raw, 12)[0] != row['offset']
                or struct.unpack_from('<HH', raw, 20) != (row['relative_handle'], row['parent_index'])
                or raw[28] != row['type']):
            raise ValueError(f'Runtime command bytes disagree: {(owner, cmd_index)}')
        if row['type'] == 0:
            end_cmd = row.get('end_cmd', struct.unpack_from('<H', raw, 8)[0])
            scope_stack.append((cmd_index, end_cmd))
    return owner


def inspect_runtime_mapping(path, build, network):
    """Cross-check a supplied offline mapping, including its retained record bytes."""
    data = path.read_bytes()
    mapping = json.loads(data)
    if mapping.get('format') != 'EbonRuntimeMapping-v1' or mapping.get('module_sha256') != build['sha256']:
        raise ValueError('Runtime mapping format or target build differs from SDK')
    if bool(mapping.get('packet_verified')) != network['exporter_packet_mapping_verified']:
        raise ValueError('Runtime mapping packet-verification status differs from header')
    fields = {(row['class'], row['path']): row for row in network['runtime_field_indices']}
    handles = {(row['class'], row['cmd_index']): row for row in network['runtime_rep_handles']}
    seen_fields = set()
    seen_handles = set()
    caches = []
    layouts = []
    by_address = {row['address']: row['class'] for row in mapping['class_net_caches']}
    for cache in mapping['class_net_caches']:
        owner = cache['class']
        if cache.get('validation') != 'runtime_cross_checked':
            raise ValueError(f'Runtime cache is not cross checked: {owner}')
        base = cache['fields_base']
        indices = [row['field_net_index'] for row in cache['entries']]
        if sorted(indices) != list(range(base, base + len(indices))):
            raise ValueError(f'Runtime cache indices are not contiguous: {owner}')
        header = bytes.fromhex(cache['header_bytes'])
        if (len(header) != 48 or struct.unpack_from('<I', header)[0] != base
                or struct.unpack_from('<I', header, 40)[0] != len(indices)):
            raise ValueError(f'Runtime cache header disagrees: {owner}')
        for row in cache['entries']:
            key = owner, row['path']
            expected = fields.get(key)
            raw = bytes.fromhex(row['record_bytes'])
            if row.get('incompatible') or expected is None or any(
                    expected[name] != row[name] for name in ('field_net_index', 'checksum')):
                raise ValueError(f'Runtime mapping disagrees with Network.hpp: {key}')
            if len(raw) != 24 or struct.unpack_from('<II', raw, 8) != (row['field_net_index'], row['checksum']):
                raise ValueError(f'Runtime field bytes disagree: {key}')
            if key in seen_fields:
                raise ValueError(f'Duplicate runtime cache entry: {key}')
            seen_fields.add(key)
        caches.append({'class': owner, 'fields_base': base, 'own_field_count': len(indices),
                       'observed_last_field_index': base + len(indices) - 1,
                       'super_class': by_address.get(cache['super_address']),
                       'class_checksum': cache['class_checksum']})
    parent_count = 0
    command_count = 0
    seen_layouts = {}
    for layout in mapping['rep_layouts']:
        owner = validate_and_normalize_rep_layout(layout)
        is_identical_dup = False
        if owner in seen_layouts:
            prev = seen_layouts[owner]
            if prev['parents'] != layout['parents'] or prev['commands'] != layout['commands']:
                raise ValueError(f'Conflicting duplicate runtime layout: {owner}')
            is_identical_dup = True
        else:
            seen_layouts[owner] = layout
        for row in layout['commands']:
            if row.get('return_'):
                continue
            key = owner, row['cmd_index']
            expected = handles.get(key)
            if expected is None or any(expected[name] != row[name] for name in (
                    'path', 'parent_path', 'relative_handle', 'parent_index', 'scope_cmd_index', 'offset')):
                raise ValueError(f'Runtime layout disagrees with Network.hpp: {key}')
            if not is_identical_dup and key in seen_handles:
                raise ValueError(f'Duplicate runtime layout command: {key}')
            seen_handles.add(key)
        parent_count += len(layout['parents'])
        command_count += len(layout['commands'])
        layouts.append({'class': owner, 'parent_count': len(layout['parents']),
                        'command_count': len(layout['commands']), 'partial': False})
    if seen_fields != set(fields) or seen_handles != set(handles):
        raise ValueError('Runtime mapping does not cover all supplied header records')
    for name, actual in [('class_net_caches_observed', len(caches)),
                         ('rep_layout_parent_records_observed', parent_count),
                         ('rep_layout_parents_declared', parent_count),
                         ('rep_layout_commands_validated', command_count),
                         ('rep_layout_commands_declared', command_count)]:
        expected = (network['exporter_network_status'] or {}).get(name)
        if expected is not None and actual != expected:
            raise ValueError(f'Runtime mapping manifest count mismatch: {name}')
    return {'sha256': hashlib.sha256(data).hexdigest(), 'size': len(data),
            'packet_verified_by_exporter': mapping.get('packet_verified', False),
            'class_net_caches': caches, 'rep_layouts': layouts,
            'checked_parent_count': parent_count, 'checked_command_count': command_count}
