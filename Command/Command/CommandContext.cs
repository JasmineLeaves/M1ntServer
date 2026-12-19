using MintServer.Configuration;
using MintServer.Database;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Server.MintServer;

namespace MintServer.Command.Command;

/// <summary>World references are used only while the UDP receive thread executes a command.</summary>
public sealed class CommandContext(MintServerConfiguration config, GameAssets assets, IAccountStore? database,
    IReadOnlyCollection<MintServerSession> sessions, Action? requestStop = null, Action<string, string>? bindSdk = null)
{
    public MintServerConfiguration Config { get; } = config;
    public GameAssets Assets { get; } = assets;
    public IAccountStore Database => database ?? throw new InvalidOperationException("此指令需要 DatabaseEnabled=true。");
    public SocialService Social => new(database as ISocialStore
        ?? throw new InvalidOperationException("Social store is unavailable."));
    public IReadOnlyCollection<MintServerSession> Sessions { get; } = sessions;

    public void RequestStop() => (requestStop ?? throw new InvalidOperationException("停止服务回调未连接。"))();
    public void BindSdk(string uid, string identity) =>
        (bindSdk ?? throw new InvalidOperationException("SDK 绑定回调未连接。"))(uid, identity);

    public MintServerSession FindPlayer(long uid)
    {
        var matches = Sessions.Where(session => session.Connection.Controller.Valid && PlayerUid(session) == (ulong)uid).ToArray();
        return matches.Length switch
        {
            0 => throw new ArgumentException($"No joined player has UID {uid}."),
            1 => matches[0],
            _ => throw new ArgumentException($"UID {uid} matches multiple sessions; command rejected.")
        };
    }

    public static ulong PlayerUid(MintServerSession session) =>
        session.World.ActorObject(session.World.Player.StateGuid).Layout.Get<ulong>("role_id");

    public static string DescribePlayer(MintServerSession session) =>
        $"UID {PlayerUid(session)}: {session.World.Map.Id}; scene={session.World.Scene?.Id ?? "world"}; " +
        $"{session.World.Actors[session.World.Player.PawnGuid].Position}; " +
        $"ready={session.World.Player.PossessionAcknowledged}; pending={session.World.Player.PendingTeleport?.ToString() ?? "none"}";
}
