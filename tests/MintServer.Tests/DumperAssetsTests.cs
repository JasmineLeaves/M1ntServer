using System.Text.Json;
using System.Text.Json.Nodes;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using System.Net;

namespace MintServer.Tests;

internal static class DumperAssetsTests
{
    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-dumper-assets-");
        try
        {
            var root = directory.FullName;
            Directory.CreateDirectory(Path.Combine(root, "data"));
            Directory.CreateDirectory(Path.Combine(root, "Maps"));
            File.Copy(Path.Combine(TestAssets.Directory, "Maps/Worlds.json"), Path.Combine(root, "Maps/Worlds.json"));
            File.WriteAllText(Path.Combine(root, "StarterRoster.json"), """["player_090_elyms"]""");
            static object Ref(string value) => new { asset_path = value };
            void Dump(string name, params object[] rows) => File.WriteAllLines(Path.Combine(root, "data", name),
                rows.Select(row => JsonSerializer.Serialize(row)));
            Dump("characters.jsonl",
                new { kind = "DataTable", @object = "/Game/DataTable/Character/DT_Character.DT_Character" },
                new { row = "1019", values = new { ElementData = new { _type = "/Script/HTGame.CharacterItemData",
                    value = new { CharacterActorClass = Ref("/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C"), bIsPublic = true } } } },
                new { row = "1090", values = new { ElementData = new { _type = "/Script/HTGame.CharacterItemData",
                    value = new { CharacterActorClass = Ref("/Game/Blueprints/Character/Player/player_090_elyms.player_090_elyms_C"), bIsPublic = true } } } },
                new { row = "1003", values = new { ElementData = new { _type = "/Script/HTGame.CharacterItemData",
                    value = new { CharacterActorClass = Ref("/Game/Blueprints/Character/Player/Player_003_Sagiri.Player_003_Sagiri_C"), bIsPublic = true } } } },
                new { row = "1999", values = new { ElementData = new { _type = "/Script/HTGame.CharacterItemData",
                    value = new { CharacterActorClass = Ref("/Game/Blueprints/Character/Player/Player_1999_npc.Player_1999_npc_C"), bIsPublic = false } } } });
            Dump("mint.jsonl", new { kind = "ClassDefaults", @object = "/Game/Blueprints/Character/Player/Player_019_Mint.Default__Player_019_Mint_C",
                @class = "/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C", is_default = true,
                values = new { _super = new {
                    DefaultCharacterID = "1019",
                    GrantedAbilities = new[] { new { AbilityClass = new { @object = "/Game/Abilities/GA_Melee.GA_Melee_C" },
                        InputID = new { value = 0, name = "InputID_Melee" } } },
                    PassiveAbilities = Array.Empty<object>(), DefaultWeaponList = Array.Empty<object>() } } });
            Dump("unlocks.jsonl", new { kind = "DataTable", @object = "/Game/DataAssets/FunctionUnlockDataTable.FunctionUnlockDataTable" },
                new { row = "Menu", values = new { ID = "Menu", SwitchID = new { value = 5 } } });
            Dump("menu.jsonl", new { kind = "DataTable", @object = "/Game/DataAssets/DataAssetSet/SimpleConfig/DT_MenuButton.DT_MenuButton" },
                new { row = "AlreadyCaptured", values = new { SwitchID = new { value = 5 } } },
                new { row = "MenuOnly", values = new { SwitchID = new { value = 54 } } },
                new { row = "NoSwitch", values = new { SwitchID = new { value = 0 } } },
                new { row = "Unverified", values = new { SwitchID = new { value = 122 } } });
            Dump("guides.jsonl", new { kind = "DataTable", @object = "/Game/DataTable/Guide/DT_GuideDataTable.DT_GuideDataTable" },
                new { row = "Guide10041", values = new { bForceGuide = true, bCanRepeat = false } },
                new { row = "Guide10032", values = new { bForceGuide = true, bCanRepeat = false } },
                new { row = "//GuideCommented", values = new { bForceGuide = true, bCanRepeat = false } },
                new { row = "---GuideDisabled", values = new { bForceGuide = true, bCanRepeat = false } },
                new { row = "TeachRepeat", values = new { bForceGuide = true, bCanRepeat = true } },
                new { row = "WeakGuide", values = new { bForceGuide = false, bCanRepeat = false } });
            Dump("ability.jsonl", new { kind = "ClassDefaults", @object = "/Game/Abilities/GA_Melee.Default__GA_Melee_C",
                @class = "/Game/Abilities/GA_Melee.GA_Melee_C", is_default = true,
                values = new { AbilityTags = new { GameplayTags = new[] { new { TagName = "Ability.Melee" } } },
                    MontageToPlays = new[] { new { key = "Melee1", value = Ref("/Game/Animations/Melee.Melee") } } } });
            Dump("selector.jsonl", new { kind = "GameplayObject", @object = "/Game/Abilities/GA_Melee.Default__GA_Melee_C.Selector",
                @class = "/Script/HTGame.HTMontageSelect_Default", values = new { PlayMontageName = "Melee1" } });
            var assets = GameAssets.Load(root);
            Require(assets.SourceFormat == "dumper-jsonl" && assets.Characters["player_090_elyms"].CharacterId == "1090",
                "Dumper table resolves Elyms ID and actual blueprint");
            Require(assets.Characters["Player_019_Mint"].IsPublic && assets.Characters["Player_003_Sagiri"].IsPublic
                && !assets.Characters["Player_1999_npc"].IsPublic,
                "Dumper table preserves public playability flags for characters");
            Require(assets.StartingRoster("Player_019_Mint").SequenceEqual(new[] { "Player_019_Mint", "player_090_elyms" })
                && assets.StartingRoster("Player_019_Mint", includeAllPublicCharacters: true)
                    .SequenceEqual(new[] { "Player_019_Mint", "player_090_elyms", "Player_003_Sagiri" }),
                "UnlockAllCharacters starting roster appends all public characters without non-public NPCs");
            Require(assets.Characters["Player_019_Mint"].Abilities.Single().InputId == 0
                && assets.Characters["Player_019_Mint"].AbilitiesCaptured
                && !assets.Characters["player_090_elyms"].AbilitiesCaptured,
                "Captured enum values stay unchanged and absent skills remain unavailable");
            Require(assets.Characters["Player_019_Mint"].Abilities.Single().Action is
                { Kind: AbilityActionKind.BasicAttack, DefaultSection: "Melee1" }, "Dumper ability tags and selector preserve action definitions");
            Require(assets.AvatarIds.Count == 0 && assets.FunctionIds.SequenceEqual(new[] { "Menu" }),
                "Missing avatar table is not replaced with invented character IDs");
            using var database = new MintServerDatabase(Path.Combine(root, "test.sqlite3"));
            var account = database.CreatePasswordAccount("fixture", "Password", 12345);
            var player = new PlayerPersistence(database, assets, account, "Player_019_Mint");
            Require(player.Snapshot.Characters.Select(row => row.Key).SequenceEqual(new[] { "Player_019_Mint", "player_090_elyms" })
                && player.Snapshot.ActiveCharacter == "Player_019_Mint",
                "New account owns Mint and Elyms with Mint active");
            var reopened = new PlayerPersistence(database, assets, account, "Player_019_Mint");
            Require(reopened.Snapshot.Characters.Count == 2, "Reconnect does not duplicate initial characters");
            reopened.Update(data =>
            {
                data.Characters.RemoveAll(row => row.Key == "player_090_elyms");
                foreach (var formation in data.Formations)
                    for (var index = 0; index < formation.CharacterKeys.Count; index++)
                        if (formation.CharacterKeys[index] == "player_090_elyms") formation.CharacterKeys[index] = null;
            });
            var existing = new PlayerPersistence(database, assets, account, "Player_019_Mint", unlockAllCharacters: true);
            Require(existing.Snapshot.Characters.Count == 1, "Existing saves are not silently changed by starter roster or UnlockAllCharacters");
            var allAccount = database.CreatePasswordAccount("fixture-all", "Password", 12346);
            var allPlayer = new PlayerPersistence(database, assets, allAccount, "Player_019_Mint", unlockAllCharacters: true);
            Require(allPlayer.Snapshot.Characters.Select(row => row.Key).SequenceEqual(new[] { "Player_019_Mint", "player_090_elyms", "Player_003_Sagiri" })
                && allPlayer.Snapshot.ActiveCharacter == "Player_019_Mint",
                "New account with UnlockAllCharacters owns every public character and excludes non-public rows");
            var restrictedAccount = database.CreatePasswordAccount("fixture-starter-only", "Password", 12347);
            using (var restrictedWorld = new MintServerWorld(assets, new MintServerConfiguration { UnlockAllCharacters = false }, packetProjection: new PlayerPacketProjection()))
            {
                restrictedWorld.Player.LoadAccount(database, restrictedAccount);
                Require(restrictedWorld.Player.SavedData!.Characters.Select(row => row.Key).SequenceEqual(new[] { "Player_019_Mint", "player_090_elyms" }),
                    "Disabling UnlockAllCharacters limits new accounts to PlayerCharacter and StarterRoster");
            }
            using var world = new MintServerWorld(assets, new MintServerConfiguration(), packetProjection: new PlayerPacketProjection());
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("fixture"); session.Join();
            var snapshot = world.Player.GetActorItemsSnapshot();
            Require(snapshot.Items.Select(item => item.CharacterId).SequenceEqual(new[] { "1019", "1090", "1003" })
                && world.Player.CharacterKey == "Player_019_Mint",
                "Nonpersistent session projects all public character items while keeping Mint possessed");
            Require(assets.UiSwitchIds.SequenceEqual(new[] { 5, 54 })
                && assets.Diagnostics.Any(line => line.Contains("'Unverified' has no verified numeric SwitchID", StringComparison.Ordinal)),
                "UI switch snapshot uses captured values from both tables and skips duplicates, None and unverified IDs");
            Require(assets.ForceGuideIds.SequenceEqual(new[] { "Guide10041", "Guide10032" }),
                "One-time force guide list excludes commented, repeatable and weak guide rows");
            var stateRpcs = world.ActorObject(snapshot.State).Rpcs;
            var switchRpc = world.Profile.Rpc(MintServerRpc.ClientSyncSwitches);
            var unlockRpc = world.Profile.Rpc(MintServerRpc.ClientFunctionUnlock);
            PlayerInitializationSender.QueueActorItems(world, connection);
            var expectedInit = new[]
            {
                world.Profile.Rpc(MintServerRpc.ClientPlayerProperties),
                world.Profile.Rpc(MintServerRpc.ClientDataLayer),
                world.Profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                world.Profile.Rpc(MintServerRpc.ClientQuestInfo),
                switchRpc,
                unlockRpc,
                world.Profile.Rpc(MintServerRpc.ClientInitialRpcsFinished)
            };
            var postInitAllowed = new HashSet<uint>
            {
                world.Profile.Rpc(MintServerRpc.ClientInitAndReliableLotteryInfo),
                world.Profile.Rpc(MintServerRpc.ClientUpdateSaveChatEmojis),
                world.Profile.Rpc(MintServerRpc.ClientUpdateChatChannelId),
                world.Profile.Rpc(MintServerRpc.Client_Friend_RPC),
            };
            Require(stateRpcs.Take(expectedInit.Length).Select(rpc => rpc.Index).SequenceEqual(expectedInit)
                && stateRpcs.Skip(expectedInit.Length).All(rpc => postInitAllowed.Contains(rpc.Index)),
                "The owned PlayerState receives UI switches before the unlock notification and initialization completion");
            var switches = stateRpcs.Single(rpc => rpc.Index == switchRpc).Data.Reader();
            Require(switches.Bit() && switches.Read(16) == 2
                && switches.U32() == 5 && switches.U32() == 1 && switches.U32() == 54 && switches.U32() == 1
                && switches.Remaining == 0, "The switch snapshot carries two Int32 fields per row and consumes the entire payload");
            static Dictionary<string, byte[]> ReadHotta(BitBuffer packet, uint owner)
            {
                var reader = packet.Reader();
                Require(reader.Bit() && reader.Read(16) == 1 && reader.Read(2) == 0, "Hotta container header");
                Require(reader.U32() == 0 && reader.Packed() == owner, "Hotta container owner");
                var count = reader.U32();
                var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (var i = 0; i < count; i++)
                {
                    var name = reader.Name().Text ?? throw new InvalidDataException("Expected property name");
                    map.Add(name, reader.Bytes(checked((int)reader.U32())));
                    Require(reader.U32() == 0, "Hotta property terminator");
                }
                Require(reader.Remaining == 0, "Hotta container trailing bits");
                return map;
            }
            var enabledProps = ReadHotta(stateRpcs.Single(rpc => rpc.Index == world.Profile.Rpc(MintServerRpc.ClientPlayerProperties)).Data, snapshot.State.Value);
            var finished = new BitReader(enabledProps["FinishedGuide"]);
            Require(finished.Read(16) == 2
                && !finished.Bit() && finished.String() == "Guide10041" && finished.U32() == 0
                && !finished.Bit() && finished.String() == "Guide10032" && finished.U32() == 0
                && finished.Remaining < 8 && finished.Read(finished.Remaining) == 0,
                "ShowAllGameUi marks one-time force guides finished using full FNames");
            var triggered = new BitReader(enabledProps["TrigGuide"]);
            Require(triggered.Read(16) == 0 && triggered.Remaining == 0, "TrigGuide encodes an empty FName array");
            world.Config.ShowAllGameUi = false;
            stateRpcs.Clear();
            PlayerInitializationSender.QueueActorItems(world, connection);
            Require(stateRpcs.All(rpc => rpc.Index != switchRpc && rpc.Index != unlockRpc), "Disabling ShowAllGameUi suppresses switches and native unlock notifications");
            var disabledProps = ReadHotta(stateRpcs.Single(rpc => rpc.Index == world.Profile.Rpc(MintServerRpc.ClientPlayerProperties)).Data, snapshot.State.Value);
            var disabledFinished = new BitReader(disabledProps["FinishedGuide"]);
            Require(disabledFinished.Read(16) == 0 && disabledFinished.Remaining == 0, "Disabling ShowAllGameUi leaves FinishedGuide empty");
            VerifyStreamingImport(root);
            VerifyLocalization(root);
            File.Delete(Path.Combine(root, "data", "menu.jsonl"));
            VerifyFunctionUnlocks(root);
            File.WriteAllText(Path.Combine(root, "data/characters.jsonl"), "{broken");
            Reject(() => GameAssets.Load(root), "Malformed Dumper JSON never falls back to legacy assets");
            var config = new MintServerConfiguration();
            Require(config.AssetsPath == "Resources", "Default resource folder is Resources");
            config.AssetsPath = "MintServerAssets";
            Require(config.AssetDirectory == Path.Combine(AppContext.BaseDirectory, "Resources"), "Old default path resolves to Resources");
            Console.WriteLine("[RESULT] Dumper assets and initial roster checks passed.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void VerifyStreamingImport(string root)
    {
        var data = Path.Combine(root, "data");
        var extra = Path.Combine(data, "other.jsonl");
        var manifest = Path.Combine(root, "resource_manifest.jsonl");
        const string header = """{"kind":"DataTable","object":"/Game/Other.Other"}""";
        var unused = JsonSerializer.Serialize(new { row = "unused", values = new { payload = new string('x', 150_000) } });
        const string card = """{"row":"ForeignCard","values":{"ElementData":{"_type":"/Script/HTGame.ConsumableItemData","value":{"EXP":17,"CostGold":"gold:7"}}}}""";
        const string tool = """{"row":"ForeignTool","values":{"ToolDatas":[{"_type":"/Script/HTGame.ItemToolData_Exp","value":{"EXP":23}}]}}""";
        // Include a BOM, an oversized row, blank lines, and an unterminated final line.
        var contents = header + "\r\n" + unused + "\n \t\n" + card + "\r\n" + tool;
        File.WriteAllText(extra, contents, System.Text.Encoding.UTF8);
        File.WriteAllLines(manifest, Directory.EnumerateFiles(data, "*.jsonl").Order(StringComparer.Ordinal).Select(file =>
        {
            using var record = JsonDocument.Parse(File.ReadLines(file).First());
            return JsonSerializer.Serialize(new { @object = record.RootElement.GetProperty("object").GetString(), file = Path.GetRelativePath(root, file) });
        }));
        var assets = GameAssets.Load(root);
        Require(assets.Cultivation.ExperienceMaterials["ForeignCard"] == 17
            && assets.Cultivation.ExperienceMaterialCosts["ForeignCard"].Single() == new CultivationCost("gold", 7)
            && assets.Cultivation.ExperienceMaterials["ForeignTool"] == 23
            && assets.Characters["Player_019_Mint"].Abilities.Single().Action?.DefaultSection == "Melee1",
            "Streaming a manifest preserves cross-table experience items, costs and inherited actor fields across buffers");
        File.AppendAllText(extra, "\n" + unused);
        Reject(() => GameAssets.Load(root), "Discarded rows still participate in duplicate detection", extra, "Duplicate row unused");
        File.WriteAllText(extra, header + "\n" + unused + "\n{broken");
        Reject(() => GameAssets.Load(root), "Unrelated malformed table records retain file and line diagnostics", extra + ":3");
        File.WriteAllText(extra, header + "\n" + """{"row":"bad","values":[]} """);
        Reject(() => GameAssets.Load(root), "Non-object rows cannot be skipped as unused", extra, "no values");
        File.Delete(manifest);
        File.Delete(extra);
    }

    private static void VerifyLocalization(string root)
    {
        var file = Path.Combine(root, "LocalizationCatalog.json");
        File.WriteAllText(file, """
            {"Format":"MintServerLocalization-v1","Locale":"zh-CN",
             "LocresNamespaces":{"same":{"ID":"一致"},"variant":{"ID":"原文"}},
             "StringTables":{"/Game/Text/S.S":{"TableNamespace":"same","Entries":{"ID":"一致"}},
                             "/Game/Text/V.V":{"TableNamespace":"variant","Entries":{"ID":"不同"}}}}
            """, System.Text.Encoding.UTF8);
        var catalog = LocalizationCatalog.Load(root);
        Require(catalog.Resolve("same", "ID") == "一致" && catalog.ResolveStringTable("/Game/Text/S", "ID") == "一致"
            && catalog.Resolve("variant", "ID") == "原文" && catalog.ResolveStringTable("variant", "ID") == "不同"
            && catalog.ResolveStringTable("/GAME/TEXT/V.V", "ID") == "不同"
            && catalog.ResolveStringTable("variant", "id", "missing") == "missing",
            "String-table aliases keep their own translations when equal-sized localization namespaces differ");
        File.Delete(file);
    }

    private static void VerifyFunctionUnlocks(string dumperRoot)
    {
        var dumperPath = Path.Combine(dumperRoot, "data", "unlocks.jsonl");
        var legacyRoot = Path.Combine(dumperRoot, "legacy");
        Directory.CreateDirectory(Path.Combine(legacyRoot, "Blueprints/Character/Player"));
        Directory.CreateDirectory(Path.Combine(legacyRoot, "Blueprints/Weapon/Player"));
        var avatarDirectory = Directory.CreateDirectory(Path.Combine(legacyRoot, "DataTable/Avatar"));
        File.WriteAllText(Path.Combine(avatarDirectory.FullName, "AvatarDataTable.json"), """[{"Rows":{}}]""");
        var functionDirectory = Directory.CreateDirectory(Path.Combine(legacyRoot, "DataAssets/DataAssetSet/FunctionUnlock"));
        var legacyPath = Path.Combine(functionDirectory.FullName, "FunctionUnlockDataTable.json");
        Directory.CreateDirectory(Path.Combine(legacyRoot, "Maps"));
        File.Copy(Path.Combine(dumperRoot, "Maps/Worlds.json"), Path.Combine(legacyRoot, "Maps/Worlds.json"));

        void WriteDumper(IEnumerable<(string Name, object? Id)> rows) => File.WriteAllLines(dumperPath,
            rows.Select(row => JsonSerializer.Serialize(new { row = row.Name, values = new { ID = row.Id } }))
                .Prepend("""{"kind":"DataTable","object":"/Synthetic/FunctionUnlockDataTable.FunctionUnlockDataTable"}"""));

        void WriteLegacy(IEnumerable<(string Name, object? Id)> rows) => File.WriteAllText(legacyPath,
            JsonSerializer.Serialize(new[] { new { Rows = rows.ToDictionary(row => row.Name, row => new { ID = row.Id }) } }));

        void VerifyFormat(string root, string path, string format, Action<IEnumerable<(string Name, object? Id)>> write)
        {
            write([("Last", " Pending "), ("Middle", "None"), ("First", " pending "), ("Repeat", " Pending ")]);
            var assets = GameAssets.Load(root);
            Require(assets.SourceFormat == format && assets.FunctionIds.SequenceEqual(new[] { " Pending ", "None", " pending ", " Pending " }),
                format + " preserves function ID spelling, order, and repeated entries");
            Require(assets.FunctionActivationIds.SequenceEqual(new[] { " Pending ", " pending " }),
                format + " native notifications omit None and duplicate IDs without changing names or order");
            var duplicates = assets.Diagnostics.Where(message => message.Contains("share ID", StringComparison.Ordinal)).ToArray();
            Require(duplicates.Length == 1 && new[] { path, "'Last'", "'Repeat'" }
                .All(part => duplicates[0].Contains(part, StringComparison.Ordinal)), format + " identifies the exact duplicate without folding case");

            foreach (var (row, id) in new (string, object?)[] { ("Blank", " \t"), ("Null", null), ("Number", 123) })
            {
                write([(row, id)]);
                Reject(() => GameAssets.Load(root), $"{format} rejects a {row} function ID at load time",
                    path, $"'{row}'", "nonblank string ID");
            }
        }

        VerifyFormat(dumperRoot, dumperPath, "dumper-jsonl", WriteDumper);
        VerifyFormat(legacyRoot, legacyPath, "legacy-json", WriteLegacy);
        var entries = Enumerable.Range(0, ushort.MaxValue + 1).Select(index => ($"Row{index}", (object?)$"Id{index}"));
        WriteLegacy(entries.Take(ushort.MaxValue));
        Require(GameAssets.Load(legacyRoot).FunctionIds.Count == ushort.MaxValue, "Resource loader accepts a count of 65,535");
        WriteLegacy(entries);
        Reject(() => GameAssets.Load(legacyRoot), "Loader rejects 65,536 IDs before initialization", legacyPath, "65536", "65535");
    }

    public static void InspectActual(string directory)
    {
        var assets = GameAssets.Load(directory);
        Console.WriteLine($"Actual resources: format={assets.SourceFormat}, characters={assets.Characters.Count}, weapons={assets.Weapons.Count}, functions={assets.FunctionIds.Count}");
        Console.WriteLine($"Captured UI switch IDs: {string.Join(", ", assets.UiSwitchIds)}");
        Console.WriteLine($"Combat definitions: {assets.Combat.Effects.Count} effects, {assets.Combat.Abilities.Count} abilities, " +
            $"{assets.Combat.Effects.Values.Count(effect => effect.UnsupportedReason != null)} unsupported effects, {assets.Combat.Diagnostics.Count} data gaps");
        foreach (var key in assets.StartingRoster(MintServerConfiguration.DefaultPlayerCharacter))
        {
            var character = assets.Characters[key];
            Console.WriteLine($"{key}: id={character.CharacterId}, class={character.ReflectedClass}, abilities={character.Abilities.Count}, captured={character.AbilitiesCaptured}");
            foreach (var ability in character.Abilities)
                Console.WriteLine($"  input={ability.InputId}, ability={ability.Name}, action={ability.Action?.Kind.ToString() ?? "unavailable"}, section={ability.Action?.DefaultSection}");
        }
        Require(assets.Characters["player_090_elyms"].CharacterId == "1090", "Actual dump contains Elyms");
        Require(assets.Characters[MintServerConfiguration.DefaultPlayerCharacter].AbilitiesCaptured, "Actual dump has Mint ability configuration");
        Require(assets.Characters[MintServerConfiguration.DefaultPlayerCharacter].CharacterId == PlayerData.DefaultAvatarId
            && assets.FunctionActivationIds.Contains("Friend", StringComparer.Ordinal) && assets.UiSwitchIds.Contains(33),
            "Mint's default ID and the Friend function's captured enabled switch exist in actual resources");
        var inspectConfig = new MintServerConfiguration();
        var invPath = Path.Combine(directory, "InventoryCatalog.json");
        var invSha = File.Exists(invPath) ? JsonNode.Parse(File.ReadAllText(invPath))?["ModuleSha256"]?.GetValue<string>() : null;
        if (string.Equals(invSha, MintServerProtocolProfiles.Client165.ClientSha256, StringComparison.OrdinalIgnoreCase))
            inspectConfig.ProtocolProfile = MintServerProtocolProfiles.Client165.ClientVersion;
        using var world = new MintServerWorld(assets, inspectConfig, packetProjection: new PlayerPacketProjection());
        var connection = new MintServerConnection(
            new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
        var session = new MintServerSession(connection, world);
        session.Login("actual-resource-fixture");
        session.Join();
        PlayerInitializationSender.QueueActorItems(world, connection);
        var publicCount = assets.Characters.Values.Count(character => character.IsPublic);
        Require(publicCount == 27 && !assets.Characters["Player_056_bat"].IsPublic
            && !assets.Characters["Player_091_radio"].IsPublic && !assets.Characters["Player_1999_npc"].IsPublic,
            "Actual dump exposes 27 public playable characters and marks internal/NPC rows non-public");
        var expectedRoster = assets.StartingRoster(MintServerConfiguration.DefaultPlayerCharacter, true);
        var items = world.Player.GetActorItemsSnapshot();
        Require(items.Items.Count == expectedRoster.Count && items.Details.Count == expectedRoster.Count,
            $"Default actual session projects all {expectedRoster.Count} starting characters");
        using var native = new CharacterPageTests.NativeSchema();
        var details = native.Decode(world.ActorObject(connection.Controller).Rpcs.Single(rpc => rpc.Index == world.Profile.Rpc(MintServerRpc.ClientInventoryNotifyMessage)).Data, items.Inventory.Value);
        foreach (var item in items.Details)
        {
            CharacterPageTests.Verify(details.Single(record => record["ItemID"]!.GetValue<string>() == item.ItemId), item);
            Console.WriteLine($"Character page {item.ItemId}: {item.Skills.Count} active skills, {item.CitySkills.Count} city skills, {item.FashionDyes.Count} fashion records");
        }
        var mintSkills = assets.Cultivation.For("1019").Skills.Values.Where(skill => skill.Type == 2).ToArray();
        Require(items.Details.Single(item => item.ItemId == "1019").Skills.Select(skill => skill.Id).Order(StringComparer.Ordinal)
                .SequenceEqual(mintSkills.Select(skill => skill.Id).Order(StringComparer.Ordinal))
            && mintSkills.Any(skill => skill.Id == "GA_Mint019_Melee")
            && mintSkills.Any(skill => skill.Id == "GA_Mint019_Skill")
            && mintSkills.Any(skill => skill.Id == "GA_Mint019_UltraSkill"),
            "Actual character page uses the captured skill catalog, including separately captured evade identities");
        var state = world.ActorObject(items.State);
        var rpcs = state.Rpcs;
        IEnumerable<uint> expectedRpcs = new uint[]
            {
                world.Profile.Rpc(MintServerRpc.ClientPlayerProperties),
                world.Profile.Rpc(MintServerRpc.ClientDataLayer),
                world.Profile.Rpc(MintServerRpc.ClientSubmittedQuest),
                world.Profile.Rpc(MintServerRpc.ClientQuestInfo),
                world.Profile.Rpc(MintServerRpc.ClientSyncSwitches)
            }
            .Concat(Enumerable.Repeat(world.Profile.Rpc(MintServerRpc.ClientFunctionUnlock), assets.FunctionActivationIds.Count))
            .Append(world.Profile.Rpc(MintServerRpc.ClientInitialRpcsFinished));
        if (world.Profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var chRpc)
            && world.Profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var emojiRpc))
        {
            expectedRpcs = expectedRpcs.Concat([chRpc, emojiRpc]);
        }
        Require(rpcs.Select(rpc => rpc.Index).SequenceEqual(expectedRpcs),
            "Actual PlayerState initialization places the switch snapshot before Friend unlock events");
        var switchReader = rpcs.Single(rpc => rpc.Index == world.Profile.Rpc(MintServerRpc.ClientSyncSwitches)).Data.Reader();
        Require(switchReader.Bit() && switchReader.Read(16) == (ulong)assets.UiSwitchIds.Count,
            "Actual switch snapshot declares the captured entry count");
        var switches = Enumerable.Range(0, assets.UiSwitchIds.Count)
            .Select(_ => (Id: switchReader.U32(), State: switchReader.U32())).ToArray();
        Require(switchReader.Remaining == 0
            && switches.Select(value => checked((int)value.Id)).SequenceEqual(assets.UiSwitchIds)
            && switches.Single(value => value.Id == 33).State == 1,
            "Actual Friend switch 33 is enabled by the serialized current-client snapshot");
        ActualCharacterCultivationTests.Run(assets);
    }

    private static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidDataException(reason);
        Console.WriteLine("[PASS] " + reason);
    }
    private static void Reject(Action action, string reason, params string[] expectedMessageParts)
    {
        try { action(); }
        catch (InvalidDataException exception) when (expectedMessageParts.All(part => exception.Message.Contains(part, StringComparison.Ordinal)))
        {
            Console.WriteLine("[PASS] " + reason);
            return;
        }
        throw new InvalidDataException(reason);
    }
}
