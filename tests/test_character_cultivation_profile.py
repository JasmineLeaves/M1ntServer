import copy
import json
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import generate_nte_profile as profile


class CultivationProfileTests(unittest.TestCase):
    def setUp(self):
        self.raw = profile.REPORT.read_bytes()
        self.evidence = json.loads(self.raw)
        self.spec = json.loads(profile.CULTIVATION.read_bytes())

    def generate(self, evidence):
        lines = ['namespace MintServer.NteProtocol;']
        profile.append_cultivation_bindings(lines, self.raw, evidence)
        return lines

    def test_all_ten_bindings_have_captured_owner_and_checksum(self):
        self.assertEqual(len(self.generate(self.evidence)), 12)
        self.assertEqual({b['name']: b['index'] for b in self.spec['rpc_bindings']}, {
            'ServerCharacterUpgrade': 583, 'ServerCharacterUpgradeWithFullExps': 584,
            'ServerCharacterBreakthrough': 571, 'ServerCharacterBreakthroughRewardGet': 572,
            'ServerCharacterAwaken': 569, 'ServerUpgradeCharacterAbility': 865,
            'ServerUpgradeCharacterAbilityToLevel': 866, 'ClientCharacterUpgrade': 237,
            'ClientCharacterBreakthrough': 235, 'ClientCharacterAwaken': 232})

    def test_other_owner_cannot_supply_cultivation_rpc(self):
        evidence = copy.deepcopy(self.evidence)
        next(row for row in evidence['network_metadata']['runtime_field_indices']
             if row['path'].endswith('.ServerCharacterUpgrade'))['class'] = '/Script/HTGame.HTPlayerCharacter'
        with self.assertRaisesRegex(ValueError, 'owner/index/checksum'):
            self.generate(evidence)

    def test_changed_index_or_checksum_is_rejected(self):
        for field in ('field_net_index', 'checksum'):
            evidence = copy.deepcopy(self.evidence)
            row = next(row for row in evidence['network_metadata']['runtime_field_indices']
                       if row['path'].endswith('.ServerUpgradeCharacterAbility'))
            row[field] = row[field] + 1 if isinstance(row[field], int) else 'changed'
            with self.assertRaises(ValueError):
                self.generate(evidence)

    def test_material_and_skill_struct_field_order_is_explicit(self):
        fields = self.spec['struct_fields']
        self.assertEqual([f['name'] for f in fields['CharacterUpgradeCostItem']], ['UniqueID', 'ItemAmount'])
        self.assertEqual([f['name'] for f in fields['SkillLevelData']], ['SkillID', 'SkillTag', 'SkillLevel'])
        self.assertEqual([f['name'] for f in fields['AwakenEffectData']], ['Unlocked', 'EffectID'])


if __name__ == '__main__':
    unittest.main()
