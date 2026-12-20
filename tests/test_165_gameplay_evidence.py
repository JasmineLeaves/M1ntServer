"""Pinned same-build gameplay declaration and direct cache evidence regressions."""
import copy
import json
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import nte_165_gameplay as gameplay
import generate_nte_165_replication as replication


class Gameplay165EvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.data = json.loads(gameplay.EVIDENCE.read_bytes())
        cls.base = json.loads(gameplay.BASE.read_bytes())
        cls.replication_data = json.loads(replication.EVIDENCE.read_bytes())

    def test_reviewed_scope_and_latest_source_cover_all_parameters_and_actor_fields(self):
        bindings = gameplay.project(self.data, self.base)
        self.assertEqual(len(self.data['rpcs']), 71)
        self.assertEqual(len(self.data['classes']), 24)
        self.assertEqual(sum(row['cache_entry'] is not None for row in self.data['rpcs']), 41)
        self.assertEqual(len(bindings), 42)  # includes the independently anchored ServerExitGameplay helper
        self.assertEqual(len(self.data['other_additions']), 6)
        self.assertEqual(self.data['capture'], 'injected_20261219_205219_31136')
        self.assertTrue(all(row['parameters'] is not None for row in self.data['rpcs']))
        self.assertTrue(all(row['members'] for row in self.data['classes']))
        self.assertTrue(all(len(row) == 6 and isinstance(row[4], bool)
                            for cls in self.data['classes'] for row in cls['properties']))

    def test_unobserved_rpcs_do_not_acquire_class_table_positions_as_wire_indexes(self):
        self.assertTrue(any(row['cache_entry'] is None and row['field_net_index'] is None
                            for row in self.data['rpcs']))
        changed = copy.deepcopy(self.data)
        row = next(entry for entry in changed['rpcs'] if entry['cache_entry'] is None)
        row['field_net_index'] = row['class_position'] if row['class_position'] is not None else 1
        with self.assertRaisesRegex(ValueError, 'Uncorroborated RPC index'):
            gameplay.project(changed, self.base)

    def test_direct_cache_field_index_is_bound_to_the_exact_record_bytes(self):
        changed = copy.deepcopy(self.data)
        row = next(entry for entry in changed['rpcs'] if entry['cache_entry'] is not None)
        row['field_net_index'] += 1
        with self.assertRaisesRegex(ValueError, 'cross-checked against the class cache'):
            gameplay.project(changed, self.base)
        changed = copy.deepcopy(self.data)
        row = next(entry for entry in changed['rpcs'] if entry['cache_entry'] is not None)
        entry = row['cache_entry']
        row['cache_entry'] = [entry[0], entry[1], '00' * 24]
        with self.assertRaisesRegex(ValueError, 'cross-checked against the class cache'):
            gameplay.project(changed, self.base)

    def test_player_state_cache_rep_layout_and_four_new_properties_are_complete(self):
        projected = replication.project(self.replication_data, self.base)
        caches = {row['class']: row for row in projected['class_net_caches']}
        current = caches['/Script/HTGame.HTPlayerState']
        self.assertEqual((current['fields_base'], current['own_field_count'], current['exclusive_end']), (29, 878, 907))
        self.assertEqual([row['field_net_index'] for row in current['entries']], list(range(29, 907)))
        layouts = {row['class']: row for row in projected['rep_layouts']}
        player_state = layouts['/Game/Blueprints/Share/Character/Player/BP_PlayerStateBase.BP_PlayerStateBase_C']
        self.assertEqual((len(player_state['parents']), len(player_state['commands'])), (155, 355))
        bindings = {row['field']: row for row in projected['field_bindings'] if row['layout'] == 'PlayerState'}
        self.assertEqual(set(bindings), {'score', 'create_role_utc_time', 'current_spirit_resource', 'camp_plan_names'})
        expected = {
            'score': (11, 17, 'PropertyF32'),
            'create_role_utc_time': (22, 28, 'PropertyI64'),
            'current_spirit_resource': (29, 35, 'PropertyI32'),
            'camp_plan_names': (105, 138, 'PropertyArray<CampPlanNameData>'),
        }
        for name, (rep_index, handle, kind) in expected.items():
            self.assertEqual((bindings[name]['rep_index'], bindings[name]['rep_layout_handle'], bindings[name]['kind']),
                             (rep_index, handle, kind))

    def test_all_five_player_classes_pin_the_tps_field_indices(self):
        classes = {
            row[0] for row in self.data["fields"]
            if row[0].startswith("HTPlayerCharacter@")
        }
        self.assertEqual(len(classes), 5)
        expected = {
            "tps_vehicle_lean_requested": (113, "PropertyBool"),
            "replicated_tps_vehicle_aim_angles": (114, "PropertyVector2D"),
            "tps_ability_facing": (115, "PropertyBool"),
            "tps_hip_fire_facing": (120, "PropertyBool"),
        }
        for key in classes:
            rows = {row[1]: row for row in self.data["fields"] if row[0] == key}
            for name, (index, kind) in expected.items():
                self.assertEqual((rows[name][2], rows[name][3]), (index, kind))

    def test_all_requested_player_state_rpcs_use_the_captured_cache_indices(self):
        expected = {
            'ClientCampPlanOpResult': 233, 'ClientSetCampPlanName': 425,
            'ServerSetCampPlanName': 812, 'ServerSetFormationPersistent': 825,
            'ClientEquipmentRpc': 290, 'ServerEquipmentRpc': 656,
            'ClientBeginGameplayTrialTransition': 228, 'ClientCancelGameplayTrialTransition': 234,
            'ClientFinishGameplayTrialTransition': 300, 'ClientResetGameplayTrialContext': 405,
            'ServerConfirmGameplayTrialExit': 617, 'ServerRegisterGameplayEntranceVisit': 747,
            'ClientFinishGameplayEntranceUnload': 299, 'ClientSyncGameplayExit': 463,
            'ServerRequestGameplayExitSync': 769, 'ServerSubmitPaintingCompletion': 867,
            'ClientPaintingRewardResult': 365, 'ClientRoomNpcCommonBehaviorFun': 414,
            'ServerRoomNpcCommonBehaviorFun': 791, 'ServerRequestGangChaseSpawnManager': 770,
            'ClientGangChaseSpawnManagerByWave': 311, 'ServerReleaseGangChaseNpc': 748,
        }
        rows = {row['path'].rsplit('.', 1)[-1]: row for row in self.data['rpcs']}
        self.assertEqual(set(expected), set(expected) & rows.keys())
        for name, index in expected.items():
            self.assertEqual(rows[name]['field_net_index'], index)
            self.assertIsNotNone(rows[name]['cache_entry'])
            self.assertEqual(rows[name]['cache_entry'][0], index)

    def test_only_implemented_server_operations_escape_the_fail_closed_route(self):
        unsupported = set(gameplay.unsupported_server_rpcs(self.data))
        self.assertNotIn('ServerSetFormationPersistent', unsupported)
        self.assertNotIn('ServerRequestTPSVehicleLean', unsupported)
        self.assertNotIn('ServerSetCampPlanName', unsupported)
        self.assertIn('ServerRequestCoverEntryPreview', unsupported)
        self.assertIn('ServerSwingEventReliable', unsupported)


if __name__ == '__main__':
    unittest.main()
