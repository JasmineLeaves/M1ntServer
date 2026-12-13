import copy
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import generate_nte_profile as generator


class FormationDisplayProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.evidence = json.loads(generator.FORMATION_DISPLAY.read_bytes())
        cls.inputs = (generator.REPORT.read_bytes(),
                      (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf8'),
                      generator.NATIVE.read_bytes(), generator.EXPANDED.read_bytes())

    def generate(self, evidence):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'display.json'
            path.write_text(json.dumps(evidence), encoding='utf8')
            with patch.object(generator, 'FORMATION_DISPLAY', path):
                return generator.generate_expanded(*self.inputs)

    def test_wrong_saved_capture_cannot_enable_controlled_actors(self):
        evidence = copy.deepcopy(self.evidence)
        evidence['mapping_sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'different build'):
            self.generate(evidence)

    def test_missing_or_duplicate_actor_owner_is_rejected(self):
        for duplicate in (False, True):
            evidence = copy.deepcopy(self.evidence)
            if duplicate:
                evidence['controlled_fields'].append(evidence['controlled_fields'][0])
            else:
                evidence['controlled_fields'].pop()
            with self.subTest(duplicate=duplicate), self.assertRaisesRegex(ValueError, 'actor owner'):
                self.generate(evidence)

    def test_command_handle_type_and_record_bytes_must_agree(self):
        for property_name, value in (('relative_handle', 92), ('type', 3), ('scope_cmd_index', 13),
                                     ('offset', 0), ('record_bytes', '00')):
            evidence = copy.deepcopy(self.evidence)
            evidence['controlled_fields'][0]['command'][property_name] = value
            with self.subTest(field=property_name), self.assertRaisesRegex(ValueError, 'native bool command'):
                self.generate(evidence)


if __name__ == '__main__':
    unittest.main()
