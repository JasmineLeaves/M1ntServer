using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.Database;
using MintServer.Util;

namespace MintServer.WebServer.MintServer;

/// <summary>User-approved local SDK bindings, independent from official account authentication.</summary>
public sealed class NativeSdkCredentials
{
    private const string Format = "eboncore-native-sdk-credential-v1";
    private static readonly Logger Logger = new("MintServerSDK");
    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _clientSha256;
    private readonly ISdkCredentialStore? _database;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, Credential> _credentials = new(StringComparer.Ordinal);
    private string? _pendingUserId;
    private byte[]? _pendingIdentityHash;
    private DateTimeOffset _enrollmentExpires;

    private sealed class Credential
    {
        public string Format { get; set; } = "";
        public string UserId { get; set; } = "";
        public string TokenSha256 { get; set; } = "";
        public string ClientSha256 { get; set; } = "";
        public string SdkIdentitySha256 { get; set; } = "";
        public DateTimeOffset ExpiresUtc { get; set; }
    }

    public NativeSdkCredentials(string directory, string clientSha256, int lifetimeMinutes, TimeProvider? clock = null,
        ISdkCredentialStore? database = null)
    {
        if (lifetimeMinutes is < 0 or > 1440)
        {
            throw new InvalidDataException("Invalid local SDK credential lifetime.");
        }
        _directory = Path.GetFullPath(directory);
        _clientSha256 = clientSha256;
        _database = database;
        _clock = clock ?? TimeProvider.System;
        if (!Directory.Exists(_directory)) return;
        foreach (var path in Directory.EnumerateFiles(_directory, "*.json").Take(10001))
        {
            if (_credentials.Count >= 10000 || new FileInfo(path).Length > 4096)
            {
                throw new InvalidDataException("Local SDK credential store exceeds its limits.");
            }
            var credential = JsonSerializer.Deserialize<Credential>(File.ReadAllBytes(path), MintServerConfiguration.JsonOptions)
                ?? throw new InvalidDataException("Empty local SDK credential.");
            if (credential.Format != Format || !IsCanonicalUserId(credential.UserId)
                || Path.GetFileNameWithoutExtension(path) != credential.UserId || credential.ClientSha256 != _clientSha256
                || Convert.FromBase64String(credential.TokenSha256).Length != 32
                || (credential.SdkIdentitySha256.Length != 0 && Convert.FromBase64String(credential.SdkIdentitySha256).Length != 32)
                || !_credentials.TryAdd(credential.UserId, credential))
            {
                throw new InvalidDataException("Invalid, duplicated or mismatched local SDK credential.");
            }
            database?.ImportSdkCredential(path, new(long.Parse(credential.UserId, CultureInfo.InvariantCulture), _clientSha256,
                credential.SdkIdentitySha256.Length == 0 ? Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(credential.UserId)))
                    : credential.SdkIdentitySha256, credential.TokenSha256));
        }
    }

    public void Arm(string userId, string? sdkIdentitySha256 = null)
    {
        if (!IsCanonicalUserId(userId))
        {
            throw new ArgumentException("SDK enrollment requires a canonical positive numeric user ID.");
        }
        lock (_gate)
        {
            var identityHash = sdkIdentitySha256 == null ? SHA256.HashData(Encoding.UTF8.GetBytes(userId))
                : Convert.FromHexString(sdkIdentitySha256);
            if (identityHash.Length != 32) throw new ArgumentException("SDK identity hash must be a SHA-256 hex value.");
            _pendingUserId = userId;
            _pendingIdentityHash = identityHash;
            _enrollmentExpires = _clock.GetUtcNow().AddMinutes(10);
        }
        Logger.Info($"One-time local SDK binding armed for user {userId}; retry login within 10 minutes.");
    }

    public bool AuthorizesOrBind(string userId, string token, IPAddress remote)
        => TryAuthorizeOrBind(userId, token, remote, out _);

    public bool TryAuthorizeOrBind(string userId, string token, IPAddress remote, out long accountId)
    {
        accountId = 0;
        if (!IPAddress.IsLoopback(remote) || userId.Length is < 1 or > 4096 || token.Length is < 16 or > 1024)
        {
            return false;
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var identityHash = SHA256.HashData(Encoding.UTF8.GetBytes(userId));
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Credential? existing;
            if (_database != null)
            {
                var saved = _database.FindSdkCredential(_clientSha256, Convert.ToBase64String(identityHash));
                existing = saved == null ? null : new Credential
                {
                    UserId = saved.UserId.ToString(CultureInfo.InvariantCulture), TokenSha256 = saved.TokenSha256,
                    SdkIdentitySha256 = saved.IdentitySha256, ClientSha256 = saved.ClientSha256
                };
            }
            else existing = _credentials.Values.FirstOrDefault(value => CryptographicOperations.FixedTimeEquals(identityHash, value.SdkIdentitySha256.Length == 0
                    ? SHA256.HashData(Encoding.UTF8.GetBytes(value.UserId)) : Convert.FromBase64String(value.SdkIdentitySha256)));
            if (existing != null
                && CryptographicOperations.FixedTimeEquals(hash, Convert.FromBase64String(existing.TokenSha256)))
            {
                if (_pendingUserId == existing.UserId) { _pendingUserId = null; _pendingIdentityHash = null; }
                accountId = long.Parse(existing.UserId, CultureInfo.InvariantCulture);
                return true;
            }
            if (_pendingUserId == null || _pendingIdentityHash == null || now >= _enrollmentExpires
                || !CryptographicOperations.FixedTimeEquals(identityHash, _pendingIdentityHash))
            {
                return false;
            }
            var credential = new Credential
            {
                Format = Format, UserId = _pendingUserId, TokenSha256 = Convert.ToBase64String(hash),
                SdkIdentitySha256 = Convert.ToBase64String(identityHash),
                ClientSha256 = _clientSha256, ExpiresUtc = DateTimeOffset.MaxValue
            };
            if (_database != null)
            {
                _database.SaveSdkCredential(new(long.Parse(credential.UserId, CultureInfo.InvariantCulture), _clientSha256,
                    credential.SdkIdentitySha256, credential.TokenSha256));
            }
            else
            {
                Directory.CreateDirectory(_directory);
                var path = Path.Combine(_directory, credential.UserId + ".json");
                var temporary = Path.Combine(_directory, ".binding-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        JsonSerializer.Serialize(output, credential, MintServerConfiguration.JsonOptions);
                        output.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    File.Delete(temporary);
                }
            }
            _credentials[credential.UserId] = credential;
            accountId = long.Parse(credential.UserId, CultureInfo.InvariantCulture);
            _pendingUserId = null;
            _pendingIdentityHash = null;
            Logger.Info($"Local SDK credential bound for account {credential.UserId}; identity/token hashes only; no expiry.");
            return true;
        }
    }

    private static bool IsCanonicalUserId(string userId) => long.TryParse(userId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
        && id is > 0 and <= 9_007_199_254_740_991 && id.ToString(CultureInfo.InvariantCulture) == userId;
}
