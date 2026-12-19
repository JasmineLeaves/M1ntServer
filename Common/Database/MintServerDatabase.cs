using System.Data;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using System.Threading.Channels;

namespace MintServer.Database;

/// <summary>One shared SQLite connection, serialized transactions and detached domain records.</summary>
public sealed partial class MintServerDatabase : IDisposable, IAuthenticationStore, ISdkCredentialStore, IPlayerStore, ISocialStore, IPlayerCheckpointStore
{
    public const int SchemaVersion = 2;
    public const long MaximumAccountId = AccountIdLimits.Maximum;
    private static readonly Meter Metrics = new("MintServer.Database");
    private static readonly Histogram<double> PlayerSaveDuration = Metrics.CreateHistogram<double>(
        "mintserver.database.player_save.duration", "ms", "End-to-end SavePlayer latency including serialization and lock wait.");
    private static readonly Histogram<double> TransactionDuration = Metrics.CreateHistogram<double>(
        "mintserver.database.transaction.duration", "ms", "SQLite transaction duration including commit or rollback.");
    private static readonly Counter<long> TransactionFailures = Metrics.CreateCounter<long>(
        "mintserver.database.transaction.failures");
    public static JsonSerializerOptions JsonOptions => PlayerDataJson.Options;
    private readonly object _gate = new();
    private readonly SqliteConnectionHost _connectionHost;
    private SqliteConnection _connection => _connectionHost.Connection;
    private readonly Channel<CheckpointWrite> _checkpointQueue = Channel.CreateBounded<CheckpointWrite>(
        new BoundedChannelOptions(128) { SingleReader = true, SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
    private Task? _checkpointWorker;
    private sealed record CheckpointWrite(PlayerPositionCheckpoint Checkpoint, TaskCompletionSource<long> Completion);
    private bool _disposed;
    public SocialStore Social { get; }

    public MintServerDatabase(string path)
    {
        _connectionHost = new SqliteConnectionHost(path);
        try
        {
            new SqliteSchemaMigrator(sql => Scalar(sql), sql => Execute(sql), action => Transaction(action)).Migrate();
            Social = new(this);
            _checkpointWorker = Task.Run(ProcessCheckpointsAsync);
        }
        catch
        {
            _connectionHost.Dispose();
            throw;
        }
    }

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
        _checkpointQueue.Writer.TryComplete();
        _checkpointWorker?.GetAwaiter().GetResult();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _connectionHost.Dispose();
        }
    }
}
