using System.Text.Json;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class ActualCharacterCultivationTests
{
    public static void Run(GameAssets assets)
    {
        if (assets.Cultivation.ExperienceRules == null || !assets.CharacterAttributes.Available) return;
        const string mint = "Player_019_Mint";
        const string skill = "GA_Mint019_Skill";
        var stages = 0;
        foreach (var character in assets.Characters.Values)
        {
            var cultivation = assets.Cultivation.For(character.CharacterId);
            Require(cultivation.Breakthroughs.Count > 0);
            foreach (var (stage, definition) in cultivation.Breakthroughs)
            {
                _ = assets.CharacterAttributes.Calculate(character, definition.MaximumLevel, stage);
                stages++;
            }
        }
        Console.WriteLine($"[PASS] Actual cultivation attributes resolve {assets.Characters.Count} characters and {stages} stage caps");
        var effects = assets.Cultivation.Characters.Values.SelectMany(character => character.AwakenEffects.Values).ToArray();
        Console.WriteLine($"[INFO] Actual cultivation awaken effects: {effects.Count(effect => effect.MissingEvidence == null)}/{effects.Length} have complete static rules");
        var root = Directory.CreateTempSubdirectory("mintserver-actual-cultivation-").FullName;
        try
        {
            using var database = new MintServerDatabase(Path.Combine(root, "players.sqlite3"));
            var account = database.CreatePasswordAccount("actual-cultivation-fixture", "test-password", 12345);
            var persistence = new PlayerPersistence(database, assets, account, mint);
            var service = new CharacterCultivationService(persistence, assets);
            CharacterData Character() => persistence.Snapshot.Characters.Single(character => character.Key == mint);
            long Quantity(string template) => persistence.Snapshot.Inventory.Where(item => item.TemplateId == template).Sum(item => item.Quantity);
            var identity = new CharacterItemId(Character().Slot, Character().Serial);
            persistence.SetInventoryQuantity("backpack", "gold", 100000);
            persistence.SetInventoryQuantity("backpack", "CharacterUpMaterial_lv1", 2);
            var card = CharacterCultivationService.InventoryIdentity(persistence.Snapshot.Inventory.Single(item => item.TemplateId == "CharacterUpMaterial_lv1").InstanceId);
            var result = service.Execute(MintServerRpc.ServerCharacterUpgrade, new(identity, [new(card, 1)]));
            Require(result.After.Level == 3 && result.After.Experience == 250 && Quantity("gold") == 99750
                && Quantity("CharacterUpMaterial_lv1") == 1 && result.Attributes.MaxHealth == 1160
                && result.Attributes.Attack == 83 && result.Attributes.Defense == 70);
            Console.WriteLine("[PASS] Actual cultivation card EXP/cost, target-level rows and native Mint attributes");
            void Unchanged(Action operation)
            {
                var before = JsonSerializer.Serialize(database.LoadPlayer(account));
                try { operation(); throw new InvalidOperationException("Expected cultivation rejection"); }
                catch (InvalidDataException) { }
                Require(before == JsonSerializer.Serialize(database.LoadPlayer(account)));
            }
            foreach (var wrong in new[] { "EquipmentUpMaterial_lv1", "WeaponUpMaterial_lv1", "MovablePlayer" })
            {
                Require(!assets.Cultivation.ExperienceMaterials.ContainsKey(wrong));
                persistence.SetInventoryQuantity("backpack", wrong, 1);
                var instance = persistence.Snapshot.Inventory.Single(item => item.TemplateId == wrong);
                var invalid = CharacterCultivationService.InventoryIdentity(instance.InstanceId);
                Unchanged(() => service.Execute(MintServerRpc.ServerCharacterUpgrade, new(identity, [new(invalid, 1)])));
            }
            Console.WriteLine("[PASS] Actual cultivation rejects equipment, fork and MovablePlayer EXP before spending");
            Unchanged(() => service.Execute(MintServerRpc.ServerUpgradeCharacterAbility, new(identity, [], skill)));
            persistence.Update(data => data.Characters.Single(character => character.Key == mint).Level = 20);
            Unchanged(() => service.Execute(MintServerRpc.ServerCharacterBreakthrough, new(identity, [])));
            persistence.Update(data => data.MaximumWorldLevel = 1);
            persistence.SetInventoryQuantity("backpack", "OrdinaryMonMaterial_02_lv1", 5);
            var breakthrough = service.Execute(MintServerRpc.ServerCharacterBreakthrough, new(identity, []));
            Require(breakthrough.After.BreakthroughLevel == 1 && Quantity("gold") == 74750 && Quantity("OrdinaryMonMaterial_02_lv1") == 0);
            service.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, new(identity, [], TargetLevel: 1));
            Require(Quantity("DiceNormal") == 1);
            var revision = persistence.Snapshot.Revision;
            Require(!service.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, new(identity, [], TargetLevel: 1)).Changed
                && persistence.Snapshot.Revision == revision);
            Console.WriteLine("[PASS] Actual cultivation world prerequisite, breakthrough cost and one-time reward");
            persistence.Update(data => { var character = data.Characters.Single(character => character.Key == mint); character.Level = 30; data.MaximumWorldLevel = 2; });
            persistence.SetInventoryQuantity("backpack", "OrdinaryMonMaterial_02_lv1", 14);
            persistence.SetInventoryQuantity("backpack", "Worldboss_material_03", 2);
            persistence.SetInventoryQuantity("backpack", "SkillUpMaterial_02_lv1", 2);
            service.Execute(MintServerRpc.ServerCharacterBreakthrough, new(identity, []));
            service.Execute(MintServerRpc.ServerUpgradeCharacterAbility, new(identity, [], skill.ToLowerInvariant()));
            Require(Character().SkillLevels[skill] == 2 && Quantity("gold") == 22750
                && Quantity("OrdinaryMonMaterial_02_lv1") == 0 && Quantity("SkillUpMaterial_02_lv1") == 0);
            var reopened = new PlayerPersistence(database, assets, account, mint);
            Require(reopened.Snapshot.Characters.Single(character => character.Key == mint).SkillLevels[skill] == 2);
            Console.WriteLine("[PASS] Actual cultivation decoded skill Map costs, stage prerequisite and database reconnect");
            if (assets.Cultivation.ExperienceRules.ReturnOverflowCards)
            {
                var refundAccount = database.CreatePasswordAccount("actual-overflow-fixture", "test-password", 12347);
                var refund = new PlayerPersistence(database, assets, refundAccount, mint);
                var definition = assets.Cultivation.For(assets.Characters[mint].CharacterId);
                var cap = definition.Breakthroughs[0].MaximumLevel;
                var required = assets.Cultivation.ExperienceToNextLevel(definition, cap - 1);
                var small = assets.Cultivation.ExperienceMaterials["CharacterUpMaterial_lv1"];
                var large = assets.Cultivation.ExperienceMaterials["CharacterUpMaterial_lv2"];
                var needed = small / 2;
                refund.Update(data =>
                {
                    var row = data.Characters.Single(c => c.Key == mint);
                    row.Level = cap - 1;
                    row.Experience = required - needed;
                });
                refund.SetInventoryQuantity("backpack", "gold", 100000);
                refund.SetInventoryQuantity("backpack", "CharacterUpMaterial_lv2", 2);
                var material = refund.Snapshot.Inventory.Single(item => item.TemplateId == "CharacterUpMaterial_lv2");
                var outcome = new CharacterCultivationService(refund, assets).Execute(MintServerRpc.ServerCharacterUpgrade,
                    new(identity, [new(CharacterCultivationService.InventoryIdentity(material.InstanceId), 2)]));
                var committed = database.LoadPlayer(refundAccount)!;
                var returned = outcome.ReturnedCards!.Sum(card =>
                {
                    var stack = committed.Inventory.Single(item => CharacterCultivationService.InventoryIdentity(item.InstanceId) == card.Id);
                    Require(stack.Quantity == card.Quantity && stack.TemplateId is "CharacterUpMaterial_lv1" or "CharacterUpMaterial_lv2");
                    return card.Quantity * assets.Cultivation.ExperienceMaterials[stack.TemplateId];
                });
                Require(outcome.After.Level == cap && outcome.After.Experience == small - needed
                    && returned + outcome.After.Experience + needed == 2 * large
                    && committed.Inventory.Single(i => i.TemplateId == "gold").Quantity == 100000 - assets.Cultivation.ExperienceMaterialCosts["CharacterUpMaterial_lv1"].Single().Quantity);
                Console.WriteLine("[PASS] Actual cultivation whole-card refund preserves EXP, currency and committed identities");
            }
            var capturedAwaken = assets.Cultivation.Characters.SelectMany(pair => pair.Value.AwakenEffects.Values
                .Select(effect => new { CharacterId = pair.Key, Definition = pair.Value, Effect = effect }))
                .FirstOrDefault(candidate => candidate.Effect.MissingEvidence == null && candidate.Definition.MaximumAwakenLevel > 0
                    && candidate.Definition.AwakenCost.Count > 0 && !candidate.Definition.UnknownAwakenAwardSchedule
                    && !candidate.Definition.AwakenAwardStages.Contains(1));
            if (capturedAwaken != null)
            {
                var key = assets.Characters.Values.Single(character => character.CharacterId == capturedAwaken.CharacterId).Key;
                var awakenedAccount = database.CreatePasswordAccount("actual-awaken-fixture", "test-password", 12346);
                var awakenedPersistence = new PlayerPersistence(database, assets, awakenedAccount, key);
                foreach (var cost in capturedAwaken.Definition.AwakenCost)
                {
                    awakenedPersistence.SetInventoryQuantity("backpack", cost.ItemId, cost.Quantity);
                }
                var savedCharacter = awakenedPersistence.Snapshot.Characters.Single(character => character.Key == key);
                var awakened = new CharacterCultivationService(awakenedPersistence, assets).Execute(MintServerRpc.ServerCharacterAwaken,
                    new(new(savedCharacter.Slot, savedCharacter.Serial), [], capturedAwaken.Effect.Id));
                Require(awakened.After.AwakenLevel == 1 && awakened.After.AwakenEffects.SequenceEqual([capturedAwaken.Effect.Id])
                    && awakenedPersistence.Snapshot.Inventory.Count == 0);
                var awakenedReopened = new PlayerPersistence(database, assets, awakenedAccount, key);
                Require(awakenedReopened.Snapshot.Characters.Single(character => character.Key == key).AwakenLevel == 1);
                Console.WriteLine($"[PASS] Actual cultivation supported awaken {capturedAwaken.CharacterId}/{capturedAwaken.Effect.Id}, shard cost and reconnect");
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Actual cultivation table/transaction check failed");
    }
}
