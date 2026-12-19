using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MintServer.Database;

public sealed partial class MintServerDatabase
{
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

}
