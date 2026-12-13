"""Action profile provenance: malformed evidence must not generate executable RPC bindings."""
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


class ActionProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.actions = json.loads(generator.ACTIONS.read_bytes())
        cls.inputs = (generator.REPORT.read_bytes(),
                      (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf-8'),
                      generator.NATIVE.read_bytes(), generator.EXPANDED.read_bytes())

    def generate(self, evidence):
        with tempfile.TemporaryDirectory(prefix='mintserver-action-profile-') as folder:
            path = Path(folder) / 'actions.json'
            path.write_text(json.dumps(evidence), encoding='utf-8')
            with patch.object(generator, 'ACTIONS', path):
                return generator.generate_expanded(*self.inputs)

    def test_action_bindings_match_retained_runtime_indices(self):
        source = self.generate(self.actions)
        self.assertIn('MintServerRpc.ServerTryActivateAbility, "AbilitySystemComponent", 49, true', source)
        self.assertIn('MintServerRpc.SendEnterStateRequestToClient, "StateManagerComponent", 5, false', source)

    def test_action_index_cannot_be_guessed(self):
        evidence = copy.deepcopy(self.actions)
        evidence['rpcs'][0]['index'] += 1
        with self.assertRaisesRegex(ValueError, 'observed owner/index'):
            self.generate(evidence)

    def test_wrong_build_cannot_enable_actions(self):
        evidence = copy.deepcopy(self.actions)
        evidence['module_sha256'] = '0' * 64
        with self.assertRaisesRegex(ValueError, 'different client'):
            self.generate(evidence)

    def test_client_rpc_cannot_be_dispatched_as_server_rpc(self):
        evidence = copy.deepcopy(self.actions)
        evidence['rpcs'][0]['server'] = not evidence['rpcs'][0]['server']
        with self.assertRaisesRegex(ValueError, 'direction'):
            self.generate(evidence)

    def test_actor_rpc_cannot_be_misrouted_to_a_component(self):
        evidence = copy.deepcopy(self.actions)
        evidence['rpcs'][0]['layout'] = 'HTPlayerCharacter'
        with self.assertRaisesRegex(ValueError, 'layout'):
            self.generate(evidence)


if __name__ == '__main__':
    unittest.main()
