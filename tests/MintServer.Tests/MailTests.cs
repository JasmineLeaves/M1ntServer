using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Activities;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;

namespace MintServer.Tests;

internal static class MailTests
{
    private const string Material = "SkillUpMaterial_01_lv1";
    private const string Ingredient = "food_material_0001";

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("mintserver-mail-").FullName;
        public string DatabasePath => Path.Combine(Root, "players.sqlite3");
        public MintServerDatabase Database { get; }
        public long Account { get; }
        public string AssetsPath { get; }
        public GameAssets Assets { get; }
        public MintServerSession Session { get; private set; }
        public MintServerWorld World => Session.World;
        public ActivityService Service => World.Player.Activities ?? throw new InvalidOperationException("Missing fixture mail.");
        public Fixture()
        {
            AssetsPath = TestAssets.Create("InventoryCatalog.json");
            File.WriteAllText(Path.Combine(AssetsPath, "Activities.json"), JsonSerializer.Serialize(Rules()));
            Assets = GameAssets.Load(AssetsPath);
            Database = new(DatabasePath);
            Account = Database.EnsureSandboxAccount("mail-fixture");
            Session = Open();
        }
        private MintServerSession Open()
        {
            var world = new MintServerWorld(Assets, new MintServerConfiguration { PlayerCharacter = "player_033_adler" }, packetProjection: new PlayerPacketProjection());
            world.Player.LoadAccount(Database, Account);
            var connection = new MintServerConnection(new(1, 2, new(IPAddress.Loopback, 12345)), 100, 200, _ => { });
            var session = new MintServerSession(connection, world);
            session.Login("fixture"); session.Join();
            world.Player.AcknowledgePossession(connection.Controller, world.Player.PawnGuid);
            return session;
        }
        public void Reconnect() { Session.Dispose(); Session = Open(); }
        public void Dispatch(int op, BitBuffer? payload = null, NetworkGuid? actor = null)
        {
            RpcDispatcher.Dispatch(Session, actor ?? World.Player.StateGuid, World.Actors[World.Player.StateGuid].Archetype,
                World.Profile.Rpc(MintServerRpc.ServerMailRPC), (payload ?? Vector(op)).Reader());
        }
        public long Quantity() => World.Player.SavedData!.Inventory.Sum(item => item.Quantity);
        public string Saved() => JsonSerializer.Serialize(Database.LoadPlayer(Account));
        public void Sql(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
        }
        public void Dispose() { Session.Dispose(); Database.Dispose(); Directory.Delete(Root, recursive: true); }
    }

    public static void Run()
    {
        var count = 0;
        void Check(string name, Action<Fixture> test)
        {
            using var fixture = new Fixture(); test(fixture); count++; Console.WriteLine("[PASS] Mail " + name);
        }
        Check("independent reflected RPC vectors cover every observed UI operation", unused =>
        {
            for (var op = 2; op <= 8; op++)
            {
                var value = MailWire.Read(Vector(op).Reader());
                Require((int)value.Operation == op && value.Id == (op <= 6 ? "mail-1" : null));
            }
            var profile = MintServerProtocolProfiles.CurrentClient;
            var serverMailRpc = profile.Rpc(MintServerRpc.ServerMailRPC);
            Require(serverMailRpc == 696 && profile.TryServerRpc("PlayerState", serverMailRpc, out var rpc)
                && rpc == MintServerRpc.ServerMailRPC);
            Require(profile.Rpc(MintServerRpc.ClientMailRPC) == 334
                && !profile.TryServerRpc("PlayerControllerBase", serverMailRpc, out _));
        });
        Check("trailing, truncated, wrong-owner and malformed wrappers cannot commit rewards", f =>
        {
            f.Service.DeliverMail("gift", "mail-1"); var saved = f.Saved();
            f.Dispatch(6, actor: f.Session.Connection.Controller);
            var valid = Vector(6); var extra = new BitWriter(); extra.Bits(valid); extra.Bit(true); f.Dispatch(6, extra.Buffer);
            f.Dispatch(6, new(valid.Data, valid.Length - 1));
            var missing = new BitWriter(); missing.Bit(false); f.Dispatch(6, missing.Buffer);
            var two = new BitWriter(); two.Bit(true); two.Write(16, 2); f.Dispatch(6, two.Buffer);
            var wrongType = valid.Data.ToArray(); wrongType[2] ^= 0x02; f.Dispatch(6, new(wrongType, valid.Length));
            var readIndex = valid.Data.ToArray(); readIndex[17] ^= 0x01; f.Dispatch(6, new(readIndex, valid.Length));
            Require(f.Saved() == saved && f.Quantity() == 0);
        });
        Check("single/all claims persist before sync, reconnect and retry cannot duplicate", f =>
        {
            f.Service.DeliverMail("gift", "mail-1"); f.Dispatch(5);
            Require(f.World.Mail.Snapshot.Single().Read && f.Quantity() == 0);
            f.Dispatch(6); Require(f.Quantity() == 11 && f.World.Mail.Snapshot.Single().Claimed);
            var saved = f.Saved(); f.Dispatch(6); Require(f.Saved() == saved);
            f.Reconnect(); f.Dispatch(6); Require(f.Quantity() == 11);
            f.Service.DeliverMail("gift", "mail-2"); f.Service.DeliverMail("gift", "mail-3");
            f.Dispatch(7); Require(f.Quantity() == 33 && f.World.Mail.Snapshot.All(mail => mail.Claimed));
            saved = f.Saved(); f.Dispatch(7); Require(f.Saved() == saved);
            f.Dispatch(2); f.Reconnect(); Require(f.Service.DeliverMail("gift", "mail-1") == ActivityResult.AlreadyApplied);
            Require(f.Service.MailSnapshot().All(mail => mail.Id != "mail-1") && f.Quantity() == 33);
        });
        Check("star bypasses expiry, unstar renews lifetime, batch delete preserves unread and attachments", f =>
        {
            var clock = new Clock(); var player = new PlayerPersistence(f.Database, f.Assets, f.Account, "player_033_adler");
            var service = new ActivityService(player, new(Rules(), f.Assets.Inventory), clock);
            service.DeliverMail("gift", "mail-1"); service.StarMail("mail-1", true);
            clock.Now = clock.Now.AddHours(2); Require(service.MailSnapshot().Single().Starred);
            Reject<InvalidOperationException>(() => service.DeleteMail("mail-1"));
            service.StarMail("mail-1", false); Require(service.MailSnapshot().Single().ExpiresUtc > clock.Now.ToUnixTimeSeconds());
            service.ReadMail("mail-1"); service.DeleteReadMail(); Require(service.MailSnapshot().Count == 1);
            service.ClaimMail("mail-1"); service.DeleteReadMail(); Require(service.MailSnapshot().Count == 0);
            service.DeliverMail("info", "info"); service.DeleteReadMail(); Require(service.MailSnapshot().Count == 1);
            service.ReadMail("info"); service.DeleteReadMail(); Require(service.MailSnapshot().Count == 0);
            service.DeliverMail("gift", "expired"); clock.Now = clock.Now.AddHours(1);
            service.Tick();
            Reject<InvalidOperationException>(() => service.ClaimMail("expired")); Require(service.MailSnapshot().Count == 0);
            clock.Now = clock.Now.AddHours(-1);
            Reject<InvalidOperationException>(() => service.ClaimMail("expired")); Require(service.MailSnapshot().Count == 0);
        });
        Check("SQLite failure rolls back the entire batch and publishes no success state", f =>
        {
            f.Service.DeliverMail("gift", "mail-1"); f.Service.DeliverMail("gift", "mail-2"); f.World.Mail.Refresh();
            var saved = f.Saved(); var rpcs = f.World.ActorObject(f.Session.Connection.Controller).Rpcs.Count;
            f.Sql("CREATE TRIGGER reject_mail BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'fixture'); END;");
            f.Dispatch(7); Require(f.Saved() == saved && f.Quantity() == 0 && f.World.Mail.Snapshot.All(mail => !mail.Claimed));
            Require(f.World.ActorObject(f.Session.Connection.Controller).Rpcs.Count == rpcs);
            f.Sql("DROP TRIGGER reject_mail;"); f.Dispatch(7); Require(f.Quantity() == 22);
        });
        Check("authenticated coalesced SDK snapshot keeps map and complete 19-column mail together", f =>
        {
            var delivery = new GameSdkMapDelivery(); f.World.AttachMapDelivery(delivery);
            using var subscription = delivery.Bind("fixture", IPAddress.Loopback);
            f.Service.DeliverMail("gift", "mail-1"); f.World.Mail.Refresh(); f.World.Maps.Tick();
            Require(subscription.Reader.TryRead(out var snapshot) && snapshot.Mail.Single().Title == "邮件标题");
            f.Dispatch(3); f.World.Maps.Tick(); Require(subscription.Reader.TryRead(out snapshot) && snapshot.Mail.Single().Starred);
            if (snapshot == null) throw new InvalidOperationException("Missing SDK snapshot.");
            var mail = snapshot.Mail.Single();
            var archive = MapRecordArchive.Build(12345, ["point"], ["fog"], [new(mail.Id, mail.Title, mail.Subtitle, mail.Body,
                mail.Sender, mail.Attachments, mail.SentUtc, mail.ExpiresUtc, mail.Starred, mail.Read, mail.Claimed)]);
            var rows = Records(archive);
            Require(rows["TeleportRecord"].Single()[0].Equals("point") && rows["MiniMapFogRecord"].Single()[0].Equals("fog"));
            var row = rows["MailRecord"].Single();
            Require(row.Length == 19 && row[0].Equals("mail-1") && row[3].Equals("邮件标题") && row[5].Equals("中文正文")
                && row[7].Equals("邮件测试") && row[8].Equals(Material + ",11") && row[10].Equals(mail.SentUtc)
                && row[11].Equals(mail.ExpiresUtc) && row[12].Equals(32) && row[13].Equals(1) && row[16].Equals(2));
            var mutable = new List<GameMailRecord> { mail };
            delivery.Publish("fixture", IPAddress.Loopback, snapshot with { Mail = mutable }); mutable.Clear();
            Require(subscription.Reader.TryRead(out snapshot) && snapshot.Mail.Count == 1);
        });
        Check("inventory notifications load identity/amount and update existing stack absolutely", f =>
        {
            f.Service.DeliverMail("gift", "mail-1"); f.Dispatch(6);
            var rpcs = f.World.ActorObject(f.Session.Connection.Controller).Rpcs;
            var add = rpcs.Last().Data.Reader(); ReadStack(add, 11, false);
            f.Service.DeliverMail("gift", "mail-2"); f.Dispatch(7);
            var set = rpcs.Last().Data.Reader(); ReadStack(set, 22, true);
            var before = rpcs.Count; f.Dispatch(7); Require(rpcs.Count == before);
        });
        Check("multiple attachments merge stacks and reload the same identities after reconnect", f =>
        {
            f.Service.DeliverMail("gift", "mail-1"); f.Dispatch(6);
            f.Service.DeliverMail("bundle", "mail-2");
            f.World.Mail.Execute(new(MailOperation.Claim, "mail-2"));
            Require(f.World.Mail.Snapshot.Single(mail => mail.Id == "mail-2").Attachments == $"{Material},7;{Ingredient},3");
            var rpcs = f.World.ActorObject(f.Session.Connection.Controller).Rpcs;
            var first = ReadStack(rpcs[^2].Data.Reader(), 18, true);
            var second = ReadStack(rpcs[^1].Data.Reader(), 3, false, Ingredient);
            Require(first != second && f.Quantity() == 21);
            var saved = f.Saved(); var count = rpcs.Count;
            f.World.Mail.Execute(new(MailOperation.Claim, "mail-2"));
            Require(f.Saved() == saved && rpcs.Count == count);
            f.Reconnect(); f.World.Mail.Refresh();
            rpcs = f.World.ActorObject(f.Session.Connection.Controller).Rpcs;
            Require(ReadStack(rpcs[^2].Data.Reader(), 18, false) == first);
            Require(ReadStack(rpcs[^1].Data.Reader(), 3, false, Ingredient) == second);
            f.Service.DeliverMail("bundle", "mail-3"); f.Dispatch(7);
            Require(ReadStack(rpcs[^2].Data.Reader(), 25, true) == first);
            Require(ReadStack(rpcs[^1].Data.Reader(), 6, true, Ingredient) == second);
            Require(f.Quantity() == 31);
        });
        Check("reconnect batches ordinary stacks and gold while preserving unsupported legacy rows", f =>
        {
            var assetPath = Path.Combine(f.AssetsPath, "InventoryCatalog.json");
            using var catalog = JsonDocument.Parse(File.ReadAllText(assetPath));
            var itemIds = catalog.RootElement.GetProperty("Items").EnumerateObject()
                .Where(row => row.Value.TryGetProperty("Ordinary", out var ordinary) && ordinary.GetBoolean())
                .Select(row => row.Name).Take(40).ToArray();
            var player = new PlayerPersistence(f.Database, f.Assets, f.Account, "player_033_adler");
            player.Update(data =>
            {
                foreach (var id in itemIds)
                    data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = id.ToLowerInvariant(), Quantity = 1 });
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = "Gold", Quantity = 100 });
                data.Inventory.Add(new() { InstanceId = data.NextItemId++, TemplateId = "local-activity-token", Quantity = 5 });
            });
            var saved = f.Saved();
            f.Reconnect();
            var rpcs = f.World.ActorObject(f.Session.Connection.Controller).Rpcs;
            rpcs.Clear();
            Require(f.World.Mail.Refresh() && rpcs.Count is > 0 and < 40);
            var firstBatch = rpcs.Count;
            for (var index = 0; index < firstBatch; index++)
                ReadStack(rpcs[index].Data.Reader(), 1, false, itemIds[index]);
            rpcs.Clear();
            Require(f.World.Mail.Tick() && rpcs.Count == itemIds.Length - firstBatch + 1);
            for (var index = 0; index < rpcs.Count - 1; index++)
                ReadStack(rpcs[index].Data.Reader(), 1, false, itemIds[firstBatch + index]);
            ReadStack(rpcs[^1].Data.Reader(), 100, false, InventoryCatalog.RecipeGold);
            Require(!f.World.Mail.Refresh() && f.Saved() == saved);
        });
        Check("live mailbox capacity rejects delivery without dropping rows or delivery IDs", f =>
        {
            for (var index = 0; index < 100; index++) f.Service.DeliverMail("info", "info-" + index);
            var saved = f.Saved(); Reject<InvalidOperationException>(() => f.Service.DeliverMail("info", "overflow"));
            Require(f.Saved() == saved && f.Service.MailSnapshot().Count == 100);
        });
        Check("attachments outside native quantity/container bounds are rejected", f =>
        {
            foreach (var reward in new[] { new RewardItem(Material, (long)int.MaxValue + 1),
                         new RewardItem(Material, 10000), new RewardItem(Material, 1, "STORE"),
                         new RewardItem("HunterLvExp", 1), new RewardItem("unknown-material", 1) })
                Reject<InvalidDataException>(() => new ActivityCatalog(new ActivityRules
                { Enabled = true, MailTemplates = [new("bad", "Title", "Body", 60, [reward])] }, f.Assets.Inventory));
        });
        Check("attachment text fits the SDK budget before delivery and preserves exact boundary", f =>
        {
            var rewards = Enumerable.Range(0, 64).Select(index => new RewardItem(
                new string('a', 122) + index.ToString("D3"), 1)).ToArray();
            rewards[^1] = rewards[^1] with { TemplateId = rewards[^1].TemplateId + "a" };
            var rules = new ActivityRules { Enabled = true, MailTemplates = [new("boundary", "Title", "Body", 60, rewards)] };
            var inventory = TestAssets.InventoryFixture(rewards.Select(item => item.TemplateId));
            var catalog = new ActivityCatalog(rules, inventory);
            var player = new PlayerPersistence(f.Database, f.Assets, f.Account, "player_033_adler");
            var service = new ActivityService(player, catalog);
            service.DeliverMail("boundary", "boundary");
            var mail = service.MailSnapshot().Single();
            Require(mail.Attachments.Length == MapRecordArchive.MaximumMailAttachmentLength);
            var rows = Records(MapRecordArchive.Build(12345, [], [], [new(mail.Id, mail.Title, mail.Subtitle,
                mail.Body, mail.Sender, mail.Attachments, mail.SentUtc, mail.ExpiresUtc, mail.Starred, mail.Read, mail.Claimed)]));
            Require(rows["MailRecord"].Single()[8].Equals(mail.Attachments));
            var saved = f.Saved();
            rewards[^1] = rewards[^1] with { TemplateId = rewards[^1].TemplateId + "a" };
            Reject<InvalidDataException>(() => new ActivityCatalog(rules, inventory));
            Require(f.Saved() == saved);
        });
        Check("pending built-in sample mail grants a real item while prior claims remain intact", f =>
        {
            const string oldItem = "local-activity-token";
            var player = new PlayerPersistence(f.Database, f.Assets, f.Account, "player_033_adler");
            var legacy = new ActivityService(player, new(new()
            {
                Enabled = true, MailTemplates = [new("local-welcome", "旧示例", "Body", 3600, [new(oldItem, 5)])]
            }, TestAssets.InventoryFixture([oldItem])));
            legacy.DeliverMail("local-welcome", "old-claimed");
            legacy.ClaimMail("old-claimed");
            legacy.DeliverMail("local-welcome", "old-pending");
            f.Reconnect();
            var snapshot = f.Service.MailSnapshot();
            Require(snapshot.Single(row => row.Id == "old-claimed").Attachments == $"{oldItem},5");
            Require(snapshot.Single(row => row.Id == "old-pending").Attachments == $"{Material},5");
            Require(f.Service.ClaimMail("old-pending") == ActivityResult.Applied);
            Require(f.Service.ClaimMail("old-pending") == ActivityResult.AlreadyApplied);
            var items = f.World.Player.SavedData!.Inventory;
            Require(items.Single(row => row.TemplateId == oldItem).Quantity == 5);
            Require(items.Single(row => row.TemplateId == Material).Quantity == 5);
            Require(f.Service.MailSnapshot().Single(row => row.Id == "old-pending").Attachments == $"{Material},5");
        });
        Console.WriteLine($"[RESULT] Mail {count} passed; synthetic protocol and temporary SQLite only");
    }

    private static ActivityRules Rules() => new()
    {
        Enabled = true,
        MailTemplates = [new("gift", "邮件标题", "中文正文", 3600, [new(Material, 11)]) { Sender = "邮件测试" },
            new("bundle", "Bundle", "Body", 3600, [new(Material, 7), new(Ingredient, 3, "STORE")]),
            new("info", "Info", "Body", 3600, [])]
    };

    private static BitBuffer Vector(int operation)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "MintServer.sln"))) root = root.Parent;
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!.FullName, "docs/protocol-update/2026-11-22/mail/protocol.spec.json")));
        var vector = document.RootElement.GetProperty("vectors").EnumerateArray().Single(row => row.GetProperty("operation").GetInt32() == operation);
        return new(Convert.FromHexString(vector.GetProperty("hex").GetString()!), vector.GetProperty("bits").GetInt32());
    }

    private static Dictionary<string, object[][]> Records(byte[] archive)
    {
        var size = BitConverter.ToInt32(archive, archive.Length - 4); var cursor = 1; var literal = archive[0] >> 4;
        if (literal == 15) { byte next; do { next = archive[cursor++]; literal += next; } while (next == 255); }
        Require(size == literal && archive.Length == cursor + size + 4);
        var flat = archive.AsSpan(cursor, size).ToArray(); var table = BitConverter.ToInt32(flat);
        var vt = table - BitConverter.ToInt32(flat, table); var field = table + BitConverter.ToUInt16(flat, vt + 6);
        var vector = field + BitConverter.ToInt32(flat, field);
        using var stream = new MemoryStream(flat, vector + 4, BitConverter.ToInt32(flat, vector)); using var reader = new BinaryReader(stream);
        Require(reader.ReadInt32() == 0); var count = reader.ReadInt32(); var result = new Dictionary<string, object[][]>();
        string Text(Encoding encoding) => encoding.GetString(reader.ReadBytes(reader.ReadInt32())).TrimEnd('\0');
        for (var record = 0; record < count; record++)
        {
            var name = Text(Encoding.UTF8); var capacity = reader.ReadInt32(); var rows = reader.ReadInt32(); var cols = reader.ReadInt32();
            Require(capacity >= rows && reader.ReadByte() == 0); var types = reader.ReadBytes(cols); var values = new object[rows][];
            for (var row = 0; row < rows; row++)
            {
                values[row] = new object[cols];
                for (var col = 0; col < cols; col++) values[row][col] = types[col] switch
                { 2 => reader.ReadInt32(), 3 => reader.ReadInt64(), 8 => Text(Encoding.Unicode), _ => throw new InvalidDataException("Unknown fixture type.") };
            }
            result.Add(name, values);
        }
        Require(stream.Position == stream.Length); return result;
    }

    private static (uint Slot, uint Serial) ReadStack(BitReader outer, long amount, bool set, string templateId = Material)
    {
        Require(outer.Bit()); _ = outer.Packed(); Require(outer.Bit() && outer.Read(7) == (set ? 8UL : 1UL));
        Require(outer.Bit());
        var payloadLength = checked((int)outer.Read(16));
        var payloadBytes = new byte[payloadLength];
        for (var i = 0; i < payloadLength; i++) payloadBytes[i] = checked((byte)outer.Read(8));
        var reader = InventoryPayloadCodec.DecodeUncompressed(payloadBytes).Reader();
        Require(reader.Read(16) == 1 && reader.Name().Text == templateId);
        var slot = reader.U32(); var serial = reader.U32();
        Require(slot != 0 && serial == 0x80000000 && reader.Read(64) == (ulong)amount);
        Require(reader.U32() == 0 && reader.Read(64) == 0 && reader.Read(64) == 0);
        for (var index = 0; index < 6; index++) Require(reader.Read(16) == 0);
        Require(reader.F64() == 0 && reader.Read(64) == 0 && !reader.Bit() && reader.U32() == 0 && reader.String() == "");
        Require(reader.Remaining == 0);
        var parameters = SocialAndGachaWire.ReadWrapperArray(outer);
        Require(parameters.Count == 1);
        Require(set
            ? parameters[0].Type == ParameterWrapperType.Int64 && SocialAndGachaWire.UnwrapInt64(parameters[0]) == amount
            : parameters[0].Type == ParameterWrapperType.Int32 && SocialAndGachaWire.UnwrapInt32(parameters[0]) == 0);
        Require(outer.Remaining == 0);
        return (slot, serial);
    }

    private static void Require(bool condition) { if (!condition) throw new InvalidOperationException("Mail assertion failed."); }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
