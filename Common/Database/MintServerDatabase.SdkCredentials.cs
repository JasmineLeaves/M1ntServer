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

}
