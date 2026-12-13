using MintServer.Database;
using MintServer.Util;

namespace MintServer.Command.Command;

public interface ICommandSender
{
    bool IsConsole { get; }
    long? Uid { get; }
    bool HasPermission(string permission);
    void SendMsg(string message);
}

public sealed class ConsoleCommandSender(Logger logger) : ICommandSender
{
    public bool IsConsole => true;
    public long? Uid => null;
    public bool HasPermission(string permission) => true;
    public void SendMsg(string message) => logger.Info(message);
}

/// <summary>The game adapter must obtain the UID/permissions from an authenticated session.</summary>
public sealed class PlayerCommandSender : ICommandSender
{
    private readonly Action<string> _reply;
    private readonly HashSet<string> _permissions;
    public bool IsConsole => false;
    public long? Uid { get; }

    public PlayerCommandSender(long uid, Action<string> reply, IEnumerable<string>? permissions = null)
    {
        if (uid is < 1 or > MintServerDatabase.MaximumAccountId) throw new ArgumentOutOfRangeException(nameof(uid));
        Uid = uid;
        _reply = reply;
        _permissions = new(permissions ?? [], StringComparer.Ordinal);
    }

    public bool HasPermission(string permission) => permission.Length == 0 || _permissions.Contains(permission);
    public void SendMsg(string message) => _reply(message);
}
