using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class WorldLevelRpcHandler
{
    private static readonly Logger Logger = new("MintServerWorldLevel");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target) || world.Player.WorldLevels == null) return;
        try
        {
            var request = WorldLevelWire.Read(reader);
            var result = world.Player.WorldLevels.Execute(request.MessageType, request.Arguments);
            if (!result.Changed) return;
            var state = world.ActorObject(world.Player.StateGuid);
            state.Rpcs.Add(WorldLevelPackets.Notify(result, world.Profile));
            state.Rpcs.Add(WorldLevelPackets.Rpc(result, world.Profile));
            world.Mail.SyncInventory();
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerWorldLevelRPC: {exception.Message}");
        }
    }
}
