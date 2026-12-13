import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from import_dumper_resources import import_captures


class ImportDumperResourcesTests(unittest.TestCase):
    def capture(self, directory, value):
        (directory / "data").mkdir(parents=True)
        body = [{"kind": "DataTable", "object": "/Game/DT_Test.DT_Test"},
                {"row": "Item", "values": {"ID": value, "unknown": {"_unresolved": "unavailable"}}}]
        data = ("\n".join(json.dumps(row) for row in body) + "\n").encode()
        (directory / "data/table.jsonl").write_bytes(data)
        (directory / "resource_manifest.jsonl").write_text(json.dumps({
            "object": "/Game/DT_Test.DT_Test", "file": "data/table.jsonl", "kind": "DataTable",
            "records": 1, "unresolved": 1,
        }) + "\n")
        (directory / "resource_state.json").write_text(json.dumps({
            "status": "complete_with_unresolved", "success": True, "build_sha256": "fixture"
        }))
        return data

    def test_later_body_wins_and_original_bytes_and_unknowns_are_preserved(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            first = self.capture(root / "first", 1)
            second = self.capture(root / "second", 2)
            result = import_captures([root / "first", root / "second"], root / "Resources")
            self.assertEqual(result["resources"], 1)
            self.assertEqual((root / "Resources/data/table.jsonl").read_bytes(), second)
            self.assertEqual((root / "first/data/table.jsonl").read_bytes(), first)
            manifest = json.loads((root / "Resources/resource_manifest.jsonl").read_text())
            self.assertEqual(manifest["sha256"], hashlib.sha256(second).hexdigest())
            self.assertEqual(manifest["unresolved"], 1)
            with self.assertRaisesRegex(ValueError, "already"):
                import_captures([root / "first"], root / "Resources")

    def test_incomplete_or_wrong_build_or_escaping_capture_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            self.capture(root / "first", 1)
            self.capture(root / "second", 2)
            state = root / "second/resource_state.json"
            state.write_text(json.dumps({"success": False, "status": "failed"}))
            with self.assertRaisesRegex(ValueError, "successfully"):
                import_captures([root / "second"], root / "out")
            state.write_text(json.dumps({"success": True, "status": "complete", "build_sha256": "different"}))
            with self.assertRaisesRegex(ValueError, "same verified build"):
                import_captures([root / "first", root / "second"], root / "out")
            manifest = root / "first/resource_manifest.jsonl"
            row = json.loads(manifest.read_text())
            row["file"] = "../second/data/table.jsonl"
            manifest.write_text(json.dumps(row) + "\n")
            with self.assertRaisesRegex(ValueError, "Unsafe"):
                import_captures([root / "first"], root / "out")

    def test_incremental_import_keeps_history_and_checks_old_bytes(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            first = self.capture(root / 'first', 1)
            base = root / 'base'
            import_captures([root / 'first'], base)
            second = root / 'second'
            self.capture(second, 2)
            manifest = second / 'resource_manifest.jsonl'
            body = second / 'data/table.jsonl'
            original = body.read_bytes().replace(b'DT_Test', b'DT_Next')
            body.rename(second / 'data/next.jsonl')
            (second / 'data/next.jsonl').write_bytes(original)
            manifest.write_text(manifest.read_text().replace('DT_Test', 'DT_Next').replace('table.jsonl', 'next.jsonl'))
            out = root / 'out'
            result = import_captures([second], out, base_resources=base)
            self.assertEqual((result['resources'], len(result['sources'])), (2, 2))
            self.assertEqual((out / 'data/table.jsonl').read_bytes(), first)
            self.assertEqual((out / 'data/next.jsonl').read_bytes(), original)
            rows = {row['object']: row for row in map(json.loads, (out / 'resource_manifest.jsonl').read_bytes().splitlines())}
            self.assertEqual(rows['/Game/DT_Test.DT_Test']['source_capture'], str((root / 'first').resolve()))
            (base / 'data/table.jsonl').write_bytes(first + b' ')
            with self.assertRaisesRegex(ValueError, 'hash mismatch'):
                import_captures([second], root / 'bad', base_resources=base)

    def test_curve_rows_are_counted_and_truncation_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            capture = root / 'curves'
            self.capture(capture, 1)
            for name in ('resource_manifest.jsonl', 'data/table.jsonl'):
                path = capture / name
                path.write_bytes(path.read_bytes().replace(b'DataTable', b'CurveTable'))
            import_captures([capture], root / 'out')
            self.assertEqual(json.loads((root / 'out/resource_state.json').read_bytes())['rows'], 1)
            path = capture / 'data/table.jsonl'
            path.write_bytes(path.read_bytes().splitlines()[0])
            with self.assertRaisesRegex(ValueError, 'Incomplete table'):
                import_captures([capture], root / 'bad')

    def test_windows_misencoded_filename_must_still_match_body(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            capture = root / 'capture'
            original = self.capture(capture, 1)
            filename = 'weather_\u200cExcept.jsonl'
            disk_name = filename.encode('utf-8').decode('gbk')
            (capture / 'data/table.jsonl').rename(capture / 'data' / disk_name)
            manifest = capture / 'resource_manifest.jsonl'
            row = json.loads(manifest.read_bytes())
            row['file'] = 'data/' + filename
            manifest.write_text(json.dumps(row))
            import_captures([capture], root / 'out')
            self.assertEqual((root / 'out' / row['file']).read_bytes(), original)
            row['object'] = '/Game/Other.Other'
            manifest.write_text(json.dumps(row))
            with self.assertRaisesRegex(ValueError, 'identity mismatch'):
                import_captures([capture], root / 'bad')
