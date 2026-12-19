using MintServer.GameServer.Game.MintServer;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Server.Packet.Send.Player;

internal static class MapMarkSender
{
    internal static void Deleted(MintServerWorld world, string id)
    {
        if (!world.Profile.TryRpc(MintServerRpc.ClientDeleteMiniMapCustomMarkIcon, out var index)) return;
        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(index, writer =>
        {
            writer.Bit(true);
            writer.String(id);
            writer.Bit(false); // InMapIconID default
            writer.Bit(false); // InIconTransform default
        }));
    }
}
