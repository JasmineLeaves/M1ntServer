"""Current-client profile provenance and refusal regressions; no client execution."""
import copy
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from generate_nte_profile import generate, generate_expanded, REPORT, NATIVE, LAYOUTS, EXPANDED
import generate_nte_1514_profile
import generate_nte_165_profile
import nte_sdk_update


class CurrentProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.report = REPORT.read_bytes()
        cls.native = NATIVE.read_bytes()
        cls.layouts = json.loads(LAYOUTS.read_bytes())
        cls.baseline = (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf-8')

    def generate(self, layouts=None, report=None, native=None):
        return generate(report or self.report, self.baseline, native or self.native,
                        json.dumps(layouts or self.layouts).encode())

    def test_current_profile_cannot_borrow_a_bound_from_another_class(self):
        layouts = copy.deepcopy(self.layouts)
        layouts['class_bounds'][0]['class'] = '/Script/Engine.Actor'
        with self.assertRaisesRegex(ValueError, 'different reflected class'):
            self.generate(layouts=layouts)


    def test_changed_bound_must_match_saved_header(self):
        layouts = copy.deepcopy(self.layouts)
        layouts['class_bounds'][0]['maximum_index'] += 1
        with self.assertRaisesRegex(ValueError, 'runtime header'):
            self.generate(layouts=layouts)

    def test_unknown_network_version_requires_native_evidence_review(self):
        native = json.loads(self.native)
        native['claims']['network_version'] = 2566650454
        with self.assertRaisesRegex(ValueError, 'changed native'):
            self.generate(native=json.dumps(native).encode())

    def test_different_client_build_is_rejected(self):
        evidence = json.loads(self.report)
        evidence['source_build']['sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'different client build'):
            self.generate(report=json.dumps(evidence).encode())

    def test_primitive_field_cannot_use_a_different_wire_type(self):
        layouts = copy.deepcopy(self.layouts)
        layouts['field_commands'][0]['type'] = 3
        with self.assertRaisesRegex(ValueError, 'Primitive field type'):
            self.generate(layouts=layouts)


class ExpandedProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.report = REPORT.read_bytes()
        cls.native = NATIVE.read_bytes()
        cls.expanded = json.loads(EXPANDED.read_bytes())
        cls.baseline = (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf-8')

    def generate(self, expanded):
        return generate_expanded(self.report, self.baseline, self.native, json.dumps(expanded).encode())

    def test_empty_class_cache_bound_is_verified(self):
        expanded = copy.deepcopy(self.expanded)
        row = next(row for row in expanded['layouts'] if row['layout'] == 'PlayerState')
        row['class_bound']['maximum_index'] += 1
        with self.assertRaisesRegex(ValueError, 'runtime header'):
            self.generate(expanded)

    def test_character_projection_must_retain_its_owner(self):
        expanded = copy.deepcopy(self.expanded)
        row = next(row for row in expanded['layouts'] if row['variant'])
        row['layout_key'] = row['layout']
        with self.assertRaisesRegex(ValueError, 'incorrectly scoped'):
            self.generate(expanded)

    def test_nested_spec_scope_cannot_be_replaced_with_top_level_handle(self):
        expanded = copy.deepcopy(self.expanded)
        row = next(row for row in expanded['layouts'] if row['layout'] == 'GameplayAbilitySpec')
        row['fields'][0]['scope_cmd_index'] = -1
        with self.assertRaisesRegex(ValueError, 'different array scope'):
            self.generate(expanded)

    def test_custom_delta_handle_is_not_accepted_as_field_index(self):
        expanded = copy.deepcopy(self.expanded)
        row = next(row for row in expanded['layouts'] if row['layout'] == 'AbilitySystemComponent')
        field = next(field for field in row['fields'] if field['reference_custom_index'])
        field['custom_field_index'] = field['relative_handle']
        with self.assertRaisesRegex(ValueError, 'cache bytes'):
            self.generate(expanded)

    def test_new_double_cannot_silently_keep_the_old_float_encoder(self):
        expanded = copy.deepcopy(self.expanded)
        row = next(row for row in expanded['layouts'] if row['layout'] == 'PlayerState')
        field = next(field for field in row['fields'] if field['field'] == 'play_time_seconds')
        field['current_kind'] = 'PropertyF32'
        with self.assertRaisesRegex(ValueError, 'Projected kind'):
            self.generate(expanded)


class SdkUpdateTests(unittest.TestCase):
    def test_project_uses_explicit_sdk_dir_and_requires_runtime_mapping(self):
        with tempfile.TemporaryDirectory(prefix='mintserver-sdk-update-') as temp:
            out = Path(temp)
            capture = out / 'reflection' / 'preworld_capture'
            sdk = out / 'sdk' / 'CppSDK.custom'
            capture.mkdir(parents=True)
            sdk.mkdir(parents=True)
            (sdk / 'sdk_manifest.json').write_text(json.dumps({
                'source_build': {'module': 'HTGame.exe', 'sha256': nte_sdk_update.BUILD},
                'source_capture': str(capture),
                'sdk_validated_subset': True,
                'network_source': {'capture': str(capture), 'reflection_capture_success': True},
            }), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'no runtime_mapping\\.json'):
                nte_sdk_update.project(out, {}, '', {}, {}, {}, {}, lambda *_: 0, sdk_dir=sdk)

    def test_1514_nested_captures_keep_their_session_and_must_match_build(self):
        with tempfile.TemporaryDirectory() as temporary:
            out = Path(temporary)
            capture = out / 'reflection/session/sdk_snapshot_1'
            capture.mkdir(parents=True)
            state = {'build': {'module': 'HTGame.exe', 'sha256': generate_nte_1514_profile.BUILD},
                     'success': True, 'sdk_validated_subset': True}
            file = capture / 'dump_state.json'
            file.write_text(json.dumps(state))
            recorded = r'G:\Dumper\out\reflection\session\sdk_snapshot_1'
            self.assertEqual(generate_nte_1514_profile.resolve_capture(out, recorded)[0], capture.resolve())
            for invalid in ('../other', 'reflection/session/../../outside', 'D:/unknown/sdk_snapshot_1'):
                with self.assertRaises(ValueError):
                    generate_nte_1514_profile.resolve_capture(out, invalid)
            state['build']['sha256'] = 'other'
            file.write_text(json.dumps(state))
            with self.assertRaisesRegex(ValueError, 'different'):
                generate_nte_1514_profile.resolve_capture(out, recorded)

    def test_1514_checked_in_evidence_reproduces_generated_profile(self):
        evidence_bytes = generate_nte_1514_profile.EVIDENCE.read_bytes()
        evidence = generate_nte_1514_profile.load_saved_evidence(evidence_bytes)
        self.assertEqual(evidence['network_version'], 1039291632)
        self.assertEqual(len(evidence['rpcs']), 119)
        self.assertEqual(len(evidence['fields']), 197)
        self.assertEqual(len(evidence['bounds']), 17)
        self.assertEqual(evidence['missing_fields'], [])
        self.assertEqual(evidence['missing_bounds'], [])
        generated = generate_nte_1514_profile.generate(
            evidence, hashlib.sha256(evidence_bytes).hexdigest())
        self.assertEqual(generate_nte_1514_profile.OUTPUT.read_text(encoding='utf-8'), generated)

    def test_1514_no_startup_by_editing_missing_list_or_exporter_status(self):
        generator = generate_nte_1514_profile
        evidence = generator.read_json(generator.EVIDENCE)
        self.assertEqual(len(evidence['entry_observations']['struct_ops']), 8)
        self.assertFalse(evidence['packet_verified'])
        self.assertEqual(evidence['missing_evidence'], [])
        self.assertEqual(evidence['entry_verification']['status'], 'real_client_world_entry_confirmed')
        for changes in (
            {'missing_evidence': ['synthetic']},
            {'entry_verification': {}},
            {'entry_verification': {**evidence['entry_verification'], 'player_state_slot_0x490': {**evidence['entry_verification']['player_state_slot_0x490'], 'sha256': '0' * 64}}},
            {'packet_verified': True},
            {'review_sha256': {'entry': 'unchecked'}},
        ):
            with self.assertRaisesRegex(ValueError, 'startup gates'):
                generator.load_saved_evidence(json.dumps({**evidence, **changes}).encode())
        with self.assertRaisesRegex(ValueError, 'field/bound'):
            generator.load_saved_evidence(json.dumps({**evidence, 'bounds': evidence['bounds'][:-1]}).encode())

    def test_1514_rejects_old_review_loopback_incomplete_and_changed_artifacts(self):
        generator = generate_nte_1514_profile
        evidence = generator.read_json(generator.EVIDENCE)
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            path = folder / 'entry-acceptance.json'
            path.write_bytes(generator.WIRE_REFERENCE.read_bytes())
            with self.assertRaisesRegex(ValueError, 'Wrong build'):
                generator.reviewed_inputs(evidence, folder)
            report = {key: evidence[key] for key in ('release', 'module_sha256', 'network_version')}
            report.update(projection_sha256=generator.projection_sha256(evidence), evidence_kind='loopback')
            path.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, 'Wrong build'):
                generator.reviewed_inputs(evidence, folder)
            report.update(evidence_kind='original_client', checks={})
            path.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, 'Incomplete'):
                generator.reviewed_inputs(evidence, folder)
            (folder / 'review').mkdir()
            artifact = folder / 'review/check.json'
            artifact.write_text('{}')
            row = {'file': 'review/check.json', 'sha256': hashlib.sha256(artifact.read_bytes()).hexdigest()}
            report['checks'] = dict.fromkeys(generator.REVIEW_FILES['entry'][2], row)
            path.write_text(json.dumps(report))
            with self.assertRaisesRegex(ValueError, 'Missing reviewed observations'):
                generator.reviewed_inputs(evidence, folder)
            artifact.write_text('{"changed":true}')
            with self.assertRaisesRegex(ValueError, 'artifact mismatch'):
                generator.reviewed_inputs(evidence, folder)

    def test_1514_rejects_mismatched_cache_header_in_supplement_validation(self):
        with tempfile.TemporaryDirectory(prefix='mintserver-1514-check-') as temp:
            mapping = Path(temp) / 'runtime_mapping.json'
            mapping.write_text(json.dumps({
                'format': 'EbonRuntimeMapping-v1',
                'module_sha256': generate_nte_1514_profile.BUILD,
                'class_net_caches': [{
                    'class': '/Script/Engine.Actor',
                    'validation': 'runtime_cross_checked',
                    'fields_base': 1,
                    'header_bytes': '00' * 48,
                    'entries': [{'path': '/Script/Engine.Actor.Dummy', 'field_net_index': 1, 'checksum': 1, 'record_bytes': '00' * 24}],
                }],
                'rep_layouts': [],
            }), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'cache header'):
                generate_nte_1514_profile.validate_runtime_mapping_standalone(mapping)

    def test_165_checked_in_evidence_reproduces_generated_profile(self):
        evidence_bytes = generate_nte_165_profile.EVIDENCE.read_bytes()
        evidence = generate_nte_165_profile.load_saved_evidence(evidence_bytes)
        self.assertEqual(evidence['network_version'], 665400085)
        self.assertEqual(len(evidence['rpcs']), 119)
        self.assertEqual(len(evidence['fields']), 197)
        self.assertEqual(len(evidence['bounds']), 19)
        self.assertEqual(evidence['missing_fields'], [])
        self.assertEqual(evidence['missing_bounds'], [])
        self.assertFalse(evidence['packet_verified'])
        self.assertEqual(evidence['missing_evidence'], [])
        generated = generate_nte_165_profile.generate(
            evidence, hashlib.sha256(evidence_bytes).hexdigest())
        self.assertEqual(generate_nte_165_profile.OUTPUT.read_text(encoding='utf-8'), generated)

    def test_165_rejects_tampered_startup_gates_and_bounds(self):
        generator = generate_nte_165_profile
        evidence = generator.read_json(generator.EVIDENCE)
        self.assertEqual(len(evidence['entry_observations']['struct_ops']), 8)
        for changes in (
            {'missing_evidence': ['synthetic']},
            {'entry_verification': {}},
            {'entry_verification': {**evidence['entry_verification'], 'inventory_payload_deserialize': {**evidence['entry_verification']['inventory_payload_deserialize'], 'sha256': '0' * 64}}},
            {'packet_verified': True},
            {'review_sha256': {'entry': 'unchecked'}},
        ):
            with self.assertRaisesRegex(ValueError, 'startup gates'):
                generator.load_saved_evidence(json.dumps({**evidence, **changes}).encode())
        with self.assertRaisesRegex(ValueError, 'field/bound'):
            generator.load_saved_evidence(json.dumps({**evidence, 'bounds': evidence['bounds'][:-1]}).encode())


if __name__ == '__main__':
    unittest.main()
