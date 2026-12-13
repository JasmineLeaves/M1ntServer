using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using MintServer.Database;

namespace MintServer.WebServer.MintServer;

/// <summary>Local phone accounts created only by password login, independent of SDK credentials and player saves.</summary>
public sealed class NativePhoneAccounts
{
    private const string Format = "eboncore-native-phone-accounts-v1";
    private const int Iterations = 600000;
    private const long MaximumUserId = 9_007_199_254_740_991;
    private readonly object _gate = new();
    private readonly NativeAuthentication _authentication;
    private readonly string _path;
    private readonly bool _autoRegister;
    private readonly IAccountStore? _database;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true
    };

    private sealed class Store
    {
        public string Format { get; set; } = NativePhoneAccounts.Format;
        public List<Account> Accounts { get; set; } = [];
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalData { get; set; }
    }

    private sealed class Account
    {
        public string CountryCode { get; set; } = "";
        public string PhoneNumber { get; set; } = "";
        public long UserId { get; set; }
        public string Salt { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public int Iterations { get; set; }
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? AdditionalData { get; set; }
    }

    public NativePhoneAccounts(NativeAuthentication authentication, string path, bool autoRegister, IAccountStore? database = null)
    {
        _authentication = authentication;
        _path = Path.GetFullPath(path);
        _autoRegister = autoRegister;
        _database = database;
        var legacy = Load();
        if (File.Exists(_path)) database?.ImportAccounts(_path, legacy.Accounts.Select(account => new AccountData(account.UserId,
            "phone", account.CountryCode + ":" + account.PhoneNumber, account.Salt, account.PasswordHash, account.Iterations)).ToArray());
    }

    public static bool TryNormalize(string? countryCode, string? phoneNumber, out string country, out string phone)
    {
        country = countryCode?.Trim().TrimStart('0') ?? "";
        phone = phoneNumber?.Trim() ?? "";
        return country.Length is >= 1 and <= 3 && phone.Length is >= 5 and <= 15
            && country.All(char.IsAsciiDigit) && phone.All(char.IsAsciiDigit);
    }

    public bool TryLogin(string countryCode, string phoneNumber, string encryptedPassword,
        out long userId, out string token, out bool created)
    {
        userId = 0; token = ""; created = false;
        if (!TryNormalize(countryCode, phoneNumber, out var country, out var phone)) return false;
        var password = _authentication.DecryptPassword(encryptedPassword);
        if (password == null) return false;
        try
        {
            if (password.Length is < 1 or > 245) return false;
            if (_database != null)
            {
                var account = _database.RegisterPhone(country + ":" + phone, password, _autoRegister, out created);
                if (account == null) return false;
                if (!created)
                {
                    var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(account.Salt),
                        account.Iterations, HashAlgorithmName.SHA256, 32);
                    var matches = CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(account.PasswordHash));
                    CryptographicOperations.ZeroMemory(actual);
                    if (!matches) return false;
                }
                userId = account.UserId;
                token = _authentication.IssuePhoneSession(userId);
                return true;
            }
            lock (_gate)
            {
                // The lease serializes cooperating instances; read the latest file before appending.
                var directory = Path.GetDirectoryName(_path) ?? throw new InvalidDataException("Invalid phone account path.");
                Directory.CreateDirectory(directory);
                using var lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var original = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
                var store = Load(original);
                var account = store.Accounts.Find(row => row.CountryCode == country && row.PhoneNumber == phone);
                if (account == null)
                {
                    if (!_autoRegister || store.Accounts.Count >= 10000) return false;
                    var nextId = store.Accounts.Count == 0 ? 1_000_000_000_001L : checked(store.Accounts.Max(row => row.UserId) + 1);
                    while (nextId <= MaximumUserId && _authentication.ContainsAccountUserId(nextId)) nextId++;
                    if (nextId > MaximumUserId) throw new InvalidDataException("Phone account ID range was exhausted.");
                    var salt = RandomNumberGenerator.GetBytes(16);
                    var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
                    account = new Account
                    {
                        CountryCode = country, PhoneNumber = phone, UserId = nextId,
                        Salt = Convert.ToBase64String(salt), PasswordHash = Convert.ToBase64String(hash), Iterations = Iterations
                    };
                    CryptographicOperations.ZeroMemory(hash);
                    store.Accounts.Add(account);
                    Save(store, original);
                    created = true;
                }
                else
                {
                    var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(account.Salt),
                        account.Iterations, HashAlgorithmName.SHA256, 32);
                    var matches = CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(account.PasswordHash));
                    CryptographicOperations.ZeroMemory(actual);
                    if (!matches) return false;
                }
                userId = account.UserId;
                token = _authentication.IssuePhoneSession(userId);
                return true;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
        }
    }

    private Store Load() => Load(File.Exists(_path) ? File.ReadAllBytes(_path) : null);

    private Store Load(byte[]? bytes)
    {
        if (bytes == null) return new Store();
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("Phone account file exceeds its limit.");
        var store = JsonSerializer.Deserialize<Store>(bytes, JsonOptions) ?? throw new InvalidDataException("Empty phone account file.");
        if (store.Format != Format || store.Accounts == null || store.Accounts.Count > 10000)
            throw new InvalidDataException("Invalid phone account file format.");
        var names = new HashSet<(string Country, string Phone)>();
        var ids = new HashSet<long>();
        foreach (var account in store.Accounts)
        {
            if (account == null || !TryNormalize(account.CountryCode, account.PhoneNumber, out var country, out var phone)
                || country != account.CountryCode || phone != account.PhoneNumber || !names.Add((country, phone))
                || account.UserId is < 1 or > MaximumUserId || !ids.Add(account.UserId)
                || _authentication.ContainsAccountUserId(account.UserId) || account.Iterations is < 100000 or > 1000000
                || Convert.FromBase64String(account.Salt).Length != 16 || Convert.FromBase64String(account.PasswordHash).Length != 32)
                throw new InvalidDataException("Invalid or duplicated local phone account credentials.");
        }
        return store;
    }

    private void Save(Store store, byte[]? original)
    {
        var directory = Path.GetDirectoryName(_path) ?? throw new InvalidDataException("Invalid phone account path.");
        var temporary = Path.Combine(directory, ".phone-accounts-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var current = File.Exists(_path) ? File.ReadAllBytes(_path) : null;
            if ((original == null) != (current == null) || (original != null && current != null && !original.AsSpan().SequenceEqual(current)))
                throw new IOException("Phone account file changed during registration; retry without replacing it.");
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(JsonSerializer.SerializeToUtf8Bytes(store, JsonOptions));
                output.WriteByte((byte)'\n');
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
