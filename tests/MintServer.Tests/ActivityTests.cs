using System.Data;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MintServer.Command.Command;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.Util;

namespace MintServer.Tests;

internal static class ActivityTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 21, 19, 59, 59, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("mintserver-activities-").FullName;
        public string Path => System.IO.Path.Combine(Root, "players.sqlite3");
        public MintServerDatabase Database { get; }
        public GameAssets Assets { get; } = GameAssets.Load(TestAssets.Directory);
        public ActivityCatalog Catalog { get; } = new(Rules(), TestAssets.InventoryFixture(["token", "overflow"]));
        public Clock Clock { get; } = new();
        public PlayerPersistence Player { get; private set; }
        public ActivityService Service { get; private set; }
        public long Account { get; }

        public Fixture()
        {
            Database = new(Path);
            Account = Database.EnsureSandboxAccount("activities");
            Player = new(Database, Assets, Account, "player_033_adler");
            Service = new(Player, Catalog, Clock);
        }

        public void Reconnect()
        {
            Player = new(Database, Assets, Account, "player_033_adler");
            Service = new(Player, Catalog, Clock);
        }

        public long Quantity(string id = "token") => Player.Snapshot.Inventory.Where(row => row.TemplateId == id).Sum(row => row.Quantity);
        public string Saved() => JsonSerializer.Serialize(Database.LoadPlayer(Account));
        public void Sql(string sql)
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        public void Dispose()
        {
            Database.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    public static void Run()
    {
        var count = 0;
        void Check(string name, Action<Fixture> test)
        {
            using var fixture = new Fixture();
            test(fixture);
            Console.WriteLine("[PASS] Activities " + name);
            count++;
        }

        Check("sign-in is durable, rotates rewards and cannot replay after clock rollback", f =>
        {
            Require(f.Service.SignIn() == ActivityResult.Applied && f.Quantity() == 2);
            var saved = f.Saved();
            Require(f.Service.SignIn() == ActivityResult.AlreadyApplied && f.Saved() == saved);
            f.Reconnect();
            Require(f.Service.SignIn() == ActivityResult.AlreadyApplied && f.Quantity() == 2);
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            Require(!f.Service.Status().SignedIn && f.Service.SignIn() == ActivityResult.Applied && f.Quantity() == 5);
            f.Clock.Now = f.Clock.Now.AddDays(-3);
            Require(f.Service.SignIn() == ActivityResult.AlreadyApplied && f.Quantity() == 5);
            f.Clock.Now = new(2026, 11, 22, 20, 0, 0, TimeSpan.Zero);
            Require(f.Service.SignIn() == ActivityResult.Applied && f.Quantity() == 7);
        });

        Check("daily reset and Monday weekly reset have independent progress and claim periods", f =>
        {
            f.Service.SignIn();
            var first = f.Service.Status();
            Require(first.Commissions.Single(row => row.Id == "daily-login").Progress == 1);
            Reject<InvalidOperationException>(() => f.Service.ClaimCommission("daily-fight", first.DailyPeriod));
            Require(f.Service.ClaimCommission("daily-login", first.DailyPeriod) == ActivityResult.Applied);
            Require(f.Service.ClaimCommission("daily-login", first.DailyPeriod) == ActivityResult.AlreadyApplied);
            f.Service.RecordEvent("fight-1", "fight", 1);
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            var sunday = f.Service.Status();
            Require(sunday.DailyPeriod == first.DailyPeriod + 1 && sunday.WeeklyPeriod == first.WeeklyPeriod);
            Require(sunday.Commissions.Single(row => row.Id == "daily-fight").Progress == 0
                && sunday.Commissions.Single(row => row.Id == "weekly-fight").Progress == 1);
            Reject<InvalidOperationException>(() => f.Service.ClaimCommission("daily-login", first.DailyPeriod));
            f.Service.SignIn();
            Require(f.Service.ClaimCommission("weekly-signin", sunday.WeeklyPeriod) == ActivityResult.Applied);
            f.Clock.Now = new(2026, 11, 22, 19, 59, 59, TimeSpan.Zero);
            Require(f.Service.Status().WeeklyPeriod == first.WeeklyPeriod);
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            var monday = f.Service.Status();
            Require(monday.WeeklyPeriod == first.WeeklyPeriod + 7
                && monday.Commissions.Single(row => row.Id == "weekly-signin").Progress == 0);
        });

        Check("idle ticks do not save and online day rollover awards exactly one login event", f =>
        {
            f.Service.Status();
            var saved = f.Saved();
            f.Service.Tick(); f.Service.Tick();
            Require(f.Saved() == saved);
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            f.Service.Tick();
            var progress = f.Service.Status();
            Require(progress.Commissions.Single(row => row.Id == "daily-login").Progress == 1);
            saved = f.Saved();
            f.Reconnect(); f.Service.Status();
            Require(f.Saved() == saved);
        });

        Check("stamina preserves fractional recovery, discards time at cap and rejects duplicate debits", f =>
        {
            Require(f.Service.Status().Stamina == 10);
            f.Clock.Now = f.Clock.Now.AddDays(2);
            Require(f.Service.CompleteStaminaAction("run", "battle-1") == ActivityResult.Applied);
            Require(f.Service.Status().Stamina == 6 && f.Quantity() == 1);
            Require(f.Service.CompleteStaminaAction("run", "battle-1") == ActivityResult.AlreadyApplied);
            Reject<InvalidOperationException>(() => f.Service.CompleteStaminaAction("other", "battle-1"));
            f.Clock.Now = f.Clock.Now.AddSeconds(59);
            Require(f.Service.Status().Stamina == 6);
            f.Reconnect();
            f.Clock.Now = f.Clock.Now.AddSeconds(1);
            Require(f.Service.Status().Stamina == 7);
            f.Clock.Now = f.Clock.Now.AddSeconds(30);
            f.Service.CompleteStaminaAction("run", "battle-2");
            Require(f.Service.Status().Stamina == 3);
            var saved = f.Saved();
            Reject<InvalidOperationException>(() => f.Service.CompleteStaminaAction("run", "battle-3"));
            Require(f.Saved() == saved);
            f.Clock.Now = f.Clock.Now.AddSeconds(30);
            Require(f.Service.Status().Stamina == 4);
            f.Clock.Now = f.Clock.Now.AddSeconds(360);
            Require(f.Service.Status().Stamina == 10);
            f.Clock.Now = f.Clock.Now.AddDays(30);
            f.Service.CompleteStaminaAction("run", "battle-3");
            Require(f.Service.Status().Stamina == 6);
        });

        Check("action settlement grants, spends and advances commissions in one operation", f =>
        {
            var before = f.Service.Status();
            f.Service.CompleteStaminaAction("run", "settlement");
            var after = f.Service.Status();
            Require(after.Commissions.Single(row => row.Id == "daily-spend").Progress == 4 && after.Stamina == 6 && f.Quantity() == 1);
            f.Service.ClaimCommission("daily-spend", before.DailyPeriod);
            Require(f.Quantity() == 6);
            f.Reconnect();
            Require(f.Service.CompleteStaminaAction("run", "settlement") == ActivityResult.AlreadyApplied
                && f.Service.ClaimCommission("daily-spend", before.DailyPeriod) == ActivityResult.AlreadyApplied);
        });

        Check("trusted events deduplicate across reconnect and activity milestones require active windows", f =>
        {
            Reject<InvalidOperationException>(() => f.Service.ClaimActivity("campaign", "two"));
            Require(f.Service.RecordEvent("encounter-1", "fight", 1) == ActivityResult.Applied);
            Require(f.Service.RecordEvent("encounter-1", "fight", 1) == ActivityResult.AlreadyApplied);
            Reject<InvalidOperationException>(() => f.Service.RecordEvent("encounter-1", "fight", 2));
            f.Reconnect();
            Require(f.Service.RecordEvent("encounter-1", "fight", 1) == ActivityResult.AlreadyApplied);
            f.Service.RecordEvent("encounter-2", "fight", 1);
            Require(f.Service.ClaimActivity("campaign", "two") == ActivityResult.Applied && f.Quantity() == 10);
            Require(f.Service.ClaimActivity("campaign", "two") == ActivityResult.AlreadyApplied);
            f.Service.RecordEvent("large", "fight", long.MaxValue);
            Require(f.Service.Status().Activities.Single().Progress == 5);
            f.Clock.Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            Reject<InvalidOperationException>(() => f.Service.ClaimActivity("campaign", "five"));
            var other = f.Database.EnsureSandboxAccount("before-campaign");
            var clock = new Clock { Now = new(2026, 10, 31, 0, 0, 0, TimeSpan.Zero) };
            var service = new ActivityService(new(f.Database, f.Assets, other, "player_033_adler"), f.Catalog, clock);
            service.RecordEvent("early", "fight", 5);
            Require(service.Status().Activities.Single().Progress == 0);
            Reject<InvalidOperationException>(() => service.ClaimActivity("campaign", "two"));
        });

        Check("mail supports read, single/all claims and permanent delivery deduplication", f =>
        {
            Require(f.Service.DeliverMail("gift", "mail-1") == ActivityResult.Applied);
            Require(f.Service.DeliverMail("gift", "mail-1") == ActivityResult.AlreadyApplied);
            Reject<InvalidOperationException>(() => f.Service.DeliverMail("info", "mail-1"));
            Reject<InvalidOperationException>(() => f.Service.DeleteMail("mail-1"));
            Require(f.Service.ReadMail("mail-1") == ActivityResult.Applied && f.Service.Status().Mail.Single().Read);
            Require(f.Service.ClaimMail("mail-1") == ActivityResult.Applied && f.Quantity() == 11);
            f.Service.DeleteMail("mail-1");
            f.Reconnect();
            Require(f.Service.DeliverMail("gift", "mail-1") == ActivityResult.AlreadyApplied);
            Require(f.Service.ClaimMail("mail-1") == ActivityResult.AlreadyApplied && f.Service.Status().Mail.Count == 0);
            f.Service.DeliverMail("gift", "mail-2"); f.Service.DeliverMail("gift", "mail-3");
            Require(f.Service.ClaimAllMail() == ActivityResult.Applied && f.Quantity() == 33);
            Require(f.Service.ClaimAllMail() == ActivityResult.NothingToClaim && f.Quantity() == 33);
            f.Service.DeliverMail("info", "info");
            Require(f.Service.DeleteMail("info") == ActivityResult.Applied);
            Reject<InvalidOperationException>(() => f.Service.ClaimMail("info"));
        });

        Check("mail expires at the exact boundary and snapshots its original attachments", f =>
        {
            f.Service.DeliverMail("gift", "mail");
            var changed = Rules(99);
            var reconfigured = new ActivityService(f.Player, new(changed, f.Catalog.Inventory), f.Clock);
            Require(reconfigured.Status().Mail.Single().Rewards.Single().Quantity == 11);
            f.Clock.Now = f.Clock.Now.AddSeconds(3600);
            Reject<InvalidOperationException>(() => f.Service.ClaimMail("mail"));
            Require(f.Service.ClaimAllMail() == ActivityResult.NothingToClaim && f.Quantity() == 0);
            Require(f.Service.DeleteMail("mail") == ActivityResult.Applied);
        });

        Check("database failure rolls back attachments, receipts, progress and stamina together", f =>
        {
            f.Service.Status();
            var saved = f.Saved();
            f.Sql("CREATE TRIGGER reject_activity BEFORE INSERT ON player_features WHEN NEW.feature_key='activities.v1' BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
            Reject<SqliteException>(() => f.Service.CompleteStaminaAction("run", "retry"));
            Require(f.Saved() == saved && f.Quantity() == 0 && f.Service.Status().Stamina == 10);
            f.Sql("DROP TRIGGER reject_activity");
            Require(f.Service.CompleteStaminaAction("run", "retry") == ActivityResult.Applied && f.Quantity() == 1);
            f.Service.DeliverMail("gift", "batch-1"); f.Service.DeliverMail("gift", "batch-2");
            saved = f.Saved();
            f.Sql("CREATE TRIGGER reject_inventory BEFORE INSERT ON inventory BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
            Reject<SqliteException>(() => f.Service.ClaimAllMail());
            Require(f.Saved() == saved && f.Service.Status().Mail.All(row => !row.Claimed));
            f.Sql("DROP TRIGGER reject_inventory");
            Require(f.Service.ClaimAllMail() == ActivityResult.Applied && f.Quantity() == 23);
        });

        Check("overflow rolls back the whole reward and leaves it retryable", f =>
        {
            f.Player.SetInventoryQuantity("backpack", "overflow", long.MaxValue);
            f.Service.DeliverMail("gift", "a-good");
            f.Service.DeliverMail("overflow", "z-bad");
            var saved = f.Saved();
            Reject<OverflowException>(() => f.Service.ClaimAllMail());
            Require(f.Saved() == saved && f.Quantity() == 0 && f.Service.Status().Mail.All(row => !row.Claimed));
            f.Player.SetInventoryQuantity("backpack", "overflow", long.MaxValue - 1);
            f.Service.ClaimAllMail();
            Require(f.Quantity() == 12 && f.Quantity("overflow") == long.MaxValue);
        });

        Check("stale writers, cross-thread access and separate accounts cannot duplicate rewards", f =>
        {
            var stale = new PlayerPersistence(f.Database, f.Assets, f.Account, "player_033_adler");
            var otherService = new ActivityService(stale, f.Catalog, f.Clock);
            f.Service.SignIn();
            Reject<DBConcurrencyException>(() => otherService.SignIn());
            var other = f.Database.EnsureSandboxAccount("other");
            var otherPlayer = new PlayerPersistence(f.Database, f.Assets, other, "player_033_adler");
            Require(new ActivityService(otherPlayer, f.Catalog, f.Clock).SignIn() == ActivityResult.Applied);
            Require(f.Quantity() == 2 && otherPlayer.Snapshot.Inventory.Single().Quantity == 2);
            Require(Task.Run(() =>
            {
                try { f.Service.SignIn(); return false; }
                catch (InvalidOperationException) { return true; }
            }).GetAwaiter().GetResult());
        });

        Check("malformed saves and calendar changes fail closed, unknown state fields survive", f =>
        {
            f.Service.SignIn();
            var state = f.Player.Snapshot.Features[ActivityService.FeatureKey].Deserialize<ActivityState>()!;
            state.AdditionalData = new() { ["future"] = JsonSerializer.SerializeToElement(42) };
            f.Player.SetFeature(ActivityService.FeatureKey, JsonSerializer.SerializeToElement(state));
            f.Service.DeliverMail("gift", "new");
            Require(f.Player.Snapshot.Features[ActivityService.FeatureKey].GetProperty("future").GetInt32() == 42);
            var differentCalendar = new ActivityRules { Enabled = true, UtcOffsetMinutes = 0, StaminaCapacity = 10 };
            Reject<InvalidDataException>(() => new ActivityService(f.Player, new(differentCalendar), f.Clock).Status());
            state.Version = 2;
            f.Player.SetFeature(ActivityService.FeatureKey, JsonSerializer.SerializeToElement(state));
            Reject<InvalidDataException>(() => f.Service.SignIn());
            state.Version = 1;
            var incomplete = JsonSerializer.SerializeToNode(state)!.AsObject();
            incomplete.Remove("Receipts");
            f.Player.SetFeature(ActivityService.FeatureKey, JsonSerializer.SerializeToElement(incomplete));
            Reject<InvalidDataException>(() => f.Service.SignIn());
        });

        Check("catalogs reject ambiguous IDs, invalid quantities and malformed configuration", f =>
        {
            Reject<InvalidDataException>(() => new ActivityCatalog(new() { Enabled = true, SignInRewards = [[new("token", 0)]] }));
            Reject<InvalidDataException>(() => new ActivityCatalog(new() { Commissions = [new("same", "daily", "x", 1, []), new("same", "weekly", "x", 1, [])] }));
            Reject<InvalidDataException>(() => new ActivityCatalog(new() { StaminaActions = [new("run", -1, [])] }));
            Reject<InvalidDataException>(() => f.Service.RecordEvent("bad:id", "fight", 1));
            Reject<InvalidDataException>(() => f.Service.RecordEvent("good", "fight", 0));
            var path = System.IO.Path.Combine(f.Root, "Activities.json");
            File.WriteAllText(path, "{\"Enabeld\":true}");
            Reject<InvalidDataException>(() => ActivityCatalog.Load(path));
            Require(!ActivityCatalog.Load(path + ".missing").Enabled);
        });

        Check("capacity and stack limits roll back combined grants", f =>
        {
            var inventory = TestAssets.InventoryFixture(["token", "overflow"], capacity: 1, maxAmount: 11);
            var service = new ActivityService(f.Player, new(new()
            {
                Enabled = true, SignInRewards = [[new("token", 11, "CONSUMABLE")]],
                MailTemplates = [new("full-stack", "Gift", "Body", 3600, [new("token", 1)]),
                    new("full-container", "Gift", "Body", 3600, [new("overflow", 1)])]
            }, inventory), f.Clock);
            service.SignIn();
            var originalId = f.Player.Snapshot.Inventory.Single().InstanceId;
            service.DeliverMail("full-stack", "first");
            service.DeliverMail("full-container", "second");
            var saved = f.Saved();
            Reject<InvalidDataException>(() => service.ClaimMail("first"));
            Reject<InvalidDataException>(() => service.ClaimMail("second"));
            Require(f.Saved() == saved && f.Quantity() == 11);
            f.Player.SetInventoryQuantity("backpack", "token", 10);
            Require(service.ClaimMail("first") == ActivityResult.Applied);
            Require(f.Player.Snapshot.Inventory.Single() is { Quantity: 11 } item && item.InstanceId == originalId);
        });

        Check("recipes use real rows, charge unlocked materials, roll back and survive replay", f =>
        {
            const string source = "SkillUpMaterial_01_lv1";
            const string result = "SkillUpMaterial_01_lv2";
            var inventory = InventoryCatalog.Load(TestAssets.Create("InventoryCatalog.json"));
            var recipes = new InventoryRecipeService(f.Player, inventory);
            using var legacy = JsonDocument.Parse("""
                {"old":{"Decompose":false,"ItemId":"SkillUpMaterial_01_lv2","Batches":2}}
                """);
            f.Player.SetFeature(InventoryRecipeService.FeatureKey, legacy.RootElement);
            f.Player.Update(data =>
            {
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = source, Quantity = 5, Locked = true });
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = source, Quantity = 2 });
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = source, Quantity = 4 });
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = "Gold", Quantity = 200 });
            });
            var original = f.Saved();
            Require(!recipes.Execute(false, result, 2, "old"));
            Reject<InvalidOperationException>(() => recipes.Grant(result, 2, "old"));
            Reject<InvalidDataException>(() => recipes.Execute(false, source, 1, "base-row"));
            Reject<InvalidDataException>(() => recipes.Execute(false, result, 3, "locked"));
            Require(f.Saved() == original);
            f.Sql("CREATE TRIGGER reject_recipe BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture'); END;");
            Reject<SqliteException>(() => recipes.Execute(false, result, 2, "compose"));
            Require(f.Saved() == original);
            f.Sql("DROP TRIGGER reject_recipe");
            Require(recipes.Execute(false, result, 2, "compose"));
            Require(f.Quantity(source) == 5 && f.Quantity(result) == 2 && f.Quantity("Gold") == 0);
            f.Reconnect();
            recipes = new(f.Player, inventory);
            var composed = f.Saved();
            Require(!recipes.Execute(false, result, 2, "compose") && f.Saved() == composed);
            Reject<InvalidOperationException>(() => recipes.Execute(true, result, 1, "compose"));
            Require(recipes.Execute(true, result, 2, "decompose"));
            Require(f.Quantity(source) == 11 && f.Quantity(result) == 0 && f.Quantity("Gold") == 0);
        });

        Check("login and command dispatch reach the same durable world-owned service", f =>
        {
            var assetsPath = TestAssets.Create("InventoryCatalog.json");
            var rules = Rules(token: "SkillUpMaterial_01_lv1", overflow: "SkillUpMaterial_01_lv2");
            File.WriteAllText(System.IO.Path.Combine(assetsPath, "Activities.json"), JsonSerializer.Serialize(rules));
            var assets = GameAssets.Load(assetsPath);
            var config = new MintServerConfiguration { ProtocolProfile = "current", PlayerCharacter = "player_033_adler" };
            using var world = new MintServerWorld(assets, config, packetProjection: new MintServer.GameServer.Server.Packet.Send.Player.PlayerPacketProjection());
            world.Player.LoadAccount(f.Database, f.Account);
            var connection = new MintServerConnection(new(1, 2, new IPEndPoint(IPAddress.Loopback, 12450)), 100, 200, _ => { });
            using var session = new MintServerSession(connection, world);
            session.Login("activities-fixture");
            session.Join();
            var context = new CommandContext(config, assets, f.Database, [session]);
            var manager = new CommandManager();
            var console = new ConsoleCommandSender(new Logger("ActivityTests"));
            var player = new PlayerCommandSender(f.Account, _ => { });
            manager.Execute(manager.Parse($"/activity signin @{f.Account}", console), context);
            manager.Execute(manager.Parse($"/activity settle run result-1 @{f.Account}", console), context);
            manager.Execute(manager.Parse($"/activity mail-send gift delivery-1 @{f.Account}", console), context);
            manager.Execute(manager.Parse("/activity mail-all", player), context);
            Require(f.Database.LoadPlayer(f.Account)!.Inventory.Single().Quantity == 14);
            Require(world.Player.Activities!.Status().Stamina == 6);
            foreach (var text in new[] { "/activity event forged fight 1", "/activity settle run forged", "/activity mail-send gift forged",
                         "/activity signin @99999", "/inventory grant gold 100 forged" })
                Reject<ArgumentException>(() => manager.Parse(text, player));
        });
        Console.WriteLine($"Activity and reward regression: {count} scenarios passed.");
    }

    private static ActivityRules Rules(long mailReward = 11, string token = "token", string overflow = "overflow") => new()
    {
        Enabled = true, StaminaCapacity = 10, StaminaRecoverySeconds = 60,
        SignInRewards = [[new(token, 2)], [new(token, 3)]],
        Commissions = [new("daily-login", "daily", "login", 1, [new(token, 1)]),
            new("daily-fight", "daily", "fight", 2, [new(token, 5)]),
            new("daily-spend", "daily", "stamina.spend", 4, [new(token, 5)]),
            new("weekly-signin", "weekly", "signin", 2, [new(token, 7)]),
            new("weekly-fight", "weekly", "fight", 2, [new(token, 7)])],
        Activities = [new("campaign", new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), "fight",
            [new("two", 2, [new(token, 10)]), new("five", 5, [new(token, 20)])])],
        StaminaActions = [new("run", 4, [new(token, 1)]), new("other", 4, [])],
        MailTemplates = [new("gift", "Gift", "Body", 3600, [new(token, mailReward)]), new("info", "Info", "Body", 3600, []),
            new("overflow", "Overflow", "Body", 3600, [new(token, 1), new(overflow, 1)])]
    };

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Activity regression assertion failed.");
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
