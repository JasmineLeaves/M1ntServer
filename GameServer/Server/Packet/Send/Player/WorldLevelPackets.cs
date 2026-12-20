using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer.Player;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class WorldLevelPackets
{
    public static (uint Index, BitBuffer Data) Notify(WorldLevelResult result, MintServerProtocolProfile profile) =>
        PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientNotifyWorldLevelChange), writer =>
        {
            writer.Bit(true); writer.U32(result.OldWorldLevel);
            writer.Bit(true); writer.U32(result.NewWorldLevel);
        });

    public static (uint Index, BitBuffer Data) Rpc(WorldLevelResult result, MintServerProtocolProfile profile) =>
        PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientWorldLevelRPC), writer =>
        {
            writer.Bit(true); writer.U32(unchecked((uint)result.MessageType));
            SocialAndGachaWire.WriteWrapperArray(writer,
                [SocialAndGachaWire.WrapInt32(checked((int)result.NewWorldLevel))]);
        });
}
