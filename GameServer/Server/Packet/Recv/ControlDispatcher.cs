using MintServer.NteProtocol.Wire;
using MintServer.NteProtocol.Unreal;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Recv.Session;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv;

public static class ControlDispatcher
{
    private static readonly Logger Logger = new("MintServerControl");
    public static void Dispatch(MintServerSession session, BitReader reader)
    {
        var connection = session.Connection;
        var type = (byte)reader.Read(8);
        Logger.Debug($"Control {type} received on {connection.Id.Remote}; payload bits={reader.Remaining}.");
        switch ((ControlMessageId)type)
        {
            case ControlMessageId.Hello:
                SessionControlHandler.HandleHello(session, reader);
                if (!session.CloseRequested) Logger.Debug("Hello NetworkVersion validated; Challenge queued.");
                break;
            case ControlMessageId.NetSpeed:
                SessionControlHandler.HandleNetSpeed(connection, reader); break;
            case ControlMessageId.Login:
                SessionControlHandler.HandleLogin(session, reader);
                Logger.Debug("Control Login decoded; Welcome queued.");
                break;
            case ControlMessageId.Join:
                SessionControlHandler.HandleJoin(session);
                Logger.Debug($"Join decoded; controller valid={connection.Controller.Valid}, actor channels={connection.Channels.Count}.");
                break;
            case ControlMessageId.CloseReason:
                // UE control 23 is a bounded FString close reason, not a request for success.
                var reason = SessionControlHandler.HandleCloseReason(reader);
                Logger.Warn($"Client close reason: {reason}");
                session.RequestClose();
                break;
            default: Logger.Warn($"Unknown or server-only MintServer control message {type}; remaining bits={reader.Remaining}."); break;
        }
        if (reader.Remaining >= 8)
        {
            Logger.Debug($"Control {type} left {reader.Remaining} unread bits; next byte={reader.Read(8)}.");
        }
    }
}
