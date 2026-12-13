namespace MintServer.Database;

/// <summary>Persistence ports exposed to application layers; SQLite remains the composition-root implementation.</summary>
public interface IAccountStore
{
    void ImportAccounts(string sourcePath, IReadOnlyList<AccountData> accounts);
    AccountData? FindAccount(long id);
    AccountData? FindAccount(string kind, string identity);
    bool HasPasswordAccounts();
    long CreatePasswordAccount(string username, string password, long? requestedId = null);
    long EnsureSandboxAccount(string identity);
    long EnsureAccountLogin(string username, string password, bool autoRegister, bool acceptAnyPassword, out bool created);
    AccountData? RegisterPhone(string identity, byte[] password, bool autoRegister, out bool created);
}

public interface ISessionStore
{
    void SaveSession(long accountId, byte[] hash);
    bool MatchesSession(long accountId, byte[] hash);
    bool RevokeSession(long accountId);
}

public interface IAuthenticationStore : IAccountStore, ISessionStore { }

public interface ISdkCredentialStore
{
    void ImportSdkCredential(string path, SdkCredentialData credential);
    SdkCredentialData? FindSdkCredential(string client, string identityHash);
    void SaveSdkCredential(SdkCredentialData credential);
}

public interface IPlayerStore
{
    PlayerData? LoadPlayer(long accountId);
    long SavePlayer(PlayerData snapshot);
}