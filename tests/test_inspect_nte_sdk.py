"""Offline evidence-import regressions. No SDK/runtime calls or real client data."""
import json
import struct
from pathlib import Path
import sys
import subprocess
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
from inspect_nte_sdk import declarations, inspect, related_symbols
from nte_sdk_network import inspect_network, inspect_runtime_mapping
from nte_profile_migration import migration_plan, RPC_BINDINGS, ATTRIBUTE_SET


PARAMETER = '''// /Script/Test.Player.ClientTest | size 0x1
struct Params_ClientTest {
    bool Enabled; // 0x0 (0x1)
};
static_assert(sizeof(Params_ClientTest) == 0x1);
static_assert(offsetof(Params_ClientTest, Enabled) == 0x0);
'''

NETWORK = '''inline constexpr std::array<FRpcInfo, 1> Rpcs{{
    {"/Script/Test.Player.ClientTest", 0x1000080U, ERpcDirection::Client, true, 0, 0, -1},
}};
inline constexpr std::array<FReplicatedPropertyInfo, 1> ReplicatedProperties{{
    {"/Script/Test.Player", "Enabled", 0x20ULL, 7, 0, "OnRep_Enabled", -1, true},
}};
inline constexpr std::array<FClassRpcField, 1> ClassNetFields{{
    {"/Script/Test.Player", "/Script/Test.Player.ClientTest", 12, 240},
}};
inline constexpr std::array<FClassRepRecord, 1> ClassRepRecords{{
    {"/Script/Test.Player", "/Script/Test.Player", "Enabled", 7, 0, 240},
}};
inline constexpr bool HasObservedWireMapping = false;
'''

RUNTIME_NETWORK = NETWORK.replace('true, 0, 0, -1}', 'true, 0, 0, 0}') + '''
inline constexpr std::array<FRuntimeFieldIndex, 1> RuntimeFieldIndices{{
    {"/Script/Test.Player", "/Script/Test.Player.ClientTest", 0, 123U},
}};
inline constexpr std::array<FRuntimeRepHandle, 1> RuntimeRepHandles{{
    {"/Script/Test.Player", "/Script/Test.Player.Enabled", "/Script/Test.Player.Enabled", 1, 0, 0, -1, 8},
}};
inline constexpr bool HasObservedRuntimeMapping = true;
inline constexpr bool PacketMappingVerified = false;
'''


class RuntimeMappingTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='ebon-runtime-evidence-')
        self.addCleanup(self.temporary.cleanup)
        self.path = Path(self.temporary.name) / 'mapping.json'
        self.network = inspect_network(RUNTIME_NETWORK.encode(), {}, [])
        raw = bytearray(32)
        struct.pack_into('<I', raw, 12, 8)
        struct.pack_into('<HH', raw, 20, 1, 0)
        raw[28] = 3
        cache_header = bytearray(48)
        struct.pack_into('<I', cache_header, 40, 1)
        self.mapping = {'format': 'EbonRuntimeMapping-v1', 'module_sha256': 'a' * 64,
                        'packet_verified': False, 'class_net_caches': [{
                            'class': '/Script/Test.Player', 'address': '0x1', 'super_address': '0x0',
                            'fields_base': 0, 'header_bytes': cache_header.hex(), 'class_checksum': 456,
                            'validation': 'runtime_cross_checked', 'entries': [{
                                'path': '/Script/Test.Player.ClientTest', 'field_net_index': 0,
                                'checksum': 123, 'incompatible': False,
                                'record_bytes': struct.pack('<QIIQ', 0, 0, 123, 0).hex()}]}],
                        'rep_layouts': [{'class': '/Script/Test.Player', 'partial': False,
                                         'validation': 'runtime_cross_checked', 'declared_parent_count': 1,
                                         'declared_command_count': 1, 'parents': [{}], 'commands': [{
                                             **self.network['runtime_rep_handles'][0], 'type': 3,
                                             'record_bytes': raw.hex()}]}]}

    def parse(self):
        self.path.write_text(json.dumps(self.mapping), encoding='utf-8')
        return inspect_runtime_mapping(self.path, {'sha256': 'a' * 64}, self.network)

    def test_cross_checks_record_bytes_and_keeps_packet_verification_separate(self):
        report = self.parse()
        self.assertEqual(report['checked_command_count'], 1)
        self.assertEqual(report['class_net_caches'][0]['observed_last_field_index'], 0)
        self.assertFalse(report['packet_verified_by_exporter'])

    def test_rejects_wrong_build(self):
        self.mapping['module_sha256'] = 'b' * 64
        with self.assertRaisesRegex(ValueError, 'target build differs'):
            self.parse()

    def test_rejects_field_index_changed_without_record_bytes(self):
        self.mapping['class_net_caches'][0]['entries'][0]['checksum'] = 321
        self.network['runtime_field_indices'][0]['checksum'] = 321
        with self.assertRaisesRegex(ValueError, 'field bytes disagree'):
            self.parse()

    def test_rejects_changed_command_bytes(self):
        self.mapping['rep_layouts'][0]['commands'][0]['record_bytes'] = '00' * 32
        with self.assertRaisesRegex(ValueError, 'command bytes disagree'):
            self.parse()

    def test_rejects_partial_layout(self):
        self.mapping['rep_layouts'][0]['partial'] = True
        with self.assertRaisesRegex(ValueError, 'partial or not cross checked'):
            self.parse()

    def test_derives_header_counts_and_nested_scopes_from_dumper_rep_layout(self):
        network_text = RUNTIME_NETWORK.replace('FRuntimeRepHandle, 1', 'FRuntimeRepHandle, 2')
        extra_row = '    {"/Script/Test.Player", "/Script/Test.Item.Value", "/Script/Test.Player.Enabled", 1, 1, 0, 0, 12},\n'
        marker = '{"/Script/Test.Player", "/Script/Test.Player.Enabled", "/Script/Test.Player.Enabled", 1, 0, 0, -1, 8},\n'
        network = inspect_network(network_text.replace(marker, marker + extra_row).encode(), {}, [])
        self.network = network

        arr_raw = bytearray(32)
        struct.pack_into('<H', arr_raw, 8, 3)
        struct.pack_into('<I', arr_raw, 12, 8)
        struct.pack_into('<HH', arr_raw, 20, 1, 0)
        arr_raw[28] = 0

        item_raw = bytearray(32)
        struct.pack_into('<I', item_raw, 12, 12)
        struct.pack_into('<HH', item_raw, 20, 1, 0)
        item_raw[28] = 5

        ret_raw = bytearray(32)
        ret_raw[28] = 1

        header = bytearray(48)
        struct.pack_into('<i', header, 16 + 8, 1)
        struct.pack_into('<i', header, 16 + 24, 3)

        self.mapping['rep_layouts'] = [{
            'class': '/Script/Test.Player',
            'validation': 'runtime_cross_checked',
            'parents_offset': 16,
            'header_bytes': header.hex(),
            'parents': [{}],
            'commands': [
                {
                    'path': '/Script/Test.Player.Enabled',
                    'parent_path': '/Script/Test.Player.Enabled',
                    'cmd_index': 0,
                    'relative_handle': 1,
                    'parent_index': 0,
                    'offset': 8,
                    'type': 0,
                    'end_cmd': 3,
                    'record_bytes': arr_raw.hex(),
                },
                {
                    'path': '/Script/Test.Item.Value',
                    'parent_path': '/Script/Test.Player.Enabled',
                    'cmd_index': 1,
                    'relative_handle': 1,
                    'parent_index': 0,
                    'offset': 12,
                    'type': 5,
                    'end_cmd': 0,
                    'record_bytes': item_raw.hex(),
                },
                {
                    'cmd_index': 2,
                    'type': 1,
                    'return': True,
                    'record_bytes': ret_raw.hex(),
                },
            ],
        }]
        report = self.parse()
        self.assertEqual(report['checked_command_count'], 3)

    def test_rejects_packet_verification_status_drift(self):
        self.mapping['packet_verified'] = True
        with self.assertRaisesRegex(ValueError, 'packet-verification status'):
            self.parse()

    def test_rejects_truncated_record_bytes(self):
        self.mapping['class_net_caches'][0]['entries'][0]['record_bytes'] = '00'
        with self.assertRaisesRegex(ValueError, 'field bytes disagree'):
            self.parse()

    def test_rejects_header_and_runtime_rpc_disagreement(self):
        text = RUNTIME_NETWORK.replace('ClientTest", 0, 123U', 'ClientTest", 1, 123U')
        with self.assertRaisesRegex(ValueError, 'runtime RPC index disagrees'):
            inspect_network(text.encode(), {}, [])

    def test_rejects_duplicate_runtime_scope_handles(self):
        text = RUNTIME_NETWORK.replace('FRuntimeRepHandle, 1', 'FRuntimeRepHandle, 2')
        row = '    {"/Script/Test.Player", "/Script/Test.Player.Other", "/Script/Test.Player.Other", 1, 1, 1, -1, 12},\n'
        marker = '1, 0, 0, -1, 8},\n'
        with self.assertRaisesRegex(ValueError, 'ambiguous runtime'):
            inspect_network(text.replace(marker, marker + row).encode(), {}, [])


class MigrationPlanTests(unittest.TestCase):
    def setUp(self):
        self.evidence = {'source_build': {'sha256': 'a' * 64},
                         'source_files': {'Network.hpp': {'sha256': 'b' * 64}},
                         'runtime_mapping_evidence': {'sha256': 'c' * 64, 'class_net_caches': []},
                         'network_metadata': {'selected_rpcs': [
                             {'path': path, 'field_net_index': old + 1, 'direction': 'client'}
                             for path, (_, old) in RPC_BINDINGS.items()], 'runtime_rep_handles': []}}
        for index, name in enumerate(('HPMaxBase', 'AtkBase')):
            self.evidence['network_metadata']['runtime_rep_handles'].append({
                'class': ATTRIBUTE_SET, 'path': '/Script/GameplayAbilities.GameplayAttributeData.BaseValue',
                'parent_path': ATTRIBUTE_SET + '.' + name, 'relative_handle': 1 + index * 20,
                'cmd_index': index * 20, 'scope_cmd_index': -1})
        self.baseline = '''"HTAttributeSet" => new(name, 1,
        [new("hp_max_base", "PropertyF32", 1, 0), new("atk_base", "PropertyF32", 17, 0),]),
        "PlayerState" => new(name, 840, [new("role", "PropertyNetRole", 14, 0),]),'''

    def test_binds_repeated_leaf_names_by_parent_and_never_falls_back_to_old_layout(self):
        report = migration_plan(self.evidence, self.baseline)
        fields = report['layout_candidates'][0]['fields']
        self.assertEqual([row['observed_handle'] for row in fields], [1, 21])
        self.assertEqual(report['unmapped_reference_layouts'], ['PlayerState'])
        self.assertFalse(report['runtime_profile_ready'])
        self.assertFalse(report['runtime_profile_activated'])

    def test_rejects_missing_exact_scoped_leaf(self):
        self.evidence['network_metadata']['runtime_rep_handles'][1]['scope_cmd_index'] = 12
        with self.assertRaisesRegex(ValueError, 'Exact scoped leaf not found'):
            migration_plan(self.evidence, self.baseline)

    def test_rejects_missing_cross_checked_runtime_evidence(self):
        self.evidence['runtime_mapping_evidence'] = None
        with self.assertRaisesRegex(ValueError, 'cross-checked runtime'):
            migration_plan(self.evidence, self.baseline)

    def test_rejects_rpc_binding_drift(self):
        self.evidence['network_metadata']['selected_rpcs'].pop()
        with self.assertRaisesRegex(ValueError, 'reviewed migration bindings'):
            migration_plan(self.evidence, self.baseline)


class NetworkImportTests(unittest.TestCase):
    def parse(self, text=NETWORK, manifest=None):
        return inspect_network(text.encode(), manifest or {},
                               [{'path': '/Script/Test.Player.ClientTest', 'direction': 'client'}])

    def test_class_positions_and_validated_rep_indices_never_become_wire_ids(self):
        report = self.parse()
        rpc = report['selected_rpcs'][0]
        prop = report['selected_owner_properties'][0]
        self.assertIsNone(rpc['field_net_index'])
        self.assertEqual(rpc['captured_rpc_id'], 0)
        self.assertEqual(prop['rep_index'], 7)
        self.assertTrue(prop['rep_index_validated'])
        self.assertIsNone(prop['rep_layout_handle'])
        self.assertFalse(report['exporter_has_observed_wire_mapping'])

    def test_manifest_id_counters_count_observed_values_not_declarations(self):
        text = NETWORK.replace('true, 0, 0, -1}', 'true, -1, -1, -1}')
        text = text.replace('0x20ULL, 7, 0', '0x20ULL, 65535, 0').replace('-1, true}', '-1, false}')
        report = self.parse(text, manifest={'network': {
            'rpc_ids_read': 0, 'rpc_ids_nonzero': 0, 'rep_indices_read': 1,
            'rep_indices_not_sentinel': 0, 'rep_indices_validated': 0}})
        self.assertEqual(report['statistics']['rpc_ids_read'], 0)
        self.assertEqual(report['statistics']['rpc_ids_nonzero'], 0)
        self.assertEqual(report['statistics']['rep_indices_read'], 1)
        self.assertEqual(report['statistics']['rep_indices_not_sentinel'], 0)
        self.assertEqual(report['statistics']['rep_indices_validated'], 0)

    def test_reports_partial_capture_without_discarding_available_declarations(self):
        source = {'reflection_capture_success': False, 'reflection_errors': 75}
        self.assertEqual(self.parse(manifest={'network_source': source})['capture_status_from_manifest'], source)

    def test_rejects_manifest_counter_drift(self):
        with self.assertRaisesRegex(ValueError, 'manifest count mismatch'):
            self.parse(manifest={'network': {'field_net_indices_observed': 1}})

    def test_rejects_silently_unparsed_records(self):
        with self.assertRaisesRegex(ValueError, 'unsupported Rpcs record'):
            self.parse(NETWORK.replace('ERpcDirection::Client', 'NewDirection::Client'))

    def test_rejects_incomplete_array(self):
        with self.assertRaisesRegex(ValueError, 'array count mismatch'):
            self.parse(NETWORK.replace('FRpcInfo, 1', 'FRpcInfo, 2'))

    def test_rejects_inconsistent_rpc_direction_and_flags(self):
        with self.assertRaisesRegex(ValueError, 'inconsistent RPC flags'):
            self.parse(NETWORK.replace('ERpcDirection::Client', 'ERpcDirection::Server'))

    def test_rejects_claimed_mapping_when_no_mapping_was_exported(self):
        with self.assertRaisesRegex(ValueError, 'without any observed'):
            self.parse(NETWORK.replace('HasObservedWireMapping = false', 'HasObservedWireMapping = true'))

    def test_unassigned_rep_index_is_not_a_validated_index(self):
        text = NETWORK.replace('0x20ULL, 7', '0x20ULL, 65535')
        with self.assertRaisesRegex(ValueError, 'validated property has no RepIndex'):
            self.parse(text)
        prop = self.parse(text.replace('-1, true}', '-1, false}'))['selected_owner_properties'][0]
        self.assertIsNone(prop['rep_index'])

    def test_rejects_class_rep_record_disagreeing_with_validated_index(self):
        with self.assertRaisesRegex(ValueError, 'class RepIndex disagrees'):
            self.parse(NETWORK.replace('"Enabled", 7, 0, 240', '"Enabled", 8, 0, 240'))

    def test_preserves_observed_indices_without_treating_them_as_profile_activation(self):
        text = NETWORK.replace('true, 0, 0, -1}', 'true, 0, 0, 0}').replace(
            '"OnRep_Enabled", -1', '"OnRep_Enabled", 17')
        report = self.parse(text)
        self.assertEqual(report['selected_rpcs'][0]['field_net_index'], 0)
        self.assertEqual(report['selected_owner_properties'][0]['rep_layout_handle'], 17)
        self.assertEqual(report['statistics']['field_net_indices_observed'], 1)


class SdkImportTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='ebon-sdk-import-')
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.sdk = self.root / 'sdk'
        self.sdk.mkdir()
        self.native = self.root / 'native.json'
        self.write('sdk_manifest.json', {'format': 2, 'source_build': {
            'module': 'HTGame.exe', 'sha256': 'a' * 64}})
        self.write('type_map.json', {'/Script/Test.Player': 'APlayer'})
        self.write('Types.hpp', '// /Script/Test.Player | size 0x0\nstruct APlayer {\n};\n')
        self.write('Parameters.hpp', PARAMETER)
        self.write('Functions.hpp', 'Runtime::Invoke(this, "/Script/Test.Player.ClientTest", &params);')
        for name in ('Basic.hpp', 'Enums.hpp'):
            self.write(name, '')
        self.write('unresolved.json', [])
        self.native.write_text(json.dumps({
            'format': 'nte-static-registration-evidence-v1', 'sha256': 'a' * 64,
            'classes': [{'registration': {'name': 'APlayer'}, 'selected_functions': [{
                'name': 'ClientTest', 'direction': 'client', 'parameter_size': 8,
                'registered_properties': [{'name': 'Enabled', 'is_parameter': True}]}]}],
        }), encoding='utf-8')

    def write(self, name, content):
        if not isinstance(content, str):
            content = json.dumps(content)
        (self.sdk / name).write_text(content, encoding='utf-8', newline='\n')

    def test_import_preserves_size_difference_without_inventing_wire_values(self):
        report = inspect(self.sdk, self.native)
        rpc = report['rpc_declarations'][0]
        self.assertEqual((rpc['memory_size'], rpc['native_registration_size']), (1, 8))
        self.assertIsNone(rpc['rpc_index'])
        self.assertIsNone(rpc['wire_encoding'])
        self.assertFalse(report['runtime_profile_ready'])
        self.assertEqual(report['metadata_differences'][0]['kind'], 'parameter_memory_size')

    def test_rejects_different_build_before_import(self):
        self.write('sdk_manifest.json', {'format': 2, 'source_build': {
            'module': 'HTGame.exe', 'sha256': 'b' * 64}})
        with self.assertRaisesRegex(ValueError, 'SDK build differs'):
            inspect(self.sdk, self.native)

    def test_does_not_accept_path_string_without_invocation_wrapper(self):
        self.write('Functions.hpp', '// /Script/Test.Player.ClientTest')
        with self.assertRaisesRegex(ValueError, 'RPC wrapper missing'):
            inspect(self.sdk, self.native)

    def test_detects_argument_drift(self):
        self.write('Parameters.hpp', PARAMETER.replace('Enabled', 'DifferentArgument'))
        report = inspect(self.sdk, self.native)
        self.assertEqual(report['metadata_differences'][0]['kind'], 'parameter_names_or_order')
        self.assertFalse(report['runtime_profile_ready'])

    def test_rejects_inconsistent_member_assertion(self):
        text = PARAMETER.replace('Enabled) == 0x0', 'Enabled) == 0x1')
        with self.assertRaisesRegex(ValueError, 'inconsistent offsetof'):
            declarations(text, 'Parameters.hpp')

    def test_rejects_unparsed_rpc_members(self):
        text = PARAMETER.replace('    bool Enabled;', '    Unexpected Enabled[1];')
        with self.assertRaisesRegex(ValueError, 'unsupported parameter'):
            declarations(text, 'Parameters.hpp')

    def test_rejects_ambiguous_reflection_paths(self):
        with self.assertRaisesRegex(ValueError, 'duplicate reflected path'):
            declarations(PARAMETER + PARAMETER, 'Parameters.hpp')

    def test_rejects_inconsistent_type_map(self):
        self.write('Types.hpp', '// /Script/Test.Player | size 0x0\nstruct AOther {\n};\n')
        with self.assertRaisesRegex(ValueError, 'Type map and class declaration disagree'):
            inspect(self.sdk, self.native)

    def run_tool(self, *arguments):
        tool = Path(__file__).resolve().parents[1] / 'tools/inspect_nte_sdk.py'
        return subprocess.run([sys.executable, str(tool), str(self.sdk),
                               '--native-evidence', str(self.native), *map(str, arguments)],
                              capture_output=True, text=True, encoding='utf-8')

    def test_check_rejects_source_drift_without_rewriting_report(self):
        output = self.root / 'evidence.json'
        self.assertEqual(self.run_tool('--output', output).returncode, 0)
        original = output.read_bytes()
        self.write('Basic.hpp', '// source changed\n')
        result = self.run_tool('--output', output, '--check')
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('SDK evidence changed', result.stderr)
        self.assertEqual(output.read_bytes(), original)

    def test_rejects_writing_inside_sdk_inputs(self):
        before = (self.sdk / 'Parameters.hpp').read_bytes()
        result = self.run_tool('--output', self.sdk / 'Parameters.hpp')
        self.assertEqual(result.returncode, 2)
        self.assertEqual((self.sdk / 'Parameters.hpp').read_bytes(), before)

    def test_imports_windows_line_endings(self):
        (self.sdk / 'Parameters.hpp').write_bytes(PARAMETER.replace('\n', '\r\n').encode('utf-8'))
        report = inspect(self.sdk, self.native)
        self.assertEqual(report['rpc_declarations'][0]['fields'][0]['name'], 'Enabled')

    def test_imports_network_header_and_detects_network_source_drift(self):
        self.write('Network.hpp', NETWORK)
        report = inspect(self.sdk, self.native)
        self.assertIn('Network.hpp', report['source_files'])
        self.assertIsNone(report['rpc_declarations'][0]['rpc_index'])
        self.assertEqual(report['network_metadata']['statistics']['rep_indices_validated'], 1)
        output = self.root / 'evidence.json'
        self.assertEqual(self.run_tool('--output', output).returncode, 0)
        before = output.read_bytes()
        self.write('Network.hpp', NETWORK + '// changed source\n')
        result = self.run_tool('--output', output, '--check')
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('SDK evidence changed', result.stderr)
        self.assertEqual(output.read_bytes(), before)

    def test_rejects_missing_network_header_advertised_by_manifest(self):
        manifest = json.loads((self.sdk / 'sdk_manifest.json').read_text())
        manifest['network'] = {'rpc_count': 1}
        self.write('sdk_manifest.json', manifest)
        with self.assertRaisesRegex(ValueError, 'Network.hpp is missing'):
            inspect(self.sdk, self.native)

    def test_rejects_network_direction_disagreeing_with_native_evidence(self):
        self.write('Network.hpp', NETWORK.replace('0x1000080U, ERpcDirection::Client',
                                                '0x200080U, ERpcDirection::Server'))
        with self.assertRaisesRegex(ValueError, 'direction differs'):
            inspect(self.sdk, self.native)

    def test_reflection_path_is_not_a_cpp_dependency(self):
        row = {'path': '/Script/Test.FormationItemInfo', 'parent': 'FBase',
               'fields': [{'cpp_type': 'TArray<FItem>'}],
               'declaration': '// /Script/Test.FormationItemInfo'}
        self.assertEqual(related_symbols(row), {'FBase', 'FItem'})


if __name__ == '__main__':
    unittest.main()
