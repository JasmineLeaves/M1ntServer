import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from import_cultivation_packages import build_supplement


class CultivationPackageImportTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.image = self.root / "module.fixture"
        self.image.write_bytes(b"synthetic module; not a client")
        digest = hashlib.sha256(self.image.read_bytes()).hexdigest()
        (self.root / "dumper_import.json").write_text(json.dumps({"build_sha256": digest}), encoding="utf8")
        self.table("DT_PlayerPackData", {"Mint_base": {"HPMaxBase": 1000}})
        self.table("DT_PlayerModifyPackData", {"Mint_lv_1": {"ConditionArray": [], "ModifyData": []}})
        self.table("DT_CharacterAbilityConfig", {"1019": {
            "CharacterAbilityList": [{"Key": "Skill", "Value": {
                "AbilityType": "ECharacterAbilityType::Proactive", "LevelsCostItems": [{
                    "Level": 1, "RequireTupoLevel": 2, "RequireAwakenLevel": 0,
                    "CostItems": [{"ID": "gold", "Number": 2000}]}]}}],
            "PassiveAbilityList": [], "CityList": []}})
        self.table("DT_ItemConfig", {f"CharacterUpMaterial_lv{level}": {"ElementData": {
            "EXP": experience, "CostGold": f"gold:{experience // 4}"}}
            for level, experience in enumerate((1000, 5000, 20000), 1)})
        self.table("DT_Character", {"1019": {"ElementData": {"AwakenAwards": [{"Key": "6", "Value": "card-drop"}]}}})

    def table(self, name, rows):
        path = self.root / (name + ".package.json")
        path.write_text(json.dumps([{"Type": "DataTable", "Name": name,
                                     "Package": "/Game/" + name, "Rows": rows}]), encoding="utf8")

    def test_parsed_package_maps_and_material_economy_keep_native_values(self):
        result = build_supplement(self.root, self.root, self.image)
        skill = result["Tables"]["/Game/DT_CharacterAbilityConfig.DT_CharacterAbilityConfig"]["1019"]["CharacterAbilityList"][0]
        self.assertEqual(skill["key"], "Skill")
        self.assertEqual(skill["value"]["AbilityType"]["value"], 2)
        self.assertEqual(skill["value"]["LevelsCostItems"][0]["CostItems"][0]["Number"], 2000)
        card = result["Tables"]["/Game/DT_ItemConfig.DT_ItemConfig"]["CharacterUpMaterial_lv3"]["ElementData"]
        self.assertEqual(card["_type"], "/Script/HTGame.ConsumableItemData")
        self.assertEqual(card["value"], {"EXP": 20000, "CostGold": "gold:5000"})
        self.assertEqual(len(result["Sources"]), 5)

    def test_changed_module_and_empty_skill_package_cannot_supply_rules(self):
        self.image.write_bytes(b"another module")
        with self.assertRaisesRegex(ValueError, "different fingerprints"):
            build_supplement(self.root, self.root, self.image)
        self.image.write_bytes(b"synthetic module; not a client")
        self.table("DT_CharacterAbilityConfig", {})
        with self.assertRaisesRegex(ValueError, "nonempty"):
            build_supplement(self.root, self.root, self.image)

    def test_unknown_experience_shape_cannot_enable_consumption(self):
        self.table("DT_ItemConfig", {"CharacterUpMaterial_lv1": {"ElementData": {"EXP": 1000, "Unknown": 250}}})
        with self.assertRaisesRegex(ValueError, "Invalid consumable"):
            build_supplement(self.root, self.root, self.image)


if __name__ == "__main__":
    unittest.main()
