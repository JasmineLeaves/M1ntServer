"""Build-bound regression for the 1.6.5 replication cache and layout projection."""
import json
import re
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import generate_nte_165_profile as profile
import generate_nte_165_replication as replication


class ReplicationEvidenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.evidence = json.loads(replication.EVIDENCE.read_bytes())
        cls.base = profile.load_saved_evidence(profile.EVIDENCE.read_bytes())
        replication.project(cls.evidence, cls.base)

    def test_attribute_set_has_95_new_attributes_and_all_397_commands(self):
        self.assertEqual((self.evidence["legacy_attribute_count"], self.evidence["attribute_count"],
                          self.evidence["new_attribute_count"]), (103, 198, 95))
        self.assertEqual(len(self.evidence["new_attribute_names"]), 95)
        self.assertEqual(len(self.evidence["attribute_fields"]), 396)
        layout = next(row for row in self.evidence["rep_layouts"]
                      if row["class"] == "/Script/HTGame.GameplayAttributeSet")
        self.assertEqual((len(layout["parents"]), len(layout["commands"])), (198, 397))
        self.assertIn("SuperCritBase", self.evidence["new_attribute_names"])
        self.assertIn("FixedSuperCritRateBase", self.evidence["new_attribute_names"])
        self.assertIn("ReactionGuangAnDamageUp", self.evidence["new_attribute_names"])
        self.assertIn("DamageImmuFist", self.evidence["new_attribute_names"])
        generated = replication.CS_OUTPUT.read_text(encoding="utf-8")
        self.assertEqual(generated, replication.generate_cs(self.evidence))
        self.assertIn('new("SuperCritBase.BaseValue", "PropertyF32", 0, 0)', generated)
        profile_source = (ROOT / "NteProtocol/MintServer165.Generated.cs").read_text(encoding="utf-8")
        rpc_rows = re.findall(r'^\s*new\(MintServerRpc\.(\w+),', profile_source, re.M)
        field_rows = re.findall(
            r'^\s*new\("([^"\n]+)", "([^"\n]+)", (\d+), (?:null|"[^"\n]+"), \d+(?:, (true|false))?\),$',
            profile_source, re.M)
        self.assertEqual(len(rpc_rows), 167)
        self.assertEqual(len(rpc_rows), len(set(rpc_rows)))
        self.assertTrue({"ServerWorldLevelRPC", "ClientWorldLevelRPC", "ClientNotifyWorldLevelChange"} <= set(rpc_rows))
        self.assertEqual(len(field_rows), 620)
        self.assertEqual(len({(layout, field) for layout, field, *_ in field_rows}), 620)
        self.assertEqual(len([row for row in field_rows if row[0] == "HTAttributeSet"]), 396)
        self.assertEqual(len([row for row in field_rows if row[3] == "true"]), 5)

    def test_requested_native_cache_ranges_and_ugc_replication_handles(self):
        caches = {row["class"]: row for row in self.evidence["class_net_caches"]}
        expected = {
            "/Script/HTGame.HTAbilitySystemComponent": (65, 21),
            "/Script/GameplayAbilities.AbilitySystemComponent": (3, 48),
            "/Script/HTGame.HTPlayerAttributeSet": (7, 1),
            "/Script/HTGame.HTGameState": (18, 23),
            "/Script/HTGame.GameExperienceComponent": (2, 1),
            "/Script/HTGame.HTVehicleComponent": (2, 7),
            "/Script/HTGame.HTInventoryComponent": (2, 10),
            "/Script/HTGame.HTLogisticsComponent": (2, 39),
            "/Script/HTGame.HTGuitarGamePlayComponent": (2, 16),
            "/Script/HTGame.HTShieldComponent": (2, 6),
            "/Script/ContextualAnimation.ContextualAnimSceneActorComponent": (18, 6),
            "/Script/HTGame.HTTimerClockComponent": (2, 3),
            "/Script/HTGame.HTCharacterStateManagerComponent": (2, 5),
            "/Script/Engine.WorldDataLayers": (11, 5),
            "/Script/HTGame.DamageTriggerActor": (16, 3),
            "/Script/HTGame.HTAbilitySpawnActor": (12, 4),
            "/Script/HTGame.HTOracleStoneActor": (16, 1),
        }
        self.assertTrue(expected.keys() <= caches.keys())
        for owner, counts in expected.items():
            self.assertEqual((caches[owner]["fields_base"], caches[owner]["own_field_count"]), counts, owner)
        layouts = {row["class"]: row for row in self.evidence["rep_layouts"]}
        self.assertEqual((len(layouts["/Script/HTGame.HTAbilitySystemComponent"]["parents"]),
                          len(layouts["/Script/HTGame.HTAbilitySystemComponent"]["commands"])), (37, 108))
        game_state = caches["/Script/HTGame.HTGameState"]
        game_fields = {row["path"].rsplit(".", 1)[-1]: row["field_net_index"] for row in game_state["entries"]}
        self.assertEqual([game_fields[name] for name in ("UGCRacingTrackSaveData",
            "RacingUGCInviteModeGameData", "CachedUGCTrackModules")], [28, 31, 33])

    def test_vehicle_and_achievement_layouts_are_registered_as_derived_not_packet_verified(self):
        layouts = {row["class"] for row in self.evidence["rep_layouts"]}
        self.assertIn("/Script/HTGame.HTVehicleComponent", layouts)
        self.assertIn("/Script/HTGame.HTAchievementComponent", layouts)
        layout_rows = {row["class"]: row for row in self.evidence["rep_layouts"]}
        vehicle = layout_rows["/Script/HTGame.HTVehicleComponent"]
        achievement = layout_rows["/Script/HTGame.HTAchievementComponent"]
        self.assertEqual((len(vehicle["parents"]), len(vehicle["commands"])), (3, 4))
        self.assertEqual((len(achievement["parents"]), len(achievement["commands"])), (2, 3))
        self.assertEqual(vehicle["evidence_kind"], "derived_from_field_net_index")
        self.assertEqual(achievement["evidence_kind"], "derived_from_inherited_actor_component")
        self.assertFalse(vehicle["packet_verified"])
        self.assertFalse(achievement["packet_verified"])
        self.assertTrue(all("record_bytes" not in cmd for row in (vehicle, achievement) for cmd in row["commands"]))
        bindings = {(row["layout"], row["field"]): row for row in self.evidence["field_bindings"]
                    if row.get("derived") is True}
        self.assertEqual(bindings[("HTVehicleComponent", "maintainDiscountFromCitySkill")]["rep_layout_handle"], 3)
        self.assertEqual(bindings[("HTAchievementComponent", "bReplicates")]["rep_layout_handle"], 1)
        self.assertEqual(bindings[("HTAchievementComponent", "bIsActive")]["rep_layout_handle"], 2)
        unresolved = {row["class"] for row in self.evidence["unresolved_layout_claims"]}
        self.assertEqual(unresolved, {"/Script/HTGame.HTVehicleComponent", "/Script/HTGame.HTAchievementComponent"})
        self.assertTrue(all("RepLayout command bytes" in row["reason"]
                            for row in self.evidence["unresolved_layout_claims"]))

    def test_new_multicast_rpc_indices_are_directly_cache_anchored(self):
        values = {row["path"]: row for row in self.evidence["rpcs"]}
        self.assertEqual(values["/Script/HTGame.HTAbilityCharacter.MulticastShowBuffReactionText"]["field_net_index"], 72)
        self.assertEqual(values["/Script/HTGame.HTOracleStoneActor.NetMulticast_NotifyOracleStoneOpen"]["field_net_index"], 16)
        self.assertFalse(self.evidence["packet_verified"])

    def test_latest_character_tps_and_chiichan_layouts_are_pinned(self):
        caches = {row["class"]: row for row in self.evidence["class_net_caches"]}
        player = caches["/Script/HTGame.HTPlayerCharacter"]
        self.assertEqual((player["fields_base"], player["own_field_count"]), (87, 135))
        coins = caches["/Script/HTGame.ChiiChanLogicObj"]
        self.assertEqual((coins["fields_base"], coins["own_field_count"]), (0, 5))
        coin_names = [row["path"].rsplit('.', 1)[-1] for row in coins["entries"]]
        self.assertEqual(coin_names, ["CurrentCoin", "LoanedCoin", "LoanCoinMax", "CoinMax", "ClientUpdateStockMarket"])
        layouts = {row["class"]: row for row in self.evidence["rep_layouts"]}
        player_names = [
            "/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C",
            "/Game/Blueprints/Character/Player/Player_020_Haniel.Player_020_Haniel_C",
            "/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C",
            "/Game/Blueprints/Character/Player/player_046_male.player_046_male_C",
            "/Game/Blueprints/Character/Player/Player_073_Chiichan.Player_073_Chiichan_C",
        ]
        weapon_names = [
            "/Game/Blueprints/Weapon/Player/Weapon_Player_Adler.Weapon_Player_Adler_C",
            "/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C",
            "/Game/sequence_pack/SkillsAnimation_Live/haniel/Weapon_Player_Haniel_2.Weapon_Player_Haniel_2_C",
            "/Game/Blueprints/Weapon/Player/Weapon_Female051_Player.Weapon_Female051_Player_C",
            "/Game/Blueprints/Weapon/Player/Weapon_Female073_Player.Weapon_Female073_Player_C",
        ]
        for name in player_names: self.assertEqual((len(layouts[name]["parents"]), len(layouts[name]["commands"])), (87, 152))
        for name in weapon_names: self.assertEqual((len(layouts[name]["parents"]), len(layouts[name]["commands"])), (13, 19))
        fields = {row["path"].rsplit('.', 1)[-1]: row["field_net_index"] for row in player["entries"]}
        self.assertEqual({fields[name] for name in (
            "bTPSVehicleLeanRequested", "ReplicatedTPSVehicleAimAngles", "bTPSAbilityFacing", "bTPSHipFireFacing")},
            {109, 110, 111, 116})


if __name__ == "__main__":
    unittest.main()
