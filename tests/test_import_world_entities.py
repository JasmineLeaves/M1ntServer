import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from import_world_entities import project


class ImportWorldEntitiesTests(unittest.TestCase):
    map_package = "/Game/Maps/Map_bigworld/XL_map_bigworld_test"
    build = "1" * 64
    capture = "verified-capture"

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.resources = Path(self.temporary.name) / "Resources"
        (self.resources / "data").mkdir(parents=True)
        self.entries = []
        (self.resources / "WorldEntities.json").write_text(json.dumps({
            "Format": "MintServerWorldEntities-v1",
            "BuildSha256": "2" * 64,
            "Maps": [{"Package": self.map_package, "PakPath": "map.umap", "Name": "XL_map_bigworld_test"}],
            "Entities": [],
        }), encoding="utf-8")
        (self.resources / "resource_state.json").write_text(json.dumps({
            "success": True, "build_sha256": self.build,
        }), encoding="utf-8")

    def add_body(self, object_path, kind, class_path, values, *, outer=None,
                 build=None, capture=None, is_default=False):
        body = {
            "object": object_path,
            "kind": kind,
            "class": class_path,
            "outer": outer,
            "is_default": is_default,
            "values": values,
        }
        raw = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        relative = Path("data") / f"body_{len(self.entries)}.jsonl"
        (self.resources / relative).write_bytes(raw)
        entry = {
            "object": object_path,
            "kind": kind,
            "class": class_path.rsplit(".", 1)[-1],
            "file": relative.as_posix(),
            "sha256": hashlib.sha256(raw).hexdigest(),
            "build_sha256": self.build if build is None else build,
            "source_capture": self.capture if capture is None else capture,
            "is_default": is_default,
        }
        self.entries.append(entry)
        return entry

    def add_actor(self, name, *, actor_class="/Game/World/BP_TestActor.BP_TestActor_C",
                  properties=None, cell="", root=True, root_build=None, root_capture=None,
                  attach_parent=None, root_outer=None):
        package = self.map_package if not cell else f"{self.map_package}/_Generated_/{cell}"
        actor_path = f"{package}.XL_map_bigworld_test.PersistentLevel.{name}"
        root_path = f"{actor_path}.RootComponent"
        values = {"RootComponent": {"object": root_path if root else None}}
        values.update(properties or {})
        actor = self.add_body(actor_path, "RuntimeActor", actor_class, values,
                              outer=f"{package}.XL_map_bigworld_test.PersistentLevel")
        root_entry = None
        if root:
            root_entry = self.add_body(
                root_path, "RuntimeComponent", "/Script/Engine.SceneComponent",
                {
                    "AttachParent": attach_parent,
                    "RelativeLocation": {"X": 100.0, "Y": 200.0, "Z": 300.0},
                    "RelativeRotation": {"Pitch": 0.0, "Yaw": 45.0, "Roll": 0.0},
                    "RelativeScale3D": {"X": 1.0, "Y": 1.0, "Z": 1.0},
                },
                outer=actor_path if root_outer is None else root_outer,
                build=root_build,
                capture=root_capture,
            )
        return actor, root_entry

    def write_manifest(self):
        path = self.resources / "resource_manifest.jsonl"
        path.write_text("".join(json.dumps(row) + "\n" for row in self.entries), encoding="utf-8")

    def test_imports_uaid_and_semantically_identified_instances(self):
        start, _ = self.add_actor("HTPlayerStart_UAID_ABC_1", actor_class="/Script/HTGame.HTPlayerStart")
        wave_entries = [{"SpawnEntries": [{"AITemplate": {"asset_path": "/Game/NPC/BP_Test.BP_Test_C"}}]}]
        interactable, interactable_root = self.add_actor(
            "BP_TestActor_C_2147480001", cell="CELL_A",
            properties={"RandomKeyID": "CabinetKey_999", "SpawnWaveEntries": wave_entries},
        )
        self.add_actor("TransientActor_C_2147480002", properties={"UniqueID": {"slot": 7}})
        self.write_manifest()

        result = project(self.resources)
        actors = {row["Name"]: row for row in result["Entities"]}
        self.assertEqual(set(actors), {"HTPlayerStart_UAID_ABC_1", "BP_TestActor_C_2147480001"})
        entity = actors["BP_TestActor_C_2147480001"]
        self.assertEqual((entity["Map"], entity["Cell"], entity["Type"]),
                         (self.map_package, "CELL_A", "BP_TestActor_C"))
        self.assertEqual(entity["Properties"], {
            "RandomKeyID": "CabinetKey_999", "SpawnWaveEntries": wave_entries,
        })
        self.assertEqual(entity["SourceSha256"], interactable["sha256"])
        self.assertEqual(entity["RootSha256"], interactable_root["sha256"])
        self.assertEqual(entity["Location"], {"X": 100.0, "Y": 200.0, "Z": 300.0})
        self.assertEqual(actors["HTPlayerStart_UAID_ABC_1"]["SourceSha256"], start["sha256"])

    def test_skips_missing_mismatched_or_attached_roots(self):
        self.add_actor("Good_C_1", properties={"ID": "target_good"})
        self.add_actor("NoRoot_C_2", properties={"ID": "target_no_root"}, root=False)
        self.add_actor("Attached_C_3", properties={"ID": "target_attached"}, attach_parent={"object": "/Game/Parent"})
        self.add_actor("WrongBuild_C_4", properties={"ID": "target_wrong_build"}, root_build="3" * 64)
        self.add_actor("WrongCapture_C_5", properties={"ID": "target_wrong_capture"}, root_capture="other-capture")
        self.write_manifest()

        result = project(self.resources)
        self.assertEqual([row["Name"] for row in result["Entities"]], ["Good_C_1"])

    def test_deduplicates_by_semantic_identity_and_preserves_authored_rows(self):
        authored = {
            "Map": self.map_package, "Cell": "", "Name": "old-transient-name",
            "Type": "BP_TestActor_C", "Properties": {"RandomKeyID": "CabinetKey_001"},
            "SourceKind": "Authored",
        }
        catalog = json.loads((self.resources / "WorldEntities.json").read_text(encoding="utf-8"))
        catalog["Entities"].append(authored)
        (self.resources / "WorldEntities.json").write_text(json.dumps(catalog), encoding="utf-8")
        self.add_actor("new-transient-name", properties={"RandomKeyID": "CabinetKey_001"})
        self.add_actor("another-transient-name", properties={"RandomKeyID": "CabinetKey_002"})
        self.write_manifest()

        result = project(self.resources)
        self.assertEqual([row["Name"] for row in result["Entities"]], [
            "old-transient-name", "another-transient-name",
        ])
        self.assertEqual(result["Entities"][0], authored)


if __name__ == "__main__":
    unittest.main()
