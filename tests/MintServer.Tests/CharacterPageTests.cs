using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Assets;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class CharacterPageTests
{
    private static readonly MintServerProtocolProfile Profile = MintServerProtocolProfiles.CurrentClient;

    public static void Run()
    {
        var count = 0;
        void Check(string name, Action action)
        {
            action();
            count++;
            Console.WriteLine($"[PASS] Character page {name}");
        }
        using var schema = new NativeSchema();
        Check("native schema consumes breakthrough, multiple characters and saved fashion dyes", () =>
        {
            var items = new CharacterInventoryItem[]
            {
                new("1019", 1, 1, 41, 98765, "MintFashion", 3)
                {
                    BreakthroughLevel = 2,
                    AwakenLevel = 1,
                    Skills = [new("GA_Mint019_Melee", "Ability.Melee", 3), new("GA_Mint019_Skill", "Ability.Skill", 7)],
                    CitySkills = [new("Mint_City", "None", 2)],
                    PassiveSkills = ["Mint_Passive"],
                    AwakenEffects = [new("Mint_Effect1", true), new("Mint_Effect2", false)],
                    FashionDyes = [new("MintFashion", 3), new("DefaultFashion", -1), new("薄荷时装", 5)],
                    ClaimedBreakthroughRewards = [1, 2]
                },
                new("1033", 7, 8, 23, 5678, "DefaultFashion", -1) { BreakthroughLevel = 1 }
            };
            var packet = InventoryRpcPackets.InitialInventoryItems(new(28), items, Profile);
            var decoded = schema.Decode(packet.Data, 28);
            Require(packet.Index == 133 && decoded.Count == 2, "Both owned characters need complete native records.");
            Verify(decoded[0], items[0]);
            Verify(decoded[1], items[1]);
            Require(Detail(decoded[0])["BreakRewardGetLevels"]!.AsArray().Select(value => value!.GetValue<int>()).SequenceEqual([1, 2]),
                "Fields after multiple dye records must remain aligned.");
        });
        Check("existing character reload carries changed skills and appearance without registering or losing other characters", () =>
        {
            var owned = new CharacterInventoryItem[]
            {
                new("1019", 1, 1, 10, 400, "DefaultFashion", -1),
                new("1033", 8, 3, 25, 600, "OtherFashion", 2)
            };
            var initial = schema.Decode(InventoryRpcPackets.InitialInventoryItems(new(28), owned, Profile).Data, 28);
            var changed = owned[1] with
            {
                Level = 26, Experience = 123, BreakthroughLevel = 2,
                Skills = [new("Adler_Skill", "Ability.Skill", 5)],
                CitySkills = [new("Adler_City", "None", 1)],
                FashionId = "薄荷时装", DyeId = 4,
                FashionDyes = [new("薄荷时装", 4), new("OtherFashion", 2)],
                ClaimedBreakthroughRewards = [1, 2]
            };
            var update = InventoryRpcPackets.UpdateCharacterItems(new(28), [changed], Profile);
            var decoded = schema.Decode(update.Data, 28, 43).Single();
            Verify(decoded, changed);
            Require(initial.Count == 2 && initial[0]["UniqueID"]!.ToJsonString() != decoded["UniqueID"]!.ToJsonString(),
                "Reload must address only the changed owned identity.");
            Verify(initial[0], owned[0]);
        });
        Check("legacy saves retain default fashion and signed dye without new fields", () =>
        {
            var saved = JsonSerializer.Deserialize<CharacterData>("{\"Key\":\"Player_019_Mint\",\"Slot\":1}")!;
            Require(saved.FashionDyes.Count == 0 && saved.FashionId == "DefaultFashion" && saved.DyeId == -1,
                "Missing fashion history must preserve existing saves.");
            var item = new CharacterInventoryItem("1019", saved.Slot, saved.Serial, 1, 0, saved.FashionId, saved.DyeId);
            Verify(schema.Decode(InventoryRpcPackets.InitialInventoryItems(new(28), [item], Profile).Data, 28).Single(), item);
        });
        var appearanceAssets = GameAssets.Load(TestAssets.Create("CharacterAppearances.json"));
        Check("catalog defaults are explicit and unknown characters keep their legacy selection", () =>
        {
            var catalog = appearanceAssets.Appearance;
            Require(catalog.Selection("1019", null) == new CharacterFashionDye("Fashion_1019_0", -1)
                && catalog.Selection("1090", null) == new CharacterFashionDye("Fashion_1090_0", -1)
                && catalog.Selection("1056", null) == new CharacterFashionDye("DefaultFashion", -1),
                "Catalogued defaults must come from the table and missing rows must retain the legacy default.");
            var explicitDefault = new CharacterData { FashionId = "Fashion_1019_0", DyeId = 3 };
            Require(catalog.ActorSelection("1019", explicitDefault) == new CharacterFashionDye("DefaultFashion", 3),
                "The default model must be selected through the native marker, preserving its saved dye.");
            var historyOnly = new CharacterData { FashionDyes = new() { ["fashion_1019_0"] = 5, ["DefaultFashion"] = 7 } };
            Require(catalog.Selection("1019", historyOnly) == new CharacterFashionDye("Fashion_1019_0", 5)
                && catalog.ActorSelection("1019", historyOnly) == new CharacterFashionDye("DefaultFashion", 5),
                "A legacy default marker with only saved dye history must restore the catalogued default dye.");
            historyOnly.FashionId = "Fashion_1019_0";
            Require(catalog.Selection("1019", historyOnly) == new CharacterFashionDye("Fashion_1019_0", -1),
                "An explicit current fashion and its dye take precedence over history.");
            var saved = new CharacterData { FashionId = "CustomOldFashion", DyeId = 2,
                FashionDyes = new() { ["Fashion_1019_0"] = 4, ["Glide_all_Default"] = 8, ["OldFashion"] = 3 } };
            var selected = catalog.Selection("1056", saved);
            Require(catalog.Dyes("1056", saved, selected).SequenceEqual(new CharacterFashionDye[]
            {
                new("CustomOldFashion", 2), new("OldFashion", 3)
            }), "Characters with missing rows keep unclassified legacy IDs, excluding known foreign or non-fashion IDs.");
        });
        Check("catalogued appearances match actor and both native inventory messages after cold reconnect", () =>
        {
            const string mint = "Player_019_Mint";
            const string adler = "player_033_adler";
            var directory = Directory.CreateTempSubdirectory("mintserver-character-appearance-");
            try
            {
                var path = Path.Combine(directory.FullName, "players.sqlite3");
                long account;
                using (var database = new MintServerDatabase(path))
                {
                    account = database.CreatePasswordAccount("appearance-page", "test-password");
                    var persistence = new PlayerPersistence(database, appearanceAssets, account, mint);
                    persistence.AddCharacter(adler);
                    persistence.AddCharacter("Player_052_Jin");
                    persistence.AddCharacter("Player_003_Sagiri");
                    persistence.Update(data =>
                    {
                        var active = data.Characters.Single(character => character.Key == mint);
                        active.FashionId = "fashion_1019_1";
                        active.DyeId = 6;
                        active.FashionDyes = new()
                        {
                            ["Fashion_1019_1"] = 99, ["Fashion_1019_0"] = 3, ["DefaultFashion"] = 9,
                            ["Fashion_1019_swimsuit"] = 5, ["Fashion_1033_0"] = 4,
                            ["Fashion_Glide_1074"] = 8, ["UnverifiedFashion"] = 1
                        };
                        var other = data.Characters.Single(character => character.Key == adler);
                        other.FashionId = "Fashion_1019_1";
                        other.DyeId = 8;
                        other.FashionDyes = new() { ["DefaultFashion"] = 2, ["Fashion_1019_1"] = 7 };
                        var legacy = data.Characters.Single(character => character.Key == "Player_052_Jin");
                        legacy.DyeId = 4;
                        legacy.FashionDyes.Add("Fashion_1052_0", 7);
                        data.Characters.Single(character => character.Key == "Player_003_Sagiri")
                            .FashionDyes.Add("Fashion_1003_0", 3);
                    });
                }
                using var reopened = new MintServerDatabase(path);
                var before = JsonSerializer.Serialize(reopened.LoadPlayer(account));
                using var world = new MintServerWorld(appearanceAssets, new() { ProtocolProfile = "current", PlayerCharacter = mint }, packetProjection: new PlayerPacketProjection());
                world.Player.LoadAccount(reopened, account);
                var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                using var session = new MintServerSession(connection, world);
                session.Login("appearance-page"); session.Join();
                var snapshot = world.Player.GetActorItemsSnapshot();
                var activeItem = snapshot.Details.Single(item => item.ItemId == "1019");
                Require(activeItem.FashionDyes.SequenceEqual(new CharacterFashionDye[]
                {
                    new("Fashion_1019_1", 6), new("Fashion_1019_0", 3), new("Fashion_1019_swimsuit", 5)
                }), "A valid saved choice and dye history must survive without foreign, glide, or unknown fashions.");
                var inactiveItem = snapshot.Details.Single(item => item.ItemId == "1033");
                Require(inactiveItem.EquippedFashionId == "DefaultFashion"
                    && inactiveItem.FashionDyes.SequenceEqual([new("Fashion_1033_0", 2)]),
                    "A foreign active fashion must fall back to the owning character's saved default dye.");
                Require(snapshot.Details.Single(item => item.ItemId == "1052").FashionDyes.SequenceEqual([new("Fashion_1052_0", 4)])
                    && snapshot.Details.Single(item => item.ItemId == "1003").FashionDyes.SequenceEqual([new("Fashion_1003_0", 3)]),
                    "Legacy active dyes and default history must resolve for owned characters outside the formation.");
                var pawn = world.ActorObject(world.Player.PawnGuid).Layout;
                Require(pawn.Get<UnrealName>("fashion_id") == UnrealName.Custom("Fashion_1019_1")
                    && pawn.Get<int>("dye_id") == activeItem.DyeId && activeItem.EquippedFashionId == "Fashion_1019_1"
                    && activeItem.FashionId == "Fashion_1019_1" && activeItem.DyeId == 6,
                    "Actor and inventory must use the same normalized active selection.");
                session.QueueActorItems();
                var packet = world.ActorObject(connection.Controller).Rpcs.Last(rpc => rpc.Index == 133);
                var decoded = schema.Decode(packet.Data, snapshot.Inventory.Value);
                Require(decoded.Count == 4, "Appearance projection must not add owned characters.");
                foreach (var item in snapshot.Details)
                    Verify(decoded.Single(row => row["ItemID"]!.GetValue<string>() == item.ItemId), item);
                var rpcs = world.ActorObject(connection.Controller).Rpcs;
                var previousCount = rpcs.Count;
                session.QueueActorItems();
                var replay = rpcs.Skip(previousCount).Where(rpc => rpc.Index == 133).ToArray();
                Require(replay.Length == 2, "A repeated request must rebuild missing items and reload existing details.");
                var registered = schema.Decode(replay[0].Data, snapshot.Inventory.Value);
                var reloaded = schema.Decode(replay[1].Data, snapshot.Inventory.Value, 43);
                Require(JsonNode.DeepEquals(new JsonArray(registered.ToArray()), new JsonArray(reloaded.ToArray())),
                    "Registration and reload must publish the same owned identities and character details.");
                var reload = InventoryRpcPackets.UpdateCharacterItems(snapshot.Inventory, [inactiveItem], Profile);
                Verify(schema.Decode(reload.Data, snapshot.Inventory.Value, 43).Single(), inactiveItem);
                Require(JsonSerializer.Serialize(reopened.LoadPlayer(account)) == before, "Appearance projection must not rewrite old saves.");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
        Check("six owned characters survive repeated initialization and cold reconnect outside the active formation", () =>
        {
            var directory = Directory.CreateTempSubdirectory("mintserver-character-page-");
            try
            {
                var path = Path.Combine(directory.FullName, "players.sqlite3");
                var assets = GameAssets.Load(TestAssets.Directory);
                const string active = "Player_019_Mint";
                long account;
                using (var database = new MintServerDatabase(path))
                {
                    account = database.CreatePasswordAccount("character-page", "test-password");
                    var persistence = new PlayerPersistence(database, assets, account, active);
                    persistence.Update(data =>
                    {
                        foreach (var key in assets.Characters.Keys.Where(key => key != active).Order(StringComparer.Ordinal).Take(5))
                        {
                            data.Characters.Add(new() { Key = key, Slot = checked((uint)data.Characters.Count + 1), Serial = 8 });
                        }
                        for (var index = 0; index < data.Characters.Count; index++)
                        {
                            var character = data.Characters[index];
                            character.Level = checked((uint)(15 + index));
                            character.Experience = 1000 + index;
                            character.BreakthroughLevel = checked((uint)(index % 4));
                            character.FashionId = "SavedFashion";
                            character.DyeId = index;
                            character.FashionDyes.Add("DefaultFashion", -1);
                            character.FashionDyes.Add("OtherFashion", index + 10);
                            character.FashionDyes.Add("SavedFashion", 99); // Old history must not override the active actor selection.
                        }
                    });
                }
                for (var reconnect = 0; reconnect < 2; reconnect++)
                {
                    using var database = new MintServerDatabase(path);
                    var saved = database.LoadPlayer(account) ?? throw new InvalidDataException("Missing character page fixture save.");
                    var before = JsonSerializer.Serialize(saved);
                    using var world = new MintServerWorld(assets, new() { ProtocolProfile = "current", PlayerCharacter = active }, packetProjection: new PlayerPacketProjection());
                    world.Player.LoadAccount(database, account);
                    var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
                    using var session = new MintServerSession(connection, world);
                    session.Login("character-page"); session.Join();
                    var snapshot = world.Player.GetActorItemsSnapshot();
                    Require(snapshot.Details.Count == 6 && world.Player.GetFormationsSnapshot().Formations[0].Slots.Count(slot => slot != null) == 1,
                        "Ownership must include characters without an active actor or formation slot.");
                    foreach (var character in saved.Characters)
                    {
                        var detail = snapshot.Details.Single(item => item.ItemId == assets.Characters[character.Key].CharacterId);
                        Require(detail.Level == character.Level && detail.Experience == character.Experience && detail.BreakthroughLevel == character.BreakthroughLevel
                            && detail.Slot == character.Slot && detail.Serial == character.Serial, "Projection must read each owned character's saved progression and identity.");
                        Require(detail.FashionDyes.SequenceEqual(new CharacterFashionDye[]
                        {
                            new("SavedFashion", character.DyeId), new("DefaultFashion", -1), new("OtherFashion", character.DyeId + 10)
                        }), "Projection must retain every saved dye and prefer the active selection over stale history.");
                    }
                    for (var repeat = 0; repeat < 2; repeat++)
                    {
                        PlayerInitializationSender.QueueActorItems(world, connection);
                        var packet = world.ActorObject(connection.Controller).Rpcs.Last(rpc => rpc.Index == 133);
                        var decoded = schema.Decode(packet.Data, snapshot.Inventory.Value);
                        Require(decoded.Count == 6, "Repeated initialization must include all owned characters.");
                        foreach (var item in snapshot.Details)
                        {
                            Verify(decoded.Single(row => row["ItemID"]!.GetValue<string>() == item.ItemId), item);
                        }
                    }
                    var pawn = world.ActorObject(world.Player.PawnGuid).Layout;
                    Require(pawn.Get<UnrealName>("fashion_id") == UnrealName.Custom("SavedFashion") && pawn.Get<int>("dye_id") == 0,
                        "Inventory and actor must use the same appearance selection.");
                    Require(JsonSerializer.Serialize(database.LoadPlayer(account)) == before, "Projection must not rewrite the save.");
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
        Check("invalid native int32 and appearance fields roll back before persistence", () =>
        {
            var directory = Directory.CreateTempSubdirectory("mintserver-character-page-invalid-");
            try
            {
                using var database = new MintServerDatabase(Path.Combine(directory.FullName, "players.sqlite3"));
                var account = database.CreatePasswordAccount("invalid-page", "test-password");
                var persistence = new PlayerPersistence(database, GameAssets.Load(TestAssets.Directory), account, "Player_019_Mint");
                var before = JsonSerializer.Serialize(persistence.Snapshot);
                foreach (var change in new Action<CharacterData>[]
                {
                    character => character.Level = (uint)int.MaxValue + 1,
                    character => character.Experience = (long)int.MaxValue + 1,
                    character => character.FashionId = "",
                    character => character.DyeId = -2,
                    character => character.FashionDyes.Add("OtherFashion", -2)
                })
                {
                    Reject(() => persistence.Update(data => change(data.Characters[0])));
                    Require(JsonSerializer.Serialize(persistence.Snapshot) == before && JsonSerializer.Serialize(database.LoadPlayer(account)) == before,
                        "Invalid page values must not publish or persist a candidate.");
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        });
        Check("duplicate identities and inconsistent active appearance are rejected before sending", () =>
        {
            var valid = new CharacterInventoryItem("1019", 1, 1, 1, 0, "DefaultFashion", -1);
            Reject(() => InventoryRpcPackets.InitialInventoryItems(default, [valid], Profile));
            Reject(() => InventoryRpcPackets.InitialInventoryItems(new(28), [valid, valid with { ItemId = "1033" }], Profile));
            Reject(() => InventoryRpcPackets.InitialInventoryItems(new(28), [valid with { EquippedFashionId = "" }], Profile));
            Reject(() => InventoryRpcPackets.InitialInventoryItems(new(28), [valid with { FashionDyes = [new("OtherFashion", 2)] }], Profile));
            Reject(() => InventoryRpcPackets.InitialInventoryItems(new(28), [valid with { FashionDyes = [new("DefaultFashion", -1), new("DefaultFashion", 3)] }], Profile));
            Reject(() => InventoryRpcPackets.UpdateCharacterItems(new(28), [valid with { Skills = [new("skill", "Ability.Skill", uint.MaxValue)] }], Profile));
            Reject(() => InventoryRpcPackets.UpdateCharacterItems(new(28), [valid with { Skills = [new("skill", "Ability.Skill", 1), new("skill", "Ability.Skill", 2)] }], Profile));
            Reject(() => InventoryRpcPackets.UpdateCharacterItems(new(28), [valid with { CitySkills = [new("", "None", 1)] }], Profile));
            Reject(() => InventoryRpcPackets.UpdateCharacterItems(new(28), [valid with { AwakenEffects = [new("effect", true), new("effect", false)] }], Profile));
        });
        Console.WriteLine($"[RESULT] Character page {count} passed; saved native schema, temporary data only; real client not exercised");
    }

    private static JsonObject Detail(JsonObject item) => item["CharacterNetInfo"]!.AsArray().Single()!.AsObject();

    internal static void Verify(JsonObject decoded, CharacterInventoryItem expected)
    {
        var detail = Detail(decoded);
        Require(decoded["ItemID"]!.GetValue<string>() == expected.ItemId && decoded["UniqueID"]!["solt"]!.GetValue<uint>() == expected.Slot
            && decoded["UniqueID"]!["serial"]!.GetValue<uint>() == expected.Serial, "Native item identity differs from its owning character.");
        Require(detail["CharacterLevel"]!.GetValue<int>() == expected.Level && detail["Exp"]!.GetValue<int>() == expected.Experience
            && detail["BreakthroughLevel"]!.GetValue<int>() == expected.BreakthroughLevel
            && detail["AwakenLevel"]!.GetValue<int>() == expected.AwakenLevel, "Native progression differs from the save.");
        var skills = detail["SkillLevelData"]!.AsArray();
        Require(skills.Count == expected.Skills.Count, "Missing active skills.");
        for (var index = 0; index < skills.Count; index++)
        {
            Require(skills[index]!["SkillID"]!.GetValue<string>() == expected.Skills[index].Id
                && skills[index]!["SkillTag"]!.GetValue<string>() == expected.Skills[index].Tag
                && skills[index]!["SkillLevel"]!.GetValue<int>() == expected.Skills[index].Level, "Active skill differs from the snapshot.");
        }
        var city = detail["CityAbilityLevelData"]!.AsArray();
        Require(city.Count == expected.CitySkills.Count, "Missing city skills.");
        for (var index = 0; index < city.Count; index++)
        {
            Require(city[index]!["CityAbilityId"]!.GetValue<string>() == expected.CitySkills[index].Id
                && city[index]!["CityAbilityLevel"]!.GetValue<int>() == expected.CitySkills[index].Level, "City skill differs from the snapshot.");
        }
        Require(detail["PassiveSkillData"]!.AsArray().Select(value => value!.GetValue<string>()).SequenceEqual(expected.PassiveSkills),
            "Passive skills differ from the snapshot.");
        var effects = detail["AwakenEffectDataLists"]!.AsArray();
        Require(effects.Count == expected.AwakenEffects.Count, "Missing awaken effects.");
        for (var index = 0; index < effects.Count; index++)
        {
            Require(effects[index]!["EffectID"]!.GetValue<string>() == expected.AwakenEffects[index].Id
                && effects[index]!["Unlocked"]!.GetValue<bool>() == expected.AwakenEffects[index].Unlocked, "Awaken effect differs from the snapshot.");
        }
        var equipped = detail["AppearanceEquipData"]!.AsArray();
        Require(expected.EquippedFashionId is { } fashion
            ? equipped.Count == 1 && equipped[0]!.GetValue<string>() == fashion : equipped.Count == 0,
            "Equipped fashion must match the Actor's appearance selection.");
        IReadOnlyList<CharacterFashionDye> expectedDyes = expected.FashionDyes.Count == 0
            ? [new(expected.FashionId, expected.DyeId)] : expected.FashionDyes;
        var dyes = detail["FashionDyeDataArray"]!.AsArray();
        Require(dyes.Count == expectedDyes.Count, "Missing saved fashion dye records.");
        for (var index = 0; index < dyes.Count; index++)
        {
            Require(dyes[index]!["FashionID"]!.GetValue<string>() == expectedDyes[index].FashionId
                && dyes[index]!["CurrentDyeID"]!.GetValue<int>() == expectedDyes[index].DyeId, "Fashion dye differs from the save.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("Invalid character page data was accepted.");
    }

    // Field order and types come from native registrations, independently of the C# writer.
    internal sealed class NativeSchema : IDisposable
    {
        private readonly JsonDocument _characters;
        private readonly JsonDocument _inventory;
        private readonly JsonDocument _growth;
        private readonly JsonElement _fields;

        public NativeSchema()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "docs/protocol-update/2026-11-20/character-item-evidence.json")))
            {
                root = root.Parent;
            }
            var source = root?.FullName ?? throw new DirectoryNotFoundException("Native character evidence");
            _characters = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, "docs/protocol-update/2026-11-20/character-item-evidence.json")));
            _inventory = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, "docs/protocol-update/2026-11-15/out/inventory-notify-evidence.json")));
            _growth = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, "docs/protocol-update/2026-11-22/character-cultivation/protocol.spec.json")));
            _fields = _characters.RootElement.GetProperty("struct_fields");
        }

        public List<JsonObject> Decode(BitBuffer data, uint inventory, uint notifyType = 3)
        {
            var reader = data.Reader();
            Require(reader.Bit() && reader.Packed() == inventory && reader.Bit() && reader.Read(7) == notifyType && reader.Bit(), "Invalid native inventory header.");
            var count = reader.Read(16);
            var items = new List<JsonObject>();
            for (var index = 0UL; index < count; index++)
            {
                var item = new JsonObject();
                foreach (var field in _inventory.RootElement.GetProperty("item_fields").EnumerateArray())
                {
                    var name = field.GetProperty("name").GetString()!;
                    item[name] = field.GetProperty("kind").GetString() switch
                    {
                        "StructProperty" => ReadStruct(reader, "HTItemNetID"),
                        "ArrayProperty" => ReadArray(reader, name == "CharacterNetInfo" ? "CharacterItemNetInfo" : name),
                        "NameProperty" => JsonValue.Create(reader.Name().Text),
                        "Int64Property" => JsonValue.Create(unchecked((long)reader.Read(64))),
                        "IntProperty" => JsonValue.Create(unchecked((int)reader.U32())),
                        "DoubleProperty" => JsonValue.Create(reader.F64()),
                        "BoolProperty" => JsonValue.Create(reader.Bit()),
                        "StrProperty" => JsonValue.Create(reader.String()),
                        _ => throw new InvalidDataException("Unconfirmed native inventory field: " + name)
                    };
                }
                items.Add(item);
            }
            Require(!reader.Bit() && reader.Remaining == 0, "Native inventory fields were not consumed completely.");
            return items;
        }

        private JsonObject ReadStruct(BitReader reader, string name)
        {
            var result = new JsonObject();
            var fields = _fields.TryGetProperty(name, out var captured) ? captured : _growth.RootElement.GetProperty("struct_fields").GetProperty(name);
            foreach (var field in fields.EnumerateArray())
            {
                result[field.GetProperty("name").GetString()!] = field.GetProperty("kind").GetString() switch
                {
                    "Struct" => ReadStruct(reader, field.GetProperty("struct").GetString()!),
                    "Array" => ReadArray(reader, field.GetProperty("element").GetString()!),
                    var kind => ReadValue(reader, kind!)
                };
            }
            return result;
        }

        private JsonArray ReadArray(BitReader reader, string element)
        {
            var result = new JsonArray();
            var count = reader.Read(16);
            var name = element.StartsWith('F') ? element[1..] : element;
            for (var index = 0UL; index < count; index++)
            {
                result.Add(_fields.TryGetProperty(name, out _) || _growth.RootElement.GetProperty("struct_fields").TryGetProperty(name, out _) ? ReadStruct(reader, name)
                    : ReadValue(reader, name == "std::int32_t" ? "Int32" : name));
            }
            return result;
        }

        private static JsonNode? ReadValue(BitReader reader, string kind) => kind switch
        {
            "Name" or "NameProperty" => JsonValue.Create(reader.Name().Text),
            "Int32" or "IntProperty" => JsonValue.Create(unchecked((int)reader.U32())),
            "UInt32" => JsonValue.Create(reader.U32()),
            "Float" => JsonValue.Create(reader.F32()),
            "Double" => JsonValue.Create(reader.F64()),
            "Bool" or "BoolProperty" => JsonValue.Create(reader.Bit()),
            "Byte" => JsonValue.Create(reader.Read(8)),
            "Class" => JsonValue.Create(reader.Packed()),
            _ => throw new InvalidDataException("Unconfirmed nonempty native character field: " + kind)
        };

        public void Dispose()
        {
            _characters.Dispose();
            _inventory.Dispose();
            _growth.Dispose();
        }
    }
}
