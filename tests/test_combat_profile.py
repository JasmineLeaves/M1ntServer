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


class CombatProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.evidence = json.loads(generator.COMBAT.read_bytes())
        cls.inputs = (generator.REPORT.read_bytes(),
                      (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf8'),
                      generator.NATIVE.read_bytes(), generator.EXPANDED.read_bytes())

    def generate(self, evidence):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'combat.json'
            path.write_text(json.dumps(evidence), encoding='utf8')
            with patch.object(generator, 'COMBAT', path):
                return generator.generate_expanded(*self.inputs)

    def test_changed_rpc_index_is_rejected(self):
        evidence = copy.deepcopy(self.evidence)
        evidence['rpcs'][0]['index'] += 1
        with self.assertRaisesRegex(ValueError, 'owner/index'):
            self.generate(evidence)

    def test_misrouted_character_change_is_rejected(self):
        evidence = copy.deepcopy(self.evidence)
        next(row for row in evidence['rpcs'] if row['name'] == 'ServerChangeCharacter')['layout'] = 'PlayerState'
        with self.assertRaisesRegex(ValueError, 'direction/layout'):
            self.generate(evidence)

    def test_changed_visibility_command_is_rejected(self):
        evidence = copy.deepcopy(self.evidence)
        evidence['hidden_fields'][0]['command']['relative_handle'] += 1
        with self.assertRaisesRegex(ValueError, 'visibility'):
            self.generate(evidence)

    def test_client_notification_cannot_become_server_request(self):
        evidence = copy.deepcopy(self.evidence)
        next(row for row in evidence['rpcs'] if row['name'] == 'ClientChangeCharacter')['server'] = True
        with self.assertRaisesRegex(ValueError, 'direction/layout'):
            self.generate(evidence)


if __name__ == '__main__':
    unittest.main()
