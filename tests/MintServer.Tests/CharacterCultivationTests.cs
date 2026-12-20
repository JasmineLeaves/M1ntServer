using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv.Player;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterCultivationTests
{
    private const string Mint = "Player_019_Mint";
    private const string Skill = "GA_Mint019_Skill";
    public static void Run()
    {
        var count = 0;
        void Check(string name, Action<Fixture> action)
        {
            using var fixture = new Fixture(); action(fixture); count++;
            Console.WriteLine("[PASS] Cultivation " + name);
        }
        Check("multi-level experience, cap, breakthrough, retained experience and reconnect", f =>
        {
            var result = f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 2)]);
            Require(result.After.Level == 2 && result.After.Experience == 1700 && f.Quantity("gold") == 600 && f.Quantity("ExpCard") == 8);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1)]));
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterBreakthrough));
            f.Persistence.Update(data => data.MaximumWorldLevel = 1);
            var breakthrough = f.Execute(MintServerRpc.ServerCharacterBreakthrough);
            Require(breakthrough.After.BreakthroughLevel == 1 && breakthrough.After.Level == 2 && f.Quantity("material") == 5 && f.Quantity("gold") == 550);
            var next = f.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps);
            Require(next.After.Level == 4 && next.After.Experience == 500 && f.Quantity("gold") == 550);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps));
            var reopened = new PlayerPersistence(f.Database, f.Assets, f.Account, Mint);
            Require(reopened.Snapshot.Characters.Single().Level == 4 && reopened.Snapshot.Characters.Single().BreakthroughLevel == 1);
            var packet = CharacterCultivationPackets.Result(result, MintServerProtocolProfiles.CurrentClient)!.Value.Data.Reader();
            Require(packet.Bit() && packet.U32() == 1 && packet.U32() == 1);
            Require(packet.Bit() && packet.U32() == 1 && packet.Bit() && packet.U32() == 2);
            Require(packet.Bit() && packet.U32() == 0 && packet.Bit() && packet.U32() == 1700 && !packet.Bit() && packet.Remaining == 0);
        });
        Check("insufficient, locked, duplicate, wrong container, unknown material and overflow rollback", f =>
        {
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 11)]));
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1), new(f.CardId, 1)]));
            f.Persistence.Update(data => data.Inventory.Single(item => item.TemplateId == "ExpCard").Locked = true);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1)]));
            f.Persistence.Update(data => { var item = data.Inventory.Single(item => item.TemplateId == "ExpCard"); item.Locked = false; item.Container = "storage"; });
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1)]));
            f.Persistence.Update(data => { var item = data.Inventory.Single(item => item.TemplateId == "ExpCard"); item.Container = "backpack"; item.TemplateId = "unknown"; });
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1)]));
            f.Persistence.Update(data => { var item = data.Inventory.Single(item => item.TemplateId == "unknown"); item.TemplateId = "ExpCard"; item.Quantity = long.MaxValue; });
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, long.MaxValue)]));
            f.Persistence.SetInventoryQuantity("backpack", "gold", 1);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterUpgrade, materials: [new(f.CardId, 1)]));
        });
        Check("both upgrade paths reject unresolved overflow but can land exactly on the cap", f =>
        {
            var path = Path.Combine(f.Root, "CharacterExperienceRules.json");
            var rules = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            rules["RetainOverflow"] = false;
            File.WriteAllText(path, rules.ToJsonString());
            var service = new CharacterCultivationService(f.Persistence, GameAssets.Load(f.Root));
            f.Unchanged(() => service.Execute(MintServerRpc.ServerCharacterUpgrade, new(new(1, 1), [new(f.CardId, 1)])));
            f.Persistence.Update(data =>
            {
                data.Characters[0].Level = 2;
                data.Characters[0].BreakthroughLevel = 1;
                data.Characters[0].Experience = 1700;
            });
            f.Unchanged(() => service.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps, new(new(1, 1), [])));
            f.Persistence.Update(data => data.Characters[0].Experience = 1200);
            var exact = service.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps, new(new(1, 1), []));
            Require(exact.After.Level == 4 && exact.After.Experience == 0 && f.Quantity("gold") == 1000 && f.Quantity("ExpCard") == 10);
        });
        Check("verified overflow returns whole cards once, keeps residual EXP and reports the credited identity", f =>
        {
            var path = Path.Combine(f.Root, "CharacterExperienceRules.json");
            var rules = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            rules["RetainOverflow"] = false;
            rules["ReturnOverflowCards"] = true;
            File.WriteAllText(path, rules.ToJsonString());
            var service = new CharacterCultivationService(f.Persistence, GameAssets.Load(f.Root));
            var result = service.Execute(MintServerRpc.ServerCharacterUpgrade, new(new(1, 1), [new(f.CardId, 2)]));
            Require(result.After.Level == 2 && result.After.Experience == 700 && f.Quantity("gold") == 800 && f.Quantity("ExpCard") == 9);
            Require(result.ReturnedCards!.Single() == new CharacterExperienceMaterial(f.CardId, 1));
            f.Unchanged(() => service.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps, new(new(1, 1), [])));
            f.Persistence.Update(data =>
            {
                data.Characters[0].BreakthroughLevel = 1;
                data.Characters[0].Experience = 2300;
                data.Inventory.RemoveAll(row => row.TemplateId == "ExpCard");
            });
            var next = f.Persistence.Snapshot.NextItemId;
            var saved = service.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps, new(new(1, 1), []));
            Require(saved.After.Level == 4 && saved.After.Experience == 100 && f.Quantity("gold") == 800 && f.Quantity("ExpCard") == 1);
            Require(saved.ReturnedCards!.Single() == new CharacterExperienceMaterial(CharacterCultivationService.InventoryIdentity(next), 1));
            Require(f.Database.LoadPlayer(f.Account)!.NextItemId == next + 1);
        });
        Check("overflow card stack limit rolls back levels, experience and inventory", f =>
        {
            var path = Path.Combine(f.Root, "CharacterExperienceRules.json");
            var rules = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            rules["RetainOverflow"] = false;
            rules["ReturnOverflowCards"] = true;
            File.WriteAllText(path, rules.ToJsonString());
            var service = new CharacterCultivationService(f.Persistence, GameAssets.Load(f.Root));
            f.Persistence.Update(data =>
            {
                data.Characters[0].Experience = 1300;
                data.Inventory.Single(row => row.TemplateId == "ExpCard").Quantity = 10000;
            });
            f.Unchanged(() => service.Execute(MintServerRpc.ServerCharacterUpgradeWithFullExps, new(new(1, 1), [])));
        });
        Check("skill source-level costs, multi-step prerequisites and idempotent target", f =>
        {
            f.Unchanged(() => f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill, 3));
            var upgraded = f.Execute(MintServerRpc.ServerUpgradeCharacterAbility, Skill);
            Require(upgraded.After.SkillLevels[Skill] == 2 && f.Quantity("gold") == 900 && f.Quantity("material") == 8);
            var revision = f.Persistence.Snapshot.Revision;
            Require(!f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill, 2).Changed && f.Persistence.Snapshot.Revision == revision);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill, 0));
            f.Unchanged(() => f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill, 4));
            f.Persistence.Update(data => { data.Characters[0].Level = 2; data.Characters[0].BreakthroughLevel = 1; });
            f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill, 3);
            Require(f.Quantity("gold") == 700 && f.Quantity("material") == 5);
            f.Execute(MintServerRpc.ServerUpgradeCharacterAbility, "Passive_Test");
            Require(f.Character.SkillLevels["Passive_Test"] == 1);
            var modifiers = CharacterCultivationState.AttributeModifiers(f.Assets.Cultivation.For("1019"), f.Character);
            Near(f.Assets.CharacterAttributes.Calculate(f.Assets.Characters[Mint], 2, 1, modifiers).MaxHealth, 1800);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerUpgradeCharacterAbility, "other-character-skill"));
        });
        Check("selectable awaken persists skill bonus and permanent attribute modifier", f =>
        {
            var awakened = f.Execute(MintServerRpc.ServerCharacterAwaken, "Effect2");
            Require(awakened.After.AwakenLevel == 1 && awakened.After.AwakenEffects.SequenceEqual(["Effect2"]) && f.Quantity("shard") == 1);
            Near(awakened.Attributes.MaxHealth, 1500);
            var definition = f.Assets.Cultivation.For("1019");
            Require(CharacterCultivationState.SkillLevel(definition, f.Character, Skill) == 3);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterAwaken, "Effect2"));
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterAwaken, "Unknown"));
            f.Execute(MintServerRpc.ServerCharacterAwaken, "Effect1");
            Require(f.Character.AwakenLevel == 2 && f.Quantity("shard") == 0);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterAwaken, "Effect1"));
        });
        Check("breakthrough rewards commit once and survive reconnect", f =>
        {
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1));
            f.Persistence.Update(data => { data.Characters[0].Level = 2; data.Characters[0].BreakthroughLevel = 1; });
            f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1);
            Require(f.Quantity("DiceNormal") == 1 && f.Character.ClaimedBreakthroughRewards.SequenceEqual([1U]));
            var revision = f.Persistence.Snapshot.Revision;
            Require(!f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1).Changed && f.Persistence.Snapshot.Revision == revision);
            var reopened = new PlayerPersistence(f.Database, f.Assets, f.Account, Mint);
            var service = new CharacterCultivationService(reopened, f.Assets);
            Require(!service.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, new(new(1,1),[],TargetLevel:1)).Changed);
        });
        Check("breakthrough rewards respect stack limits and container capacity before receipt", f =>
        {
            f.Persistence.Update(data =>
            {
                data.Characters[0].Level = 2;
                data.Characters[0].BreakthroughLevel = 1;
            });
            f.Persistence.SetInventoryQuantity("backpack", "ExistingRewardItem", 1);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1));
            f.Persistence.SetInventoryQuantity("backpack", "ExistingRewardItem", 0);
            f.Persistence.SetInventoryQuantity("backpack", "DiceNormal", 2);
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1));
            f.Persistence.SetInventoryQuantity("backpack", "DiceNormal", 1);
            f.Execute(MintServerRpc.ServerCharacterBreakthroughRewardGet, target: 1);
            Require(f.Quantity("DiceNormal") == 2 && f.Character.ClaimedBreakthroughRewards.SequenceEqual([1U]));
        });
        Check("database concurrency failure publishes no growth or deduction", f =>
        {
            var stale = new PlayerPersistence(f.Database, f.Assets, f.Account, Mint);
            var service = new CharacterCultivationService(stale, f.Assets);
            var before = JsonSerializer.Serialize(stale.Snapshot);
            f.Persistence.SetInventoryQuantity("backpack", "gold", 1500);
            var databaseBefore = JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account));
            Reject(() => service.Execute(MintServerRpc.ServerCharacterUpgrade, new(new(1,1),[new(f.CardId,1)])));
            Require(JsonSerializer.Serialize(stale.Snapshot) == before && JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account)) == databaseBefore);
        });
        Check("wire bounds and unauthorized dispatch cannot mutate", f =>
        {
            var valid = Request(MintServerRpc.ServerCharacterUpgrade, f.CardId);
            Require(CharacterCultivationWire.Read(MintServerRpc.ServerCharacterUpgrade, valid.Reader()).Materials.Single().Quantity == 1);
            var tail = new BitWriter(); tail.Bits(valid); tail.Bit(true);
            Reject(() => CharacterCultivationWire.Read(MintServerRpc.ServerCharacterUpgrade, tail.Buffer.Reader()));
            Reject(() => CharacterCultivationWire.Read(MintServerRpc.ServerCharacterUpgrade, new BitBuffer(valid.Data,valid.Length-1).Reader()));
            var empty = new BitWriter(); empty.Bit(false);
            Reject(() => CharacterCultivationWire.Read(MintServerRpc.ServerCharacterAwaken, empty.Buffer.Reader()));
            using var world = f.World(out var session);
            var before = JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account));
            CharacterCultivationRpcHandler.Handle(session, world.Player.PawnGuid, world.Actors[world.Player.StateGuid].Archetype,
                MintServerRpc.ServerCharacterUpgrade, valid.Reader());
            Require(JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account)) == before);
        });
        Check("live actor, GAS skill, details and spent stack use committed state without healing", f =>
        {
            using var world = f.World(out var session);
            session.QueueActorItems();
            var controller = world.ActorObject(session.Connection.Controller);
            controller.Rpcs.Clear();
            using var native = new CharacterPageTests.NativeSchema();
            var pawn = world.Player.PawnGuid;
            world.Combat.Damage(pawn,pawn,250,1);
            world.Combat.SetBase(pawn,"Charge",17);
            var request = Request(MintServerRpc.ServerCharacterUpgrade, f.CardId);
            CharacterCultivationRpcHandler.Handle(session, world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype,
                MintServerRpc.ServerCharacterUpgrade, request.Reader());
            var item = world.Player.GetActorItemsSnapshot().Details.Single();
            CharacterPageTests.Verify(native.Decode(controller.Rpcs.Last(packet => packet.Index == world.Profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data, world.Player.InventoryGuid.Value, 43).Single(), item);
            Require(item.Level == 2 && item.Experience == 700);
            Near(item.Attributes.MaxHealth,1100); Near(item.Vitals!.HealthPercent,0.75F); Near(item.Vitals.Charge,17);
            Near((float)world.Combat.Attribute(pawn,"HealthMax"),1100);
            Near((float)world.Combat.Attribute(pawn, "ChargeMax"), 90);
            var layouts = world.Objects[pawn].Children.Select(id => world.Objects[id].Layout).ToArray();
            var abilitySystem = layouts.Single(layout => layout.Name == "AbilitySystemComponent");
            var attributeSet = layouts.Single(layout => layout.Name == "HTAttributeSet");
            foreach (var field in attributeSet.Fields)
                Near(attributeSet.Get<float>(field.Name), item.Attributes.ReplicatedValue(field.Name));
            Near(abilitySystem.Get<float>("max_hp_temp"), 1100);
            Near(abilitySystem.Get<float>("unbal_speed"), 210);
            Near(item.Vitals.SatietyMax, 95);
            world.Combat.SetBase(pawn, "Attack", 150);
            var skill = new BitWriter(); skill.Bit(true); skill.U32(1);skill.U32(1);skill.Bit(true);skill.Name(UnrealName.Custom(Skill));
            CharacterCultivationRpcHandler.Handle(session, world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype,
                MintServerRpc.ServerUpgradeCharacterAbility,skill.Buffer.Reader());
            Require(abilitySystem.Get<AbilityArray>("activatable_abilities").Items[0].Get<uint>("level")==2);
            Require(world.Player.AbilityLevel(pawn, Skill.ToLowerInvariant()) == 2);
            Near((float)world.Combat.Attribute(pawn, "Attack"), 150);
            var awake = new BitWriter(); awake.Bit(true);awake.U32(1);awake.U32(1);awake.Bit(true);awake.Name(UnrealName.Custom("Effect2"));
            CharacterCultivationRpcHandler.Handle(session, world.Player.StateGuid, world.Actors[world.Player.StateGuid].Archetype,
                MintServerRpc.ServerCharacterAwaken,awake.Buffer.Reader());
            item=world.Player.GetActorItemsSnapshot().Details.Single();
            Require(item.AwakenLevel==1 && item.Skills.Single().Level==4 && item.AwakenEffects.Single(effect=>effect.Id=="Effect2").Unlocked);
            CharacterPageTests.Verify(native.Decode(controller.Rpcs.Last(packet => packet.Index == world.Profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data, world.Player.InventoryGuid.Value, 43).Single(), item);
            Near(item.Vitals!.HealthPercent,0.75F); Near(item.Attributes.MaxHealth,1600);
            var zero = InventoryRpcPackets.StackItem(world.Player.InventoryGuid,new(){InstanceId=77,TemplateId="shard",Quantity=0},true,world.Profile);
            Require(zero.Data.Length>0);
            var zr = zero.Data.Reader();
            Require(zr.Bit() && zr.Packed() == world.Player.InventoryGuid.Value);
            Require(zr.Bit() && zr.Read(MintServerProtocolProfiles.InventoryNotifyTypeBits) == 8UL && zr.Bit());
            var zPayloadLen = checked((int)zr.Read(16));
            zr.Bytes(zPayloadLen);
            var zParams = SocialAndGachaWire.ReadWrapperArray(zr);
            Require(zParams.Count == 1 && zParams[0].Type == ParameterWrapperType.Int64 && SocialAndGachaWire.UnwrapInt64(zParams[0]) == 0 && zr.Remaining == 0);
            var addItem = InventoryRpcPackets.StackItem(world.Player.InventoryGuid,new(){InstanceId=78,TemplateId="shard",Quantity=5},false,world.Profile);
            var ar = addItem.Data.Reader();
            Require(ar.Bit() && ar.Packed() == world.Player.InventoryGuid.Value);
            Require(ar.Bit() && ar.Read(MintServerProtocolProfiles.InventoryNotifyTypeBits) == 1UL && ar.Bit());
            ar.Bytes(checked((int)ar.Read(16)));
            var aParams = SocialAndGachaWire.ReadWrapperArray(ar);
            Require(aParams.Count == 1 && aParams[0].Type == ParameterWrapperType.Int32 && SocialAndGachaWire.UnwrapInt32(aParams[0]) == 0 && ar.Remaining == 0);
        });
        Check("captured grants keep active skill details when upgrade maps are unresolved", f =>
        {
            File.WriteAllText(Path.Combine(f.Root, "data/skills.jsonl"),
                "{\"kind\":\"DataTable\",\"object\":\"/Game/DataTable/Character/DT_CharacterAbilityConfig.DT_CharacterAbilityConfig\"}\n"
                + "{\"row\":\"1019\",\"values\":{\"CharacterAbilityList\":{\"_unresolved\":\"map layout\"},\"PassiveAbilityList\":[],\"CityList\":[]}}\n");
            var assets = GameAssets.Load(f.Root);
            var definition = assets.Cultivation.For("1019");
            Require(definition.Skills.Keys.SequenceEqual([Skill]) && !definition.Skills[Skill].UpgradeRulesCaptured);
            var persistence = new PlayerPersistence(f.Database, assets, f.Account, Mint);
            persistence.Update(data => data.Characters[0].SkillLevels[Skill] = 4);
            using var world = new MintServerWorld(assets, new MintServerConfiguration { PlayerCharacter = Mint }, packetProjection: new PlayerPacketProjection());
            world.Player.LoadAccount(f.Database, f.Account);
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("fixture"); session.Join();
            var details = world.Player.GetActorItemsSnapshot();
            Require(details.Details.Single().Skills.Single().Level == 4);
            using var native = new CharacterPageTests.NativeSchema();
            CharacterPageTests.Verify(native.Decode(InventoryRpcPackets.InitialInventoryItems(details.Inventory, details.Details, world.Profile).Data,
                details.Inventory.Value).Single(), details.Details.Single());
            var before = JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account));
            Reject(() => new CharacterCultivationService(persistence, assets).Execute(MintServerRpc.ServerUpgradeCharacterAbility,
                new(new(1, 1), [], Skill)));
            Require(JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account)) == before);
        });
        Check("decoded city skill identity survives an unresolved nested cost map", f =>
        {
            File.WriteAllText(Path.Combine(f.Root, "data/skills.jsonl"),
                "{\"kind\":\"DataTable\",\"object\":\"/Game/DataTable/Character/DT_CharacterAbilityConfig.DT_CharacterAbilityConfig\"}\n"
                + "{\"row\":\"1019\",\"values\":{\"CharacterAbilityList\":[],\"PassiveAbilityList\":[],\"CityList\":[{\"key\":\"Mint_City\",\"value\":{\"AbilityType\":{\"value\":4},\"LevelsCostItems\":{\"_unresolved\":\"cost map\"}}}]}}\n");
            var assets = GameAssets.Load(f.Root);
            var definition = assets.Cultivation.For("1019");
            Require(definition.Skills.ContainsKey("Mint_City") && !definition.Skills["Mint_City"].UpgradeRulesCaptured);
            var persistence = new PlayerPersistence(f.Database, assets, f.Account, Mint);
            persistence.Update(data => data.Characters[0].SkillLevels["Mint_City"] = 2);
            var saved = new PlayerPersistence(f.Database, assets, f.Account, Mint).Snapshot.Characters.Single();
            Require(CharacterCultivationState.SkillLevel(definition, saved, "Mint_City") == 2);
            var before = JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account));
            Reject(() => new CharacterCultivationService(persistence, assets).Execute(MintServerRpc.ServerUpgradeCharacterAbility,
                new(new(1, 1), [], "Mint_City")));
            Require(JsonSerializer.Serialize(f.Database.LoadPlayer(f.Account)) == before);
        });
        Check("missing authentic inputs reject before any save", f =>
        {
            File.Delete(Path.Combine(f.Root,"data/bases.jsonl"));
            var incomplete=GameAssets.Load(f.Root);
            var service=new CharacterCultivationService(f.Persistence,incomplete);
            f.Unchanged(()=>service.Execute(MintServerRpc.ServerCharacterUpgrade,new(new(1,1),[new(f.CardId,1)])));
            File.Delete(Path.Combine(f.Root,"CharacterExperienceRules.json"));
            var missingPolicy=GameAssets.Load(f.Root);
            Require(missingPolicy.Cultivation.ExperienceRules==null);
        });
        Check("unavailable awaken inputs do not disable evidenced growth or skill costs", f =>
        {
            var path = Path.Combine(f.Root, "data/characters.jsonl");
            var rows = File.ReadAllLines(path).Select(line => JsonNode.Parse(line)!).ToArray();
            var values = rows[1]["values"]!["ElementData"]!["value"]!.AsObject();
            values.Remove("AwakenCostItem");
            values.Remove("MaxAwakenLevel");
            File.WriteAllLines(path, rows.Select(row => row.ToJsonString()));
            var service = new CharacterCultivationService(f.Persistence, GameAssets.Load(f.Root));
            var upgraded = service.Execute(MintServerRpc.ServerCharacterUpgrade, new(new(1, 1), [new(f.CardId, 1)]));
            Require(upgraded.After.Level == 2 && f.Quantity("gold") == 800);
            var skill = service.Execute(MintServerRpc.ServerUpgradeCharacterAbility, new(new(1, 1), [], Skill));
            Require(skill.After.SkillLevels[Skill] == 2 && f.Quantity("gold") == 700);
            f.Persistence.Update(data => data.MaximumWorldLevel = 1);
            var breakthrough = service.Execute(MintServerRpc.ServerCharacterBreakthrough, new(new(1, 1), []));
            Require(breakthrough.After.BreakthroughLevel == 1 && f.Quantity("gold") == 650 && f.Quantity("material") == 3);
            f.Unchanged(() => service.Execute(MintServerRpc.ServerCharacterAwaken, new(new(1, 1), [], "Effect2")));
        });
        Check("multiple stacks spend only unlocked owned inventory and depleted stacks synchronize", f =>
        {
            f.Persistence.Update(data =>
            {
                data.Inventory.Single(item=>item.TemplateId=="material").Quantity=1;
                data.Inventory.Add(new(){InstanceId=data.NextItemId++,TemplateId="material",Quantity=4});
                data.Inventory.Single(item=>item.TemplateId=="gold").Locked=true;
                data.Inventory.Add(new(){InstanceId=data.NextItemId++,TemplateId="gold",Quantity=100});
            });
            using var world=f.World(out var session);
            session.QueueActorItems();
            var request=new BitWriter();request.Bit(true);request.U32(1);request.U32(1);request.Bit(true);request.Name(UnrealName.Custom(Skill));
            CharacterCultivationRpcHandler.Handle(session,world.Player.StateGuid,world.Actors[world.Player.StateGuid].Archetype,
                MintServerRpc.ServerUpgradeCharacterAbility,request.Buffer.Reader());
            Require(f.Database.LoadPlayer(f.Account)!.Inventory.Single(item=>item.TemplateId=="gold").Quantity==1000);
            var inventory=f.Database.LoadPlayer(f.Account)!.Inventory;
            Require(inventory.Single(item=>item.TemplateId=="material").Quantity==3);
            var controller=world.ActorObject(session.Connection.Controller);
            var zeroUpdates=controller.Rpcs.Where(packet=>packet.Index==world.Profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Count(packet=>
            {
                var outer=packet.Data.Reader();
                if(!outer.Bit())return false;
                _=outer.Packed();
                if(!outer.Bit()||outer.Read(7)!=8||!outer.Bit())return false;
                var payloadLen=checked((int)outer.Read(16));
                var bits=InventoryPayloadCodec.DecodeUncompressed(outer.Bytes(payloadLen)).Reader();
                if(bits.Read(16)!=1)return false;
                _=bits.Name();_=bits.U32();_=bits.U32();
                return bits.Read(64)==0;
            });
            Require(zeroUpdates==2);
            Require(world.Player.GetActorItemsSnapshot().Details.Single().Skills.Single().Level==2);
        });
        Check("world level projection uses durable values instead of granting default breakthrough access", f =>
        {
            f.Persistence.Update(data=>{data.WorldLevel=1;data.MaximumWorldLevel=2;});
            using var world=f.World(out var session);
            session.QueueActorItems();
            var packet=world.ActorObject(world.Player.StateGuid).Rpcs.Single(packet=>packet.Index==world.Profile.Rpc(MintServerRpc.ClientPlayerProperties));
            var bits=packet.Data.Reader();
            Require(bits.Bit()&&bits.Read(16)==1&&bits.Read(2)==0&&bits.U32()==0&&bits.Packed()==world.Player.StateGuid.Value);
            var fields=bits.U32();
            var values=new Dictionary<string,uint>();
            for(var index=0;index<fields;index++)
            {
                var name=bits.Name().Text;
                var payload=bits.Bytes(checked((int)bits.U32()));
                _=bits.U32();
                if(name is "WorldLevel" or "MaxWorldLevel")values.Add(name,BitConverter.ToUInt32(payload));
            }
            Require(values["WorldLevel"]==1&&values["MaxWorldLevel"]==2&&bits.Remaining==0);
        });
        Check("world level RPC progression commits the durable maximum and deduplicates the same request", f =>
        {
            var service = new WorldLevelService(f.Persistence, f.Assets);
            var first = service.Execute(7, [SocialAndGachaWire.WrapInt32(1)]);
            var revision = f.Persistence.Snapshot.Revision;
            var second = service.Execute(7, [SocialAndGachaWire.WrapInt32(1)]);
            Require(first.Changed && first.NewWorldLevel == 1 && first.NewMaximumWorldLevel == 1
                && !second.Changed && f.Persistence.Snapshot.Revision == revision);
        });
        Check("an unresolved award at an intermediate awaken stage rejects before cost", f =>
        {
            var path=Path.Combine(f.Root,"data/characters.jsonl");
            var rows=File.ReadAllLines(path).Select(line=>JsonNode.Parse(line)!).ToArray();
            rows[1]["values"]!["ElementData"]!["value"]!["AwakenAwards"]=new JsonArray(new JsonObject{["key"]=1,["value"]="missing-drop"});
            File.WriteAllLines(path,rows.Select(row=>row.ToJsonString()));
            var assets=GameAssets.Load(f.Root);
            var service=new CharacterCultivationService(f.Persistence,assets);
            f.Unchanged(()=>service.Execute(MintServerRpc.ServerCharacterAwaken,new(new(1,1),[],"Effect2")));
            f.Persistence.Update(data=>{data.Characters[0].AwakenLevel=1;data.Characters[0].AwakenEffects.Add("Effect1");});
            Require(service.Execute(MintServerRpc.ServerCharacterAwaken,new(new(1,1),[],"Effect2")).After.AwakenLevel==2);
        });
        Check("consumable card data supplies exact per-item currency costs", f =>
        {
            File.WriteAllText(Path.Combine(f.Root, "data", "native-card.jsonl"),
                "{\"kind\":\"DataTable\",\"object\":\"/Game/DT_NativeCards.DT_NativeCards\"}\n"
                + "{\"row\":\"NativeCard\",\"values\":{\"ElementData\":{\"_type\":\"/Script/HTGame.ConsumableItemData\",\"value\":{\"EXP\":300,\"CostGold\":\"gold:7,material:2\"}}}}\n");
            var assets = GameAssets.Load(f.Root);
            f.Persistence.SetInventoryQuantity("backpack", "NativeCard", 2);
            var id = CharacterCultivationService.InventoryIdentity(f.Persistence.Snapshot.Inventory.Single(item => item.TemplateId == "NativeCard").InstanceId);
            var service = new CharacterCultivationService(f.Persistence, assets);
            var result = service.Execute(MintServerRpc.ServerCharacterUpgrade, new(new(1, 1), [new(id, 2)]));
            Require(result.After.Level == 2 && result.After.Experience == 300
                && f.Quantity("gold") == 986 && f.Quantity("material") == 6 && f.Quantity("NativeCard") == 0);
        });
        Check("supplement fills unresolved maps, preserves resolved values and checks provenance", f =>
        {
            var path = Path.Combine(f.Root, "CharacterCultivationResources.json");
            var tablePath = "/Game/DataTable/Character/DT_CharacterAbilityConfig.DT_CharacterAbilityConfig";
            var source = new { File = "fixture.package.json", Package = "/Game/Fixture", Sha256 = new string('a', 64), Rows = 1 };
            var clientHash = MintServerProtocolProfiles.CurrentClient.ClientSha256 ?? throw new InvalidOperationException("Missing current client hash");
            void Write(string hash, object tables) => File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                Format = "MintServerCultivationResources-v1", ModuleSha256 = hash, Source = "synthetic package fixture",
                Sources = new[] { source }, Tables = tables
            }));
            Write(clientHash,
                new Dictionary<string, object> { [tablePath] = new Dictionary<string, object> { ["1019"] = new { CityList = Array.Empty<object>() } } });
            Require(GameAssets.Load(f.Root).Cultivation.For("1019").Skills.ContainsKey(Skill));
            Write(new string('0', 64), new Dictionary<string, object>());
            Reject(() => GameAssets.Load(f.Root));
            Write(clientHash,
                new Dictionary<string, object> { [tablePath] = new Dictionary<string, object> { ["1019"] = new { CharacterAbilityList = Array.Empty<object>() } } });
            Reject(() => GameAssets.Load(f.Root));
            Write(clientHash,
                new Dictionary<string, object> { ["/Game/Unexpected.Unexpected"] = new { } });
            Reject(() => GameAssets.Load(f.Root));
        });
        Check("native names ignore case without resetting saved skills or charging aliases twice", f =>
        {
            f.Persistence.Update(data => data.Characters[0].SkillLevels[Skill.ToLowerInvariant()] = 1);
            f.Execute(MintServerRpc.ServerUpgradeCharacterAbility, Skill.ToUpperInvariant());
            Require(f.Character.SkillLevels.Count == 1 && f.Character.SkillLevels[Skill] == 2 && f.Quantity("gold") == 900);
            var revision = f.Persistence.Snapshot.Revision;
            Require(!f.Execute(MintServerRpc.ServerUpgradeCharacterAbilityToLevel, Skill.ToLowerInvariant(), 2).Changed
                && f.Persistence.Snapshot.Revision == revision);
            f.Unchanged(() => f.Persistence.Update(data => data.Characters[0].SkillLevels[Skill.ToLowerInvariant()] = 2));
            f.Execute(MintServerRpc.ServerCharacterAwaken, "effect2");
            Require(f.Character.AwakenEffects.SequenceEqual(["Effect2"]));
            f.Unchanged(() => f.Execute(MintServerRpc.ServerCharacterAwaken, "EFFECT2"));
            f.Persistence.Update(data => data.Characters[0].AwakenEffects[0] = "effect2");
            using var world = f.World(out _);
            var item = world.Player.GetActorItemsSnapshot().Details.Single();
            Require(item.AwakenEffects.Single(effect => effect.Id == "Effect2").Unlocked && item.Skills.Single().Level == 4);
        });
        Console.WriteLine($"[RESULT] Character cultivation {count} passed; fixture rules, no real client execution");
    }
    private static BitBuffer Request(MintServerRpc rpc, CharacterItemId material)
    {
        var writer=new BitWriter();writer.Bit(true);writer.U32(1);writer.U32(1);
        if(rpc==MintServerRpc.ServerCharacterUpgrade){writer.Bit(true);writer.Write(16,1);writer.U32(material.Slot);writer.U32(material.Serial);writer.Write(64,1);}
        return writer.Buffer;
    }
    private static void Require(bool value) { if(!value)throw new InvalidDataException("Cultivation assertion failed."); }
    private static void Near(float actual,float expected)=>Require(Math.Abs(actual-expected)<0.001F);
    private static void Reject(Action action)
    {
        try{action();}catch(Exception error)when(error is InvalidDataException or InvalidOperationException or OverflowException or System.Data.DBConcurrencyException){return;}
        throw new InvalidDataException("Invalid cultivation mutation was accepted.");
    }
    private sealed class Fixture:IDisposable
    {
        public string Root {get;}=Directory.CreateTempSubdirectory("mintserver-cultivation-").FullName;
        public MintServerDatabase Database {get;}
        public GameAssets Assets {get;}
        public PlayerPersistence Persistence {get;}
        public long Account {get;}
        public CharacterData Character=>Persistence.Snapshot.Characters.Single();
        public CharacterItemId CardId {get;}
        public Fixture()
        {
            Directory.CreateDirectory(Path.Combine(Root,"data"));Directory.CreateDirectory(Path.Combine(Root,"Maps"));
            File.Copy(Path.Combine(TestAssets.Directory,"Maps/Worlds.json"),Path.Combine(Root,"Maps/Worlds.json"));
            Table("characters","/Game/DataTable/Character/DT_Character.DT_Character",new{row="1019",values=new{ElementData=new{_type="/Script/HTGame.CharacterItemData",value=new{
                CharacterActorClass=new{asset_path=$"/Game/Blueprints/Character/Player/{Mint}.{Mint}_C"},PropModifyID="Mint_base",UpgradeModifyPackId="Mint_lv",BreakthroughPackId="Mint_Breakthrough",UpgradePackId="character_Upgrade",AwakenCostItem="shard:1",MaxAwakenLevel=2,MaxAwakenAwardDropId="None"}}}});
            Dump("actor",new{kind="ClassDefaults",@object=$"/Game/Blueprints/Character/Player/{Mint}.Default__{Mint}_C",@class=$"/Game/Blueprints/Character/Player/{Mint}.{Mint}_C",is_default=true,
                values=new{DefaultCharacterID="1019",GrantedAbilities=new[]{new{AbilityClass=new{asset_path=$"/Game/Blueprints/Abilities/Player/Ability_019_Mint/{Skill}.{Skill}_C"},InputID=new{value=3}}},PassiveAbilities=Array.Empty<object>(),DefaultWeaponList=Array.Empty<object>()}});
            Table("unlocks","/Game/FunctionUnlockDataTable.FunctionUnlockDataTable",new{row="Menu",values=new{ID="Menu"}});
            Table("bases","/Game/DT_PlayerPackData.DT_PlayerPackData",new{row="Mint_base",values=new{HPMaxBase=1000,AtkBase=100,DefBase=50,ChargeMax=100,SatietyMax=100,HPMaxUp=0,UnbalReduceReset=200}});
            (string Name, int Delta)[] growth = [("HPMaxBase", 100), ("ChargeMax", -10), ("SatietyMax", -5), ("UnbalReduceReset", 10)];
            var modifiers = Enumerable.Range(1, 4).Select(level => (object)new
            {
                row = "Mint_lv_" + level,
                values = new
                {
                    ModifyData = growth.Select(entry => new
                    {
                        PropName = entry.Name, PropValue = (level - 1) * entry.Delta, ModifierOp = "MODIFY_MODOP_ADDITIVE"
                    }).ToArray()
                }
            }).ToList();
            modifiers.Add(new{row="Mint_stage_1",values=new{ModifyData=new[]{new{PropName="HPMaxBase",PropValue=200,ModifierOp="MODIFY_MODOP_ADDITIVE"}}}});
            Table("modifiers","/Game/DT_PlayerModifyPackData.DT_PlayerModifyPackData",modifiers.ToArray());
            Table("breaks","/Game/DT_CharacterBreakthroughDataTable.DT_CharacterBreakthroughDataTable",
                new{row="Mint_Breakthrough_0",values=new{MaxCharacterLevel=2,NeedMaxWorldLevel=0,NeedItems="",NeedGolds="",ModifyPackID="None",RewardItems=Array.Empty<object>()}},
                new{row="Mint_Breakthrough_1",values=new{MaxCharacterLevel=4,NeedMaxWorldLevel=1,NeedItems="material:5",NeedGolds="gold:50",ModifyPackID="Mint_stage_1",RewardItems=new[]{new{ItemID="DiceNormal",Amount=1}}}});
            Table("experience","/Game/DT_CharacterUpgradeDataTable.DT_CharacterUpgradeDataTable",new{row="character_Upgrade_2",values=new{NeedExp=300}},new{row="character_Upgrade_3",values=new{NeedExp=500}},new{row="character_Upgrade_4",values=new{NeedExp=700}});
            Table("cards","/Game/DT_Items.DT_Items",new{row="ExpCard",values=new{ToolDatas=new[]{new{_type="/Script/HTGame.ItemToolData_Exp",value=new{EXP=1000}}}}});
            object Cost(uint level,uint stage,int gold,int material)=>new{Level=level,RequireTupoLevel=stage,RequireAwakenLevel=0,CostItems=new[]{new{ID="gold",Number=gold},new{ID="material",Number=material}}};
            object SkillEntry(string id,byte type,object[] costs)=>new{key=id,value=new{AbilityType=new{value=type},LevelsCostItems=costs}};
            Table("skills","/Game/DataTable/Character/DT_CharacterAbilityConfig.DT_CharacterAbilityConfig",new{row="1019",values=new{CharacterAbilityList=new[]{SkillEntry(Skill,2,[Cost(1,0,100,2),Cost(2,1,200,3)])},PassiveAbilityList=new[]{SkillEntry("Passive_Test",1,[Cost(0,0,50,1)])},CityList=Array.Empty<object>()}});
            Table("skill-effects","/Game/DT_CharacterAbilityEffectConfig.DT_CharacterAbilityEffectConfig",new{row=Skill,values=new{AbilityGameplayTag=new{TagName="Ability.Skill"}}},
                new{row="Passive_Test",values=new{GameplayEffectToActivate=new{asset_path="/Game/Buff_Test.Buff_Test_C"}}});
            var buffPath="/Game/Buff_Test.Buff_Test_C";
            Dump("buff",new{kind="ClassDefaults",@object="/Game/Buff_Test.Default__Buff_Test_C",@class=buffPath,is_default=true,values=new{DurationPolicy=new{value=1},Period=new{Value=0},Modifiers=new[]{new{Attribute=new{AttributeName="HPMaxBase"},ModifierOp=new{value=0},ModifierMagnitude=new{MagnitudeCalculationType=new{value=0},ScalableFloatMagnitude=new{Value=500}}}}}});
            object Effect(string id,object[] modifies)=>new{EffectID=id,AwakenUnlockQuest="None",AwakenType=new{value=0},GEIdArray=Array.Empty<string>(),ModifyDataList=modifies};
            Table("awaken","/Game/DataTable/Character/Awaken/Test.Test",new{row="1019",values=new{AwakenEffectStructList=new[]{Effect("Effect1",[]),Effect("Effect2",[new{_type="/Script/HTGame.AwakenModifyStructSkill",value=new{SkillName=Skill,SkillLevel=2}},new{_type="/Script/HTGame.AwakenModifyStructBuff",value=new{Buff=new{asset_path=buffPath}}}])}}});
            File.WriteAllText(Path.Combine(Root,"CharacterExperienceRules.json"),JsonSerializer.Serialize(new{ModuleSha256=MintServerProtocolProfiles.CurrentClient.ClientSha256,Source="test fixture only; not captured game economy",UsesTargetLevelRow=true,CurrencyId="gold",CurrencyNumerator=1,CurrencyDenominator=5,RetainOverflow=true}));
            var recipes = new Dictionary<string, object[]> { ["DiceNormal"] = [] };
            File.WriteAllText(Path.Combine(Root, "InventoryCatalog.json"), JsonSerializer.Serialize(new
            {
                Format = "MintServerInventory-v1", ModuleSha256 = MintServerProtocolProfiles.CurrentClient.ClientSha256,
                Sources = new[] { new { File = "fixture", Package = "/Game/Fixture", Sha256 = new string('a', 64), Rows = 2 } },
                Items = new Dictionary<string, object>
                {
                    ["DiceNormal"] = new { Type = "STACK", MaxAmount = 2, Ordinary = true },
                    ["ExistingRewardItem"] = new { Type = "STACK", MaxAmount = 2, Ordinary = true },
                    ["gold"] = new { Type = "MATERIAL", MaxAmount = 10000, Ordinary = true },
                    ["ExpCard"] = new { Type = "MATERIAL", MaxAmount = 10000, Ordinary = true },
                    ["material"] = new { Type = "MATERIAL", MaxAmount = 10000, Ordinary = true },
                    ["shard"] = new { Type = "MATERIAL", MaxAmount = 10000, Ordinary = true }
                },
                Containers = new Dictionary<string, object>
                {
                    ["IMPORTANT"] = new { Capacity = 1, CanRepeat = false, Types = new[] { "STACK" } },
                    ["CONSUMABLE"] = new { Capacity = 100, CanRepeat = false, Types = new[] { "MATERIAL" } }
                },
                Compose = recipes, Decompose = recipes
            }));
            Assets=GameAssets.Load(Root);Database=new(Path.Combine(Root,"players.sqlite3"));Account=Database.CreatePasswordAccount("cultivation-fixture","test-password",12345);
            Persistence=new(Database,Assets,Account,Mint);
            foreach(var (id,amount) in new[]{("gold",1000L),("ExpCard",10L),("material",10L),("shard",2L)})Persistence.SetInventoryQuantity("backpack",id,amount);
            CardId=CharacterCultivationService.InventoryIdentity(Persistence.Snapshot.Inventory.Single(item=>item.TemplateId=="ExpCard").InstanceId);
        }
        public long Quantity(string id)=>Persistence.Snapshot.Inventory.Where(item=>item.TemplateId==id).Sum(item=>item.Quantity);
        public CharacterCultivationResult Execute(MintServerRpc op,string? id=null,int? target=null,IReadOnlyList<CharacterExperienceMaterial>? materials=null)=>
            new CharacterCultivationService(Persistence,Assets).Execute(op,new(new(1,1),materials??[],id,target));
        public void Unchanged(Action action)
        {
            var before=JsonSerializer.Serialize(Database.LoadPlayer(Account));var snapshot=JsonSerializer.Serialize(Persistence.Snapshot);Reject(action);
            Require(before==JsonSerializer.Serialize(Database.LoadPlayer(Account)) && snapshot==JsonSerializer.Serialize(Persistence.Snapshot));
        }
        public MintServerWorld World(out MintServerSession session)
        {
            var world=new MintServerWorld(Assets,new MintServerConfiguration{PlayerCharacter=Mint,ZeroSkillCooldowns=false,InfiniteUltimateCharge=false},packetProjection:new PlayerPacketProjection());world.Player.LoadAccount(Database,Account);
            var connection=new MintServerConnection(new(1,2,new(IPAddress.Loopback,12345)),100,200,_=>{});
            session=new(connection,world);session.Login("fixture");session.Join();world.Player.AcknowledgePossession(connection.Controller,world.Player.PawnGuid);return world;
        }
        private void Table(string name,string path,params object[] rows)=>Dump(name,new[]{(object)new{kind="DataTable",@object=path}}.Concat(rows).ToArray());
        private void Dump(string name,params object[] rows)=>File.WriteAllLines(Path.Combine(Root,"data",name+".jsonl"),rows.Select(row=>JsonSerializer.Serialize(row)));
        public void Dispose(){Database.Dispose();Directory.Delete(Root,true);}
    }
}
