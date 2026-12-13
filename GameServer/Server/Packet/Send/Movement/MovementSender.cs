using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;

namespace MintServer.GameServer.Server.Packet.Send.Movement;

public static class MovementSender
{
    public static void QueueAcknowledgement(MintServerWorld world)
    {
        if (!world.Player.TryTakeMoveAcknowledgement(out var timestamp)) return;
        world.ActorObject(world.Player.PawnGuid).Rpcs.Add(
            PlayerRpcPackets.AcknowledgeMove(timestamp, world.Profile));
    }
}
