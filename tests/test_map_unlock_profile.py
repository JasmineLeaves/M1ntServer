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


class MapUnlockProfileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.spec = json.loads(generator.MAP_UNLOCK.read_bytes())
        cls.inputs = (generator.REPORT.read_bytes(),
                      (ROOT / 'GameServer/Game/MintServer/State/MintServerLayouts.Generated.cs').read_text(encoding='utf-8'),
                      generator.NATIVE.read_bytes(), generator.EXPANDED.read_bytes())

    def generate(self, spec):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'map.json'
            path.write_text(json.dumps(spec), encoding='utf-8')
            with patch.object(generator, 'MAP_UNLOCK', path):
                return generator.generate_expanded(*self.inputs)

    def test_changed_rpc_index_is_rejected(self):
        spec = copy.deepcopy(self.spec)
        spec['rpc']['index'] += 1
        with self.assertRaisesRegex(ValueError, 'owner/index'):
            self.generate(spec)

    def test_wrong_direction_or_layout_is_rejected(self):
        for field, value in [('server', True), ('layout', 'PlayerControllerBase')]:
            with self.subTest(field=field):
                spec = copy.deepcopy(self.spec)
                spec['rpc'][field] = value
                with self.assertRaisesRegex(ValueError, 'RPC signature'):
                    self.generate(spec)

    def test_unverified_parameter_or_feature_is_rejected(self):
        spec = copy.deepcopy(self.spec)
        spec['rpc']['parameters'][0]['kind'] = 'StrProperty'
        with self.assertRaisesRegex(ValueError, 'RPC signature'):
            self.generate(spec)
        spec = copy.deepcopy(self.spec)
        spec['feature_id'] = 'BigMap'
        with self.assertRaisesRegex(ValueError, 'RPC signature'):
            self.generate(spec)


if __name__ == '__main__':
    unittest.main()
