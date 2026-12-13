import copy
import json
from pathlib import Path
import struct
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from verify_character_items import SYNC_EVIDENCE, verify_reload_dispatch


class CharacterPageSyncTests(unittest.TestCase):
    def setUp(self):
        self.evidence = json.loads(SYNC_EVIDENCE.read_bytes())
        self.table = [0] * 74
        self.table[2] = 0x9912a3f
        self.table[6] = 0x991478c
        self.table[42] = 0x9912b4f

    def image(self):
        class Image:
            base = 0x140000000
            data = struct.pack('<74I', *self.table)

            def offset(self, va, size):
                self_test.assertEqual((va, size), (0x1499147b8, 296))
                return 0

        self_test = self
        return Image()

    def test_registered_item_reload_uses_the_captured_branch(self):
        verify_reload_dispatch(self.image(), self.evidence)

    def test_noop_or_initial_branch_cannot_replace_existing_item_reload(self):
        for target in (self.table[2], self.table[6]):
            with self.subTest(target=target):
                self.table[42] = target
                with self.assertRaises(ValueError):
                    verify_reload_dispatch(self.image(), self.evidence)

    def test_notify_values_cannot_drift_from_native_evidence(self):
        evidence = copy.deepcopy(self.evidence)
        evidence['reload_notify_type'] = 7
        with self.assertRaises(ValueError):
            verify_reload_dispatch(self.image(), evidence)


if __name__ == '__main__':
    unittest.main()
