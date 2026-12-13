import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
from manage_native_accounts import add_account, MAXIMUM_USER_ID
from prepare_native_serverlist import prepare
from generate_nte_profile import generate_native_login, LOCAL_VERSION


class NativeAccountToolsTests(unittest.TestCase):
    def test_add_preserves_existing_identity_and_stores_only_password_hashes(self):
        with tempfile.TemporaryDirectory(prefix='mintserver-native-tools-') as folder:
            path = Path(folder) / 'accounts.json'
            add_account(path, 'first-local', 'Synthetic-password-1', 10001)
            first = json.loads(path.read_text())['accounts'][0]
            add_account(path, 'second-local', 'Synthetic-password-2', 10002)
            document = json.loads(path.read_text())
            self.assertEqual(document['accounts'][0], first)
            self.assertEqual(len(document['accounts']), 2)
            self.assertNotIn('Synthetic-password-', path.read_text())
            before = path.read_bytes()
            with self.assertRaises(ValueError):
                add_account(path, 'FIRST-LOCAL', 'password', 10003)
            self.assertEqual(path.read_bytes(), before)

    def test_invalid_accounts_do_not_write_or_replace_files(self):
        with tempfile.TemporaryDirectory(prefix='mintserver-native-tools-') as folder:
            path = Path(folder) / 'accounts.json'
            for identity, password in [(MAXIMUM_USER_ID + 1, 'password'), (True, 'password'), (10001, 'a' * 246)]:
                with self.assertRaises(ValueError):
                    add_account(path, 'local', password, identity)
                self.assertFalse(path.exists())
            path.write_text('{"format":"wrong","accounts":[]}')
            before = path.read_bytes()
            with self.assertRaises(ValueError):
                add_account(path, 'local', 'password', 10001)
            self.assertEqual(path.read_bytes(), before)

    def test_native_template_preserves_all_metadata_and_refuses_overwrite(self):
        with tempfile.TemporaryDirectory(prefix='mintserver-native-tools-') as folder:
            source, output = Path(folder) / 'source.json', Path(folder) / 'output.json'
            listing = [{'IP': '192.0.2.1', 'Port': 30031, 'DistrictId': '1'},
                       {'IP': '192.0.2.2', 'Port': 30032, 'DistrictId': '2', 'opaque': {'keep': True}}]
            source.write_text(json.dumps(listing))
            original = source.read_bytes()
            prepare(source, output, 1)
            self.assertEqual(json.loads(output.read_text()), [listing[1]])
            self.assertEqual(source.read_bytes(), original)
            before = output.read_bytes()
            with self.assertRaises(ValueError):
                prepare(source, output, 0)
            self.assertEqual(output.read_bytes(), before)

    def test_native_version_generator_rejects_unstable_or_unbound_evidence(self):
        data = LOCAL_VERSION.read_bytes()
        self.assertIn('1039291632U', generate_native_login(data))
        for key, value in [('cache_read_twice', False), ('build_sha256', 'wrong'), ('cache_bytes_after', '0000000000000000')]:
            record = json.loads(data)
            record['captured_record'][key] = value
            with self.assertRaises(ValueError):
                generate_native_login(json.dumps(record).encode())


if __name__ == '__main__':
    unittest.main()
