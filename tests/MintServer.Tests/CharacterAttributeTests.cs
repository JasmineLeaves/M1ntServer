using MintServer.GameData.Models;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterAttributeTests
{
    private const string Mint = "Player_019_Mint";
    private const string Adler = "player_033_adler";

    public static void Run()
    {
        var count = 0;
        void Check(string name, Action test) { test(); count++; Console.WriteLine("[PASS] Character attributes " + name); }
        using var fixture = new Fixture();
        var assets = GameAssets.Load(fixture.Root);
        Check("native attribute leaf paths preserve names and missing source rows default to zero", () =>
        {
            Near(CharacterAttributes.ServerDefaults.ReplicatedValue("HPMaxBase.BaseValue"), 1000);
            Near(CharacterAttributes.ServerDefaults.ReplicatedValue("SuperCritBase.BaseValue"), 0);
            Near(CharacterAttributes.ServerDefaults.ReplicatedValue("ReactionGuangAnDamageUp.CurrentValue"), 0);
            Reject(() => CharacterAttributes.ServerDefaults.ReplicatedValue("SuperCritBase.Base"));
        });
        Check("cumulative level and stage packs apply once without modifying shared inputs", () =>
        {
            var values = assets.CharacterAttributes.Calculate(assets.Characters[Mint], 20, 0);
            Near(values.MaxHealth, 3195); Near(values.Attack, 168.6F); Near(values.Defense, 69);
            Near(values.CritChance, 0.12F); Near(values.CritDamage, 0.75F);
            Require(values.ChargeMax == 80 && values.SatietyMax == 90 && values.Source.StartsWith("native-tables:", StringComparison.Ordinal));
            var first = assets.CharacterAttributes.Calculate(assets.Characters[Mint], 1, 0);
            Near(first.MaxHealth, 1105); Near(first.Attack, 123);
            var advanced = assets.CharacterAttributes.Calculate(assets.Characters[Mint], 21, 1);
            Near(advanced.MaxHealth, 3855); Near(advanced.Attack, 183);
        });
        Check("stable SortKey ordering supports override, add, max and decrement", () =>
        {
            var values = assets.CharacterAttributes.Calculate(assets.Characters[Mint], 2, 0);
            Near(values.MaxHealth, 439.5F);
        });
        Check("missing rows, stage caps and invalid progression never guess a result", () =>
        {
            Reject(() => assets.CharacterAttributes.Calculate(assets.Characters[Mint], 3, 0));
            Reject(() => assets.CharacterAttributes.Calculate(assets.Characters[Mint], 21, 0));
            Reject(() => assets.CharacterAttributes.Calculate(assets.Characters[Mint], 20, 2));
            Reject(() => assets.CharacterAttributes.Calculate(assets.Characters[Mint], 0, 0));
            Reject(() => assets.CharacterAttributes.Calculate(assets.Characters[Mint], uint.MaxValue, 0));
        });
        Check("table mutations invalidate unknown operations and conditional packs", () =>
        {
            using var invalid = new Fixture();
            invalid.Change("modifiers.jsonl", rows => rows[1]["values"]!["ModifyData"]![0]!["ModifierOp"] =
                new JsonObject { ["value"] = 0, ["name"] = "UNKNOWN" });
            Reject(() => GameAssets.Load(invalid.Root));
            invalid.WriteTables();
            invalid.Change("modifiers.jsonl", rows => rows[1]["values"]!["ConditionArray"] = new JsonArray(1));
            Reject(() => GameAssets.Load(invalid.Root));
        });
        Check("missing base rows and nonfinite calculations reject complete catalogs", () =>
        {
            using var invalid = new Fixture();
            invalid.Change("bases.jsonl", rows => rows.RemoveAt(1));
            var missing = GameAssets.Load(invalid.Root);
            Reject(() => missing.CharacterAttributes.Calculate(missing.Characters[Mint], 1, 0));
            invalid.WriteTables();
            invalid.Change("bases.jsonl", rows => rows[1]["values"]!["HPMaxBase"] = float.MaxValue);
            invalid.Change("bases.jsonl", rows => rows[1]["values"]!["HPMaxUp"] = 2);
            var overflow = GameAssets.Load(invalid.Root);
            Reject(() => overflow.CharacterAttributes.Calculate(overflow.Characters[Mint], 1, 0));
        });
        Check("incomplete captures use one explicit default and never combine partial growth", () =>
        {
            using var incomplete = new Fixture();
            File.Delete(Path.Combine(incomplete.Root, "data/bases.jsonl"));
            var partial = GameAssets.Load(incomplete.Root);
            var result = partial.CharacterAttributes.Calculate(partial.Characters[Mint], 20, 0);
            Require(ReferenceEquals(result, CharacterAttributes.ServerDefaults) && !partial.CharacterAttributes.Available);
            Require(partial.Diagnostics.Any(line => line.Contains("DT_PlayerPackData", StringComparison.Ordinal)));
            Require(result.MaxHealth == 1000 && result.Attack == 75 && result.ChargeMax == 100);
        });
        Check("saved progression, actor, combat and both inventory items share calculated values", () =>
        {
            using var database = new MintServerDatabase(Path.Combine(fixture.Root, "players.sqlite3"));
            var id = database.CreatePasswordAccount("attribute-fixture", "test-password", 12345);
            var persistence = new PlayerPersistence(database, assets, id, Mint);
            persistence.Update(data =>
            {
                data.Characters.Single(row => row.Key == Mint).Level = 20;
                var adler = data.Characters.Single(row => row.Key == Adler);
                adler.Level = 21; adler.BreakthroughLevel = 1;
            });
            var saved = database.LoadPlayer(id) ?? throw new InvalidDataException("Missing test save");
            var before = JsonSerializer.Serialize(saved);
            Reject(() => persistence.Update(data => data.Characters.Single(row => row.Key == Mint).Level = 21));
            Require(JsonSerializer.Serialize(database.LoadPlayer(id)) == before);
            using var world = new MintServerWorld(assets, new MintServerConfiguration
            {
                ZeroSkillCooldowns = false,
                InfiniteUltimateCharge = false
            }, packetProjection: new PlayerPacketProjection());
            world.Player.LoadAccount(database, id);
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("fixture"); session.Join();
            var pawn = world.Player.PawnGuid;
            var snapshot = world.Player.GetActorItemsSnapshot();
            var mint = snapshot.Details.Single(row => row.ItemId == "1019");
            var adlerItem = snapshot.Details.Single(row => row.ItemId == "1033");
            Require(ReferenceEquals(mint.Attributes, world.Player.GetCharacterAttributes(Mint)));
            Near(mint.Attributes.MaxHealth, 3195); Near(adlerItem.Attributes.MaxHealth, 4500);
            Require(adlerItem.BreakthroughLevel == 1 && mint.Level == 20 && adlerItem.Level == 21);
            var components = world.Objects[pawn].Children.Select(guid => world.Objects[guid].Layout).ToArray();
            var ability = components.Single(layout => layout.Name == "AbilitySystemComponent");
            var attributes = components.Single(layout => layout.Name == "HTAttributeSet");
            Require(ability.Get<float>("max_hp") == mint.Attributes.MaxHealth
                && attributes.Get<float>("HPMaxBase.CurrentValue") == mint.Attributes.Values["HPMaxBase"]
                && ability.Get<float>("atk") == mint.Attributes.Attack
                && attributes.Get<float>("AtkBase.CurrentValue") == mint.Attributes.Values["AtkBase"]
                && attributes.Get<float>("SuperCritBase.BaseValue") == 0
                && attributes.Get<float>("SuperCritBase.CurrentValue") == 0
                && ability.Get<float>("charge_current") == attributes.Get<float>("ChargeMax.CurrentValue"));
            Near((float)world.Combat.Attribute(pawn, "HealthMax"), mint.Attributes.MaxHealth);
            Near((float)world.Combat.Attribute(pawn, "Attack"), mint.Attributes.Attack);
            VerifyInventory(snapshot.Inventory, snapshot.Details);
            world.Combat.Damage(pawn, pawn, mint.Attributes.MaxHealth / 4, 1);
            world.Combat.SetBase(pawn, "Charge", 17);
            var damaged = world.Player.GetActorItemsSnapshot();
            var vitals = damaged.Details.Single(row => row.ItemId == "1019").Vitals!;
            Near(vitals.HealthPercent, 0.75F); Require(vitals.Charge == 17);
            VerifyInventory(damaged.Inventory, damaged.Details);
            Require(JsonSerializer.Serialize(database.LoadPlayer(id)) == before);
            world.Player.AcknowledgePossession(connection.Controller, pawn);
            Require(world.Player.ChangeCharacter(connection, adlerItem.Slot, adlerItem.Serial, adlerItem.ItemId, out _));
            Near((float)world.Combat.Attribute(world.Player.PawnGuid, "HealthMax"), adlerItem.Attributes.MaxHealth);
            var afterSwitch = database.LoadPlayer(id) ?? throw new InvalidDataException("Missing test save");
            Require(afterSwitch.Characters.Single(row => row.Key == Adler).BreakthroughLevel == 1);
        });
        Console.WriteLine($"[RESULT] Character attributes {count} passed; real client not exercised");
    }

    private static void VerifyInventory(NetworkGuid inventory, IReadOnlyList<CharacterInventoryItem> items)
    {
        var outer = InventoryRpcPackets.InitialInventoryItems(inventory, items, MintServerProtocolProfiles.CurrentClient).Data.Reader();
        Require(outer.Bit() && outer.Packed() == inventory.Value && outer.Bit() && outer.Read(7) == 3 && outer.Bit());
        var payloadLength = checked((int)outer.Read(16));
        var payloadBytes = new byte[payloadLength];
        for (var i = 0; i < payloadLength; i++) payloadBytes[i] = checked((byte)outer.Read(8));
        Require(!outer.Bit() && outer.Remaining == 0);
        var reader = InventoryPayloadCodec.DecodeUncompressed(payloadBytes).Reader();
        Require(reader.Read(16) == (uint)items.Count);
        foreach (var item in items)
        {
            var vitals = item.Vitals ?? item.Attributes.InitialVitals;
            Require(reader.Name() == UnrealName.Custom(item.ItemId) && reader.U32() == item.Slot && reader.U32() == item.Serial);
            Require(reader.Read(64) == 1 && reader.U32() == 0 && reader.Read(64) == 0 && reader.Read(64) == 0 && reader.Read(16) == 1);
            Require(reader.U32() == item.Level && reader.U32() == item.BreakthroughLevel);
            Require(reader.U32() == 0 && reader.U32() == 0 && reader.U32() == 0);
            Near(reader.F32(), vitals.HealthPercent); Near(reader.F32(), vitals.MaxHealth); Near(reader.F32(), vitals.Charge);
            Require(reader.F32() == 0); Near(reader.F32(), vitals.Satiety);
            Require(reader.F64() == 0); Near(reader.F32(), vitals.SatietyMax); Require(reader.Bit() == (vitals.HealthPercent <= 0));
            Require(reader.U32() == item.Experience);
            for (var i = 0; i < 6; i++) Require(reader.Read(16) == 0);
            // 1.6.5 FStolenAbilityNetInfo: two empty FSoftObjectPath (FString SaveNum=0 at EngineNetVer=28) + float TargetAtk
            for (var i = 0; i < 2; i++) Require(reader.U32() == 0);
            Require(reader.F32() == 0);
            Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 1);
            Require(reader.Name() == UnrealName.Custom(item.FashionId) && unchecked((int)reader.U32()) == item.DyeId);
            // DecorationEquipData, DecorationEmojiEquipData, BreakRewardGetLevels
            Require(reader.Read(16) == 0 && reader.Read(16) == 0 && reader.Read(16) == 0);
            for (var i = 0; i < 4; i++) Require(reader.U32() == 0);
            for (var i = 0; i < 5; i++) Require(reader.Read(16) == 0);
            Require(reader.F64() == 0 && reader.Read(64) == 0 && !reader.Bit() && reader.U32() == 0 && reader.String() == "");
        }
        Require(reader.Remaining == 0);
    }

    private static void Near(float actual, float expected) => Require(Math.Abs(actual - expected) <= Math.Max(0.001F, Math.Abs(expected) * 0.000001F));
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Character attribute assertion failed.");
    }
    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid character attributes accepted.");
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("mintserver-character-attributes-").FullName;
        public Fixture()
        {
            Directory.CreateDirectory(Path.Combine(Root, "data"));
            Directory.CreateDirectory(Path.Combine(Root, "Maps"));
            File.Copy(Path.Combine(TestAssets.Directory, "Maps/Worlds.json"), Path.Combine(Root, "Maps/Worlds.json"));
            File.WriteAllText(Path.Combine(Root, "StarterRoster.json"), JsonSerializer.Serialize(new[] { Mint, Adler }));
            object Row(string id, string key, string pack) => new { row = id, values = new { ElementData = new
            {
                _type = "/Script/HTGame.CharacterItemData", value = new
                {
                    CharacterActorClass = new { asset_path = $"/Game/Blueprints/Character/Player/{key}.{key}_C" },
                    PropModifyID = pack + "_base", UpgradeModifyPackId = pack + "_lv", BreakthroughPackId = pack + "_Breakthrough"
                }
            } } };
            Dump("characters.jsonl", new { kind = "DataTable", @object = "/Game/DataTable/Character/DT_Character.DT_Character" },
                Row("1019", Mint, "Mint"), Row("1033", Adler, "Adler"));
            foreach (var (key, id) in new[] { (Mint, "1019"), (Adler, "1033") })
                Dump(key + ".jsonl", new
                {
                    kind = "ClassDefaults", @object = $"/Game/Blueprints/Character/Player/{key}.Default__{key}_C",
                    @class = $"/Game/Blueprints/Character/Player/{key}.{key}_C", is_default = true,
                    values = new { DefaultCharacterID = id, GrantedAbilities = Array.Empty<object>(),
                        PassiveAbilities = Array.Empty<object>(), DefaultWeaponList = Array.Empty<object>() }
                });
            Dump("unlocks.jsonl", new { kind = "DataTable", @object = "/Game/FunctionUnlockDataTable.FunctionUnlockDataTable" },
                new { row = "Menu", values = new { ID = "Menu" } });
            WriteTables();
        }
        public void WriteTables()
        {
            object Base(string row, float hp, float attack, float defense, float charge, float satiety, bool mint) => new
            {
                row, values = new { HPMaxBase = hp, HPMaxUp = mint ? 0.1F : 0, HPMaxAdd = mint ? 5 : 0,
                    AtkBase = attack, AtkUp = mint ? 0.2F : 0, AtkAdd = mint ? 3 : 0, DefBase = defense,
                    CritBase = 0.1F, CritAdd = 0.02F, CritDamageBase = 0.5F, CritDamageAdd = 0.25F, ChargeMax = charge,
                    SatietyMax = satiety, ChargeGetEfficiencyBase = 1, UnbalAccrueEfficiencyBase = 1,
                    UnbalReduceNatur = 100, UnbalReduceReset = 200, TenacityRecoverSpeed = 10, TenacityResetTime = 3 }
            };
            Dump("bases.jsonl", new { kind = "DataTable", @object = "/Game/DT_PlayerPackData.DT_PlayerPackData" },
                Base("mint_BASE", 1000, 100, 50, 80, 90, true), Base("Adler_base", 2000, 60, 90, 120, 110, false));
            object Modify(string property, float value, int sort = 0, string operation = "MODIFY_MODOP_ADDITIVE") =>
                new { PropName = property, PropValue = value, ModifierOp = operation, SortKey = sort };
            var rows = new List<object> { new { kind = "DataTable", @object = "/Game/DT_PlayerModifyPackData.DT_PlayerModifyPackData" } };
            foreach (var pack in new[] { "Mint", "Adler" })
            {
                foreach (var (level, health, attack, defense) in new[] { (1, 0, 0, 0), (20, 1900, 38, 19), (21, 2000, 40, 20) })
                    rows.Add(new { row = pack + "_lv_" + level, values = new { ConditionArray = Array.Empty<object>(),
                        ModifyData = new[] { Modify("HPMaxBase", health), Modify("AtkBase", attack), Modify("DefBase", defense) } } });
                rows.Add(new { row = pack + "_stage_1", values = new { ModifyData = new[]
                    { Modify("HPMaxBase", 500), Modify("AtkBase", 10), Modify("DefBase", 5) } } });
            }
            rows.Add(new { row = "Mint_lv_2", values = new { ModifyData = new[]
            {
                Modify("HPMaxBase", 5, 40, "MODIFY_MODOP_DECREMENT"), Modify("HPMaxBase", 50, 20),
                Modify("HPMaxBase", 400, 30, "MODIFY_MODOP_MAX"), Modify("HPMaxBase", 200, 10, "MODIFY_MODOP_OVERRIDE")
            } } });
            Dump("modifiers.jsonl", rows.ToArray());
            rows = [new { kind = "DataTable", @object = "/Game/DT_CharacterBreakthroughDataTable.DT_CharacterBreakthroughDataTable" }];
            foreach (var pack in new[] { "Mint", "Adler" })
                foreach (var stage in new[] { 0, 1 })
                    rows.Add(new { row = pack + "_Breakthrough_" + stage, values = new
                        { MaxCharacterLevel = stage == 0 ? 20 : 40, ModifyPackID = pack + "_stage_" + stage } });
            Dump("breakthroughs.jsonl", rows.ToArray());
        }
        public void Change(string name, Action<List<JsonNode>> change)
        {
            var path = Path.Combine(Root, "data", name);
            var rows = File.ReadAllLines(path).Select(line => JsonNode.Parse(line)!).ToList();
            change(rows);
            File.WriteAllLines(path, rows.Select(row => row.ToJsonString()));
        }
        private void Dump(string name, params object[] rows) => File.WriteAllLines(Path.Combine(Root, "data", name),
            rows.Select(row => JsonSerializer.Serialize(row)));
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
