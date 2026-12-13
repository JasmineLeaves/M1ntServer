using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MintServer.Database;

/// <summary>One shared SQLite connection, serialized transactions and detached domain records.</summary>
public sealed class MintServerDatabase : IDisposable, IAuthenticationStore, ISdkCredentialStore, IPlayerStore
{
    public const int SchemaVersion = 2;
    public const long MaximumAccountId = 9_007_199_254_740_991;
    private static readonly Meter Metrics = new("MintServer.Database");
    private static readonly Histogram<double> PlayerSaveDuration = Metrics.CreateHistogram<double>(
        "mintserver.database.player_save.duration", "ms", "End-to-end SavePlayer latency including serialization and lock wait.");
    private static readonly Histogram<double> TransactionDuration = Metrics.CreateHistogram<double>(
        "mintserver.database.transaction.duration", "ms", "SQLite transaction duration including commit or rollback.");
    private static readonly Counter<long> TransactionFailures = Metrics.CreateCounter<long>(
        "mintserver.database.transaction.failures");
    public static JsonSerializerOptions JsonOptions => PlayerDataJson.Options;
    private readonly object _gate = new();
    private readonly SqliteConnection _connection;
    private bool _disposed;
    public SocialStore Social { get; }

    public MintServerDatabase(string path)
    {
        var absolute = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute) ?? throw new InvalidDataException("Invalid database path."));
        _connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = absolute, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            _connection.Open();
            Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
            var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
            if (version > SchemaVersion) throw new InvalidDataException("Database schema is newer than this server; refusing to overwrite it.");
            Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            if (version == 0)
            {
                Transaction(() =>
                {
                    // Another cooperating process may have migrated after our initial read.
                    var current = Convert.ToInt32(Scalar("PRAGMA user_version"));
                    if (current is >= 1 and <= SchemaVersion) return true;
                    if (current != 0) throw new InvalidDataException("Unsupported database schema during migration.");
                    Execute("""
                        CREATE TABLE accounts (
                            user_id INTEGER PRIMARY KEY CHECK(user_id > 0 AND user_id <= 9007199254740991),
                            kind TEXT NOT NULL, identity TEXT NOT NULL, salt TEXT NOT NULL,
                            password_hash TEXT NOT NULL, iterations INTEGER NOT NULL,
                            created_utc TEXT NOT NULL, last_login_utc TEXT,
                            UNIQUE(kind, identity));
                        CREATE TABLE sessions (
                            user_id INTEGER PRIMARY KEY REFERENCES accounts(user_id), token_hash BLOB NOT NULL,
                            issued_utc TEXT NOT NULL);
                        CREATE TABLE sdk_credentials (
                            user_id INTEGER NOT NULL REFERENCES accounts(user_id), client_sha256 TEXT NOT NULL,
                            identity_sha256 TEXT NOT NULL, token_sha256 TEXT NOT NULL,
                            PRIMARY KEY(user_id, client_sha256), UNIQUE(client_sha256, identity_sha256));
                        CREATE TABLE players (
                            account_id INTEGER PRIMARY KEY REFERENCES accounts(user_id),
                            revision INTEGER NOT NULL CHECK(revision > 0), payload_version INTEGER NOT NULL,
                            data_json TEXT NOT NULL, updated_utc TEXT NOT NULL);
                        CREATE TABLE characters (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            character_key TEXT NOT NULL, slot INTEGER NOT NULL, data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, character_key), UNIQUE(account_id, slot));
                        CREATE TABLE weapons (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            instance_id INTEGER NOT NULL, template_id TEXT NOT NULL, data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, instance_id));
                        CREATE TABLE inventory (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            instance_id INTEGER NOT NULL, container TEXT NOT NULL, template_id TEXT NOT NULL,
                            quantity INTEGER NOT NULL CHECK(quantity > 0), data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, instance_id));
                        CREATE INDEX inventory_templates ON inventory(account_id, container, template_id);
                        CREATE TABLE player_features (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            feature_key TEXT NOT NULL, data_json TEXT NOT NULL, PRIMARY KEY(account_id, feature_key));
                        CREATE TABLE legacy_imports (source TEXT PRIMARY KEY, imported_utc TEXT NOT NULL);
                        PRAGMA user_version=1;
                        """);
                    return true;
                });
            }
            if (version < 2)
            {
                Transaction(() =>
                {
                    var current = Convert.ToInt32(Scalar("PRAGMA user_version"));
                    if (current == 2) return true;
                    if (current != 1) throw new InvalidDataException("Unsupported database schema during social migration.");
                    Execute("""
                        CREATE TABLE social_friends (
                            owner_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            friend_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            PRIMARY KEY(owner_id, friend_id), CHECK(owner_id <> friend_id));
                        CREATE TABLE social_requests (
                            sender_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            recipient_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            created_utc TEXT NOT NULL, PRIMARY KEY(sender_id, recipient_id),
                            CHECK(sender_id <> recipient_id));
                        CREATE INDEX social_requests_recipient ON social_requests(recipient_id);
                        CREATE TABLE social_blocks (
                            owner_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            blocked_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            PRIMARY KEY(owner_id, blocked_id), CHECK(owner_id <> blocked_id));
                        CREATE TABLE social_messages (
                            message_id INTEGER PRIMARY KEY AUTOINCREMENT,
                            sender_id INTEGER REFERENCES accounts(user_id) ON DELETE CASCADE,
                            recipient_id INTEGER REFERENCES accounts(user_id) ON DELETE CASCADE,
                            text TEXT NOT NULL CHECK(length(text) BETWEEN 1 AND 500), created_utc TEXT NOT NULL,
                            CHECK(sender_id IS NOT recipient_id));
                        CREATE INDEX social_messages_conversation ON social_messages(sender_id, recipient_id, message_id);
                        PRAGMA user_version=2;
                        """);
                    return true;
                });
            }
            Social = new(this);
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public void ImportAccounts(string sourcePath, IReadOnlyList<AccountData> accounts)
    {
        lock (_gate)
        {
            Transaction(() =>
            {
                var source = "accounts:" + Path.GetFullPath(sourcePath);
                if (Scalar("SELECT source FROM legacy_imports WHERE source=$source", ("$source", source)) != null) return true;
                foreach (var account in accounts)
                {
                    ValidateAccount(account);
                    var existing = FindAccount(account.UserId);
                    if (existing != null)
                    {
                        if (existing != account) throw new InvalidDataException("Legacy account conflicts with an existing SQLite identity; no credentials were replaced.");
                    }
                    else InsertAccount(account);
                }
                Execute("INSERT INTO legacy_imports VALUES($source,$now)", ("$source", source), ("$now", Now()));
                return true;
            });
        }
    }

    public AccountData? FindAccount(long id)
    {
        lock (_gate)
        {
            using var command = Command("SELECT user_id,kind,identity,salt,password_hash,iterations FROM accounts WHERE user_id=$id", ("$id", id));
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadAccount(reader) : null;
        }
    }

    public AccountData? FindAccount(string kind, string identity)
    {
        lock (_gate)
        {
            using var command = Command("SELECT user_id,kind,identity,salt,password_hash,iterations FROM accounts WHERE kind=$kind AND identity=$identity",
                ("$kind", kind), ("$identity", identity));
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadAccount(reader) : null;
        }
    }

    public bool HasPasswordAccounts()
    {
        lock (_gate) { return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM accounts WHERE kind='sso'")) > 0; }
    }

    public long CreatePasswordAccount(string username, string password, long? requestedId = null)
    {
        if (string.IsNullOrWhiteSpace(username) || username != username.Trim() || username.Length > 254
            || username.Any(char.IsControl))
            throw new ArgumentException("Account name must be 1..254 characters without surrounding whitespace or control characters.");
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            if (bytes.Length is < 1 or > 245) throw new ArgumentException("Password must contain 1..245 UTF-8 bytes.");
            if (requestedId is < 1 or > MaximumAccountId) throw new ArgumentException("Account ID is out of range.");
            var identity = username.ToUpperInvariant();
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Rfc2898DeriveBytes.Pbkdf2(bytes, salt, 600000, HashAlgorithmName.SHA256, 32);
            try
            {
                return Synchronized(() => Transaction(() =>
                {
                    if (FindAccount("sso", identity) != null) throw new ArgumentException("Account name already exists.");
                    var id = requestedId ?? NextUserId();
                    if (FindAccount(id) != null) throw new ArgumentException("Account ID is unavailable.");
                    InsertAccount(new(id, "sso", identity, Convert.ToBase64String(salt), Convert.ToBase64String(hash), 600000));
                    return id;
                }));
            }
            finally { CryptographicOperations.ZeroMemory(hash); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public long EnsureSandboxAccount(string identity)
    {
        var source = string.IsNullOrWhiteSpace(identity) ? "default" : identity.Trim().ToUpperInvariant();
        if (source.Length > 254 || source.Any(char.IsControl))
            throw new InvalidDataException("Sandbox identity must be at most 254 characters without control characters.");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
        lock (_gate)
        {
            return Transaction(() =>
            {
                var existing = FindAccount("sandbox", digest);
                if (existing != null) return existing.UserId;
                var id = NextUserId();
                InsertAccount(new(id, "sandbox", digest, "", "", 0));
                return id;
            });
        }
    }

    /// <summary>
    /// Authenticates or auto-registers an embedded account login in SQLite.
    /// Existing registered accounts can bypass password mismatch when <paramref name="acceptAnyPassword"/> is enabled.
    /// </summary>
    public long EnsureAccountLogin(string username, string password, bool autoRegister, bool acceptAnyPassword, out bool created)
    {
        var trimmed = username.Trim();
        if (trimmed.Length is < 1 or > 254 || trimmed.Any(char.IsControl))
            throw new InvalidDataException("Account username must be 1..254 characters without control characters.");
        var identity = trimmed.ToUpperInvariant();
        var passwordBytes = Encoding.UTF8.GetBytes(password ?? "");
        var registered = false;
        try
        {
            if (passwordBytes.Length > 1024)
                throw new InvalidDataException("Account password exceeds maximum allowed byte length.");
            long accountId;
            lock (_gate)
            {
                accountId = Transaction(() =>
                {
                    var existing = FindAccount("sso", identity);
                    if (existing != null)
                    {
                        if (!acceptAnyPassword && !VerifyAccountPassword(existing, passwordBytes))
                            throw new InvalidDataException("Invalid account password.");
                        return existing.UserId;
                    }
                    if (!autoRegister)
                        throw new InvalidDataException("Unknown account and auto-registration is disabled.");
                    var id = NextUserId();
                    var salt = RandomNumberGenerator.GetBytes(16);
                    var hash = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, 600000, HashAlgorithmName.SHA256, 32);
                    try
                    {
                        InsertAccount(new(id, "sso", identity, Convert.ToBase64String(salt), Convert.ToBase64String(hash), 600000));
                    }
                    finally { CryptographicOperations.ZeroMemory(hash); }
                    registered = true;
                    return id;
                });
            }
            created = registered;
            return accountId;
        }
        finally { CryptographicOperations.ZeroMemory(passwordBytes); }
    }

    public AccountData? RegisterPhone(string identity, byte[] password, bool autoRegister, out bool created)
    {
        var registered = false;
        AccountData? result;
        lock (_gate)
        {
            result = Transaction(() =>
            {
                var existing = FindAccount("phone", identity);
                if (existing != null || !autoRegister) return existing;
                var id = NextUserId(1_000_000_000_001L);
                var salt = RandomNumberGenerator.GetBytes(16);
                var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600000, HashAlgorithmName.SHA256, 32);
                var account = new AccountData(id, "phone", identity, Convert.ToBase64String(salt), Convert.ToBase64String(hash), 600000);
                CryptographicOperations.ZeroMemory(hash);
                InsertAccount(account);
                registered = true;
                return account;
            });
        }
        created = registered;
        return result;
    }

    private long NextUserId(long minimumId = 10001)
    {
        var id = Math.Max(minimumId, checked(Convert.ToInt64(Scalar("SELECT COALESCE(MAX(user_id),0) FROM accounts")) + 1));
        if (id > MaximumAccountId) throw new InvalidDataException("Account ID range exhausted.");
        return id;
    }

    private static bool VerifyAccountPassword(AccountData account, byte[] passwordBytes)
    {
        var salt = Convert.FromBase64String(account.Salt);
        var expected = Convert.FromBase64String(account.PasswordHash);
        var actual = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, account.Iterations, HashAlgorithmName.SHA256, expected.Length);
        try { return CryptographicOperations.FixedTimeEquals(actual, expected); }
        finally { CryptographicOperations.ZeroMemory(actual); }
    }

    public void SaveSession(long accountId, byte[] hash)
    {
        if (hash.Length != 32) throw new ArgumentException("Session hash must be SHA-256.");
        lock (_gate)
        {
            Transaction(() =>
            {
                Execute("INSERT INTO sessions VALUES($id,$hash,$now) ON CONFLICT(user_id) DO UPDATE SET token_hash=excluded.token_hash,issued_utc=excluded.issued_utc",
                    ("$id", accountId), ("$hash", hash), ("$now", Now()));
                Execute("UPDATE accounts SET last_login_utc=$now WHERE user_id=$id", ("$now", Now()), ("$id", accountId));
                return true;
            });
        }
    }

    public bool MatchesSession(long accountId, byte[] hash)
    {
        lock (_gate)
        {
            return Scalar("SELECT token_hash FROM sessions WHERE user_id=$id", ("$id", accountId)) is byte[] saved
                && CryptographicOperations.FixedTimeEquals(saved, hash);
        }
    }

    public bool RevokeSession(long accountId)
    {
        lock (_gate) { return Execute("DELETE FROM sessions WHERE user_id=$id", ("$id", accountId)) != 0; }
    }

    public void ImportSdkCredential(string path, SdkCredentialData credential)
    {
        lock (_gate)
        {
            Transaction(() =>
            {
                var source = "sdk:" + Path.GetFullPath(path);
                if (Scalar("SELECT source FROM legacy_imports WHERE source=$source", ("$source", source)) != null) return true;
                var existing = FindSdkCredential(credential.ClientSha256, credential.IdentitySha256)
                    ?? FindSdkCredentialForAccount(credential.UserId, credential.ClientSha256);
                if (existing != null && existing != credential)
                    throw new InvalidDataException("Legacy SDK credential conflicts with SQLite.");
                SaveSdkCredentialCore(credential);
                Execute("INSERT INTO legacy_imports VALUES($source,$now)", ("$source", source), ("$now", Now()));
                return true;
            });
        }
    }

    public SdkCredentialData? FindSdkCredential(string client, string identityHash)
    {
        lock (_gate)
        {
            using var command = Command("SELECT user_id,client_sha256,identity_sha256,token_sha256 FROM sdk_credentials WHERE client_sha256=$client AND identity_sha256=$identity",
                ("$client", client), ("$identity", identityHash));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)) : null;
        }
    }

    public void SaveSdkCredential(SdkCredentialData credential)
    {
        lock (_gate)
        {
            Transaction(() => { SaveSdkCredentialCore(credential); return true; });
        }
    }

    private void SaveSdkCredentialCore(SdkCredentialData credential)
    {
        if (credential.UserId is < 1 or > MaximumAccountId || Convert.FromBase64String(credential.IdentitySha256).Length != 32
            || Convert.FromBase64String(credential.TokenSha256).Length != 32) throw new InvalidDataException("Invalid SDK credential.");
        Execute("INSERT INTO accounts VALUES($id,'sdk',$identity,'','',0,$now,NULL) ON CONFLICT(user_id) DO NOTHING",
            ("$id", credential.UserId), ("$identity", credential.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("$now", Now()));
        Execute("INSERT INTO sdk_credentials VALUES($id,$client,$identity,$token) ON CONFLICT(user_id,client_sha256) DO UPDATE SET identity_sha256=excluded.identity_sha256,token_sha256=excluded.token_sha256",
            ("$id", credential.UserId), ("$client", credential.ClientSha256), ("$identity", credential.IdentitySha256), ("$token", credential.TokenSha256));
    }

    private SdkCredentialData? FindSdkCredentialForAccount(long accountId, string client)
    {
        using var command = Command("SELECT user_id,client_sha256,identity_sha256,token_sha256 FROM sdk_credentials WHERE user_id=$id AND client_sha256=$client",
            ("$id", accountId), ("$client", client));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)) : null;
    }

    public PlayerData? LoadPlayer(long accountId)
    {
        lock (_gate)
        {
            return Transaction(() =>
            {
                PlayerData data;
                using (var command = Command("SELECT revision,payload_version,data_json FROM players WHERE account_id=$id", ("$id", accountId)))
                using (var reader = command.ExecuteReader())
                {
                    if (!reader.Read()) return null;
                    if (reader.GetInt32(1) != 1) throw new InvalidDataException("Unsupported player payload version.");
                    data = Deserialize<PlayerData>(reader.GetString(2));
                    data.AccountId = accountId;
                    data.Revision = reader.GetInt64(0);
                }
                data.Characters = ReadRows<CharacterData>("characters", "slot", accountId);
                data.Weapons = ReadRows<WeaponData>("weapons", "instance_id", accountId);
                data.Inventory = ReadRows<InventoryItemData>("inventory", "instance_id", accountId);
                using var features = Command("SELECT feature_key,data_json FROM player_features WHERE account_id=$id ORDER BY feature_key", ("$id", accountId));
                using var rows = features.ExecuteReader();
                while (rows.Read()) data.Features.Add(rows.GetString(0), Deserialize<JsonElement>(rows.GetString(1)));
                ValidatePlayer(data);
                return data;
            });
        }
    }

    public long SavePlayer(PlayerData snapshot) => Measure(PlayerSaveDuration, () =>
    {
        ValidatePlayer(snapshot);
        // Serialization detaches all mutable collections before opening the write transaction.
        var header = JsonNode.Parse(Serialize(snapshot))?.AsObject()
            ?? throw new InvalidDataException("Cannot serialize player state.");
        foreach (var key in new[] { "characters", "weapons", "inventory", "features" }) header.Remove(key);
        var headerJson = header.ToJsonString();
        var characters = snapshot.Characters.Select(row => (row.Key, row.Slot, Json: Serialize(row))).ToArray();
        var weapons = snapshot.Weapons.Select(row => (row.InstanceId, row.TemplateId, Json: Serialize(row))).ToArray();
        var inventory = snapshot.Inventory.Select(row => (row.InstanceId, row.Container, row.TemplateId, row.Quantity, Json: Serialize(row))).ToArray();
        var features = snapshot.Features.Select(row => (row.Key, Json: Serialize(row.Value))).ToArray();
        lock (_gate)
        {
            return Transaction(() =>
            {
                var stored = Scalar("SELECT revision FROM players WHERE account_id=$id", ("$id", snapshot.AccountId));
                if ((stored == null && snapshot.Revision != 0) || (stored != null && Convert.ToInt64(stored) != snapshot.Revision))
                    throw new DBConcurrencyException("Player revision changed; refusing to overwrite a newer save.");
                var next = checked(snapshot.Revision + 1);
                Execute("INSERT INTO players VALUES($id,$revision,1,$json,$now) ON CONFLICT(account_id) DO UPDATE SET revision=excluded.revision,data_json=excluded.data_json,updated_utc=excluded.updated_utc",
                    ("$id", snapshot.AccountId), ("$revision", next), ("$json", headerJson), ("$now", Now()));
                foreach (var table in new[] { "characters", "weapons", "inventory", "player_features" })
                    Execute($"DELETE FROM {table} WHERE account_id=$id", ("$id", snapshot.AccountId));
                foreach (var row in characters)
                    Execute("INSERT INTO characters VALUES($id,$key,$slot,$json)", ("$id", snapshot.AccountId), ("$key", row.Key), ("$slot", row.Slot), ("$json", row.Json));
                foreach (var row in weapons)
                    Execute("INSERT INTO weapons VALUES($id,$instance,$template,$json)", ("$id", snapshot.AccountId), ("$instance", row.InstanceId), ("$template", row.TemplateId), ("$json", row.Json));
                foreach (var row in inventory)
                    Execute("INSERT INTO inventory VALUES($id,$instance,$container,$template,$quantity,$json)", ("$id", snapshot.AccountId), ("$instance", row.InstanceId), ("$container", row.Container), ("$template", row.TemplateId), ("$quantity", row.Quantity), ("$json", row.Json));
                foreach (var row in features)
                    Execute("INSERT INTO player_features VALUES($id,$key,$json)", ("$id", snapshot.AccountId), ("$key", row.Key), ("$json", row.Json));
                return next;
            });
        }
    });

    public static PlayerData Copy(PlayerData data) => PlayerDataJson.Copy(data);

    public void Backup(string destination)
    {
        var path = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidDataException("Invalid backup path."));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Reserve exclusively so a concurrent backup cannot overwrite an existing file.
            using (var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            try
            {
                using var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
                copy.Open();
                _connection.BackupDatabase(copy);
            }
            catch
            {
                File.Delete(path);
                throw;
            }
        }
    }

    private static void ValidateAccount(AccountData account)
    {
        var sandbox = account.Kind == "sandbox";
        if (account.UserId is < 1 or > MaximumAccountId || account.Identity.Length is < 1 or > 254
            || account.Kind is not ("sso" or "phone" or "sandbox")
            || sandbox && (account.Iterations != 0 || account.Salt.Length != 0 || account.PasswordHash.Length != 0)
            || !sandbox && (account.Iterations is < 100000 or > 1000000
                || Convert.FromBase64String(account.Salt).Length is < 16 or > 64 || Convert.FromBase64String(account.PasswordHash).Length != 32))
            throw new InvalidDataException("Invalid database account.");
    }

    private static void ValidatePlayer(PlayerData data)
    {
        if (data.Characters == null || data.Weapons == null || data.Inventory == null || data.Features == null || data.Position == null
            || data.Signature == null || data.AvatarId == null || data.AccountId is < 1 or > MaximumAccountId || data.Revision < 0 || data.Level == 0 || data.Experience < 0
            || string.IsNullOrWhiteSpace(data.Name) || data.Name.Length > 128 || data.Signature.Length > 1024
            || data.AvatarId.Length > 128 || data.Position.Length != 3 || data.Position.Any(value => !double.IsFinite(value))
            || data.Characters.Count is < 1 or > 10000 || data.Weapons.Count > 100000 || data.Inventory.Count > 100000
            || data.Features.Count > 10000 || data.MaximumWorldLevel > int.MaxValue || data.WorldLevel > data.MaximumWorldLevel)
            throw new InvalidDataException("Invalid player profile.");
        var characterKeys = new HashSet<string>(StringComparer.Ordinal);
        var slots = new HashSet<uint>();
        foreach (var row in data.Characters)
        {
            if (row == null || string.IsNullOrWhiteSpace(row.Key) || row.Key.Length > 254 || !characterKeys.Add(row.Key) || row.Slot == 0 || row.Serial == 0
                || !slots.Add(row.Slot) || row.Level is 0 or > int.MaxValue || row.BreakthroughLevel > int.MaxValue
                || row.Experience is < 0 or > int.MaxValue || string.IsNullOrWhiteSpace(row.FashionId) || row.FashionId.Length > 254
                || row.DyeId < -1 || row.FashionDyes == null || row.FashionDyes.Count > 256
                || row.FashionDyes.Any(fashion => string.IsNullOrWhiteSpace(fashion.Key) || fashion.Key.Length > 254 || fashion.Value < -1)
                || row.AwakenLevel > int.MaxValue || row.SkillLevels == null || row.SkillLevels.Count > 256
                || row.SkillLevels.Any(skill => string.IsNullOrWhiteSpace(skill.Key) || skill.Key.Length > 254 || skill.Value > int.MaxValue)
                || row.AwakenEffects == null || row.AwakenEffects.Count > 256
                || row.AwakenEffects.Any(effect => string.IsNullOrWhiteSpace(effect) || effect.Length > 254)
                || row.AwakenEffects.Distinct(StringComparer.Ordinal).Count() != row.AwakenEffects.Count
                || row.ClaimedBreakthroughRewards == null || row.ClaimedBreakthroughRewards.Count > 256
                || row.ClaimedBreakthroughRewards.Distinct().Count() != row.ClaimedBreakthroughRewards.Count
                || row.ClaimedBreakthroughRewards.Any(stage => stage == 0 || stage > row.BreakthroughLevel))
                throw new InvalidDataException("Invalid character state.");
        }
        if (!characterKeys.Contains(data.ActiveCharacter)) throw new InvalidDataException("Active character is not owned.");
        var itemIds = new HashSet<long>();
        foreach (var row in data.Weapons)
        {
            if (row == null || row.InstanceId <= 0 || !itemIds.Add(row.InstanceId) || string.IsNullOrWhiteSpace(row.TemplateId)
                || row.TemplateId.Length > 254 || row.Level == 0 || row.Experience < 0) throw new InvalidDataException("Invalid weapon state.");
        }
        var equipped = new HashSet<long>();
        foreach (var character in data.Characters)
        {
            if (character.WeaponId is { } id && (!itemIds.Contains(id) || !equipped.Add(id)))
                throw new InvalidDataException("Equipped weapon is missing or used by another character.");
        }
        foreach (var row in data.Inventory)
        {
            if (row == null || row.InstanceId <= 0 || !itemIds.Add(row.InstanceId) || string.IsNullOrWhiteSpace(row.TemplateId) || row.TemplateId.Length > 254
                || string.IsNullOrWhiteSpace(row.Container) || row.Container.Length > 128 || row.Quantity <= 0)
                throw new InvalidDataException("Invalid inventory state.");
        }
        if (data.NextItemId <= itemIds.DefaultIfEmpty(0).Max()) throw new InvalidDataException("Item ID sequence would reuse an existing ID.");
        if (data.Features.Any(row => string.IsNullOrWhiteSpace(row.Key) || row.Key.Length > 128 || row.Value.ValueKind == JsonValueKind.Undefined))
            throw new InvalidDataException("Invalid feature state.");
    }

    private List<T> ReadRows<T>(string table, string order, long id)
    {
        using var command = Command($"SELECT data_json FROM {table} WHERE account_id=$id ORDER BY {order}", ("$id", id));
        using var reader = command.ExecuteReader();
        List<T> result = [];
        while (reader.Read()) result.Add(Deserialize<T>(reader.GetString(0)));
        return result;
    }

    private static string Serialize<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > 16 * 1024 * 1024) throw new InvalidDataException("Saved record exceeds its size limit.");
        return json;
    }
    private static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOptions)
        ?? throw new InvalidDataException("Empty saved record.");
    private static AccountData ReadAccount(SqliteDataReader reader) => new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5));
    private static string Now() => DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
    private void InsertAccount(AccountData account) => Execute("INSERT INTO accounts VALUES($id,$kind,$identity,$salt,$hash,$iterations,$now,NULL)",
        ("$id", account.UserId), ("$kind", account.Kind), ("$identity", account.Identity), ("$salt", account.Salt), ("$hash", account.PasswordHash), ("$iterations", account.Iterations), ("$now", Now()));

    internal TResult Synchronized<TResult>(Func<TResult> action)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return action();
        }
    }

    internal TResult Transaction<TResult>(Func<TResult> action) => Measure(TransactionDuration, () =>
    {
        var begun = false;
        try
        {
            Execute("BEGIN IMMEDIATE");
            begun = true;
            var result = action();
            Execute("COMMIT");
            return result;
        }
        catch
        {
            TransactionFailures.Add(1);
            if (begun) Execute("ROLLBACK");
            throw;
        }
    });

    private static TResult Measure<TResult>(Histogram<double> histogram, Func<TResult> operation)
    {
        var started = Stopwatch.GetTimestamp();
        try { return operation(); }
        finally { histogram.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds); }
    }
    internal SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    internal int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }
    internal object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteScalar();
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Dispose();
        }
    }
}
