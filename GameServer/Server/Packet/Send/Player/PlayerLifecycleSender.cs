using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.MintServer;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class PlayerLifecycleSender
{
    public static void QueueSpawn(MintServerWorld world, PlayerSpawnState spawn)
    {
        var controller = world.ActorObject(spawn.Controller);
        controller.Rpcs.Add(PlayerRpcPackets.Object(MintServerRpc.ClientSetHUD, world.HudClass, world.Profile));
        controller.Rpcs.Add(PlayerRpcPackets.Object(MintServerRpc.ClientRestart, spawn.Pawn, world.Profile));
    }

    public static void QueueHeartbeatResponse(MintServerWorld world, NetworkGuid actor)
    {
        world.ActorObject(actor).Rpcs.Add(PlayerRpcPackets.Build(world.Profile.Rpc(MintServerRpc.ClientHeartbeatResponse)));
    }

    public static void QueuePossessionRetry(MintServerWorld world, MintServerConnection connection)
    {
        if (!connection.Controller.Valid || !world.Player.TrySchedulePossessionRetry(out var pawn)) return;
        world.ActorObject(connection.Controller).Rpcs.Add(
            PlayerRpcPackets.Object(MintServerRpc.ClientRetryClientRestart, pawn, world.Profile));
    }
}
