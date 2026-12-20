using System.Net;
using System.Text.Json;
using MintServer.Command.Command;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.Util;

namespace MintServer.Tests;

internal static class ConsoleCommandTests
{
    public static void Run()
    {
        var manager = new CommandManager();
        var console = new ConsoleCommandSender(new Logger("CommandTests"));
        CommandArg Parse(string text, long? senderUid = null) => manager.Parse(text,
            senderUid == null ? console : new PlayerCommandSender(senderUid.Value, _ => { }, ["command.others"]));
        var count = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            count++;
        }

        var create = Parse(" /AcCoUnT CREATE '玩家甲' \"MiXeD 密码\" @10001 ");
        Check(create.Name == "account create" && create.TargetUid == 10001
            && create.Arguments.SequenceEqual(new[] { "玩家甲", "MiXeD 密码" }), "Only command names are case-folded");
        var quoted = Parse("/chat send gm \"@10002\" @10001");
        Check(quoted.TargetUid == 10001 && quoted.Arguments[1] == "@10002", "Quoted mentions remain message text");
        var escaped = Parse("/chat send gm \"他说\\\"你好\\\"\" @10001");
        Check(escaped.Arguments[1] == "他说\"你好\"", "Escaped quotes remain message text");
        Check(Parse("/tp -1.5 2 3 @10001").Arguments[0] == "-1.5", "Negative coordinates remain arguments");
        Check(Parse("/friend request 10002 @10001").TargetUid == 10001, "The target UID is the acting account");
        Check(Parse("/tp spawn", 10001).TargetUid == 10001, "In-game target defaults to the authenticated sender");
        Check(Parse("/tp spawn @10002", 10001).TargetUid == 10002, "An explicit in-game target overrides the default");
        Check(Parse("/chat send gm '@123'", 10001).Arguments[1] == "@123", "A quoted final mention is not consumed as an in-game target");
        Check(Parse("/friend list", 10001).TargetUid == 10001, "In-game social commands use the same default");
        Check(Parse("/help", 10001).TargetUid == null, "Global commands do not acquire an implicit target");
        Check(manager.Commands.ContainsKey("activity") && manager.Definitions.Any(row => row.Name == "activity signin")
            && Parse("/combat status @10001").TargetUid == 10001 && Parse("/activity status @10001").TargetUid == 10001,
            "Commands are discovered from the dedicated assembly and their attributed methods");
        Check(Parse("/h").Name == "help" && Parse("/exit").Name == "stop" && Parse("/shutdown").Name == "stop",
            "Aliases resolve to their registered command handler");
        var player = new PlayerCommandSender(10001, _ => { });
        foreach (var restricted in new[] { "/tp spawn @10002", "/account create Test password @10001", "/stop", "/status", "/bind-sdk hash @10001", "/combat start", "/give all", "/give gold 100" })
        {
            try { manager.Parse(restricted, player); throw new InvalidOperationException("Player permission check was bypassed"); }
            catch (ArgumentException) { count++; }
        }
        Check(manager.Parse("/where", player).TargetUid == 10001, "A player can select their own default target without cross-account permission");

        foreach (var line in new[] { "/tp spawn", "/where", "/friend list", "/account create A B", "/bind-sdk abcd",
            "/tp spawn @0", "/tp spawn @-1", "/tp spawn @9007199254740992", "/tp spawn @9_1234",
            "/tp spawn @abc", "/tp spawn '@10001'", "/tp @10001 spawn", "/tp spawn @10001 @10002",
            "/chat send gm @123 @10001", "/status @10001", "/stop @10001", "/help @10001", "/tp 1 2 @10001",
            "/friend list 10001", "/account create 'unfinished", "/unknown SecretPassword" })
        {
            try { Parse(line); throw new InvalidOperationException("Accepted invalid command: " + line); }
            catch (ArgumentException) { count++; }
        }
        try { Parse("/tp spawn", 0); throw new InvalidOperationException("Accepted unauthenticated game sender"); }
        catch (ArgumentException) { count++; }
        try { Parse("/tp spawn @invalid", 10001); throw new InvalidOperationException("Invalid explicit target fell back to self"); }
        catch (ArgumentException) { count++; }

        var help = manager.HelpText();
        foreach (var definition in manager.Definitions)
        {
            Check(help.Contains(definition.Usage, StringComparison.Ordinal)
                && help.Contains(definition.Description, StringComparison.Ordinal), "Help is complete for " + definition.Name);
        }
        Check(manager.HelpText(["friend"]).Contains("/friend block", StringComparison.Ordinal)
            && !manager.HelpText(["friend"]).Contains("/tp ", StringComparison.Ordinal), "Group help is scoped");
        Check(manager.HelpText(["tp"], inGame: true).Contains("[@UID]", StringComparison.Ordinal), "Game help shows an optional target");
        Check(manager.HelpText(["h"]).Contains("/help", StringComparison.Ordinal)
            && manager.HelpText(["exit"]).Contains("/stop", StringComparison.Ordinal), "Alias help uses the canonical handler");
        Check(ServerConsole.ContainsPassword("/'account' create A Secret @10001"), "Quoted account verbs also bypass terminal history");
        var longInput = new string('中', 120) + "🙂末尾";
        var view = ServerConsole.InputView(longInput, longInput.Length, 20);
        Check(view.Text.EndsWith("🙂末尾", StringComparison.Ordinal) && view.CursorColumns < 20,
            "Long Unicode commands scroll without losing the input or splitting a surrogate");
        var start = ServerConsole.InputView("abcdef" + new string('x', 100), 2, 12);
        Check(start.Text.StartsWith("abcdef", StringComparison.Ordinal) && start.CursorColumns == 2,
            "Moving to the start of a long line brings the cursor back into view");

        var logDir = Path.Combine(Path.GetTempPath(), "mintserver-log-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var logFile = ServerConsole.EnableFileLogging(logDir);
            Check(File.Exists(logFile) && ServerConsole.LogFilePath == logFile, "EnableFileLogging creates a log file in the target Logs folder");
            new Logger("LogTest").Info("hello-log-line");
            string content;
            using (var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                content = reader.ReadToEnd();
            Check(content.Contains("[LogTest] [INFO] hello-log-line", StringComparison.Ordinal) && !content.Contains('\u001b'),
                "Log file captures plain-text entries while open for concurrent reading");
        }
        finally
        {
            ServerConsole.CloseFileLogging();
            if (Directory.Exists(logDir)) Directory.Delete(logDir, recursive: true);
        }

        Check(Parse("/give all @10001").Arguments.SequenceEqual(["all"]), "/give all parses cleanly");
        Check(Parse("/give gold 100 @10001").Arguments.SequenceEqual(["gold", "100"]), "/give <id> <qty> parses cleanly");
        Check(Parse("/give Fashion_1003_1 @10001").Arguments.SequenceEqual(["Fashion_1003_1"]), "/give <id> defaults quantity to 1");
        VerifyGiveCommand(manager, console, Check);

        Console.WriteLine($"[RESULT] Console commands {count} checks passed; terminal and in-game parsing are distinct.");
    }

    private static void VerifyGiveCommand(CommandManager manager, ICommandSender console, Action<bool, string> check)
    {
        var tempDir = Directory.CreateTempSubdirectory("mintserver-give-");
        try
        {
            var dbPath = Path.Combine(tempDir.FullName, "give.sqlite3");
            var assetsDir = TestAssets.Create("InventoryCatalog.json", "CharacterAppearances.json", "GachaCatalog.json");
            var assets = GameAssets.Load(assetsDir);
            var config = new MintServerConfiguration
            {
                DatabaseEnabled = true,
                DatabasePath = dbPath,
                UnlockAllCharacters = false,
            };
            using var db = new MintServerDatabase(dbPath);
            var uid = db.CreatePasswordAccount("GiveTester", "pass-1234", 10001);
            using var world = new MintServerWorld(assets, config, db, packetProjection: new PlayerPacketProjection());
            world.Player.LoadAccount(db, uid);
            var conn = new MintServerConnection(new(1, 1, new(IPAddress.Loopback, 23456)), 100, 200, _ => { });
            using var session = new MintServerSession(conn, world);
            session.Login("give-tester");
            session.Join();
            world.ActorObject(world.Player.StateGuid).Layout.Set("role_id", (ulong)uid);
            world.Player.AcknowledgePossession(conn.Controller, world.Player.PawnGuid);

            string RunCmd(string text) => manager.Execute(manager.Parse(text, console), new(config, assets, db, [session]));

            // Invalid give invocations
            foreach (var bad in new[] { "/give all 10 @10001", "/give gold 0 @10001", "/give gold -5 @10001", "/give __no_such_item__ 1 @10001" })
            {
                try { RunCmd(bad); throw new InvalidOperationException("Accepted invalid give: " + bad); }
                catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { check(true, "Rejected " + bad); }
            }

            // Gold + ordinary item + cosmetic item + character
            var goldMsg = RunCmd("/give gold 500 @10001");
            check(goldMsg.Contains("gold x500", StringComparison.Ordinal)
                && world.Player.SavedData!.Inventory.Single(i => i.TemplateId == "gold").Quantity == 500,
                "/give gold persists currency");

            var ordinary = assets.Inventory.AllItems.First(i => i.Ordinary && i.MaxAmount >= 5);
            var ordMsg = RunCmd($"/give {ordinary.Id} 5 @10001");
            check(ordMsg.Contains(ordinary.Id, StringComparison.Ordinal)
                && world.Player.SavedData!.Inventory.Single(i => i.TemplateId == ordinary.Id).Quantity == 5,
                "/give ordinary item persists stack and queues sync");

            var cosmetic = assets.Inventory.AllItems.First(i => InventoryCatalog.IsCosmeticType(i.Type));
            RunCmd($"/give {cosmetic.Id} 1 @10001");
            var unlockedAfterOne = world.Player.SavedData!.Features[ItemGrantService.UnlockedAppearancesFeatureKey]
                .Deserialize<UnlockedAppearanceState>()!;
            check(unlockedAfterOne.Appearances.Contains(cosmetic.Id, StringComparer.OrdinalIgnoreCase),
                "/give cosmetic item records appearance unlock");

            var missingChar = assets.Characters.Values.FirstOrDefault(c => c.IsPublic
                && world.Player.SavedData!.Characters.All(owned => owned.Key != c.Key));
            if (missingChar != null)
            {
                RunCmd($"/give {missingChar.CharacterId} 1 @10001");
                check(world.Player.SavedData!.Characters.Any(c => c.Key == missingChar.Key),
                    "/give character unlocks missing playable character");
            }

            // Simulate a legacy save that owns a character but lost its captured default weapon link.
            var legacyWeaponCharacter = world.Player.SavedData!.Characters[0].Key;
            world.Player.Persistence!.Update(data =>
                data.Characters.Single(character => character.Key == legacyWeaponCharacter).WeaponId = null);

            // /give all grants everything and is idempotent on repeat
            var allMsg = RunCmd("/give all @10001");
            var saved = world.Player.SavedData!;
            var publicChars = assets.Characters.Values.Count(c => c.IsPublic);
            check(allMsg.Contains("已发放全部资源", StringComparison.Ordinal)
                && saved.Characters.Count(c => assets.Characters[c.Key].IsPublic) == publicChars,
                "/give all unlocks all public characters");
            check(saved.Inventory.Single(i => i.TemplateId == "gold").Quantity == ItemGrantService.GiveAllGoldTarget,
                "/give all tops up gold");
            check(saved.Inventory.Count >= assets.Inventory.AllItems.Count,
                "/give all grants all inventory catalog items");
            check(saved.Inventory.Count(i => i.Container == InventoryCatalog.Backpack && assets.Inventory.BelongsTo(i.TemplateId, "CONSUMABLE")) < 1000,
                "/give all leaves CONSUMABLE backpack container under its 1000 capacity limit");
            check(saved.Characters.Where(c => assets.Characters[c.Key].IsPublic && assets.WeaponFor(c.Key) != null).All(character =>
                    character.WeaponId is { } weaponId
                    && saved.Weapons.SingleOrDefault(weapon => weapon.InstanceId == weaponId) is { } weapon
                    && assets.WeaponFor(character.Key) == assets.Weapons[weapon.TemplateId]),
                "/give all repairs and grants every public character default weapon");
            check(assets.Equipment.All.All(def => saved.Inventory.Any(item =>
                    item.TemplateId == def.Id && item.Container == def.Container)),
                "/give all grants every captured air-curtain and fork definition");
            var food = assets.Inventory.AllItems.FirstOrDefault(item =>
                InventoryCatalog.IsFoodType(item.Type)
                || item.Id.StartsWith("food_", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(food.Id))
                check(saved.Inventory.Any(item => item.TemplateId == food.Id),
                    "/give all grants captured food or cooking items");
            var currency = assets.Inventory.AllItems.FirstOrDefault(item => InventoryCatalog.IsCurrencyType(item.Type));
            if (!string.IsNullOrEmpty(currency.Id))
                check(saved.Inventory.Any(item => item.TemplateId == currency.Id),
                    "/give all grants captured currency or exchange items");

            var unlockedAll = saved.Features[ItemGrantService.UnlockedAppearancesFeatureKey]
                .Deserialize<UnlockedAppearanceState>()!;
            check(assets.Appearance.AllAppearanceIds.All(id => unlockedAll.Appearances.Contains(id, StringComparer.OrdinalIgnoreCase)),
                "/give all unlocks all character and other appearances");
            check(assets.AvatarIds.Where(a => !string.IsNullOrWhiteSpace(a) && a != "None")
                .All(a => unlockedAll.Avatars.Contains(a, StringComparer.OrdinalIgnoreCase)),
                "/give all unlocks all avatars");

            var repeatMsg = RunCmd("/give all @10001");
            check(repeatMsg.Contains("角色 +0，普通背包物品 +0，其他物品/券/外观物品 +0，装备/武器配件 +0，时装/饰品/载具及滑翔皮肤解锁 +0，头像 +0，骰子皮肤 +0，金币补满=否", StringComparison.Ordinal),
                "/give all is idempotent when invoked twice");
        }
        finally { tempDir.Delete(true); }
    }
}
