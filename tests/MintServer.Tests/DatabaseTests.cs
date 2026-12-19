using System.Data;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.Authentication;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.State;
using MintServer.NteProtocol.GameSdk;
using MintServer.NteProtocol.Wire;
using MintServer.WebServer.MintServer;
using Microsoft.Data.Sqlite;

namespace MintServer.Tests;

internal static class DatabaseTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-database-");
        var path = Path.Combine(directory.FullName, "players.sqlite3");
        var source = Path.Combine(directory.FullName, "accounts.json");
        var salt = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        var digest = Rfc2898DeriveBytes.Pbkdf2("test-password", salt, 100000, HashAlgorithmName.SHA256, 32);
        var first = new AccountData(10001, "sso", "FIRST", Convert.ToBase64String(salt), Convert.ToBase64String(digest), 100000);
        var second = first with { UserId = 10002, Identity = "SECOND" };
        var clock = new Clock();
        try
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Resources"))) root = root.Parent;
            var assets = GameAssets.Load(TestAssets.Directory);
            using (var database = new MintServerDatabase(path))
            {
                database.ImportAccounts(source, [first, second]);
                Require(database.FindAccount("sso", "FIRST") == first, "SQLite schema migration and hashed account import");
                var player = new PlayerPersistence(database, assets, first.UserId, "player_033_adler");
                Require(player.Snapshot.AvatarId == PlayerData.DefaultAvatarId, "New player saves use the default avatar");
                var weapon = player.AddWeapon(player.Snapshot.Weapons[0].TemplateId);
                player.EquipWeapon(player.Snapshot.ActiveCharacter, weapon);
                player.AddCharacter("Player_039_Fadia");
                player.SetInventoryQuantity("backpack", "test-consumable", 25);
                player.SetFeature("quests", JsonSerializer.SerializeToElement(new { version = 1, completed = new[] { "q1" } }));
                player.Update(data =>
                {
                    data.Name = "Saved player";
                    data.Level = 17;
                    data.Experience = 12345;
                    data.Position = [1.25, -2, 3];
                    data.Characters[0].Level = 11;
                    data.Characters[0].FashionId = "SavedFashion";
                    data.Weapons[0].Locked = true;
                    data.AdditionalData = new() { ["futureProfile"] = JsonSerializer.SerializeToElement(new { value = 42 }) };
                });
                using var independent = new MintServerDatabase(path);
                var saved = independent.LoadPlayer(first.UserId) ?? throw new InvalidDataException("Missing save");
                Require(saved.Name == "Saved player" && saved.Level == 17 && saved.Experience == 12345 && saved.Characters.Count == 2
                    && saved.Weapons.Count == 2 && saved.Inventory.Single().Quantity == 25 && saved.Characters[0].WeaponId == weapon,
                    "Every committed domain mutation is visible immediately from another connection");
                Require(saved.AdditionalData?["futureProfile"].GetProperty("value").GetInt32() == 42
                    && saved.Features["quests"].GetProperty("completed")[0].GetString() == "q1", "Versioned extension state and unknown profile fields round-trip");
                var another = new PlayerPersistence(database, assets, second.UserId, "Player_039_Fadia");
                Require(another.Snapshot.AccountId == second.UserId && another.Snapshot.Name != saved.Name
                    && another.Snapshot.Inventory.Count == 0 && another.Snapshot.Characters.Single().Key == "Player_039_Fadia",
                    "Accounts own isolated player, character and inventory records");
                var stale = independent.LoadPlayer(first.UserId) ?? throw new InvalidDataException();
                player.SetInventoryQuantity("backpack", "test-consumable", 30);
                Reject<DBConcurrencyException>(() => independent.SavePlayer(stale), "Stale saves cannot overwrite a newer revision");
                var previous = player.Snapshot;
                using (var injection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
                {
                    injection.Open();
                    using var command = injection.CreateCommand();
                    command.CommandText = "CREATE TRIGGER reject_inventory BEFORE INSERT ON inventory BEGIN SELECT RAISE(ABORT,'test storage failure'); END;";
                    command.ExecuteNonQuery();
                    Reject<SqliteException>(() => player.Update(data => { data.Name = "Must roll back"; data.Inventory[0].Quantity = 99; }), "Storage failure rolls back the entire profile and all child tables");
                    Require(player.Snapshot.Name == previous.Name && database.LoadPlayer(first.UserId)?.Revision == previous.Revision
                        && database.LoadPlayer(first.UserId)?.Inventory[0].Quantity == 30, "A failed commit publishes no in-memory or durable mutation");
                    command.CommandText = "DROP TRIGGER reject_inventory";
                    command.ExecuteNonQuery();
                }
                var detached = player.Snapshot;
                detached.Inventory.Clear();
                PlayerData? retained = null;
                player.Update(data => retained = data);
                retained?.Inventory.Clear();
                Require(player.Snapshot.Inventory.Count == 1, "Snapshots and retained mutation callbacks cannot alias live state");
                var wrongThread = Task.Run(() =>
                {
                    try { player.SetInventoryQuantity("backpack", "test-consumable", 100); return false; }
                    catch (InvalidOperationException) { return true; }
                }).GetAwaiter().GetResult();
                Require(wrongThread, "HTTP and other worker threads cannot write the session world");
                player.SetInventoryQuantity("backpack", "test-consumable", 0);
                Require(database.LoadPlayer(first.UserId)?.Inventory.Count == 0, "Removing inventory is durable and does not return on reload");
                var invalid = first with { UserId = 10003, Identity = "THIRD" };
                Reject<SqliteException>(() => database.ImportAccounts(source + ".conflict", [invalid, second with { UserId = 10004 }]), "Conflicting legacy imports roll back every account in the batch");
                Require(database.FindAccount(10003) == null, "Failed import leaves no partial account");
                database.Backup(Path.Combine(directory.FullName, "backup.sqlite3"));
                using var backup = new MintServerDatabase(Path.Combine(directory.FullName, "backup.sqlite3"));
                Require(backup.LoadPlayer(first.UserId)?.Name == "Saved player", "SQLite online backup includes WAL commits in a consistent standalone database");
                using var auth = new NativeAuthentication(source, 1, clock, database: database);
                using var key = RSA.Create();
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(auth.PublicKey), out _);
                var encrypted = Convert.ToBase64String(key.Encrypt(Encoding.UTF8.GetBytes("test-password"), RSAEncryptionPadding.Pkcs1));
                Require(auth.TryPasswordLogin("first", encrypted, out var uid, out var code) && uid == first.UserId
                    && auth.TryRedeemAuthorizationCode(uid.ToString(), code, out _), "Password login reads accounts directly from SQLite without a JSON file");
                var phone = new NativePhoneAccounts(auth, Path.Combine(directory.FullName, "phones.json"), true, database);
                Require(phone.TryLogin("86", "13000000000", encrypted, out var phoneId, out var token, out var created) && created,
                    "Phone registration stores its password hash in SQLite");
                File.WriteAllText(Path.Combine(directory.FullName, "synthetic-token.txt"), token);
                File.WriteAllText(Path.Combine(directory.FullName, "synthetic-id.txt"), phoneId.ToString());
                clock.Now = clock.Now.AddYears(50);
                Require(auth.AuthorizesGameSdk(phoneId.ToString(), token), "Local token has no time expiration even with an old one-minute setting");
                var binding = new NativeSdkCredentials(Path.Combine(directory.FullName, "sdk"), "test-client", 0, database: database);
                binding.Arm("10005");
                Require(binding.AuthorizesOrBind("10005", new string('b', 64), IPAddress.Loopback), "SDK bindings store hashes and a stable account identity in SQLite");
                var sdkDirectory = Directory.CreateDirectory(Path.Combine(directory.FullName, "sdk"));
                var legacyPath = Path.Combine(sdkDirectory.FullName, "10006.json");
                var legacyToken = new string('c', 64);
                File.WriteAllText(legacyPath, JsonSerializer.Serialize(new
                {
                    Format = "eboncore-native-sdk-credential-v1", UserId = "10006", ClientSha256 = "test-client",
                    TokenSha256 = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(legacyToken))),
                    SdkIdentitySha256 = "", ExpiresUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)
                }));
                var originalLegacy = File.ReadAllBytes(legacyPath);
                var imported = new NativeSdkCredentials(sdkDirectory.FullName, "test-client", 0, database: database);
                Require(imported.AuthorizesOrBind("10006", legacyToken, IPAddress.Loopback)
                    && File.ReadAllBytes(legacyPath).AsSpan().SequenceEqual(originalLegacy), "Expired legacy SDK hash is imported as permanent without rewriting the original credential");
                using var concurrentDatabase = new MintServerDatabase(path);
                var results = new AccountData?[4];
                Parallel.For(0, results.Length, index =>
                {
                    results[index] = (index % 2 == 0 ? database : concurrentDatabase).RegisterPhone("86:1300000000" + (index + 1),
                        Encoding.UTF8.GetBytes("parallel-password"), true, out _);
                });
                Require(results.All(row => row != null) && results.Select(row => row?.UserId).Distinct().Count() == results.Length,
                    "Concurrent registrations on independent SQLite connections allocate distinct durable IDs");
            }
            using (var reopened = new MintServerDatabase(path))
            {
                Require(reopened.LoadPlayer(first.UserId)?.Characters.Count == 2 && reopened.LoadPlayer(first.UserId)?.Weapons.Count == 2,
                    "Cold reopen restores characters, equipped weapons and player progression");
                using var auth = new NativeAuthentication(source, 0, clock, database: reopened);
                var id = File.ReadAllText(Path.Combine(directory.FullName, "synthetic-id.txt"));
                var token = File.ReadAllText(Path.Combine(directory.FullName, "synthetic-token.txt"));
                Require(auth.AuthorizesGameSdk(id, token) && auth.RevokeSession(long.Parse(id)) && !auth.AuthorizesGameSdk(id, token),
                    "Permanent token survives restart and supports explicit revocation");
                var binding = new NativeSdkCredentials(Path.Combine(directory.FullName, "sdk"), "test-client", 0, database: reopened);
                Require(binding.AuthorizesOrBind("10005", new string('b', 64), IPAddress.Loopback), "SDK credential survives restart without JSON or enrollment");
            }
            var admission = new GameAdmission(clock);
            var unique = admission.Issue(first.UserId, IPAddress.Loopback);
            Require(!admission.TryEnter(unique, IPAddress.Parse("192.0.2.1"), out _) && admission.TryEnter(unique, IPAddress.Loopback, out var entered)
                && entered == first.UserId && !admission.TryEnter(unique, IPAddress.Loopback, out _), "UDP admission is authenticated, peer-bound and single-use");
            var next = admission.Issue(first.UserId, IPAddress.Loopback);
            Require(!admission.TryEnter(next, IPAddress.Loopback, out _), "A second simultaneous world cannot overwrite this account's save");
            admission.Leave(first.UserId);
            Require(admission.TryEnter(next, IPAddress.Loopback, out _), "Session cleanup permits a fresh account admission");
            admission.Leave(first.UserId);
            next = admission.Issue(first.UserId, IPAddress.Loopback);
            clock.Now = clock.Now.AddMinutes(6);
            Require(!admission.TryEnter(next, IPAddress.Loopback, out _), "Unused world admissions expire without expiring account credentials");
            var urlGrant = admission.Issue(first.UserId, IPAddress.Loopback);
            Require(admission.TryEnter("", $"/Game/Map?uid={urlGrant}", IPAddress.Loopback, out var urlAccount, out var urlIssued, out var urlMode)
                && urlAccount == first.UserId && urlIssued == urlGrant && urlMode == "url",
                "UDP admission matches an issued UID carried in RequestURL");
            admission.Leave(first.UserId);
            var peerGrant = admission.Issue(first.UserId, IPAddress.Loopback);
            Require(!admission.TryEnter("alternate-client-id", "/Game/Map", IPAddress.Parse("192.0.2.1"), out _, out _, out _),
                "Unambiguous peer fallback remains strictly bound to the authenticated peer IP");
            Require(admission.TryEnter("alternate-client-id", "/Game/Map", IPAddress.Loopback, out var peerAccount, out var peerIssued, out var peerMode)
                && peerAccount == first.UserId && peerIssued == peerGrant && peerMode == "peer",
                "UDP admission resolves a single unambiguous pending peer grant when client UniqueId differs");
            admission.Leave(first.UserId);
            var ambigA = admission.Issue(first.UserId, IPAddress.Loopback);
            var ambigB = admission.Issue(second.UserId, IPAddress.Loopback);
            Require(!admission.TryEnter("alternate-client-id", "/Game/Map", IPAddress.Loopback, out _, out _, out _),
                "Ambiguous multiple pending grants on the same peer are refused without exact or URL match");
            Require(admission.TryEnter(ambigA, "/Game/Map", IPAddress.Loopback, out _, out _, out var exactMode) && exactMode == "exact",
                "Exact UID match still succeeds when multiple pending grants share a peer");
            admission.Leave(first.UserId);
            Require(admission.TryEnter(ambigB, IPAddress.Loopback, out _), "Remaining pending grant stays consumable by exact UID");
            admission.Leave(second.UserId);
            using (var future = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                future.Open();
                using var command = future.CreateCommand();
                command.CommandText = "PRAGMA user_version=999";
                command.ExecuteNonQuery();
            }
            Reject<InvalidDataException>(() => { using var future = new MintServerDatabase(path); }, "A newer schema is refused without downgrading player data");
            VerifyEmbeddedAccountLogin();
            Console.WriteLine("[RESULT] Database persistence checks passed; temporary data only.");
        }
        finally
        {
            // This fresh test directory is the only cleanup target.
            directory.Delete(recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
        Console.WriteLine("[PASS] " + message);
    }
    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { Console.WriteLine("[PASS] " + message); return; }
        throw new InvalidDataException(message);
    }

    private static void VerifyEmbeddedAccountLogin()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-embedded-account-");
        var dbPath = Path.Combine(directory.FullName, "players.sqlite3");
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var sdkPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var assets = GameAssets.Load(TestAssets.Directory);
            var config = new MintServerConfiguration
            {
                GameSdkAddress = $"127.0.0.1:{sdkPort}",
                DatabaseEnabled = true,
                DatabasePath = dbPath,
                NativeAccountLoginEnabled = true,
                NativeAccountAutoRegister = true,
                NativeAccountAcceptAnyPassword = true
            };

            long registeredId;
            using (var database = new MintServerDatabase(dbPath))
            {
                var admission = new GameAdmission();
                using var sdk = new GameSdkServer(config, database: database, admission: admission);
                sdk.Start();

                (ulong AccountId, string ServerAddr) SendLogin(string user, string pass, uint loginType = 0)
                {
                    using var client = new TcpClient();
                    client.Connect(IPAddress.Loopback, sdkPort);
                    using var stream = client.GetStream();
                    ReadSdkFrame(stream); // GatewayServerVersionCmd
                    object?[] fields = ["20191124", user, pass, loginType, "", "", "", "", "", "", "", "", "", "Windows"];
                    stream.Write(GameSdkPackets.Frame((uint)GameSdkMessageId.GatewayClientLoginReq, FlatTable.Build(fields)));
                    var (id, payload) = ReadSdkFrame(stream);
                    Require(id == (uint)GameSdkMessageId.GatewayClientTravelCmd, "Embedded account login returns TravelCmd");
                    var table = new FlatTable(payload);
                    return (table.UInt64(7), table.String(4) ?? "");
                }

                var first = SendLogin("TestPilot", "initial-secret-123", 0);
                registeredId = checked((long)first.AccountId);
                Require(registeredId >= 10001 && !string.IsNullOrEmpty(first.ServerAddr), "Unregistered embedded account auto-registers in SQLite");
                var row = database.FindAccount("sso", "TESTPILOT");
                Require(row != null && row.UserId == registeredId && !string.IsNullOrEmpty(row.Salt) && !string.IsNullOrEmpty(row.PasswordHash),
                    "Auto-registered embedded account persists salted PBKDF2 row in SQLite");
                Require(!row!.PasswordHash.Contains("initial-secret-123", StringComparison.Ordinal),
                    "SQLite account row stores no plaintext password");

                var arbitrary = SendLogin("TestPilot", "completely-different-password", 0);
                Require(arbitrary.AccountId == (ulong)registeredId, "Registered embedded account logs in with a different password");
                var emptyPass = SendLogin("TestPilot", "", 0);
                Require(emptyPass.AccountId == (ulong)registeredId, "Registered embedded account logs in even with an empty password");

                var ssoStrictDb = database.EnsureAccountLogin("TestPilot", "initial-secret-123", autoRegister: false, acceptAnyPassword: false, out var strictCreated);
                Require(ssoStrictDb == registeredId && !strictCreated, "Correct password passes when password check is enabled");
                Reject<InvalidDataException>(() => database.EnsureAccountLogin("TestPilot", "wrong", autoRegister: false, acceptAnyPassword: false, out _),
                    "Wrong password is rejected when acceptAnyPassword is disabled");
                Reject<InvalidDataException>(() => database.EnsureAccountLogin("BrandNewUser", "pass", autoRegister: false, acceptAnyPassword: true, out _),
                    "Unknown account is rejected when autoRegister is disabled");

                var persistence = new PlayerPersistence(database, assets, registeredId, "Player_019_Mint");
                persistence.Update(data => data.Name = "EmbeddedAccountHero");
            }

            using (var reopened = new MintServerDatabase(dbPath))
            {
                var admission = new GameAdmission();
                var nativeConfig = new MintServerConfiguration
                {
                    GameSdkAddress = $"127.0.0.1:{sdkPort}",
                    DatabaseEnabled = true,
                    DatabasePath = dbPath,
                    NativeLoginEnabled = true,
                    NativeAccountLoginEnabled = true,
                    NativeAccountAutoRegister = true,
                    NativeAccountAcceptAnyPassword = true
                };
                using var auth = new NativeAuthentication(Path.Combine(directory.FullName, "unused.json"), 0, allowEmptyAccounts: true, database: reopened);
                using var sdk = new GameSdkServer(nativeConfig, auth, database: reopened, admission: admission);
                sdk.Start();

                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, sdkPort);
                using var stream = client.GetStream();
                ReadSdkFrame(stream);
                object?[] fields = ["20191124", "TestPilot", "another-random-password", 0U, "", "", "", "", "", "", "", "", "", "Windows"];
                stream.Write(GameSdkPackets.Frame((uint)GameSdkMessageId.GatewayClientLoginReq, FlatTable.Build(fields)));
                var (id, payload) = ReadSdkFrame(stream);
                Require(id == (uint)GameSdkMessageId.GatewayClientTravelCmd, "Embedded account login works in NativeLogin mode after restart");
                var travel = new FlatTable(payload);
                var uid = travel.String(1);
                Require(travel.UInt64(7) == (ulong)registeredId && !string.IsNullOrEmpty(uid),
                    "Cold reopen restores the exact SQLite account ID and issues a UDP admission token");
                Require(admission.TryEnter(uid!, IPAddress.Loopback, out var admittedId) && admittedId == registeredId,
                    "UDP admission resolves back to the persisted SQLite account");
                Require(reopened.LoadPlayer(admittedId)?.Name == "EmbeddedAccountHero",
                    "Cold reopen restores the saved player profile for the embedded account");
            }
            Console.WriteLine("[PASS] Embedded SQLite account auto-registration and arbitrary-password re-login checks passed");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (uint Id, byte[] Payload) ReadSdkFrame(NetworkStream stream)
    {
        var prefix = new byte[4];
        stream.ReadExactly(prefix);
        var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(prefix);
        var body = new byte[size];
        stream.ReadExactly(body);
        return GameSdkPackets.Parse(body);
    }
}
