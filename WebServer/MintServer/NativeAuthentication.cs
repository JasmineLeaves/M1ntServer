using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;

namespace MintServer.WebServer.MintServer;

/// <summary>Local account credentials and short-lived native login grants; no game-world writes.</summary>
public sealed class NativeAuthentication : IDisposable
{
    private const long MaximumExactJsonInteger = 9_007_199_254_740_991;
    private readonly object _gate = new();
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly Dictionary<string, Account> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Grant> _authorizationCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Grant> _sessions = new(StringComparer.Ordinal);
    private readonly IAuthenticationStore? _database;
    private readonly TimeProvider _clock;

    private sealed record Account(string Username, long UserId, byte[] Salt, byte[] PasswordHash, int Iterations);
    private sealed record Grant(long UserId, byte[] SecretHash, DateTimeOffset Expires);

    private sealed class AccountFile
    {
        public string Format { get; set; } = "";
        public AccountEntry[] Accounts { get; set; } = [];
    }

    private sealed class AccountEntry
    {
        public string Username { get; set; } = "";
        public long UserId { get; set; }
        public string Salt { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public int Iterations { get; set; }
    }

    public NativeAuthentication(string accountPath, int sessionMinutes, TimeProvider? clock = null, bool allowEmptyAccounts = false,
        IAuthenticationStore? database = null)
    {
        if (sessionMinutes is < 0 or > 1440)
        {
            _rsa.Dispose();
            throw new InvalidDataException("NativeSessionMinutes must be between 0 and 1440 (legacy setting, credentials are permanent).");
        }
        _database = database;
        _clock = clock ?? TimeProvider.System;
        try
        {
            if (!File.Exists(accountPath))
            {
                if (allowEmptyAccounts || database?.HasPasswordAccounts() == true) return;
                throw new FileNotFoundException("Create the local account file with tools/manage_native_accounts.py before enabling native login.", accountPath);
            }
            var file = JsonSerializer.Deserialize<AccountFile>(File.ReadAllBytes(accountPath), MintServerConfiguration.JsonOptions)
                ?? throw new InvalidDataException("The native account file is empty.");
            if (file.Format != "eboncore-native-accounts-v1" || file.Accounts == null || file.Accounts.Length > 10000
                || (!allowEmptyAccounts && file.Accounts.Length == 0))
            {
                throw new InvalidDataException("Invalid native account file format or account count.");
            }
            var ids = new HashSet<long>();
            foreach (var entry in file.Accounts)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Username) || entry.Username.Length > 254
                    || entry.Username != entry.Username.Trim() || entry.UserId is < 1 or > MaximumExactJsonInteger
                    || entry.Iterations is < 100000 or > 1000000 || !ids.Add(entry.UserId))
                {
                    throw new InvalidDataException("Invalid or duplicated local account identity or password parameters.");
                }
                var salt = Convert.FromBase64String(entry.Salt);
                var hash = Convert.FromBase64String(entry.PasswordHash);
                if (salt.Length is < 16 or > 64 || hash.Length != 32
                    || !_accounts.TryAdd(entry.Username, new(entry.Username, entry.UserId, salt, hash, entry.Iterations)))
                {
                    throw new InvalidDataException("Invalid or duplicated local account credentials.");
                }
            }
            database?.ImportAccounts(accountPath, _accounts.Values.Select(account => new AccountData(account.UserId,
                "sso", account.Username.ToUpperInvariant(), Convert.ToBase64String(account.Salt),
                Convert.ToBase64String(account.PasswordHash), account.Iterations)).ToArray());
        }
        catch
        {
            _rsa.Dispose();
            throw;
        }
    }

    public string PublicKey
    {
        get
        {
            lock (_gate)
            {
                // Native code wraps this SPKI body in BEGIN/END PUBLIC KEY lines.
                return Convert.ToBase64String(_rsa.ExportSubjectPublicKeyInfo());
            }
        }
    }

    public bool TryPasswordLogin(string username, string encryptedPassword, out long userId, out string authorizationCode)
    {
        userId = 0;
        authorizationCode = "";
        if (username.Length > 254 || encryptedPassword.Length > 4096)
        {
            return false;
        }
        var password = DecryptPassword(encryptedPassword);
        if (password == null) return false;
        try
        {
            Account? account;
            if (_database != null)
            {
                var saved = _database.FindAccount("sso", username.ToUpperInvariant());
                account = saved == null ? null : new(saved.Identity, saved.UserId, Convert.FromBase64String(saved.Salt),
                    Convert.FromBase64String(saved.PasswordHash), saved.Iterations);
            }
            else _accounts.TryGetValue(username, out account);
            if (account == null || password.Length is < 1 or > 1024)
            {
                return false;
            }
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, account.Salt, account.Iterations, HashAlgorithmName.SHA256, 32);
            var matches = CryptographicOperations.FixedTimeEquals(actual, account.PasswordHash);
            CryptographicOperations.ZeroMemory(actual);
            if (!matches)
            {
                return false;
            }
            userId = account.UserId;
            authorizationCode = NewSecret();
            lock (_gate)
            {
                _authorizationCodes[userId.ToString(CultureInfo.InvariantCulture)] = new(userId, HashSecret(authorizationCode),
                    _clock.GetUtcNow().AddMinutes(5));
            }
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(password);
        }
    }

    public bool TryRedeemAuthorizationCode(string userId, string authorizationCode, out string token)
    {
        token = "";
        lock (_gate)
        {
            if (!Matches(_authorizationCodes, userId, authorizationCode, out var grant) || grant == null)
            {
                return false;
            }
            token = NewSecret();
            StoreSession(grant.UserId, token);
            _authorizationCodes.Remove(userId);
            return true;
        }
    }

    public bool AuthorizesGameSdk(string userId, string token)
    {
        lock (_gate)
        {
            if (_database != null)
            {
                return userId.Length <= 32 && token.Length is >= 1 and <= 1024
                    && long.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    && id.ToString(CultureInfo.InvariantCulture) == userId && _database.MatchesSession(id, HashSecret(token));
            }
            return Matches(_sessions, userId, token, out _);
        }
    }

    internal byte[]? DecryptPassword(string encryptedPassword)
    {
        if (encryptedPassword.Length is < 1 or > 4096) return null;
        try
        {
            var ciphertext = Convert.FromBase64String(encryptedPassword);
            lock (_gate)
            {
                return _rsa.Decrypt(ciphertext, RSAEncryptionPadding.Pkcs1);
            }
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            // Invalid client ciphertext is a failed login, never an account registration.
            return null;
        }
    }

    internal bool ContainsAccountUserId(long userId) => _accounts.Values.Any(account => account.UserId == userId)
        || _database?.FindAccount(userId)?.Kind == "sso";

    internal string IssuePhoneSession(long userId)
    {
        var token = NewSecret();
        lock (_gate)
        {
            StoreSession(userId, token);
        }
        return token;
    }

    private void StoreSession(long userId, string token)
    {
        var hash = HashSecret(token);
        if (_database != null) _database.SaveSession(userId, hash);
        else _sessions[userId.ToString(CultureInfo.InvariantCulture)] = new(userId, hash, DateTimeOffset.MaxValue);
    }

    public bool RevokeSession(long userId)
    {
        lock (_gate)
        {
            return _database?.RevokeSession(userId) ?? _sessions.Remove(userId.ToString(CultureInfo.InvariantCulture));
        }
    }

    private bool Matches(Dictionary<string, Grant> grants, string userId, string secret, out Grant? grant)
    {
        grant = null;
        if (userId.Length > 32 || secret.Length is < 1 or > 1024 || !grants.TryGetValue(userId, out var stored))
        {
            return false;
        }
        if (stored.Expires <= _clock.GetUtcNow())
        {
            grants.Remove(userId);
            return false;
        }
        if (!CryptographicOperations.FixedTimeEquals(stored.SecretHash, HashSecret(secret)))
        {
            return false;
        }
        grant = stored;
        return true;
    }

    private static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    private static byte[] HashSecret(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    public void Dispose()
    {
        lock (_gate)
        {
            _authorizationCodes.Clear();
            _sessions.Clear();
            _rsa.Dispose();
        }
    }
}
