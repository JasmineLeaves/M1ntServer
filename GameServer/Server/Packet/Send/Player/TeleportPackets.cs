using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class TeleportPackets
{
    public static (uint Index, BitBuffer Data) EnterLevelTransfer(MintServerProtocolProfile profile,
        string level, UnrealVector position, UnrealRotation rotation, UnrealVector scale, UnrealVector camera)
    {
        var writer = new BitWriter();
        writer.Bit(true);
        writer.Write(7, (byte)CharacterState.LevelTransfer);
        writer.U32(5);
        static void Text(BitWriter output, string value) { output.Write(8, 12); output.String(value); }
        Text(writer, level);
        Text(writer, FormattableString.Invariant($"{position.X:R},{position.Y:R},{position.Z:R}|{rotation.Pitch:R},{rotation.Yaw:R},{rotation.Roll:R}|{scale.X:R},{scale.Y:R},{scale.Z:R}"));
        writer.Write(8, 4); writer.U32(1);
        Text(writer, "");
        writer.Write(8, 16); writer.Vector(camera);
        writer.U32(0); // FParameterWrapperArray::NetSerialize (0x6bdc980): uint32 count = 0.
        writer.F32(0);
        writer.Write(2, (byte)StateExecutionPolicy.Client);
        default(CurrentPredictionKey).Write(writer);
        writer.Bit(false);
        return (profile.Rpc(MintServerRpc.SendEnterStateRequestToClient), writer.Buffer);
    }

    public static (uint Index, BitBuffer Data) SetLocation(MintServerProtocolProfile profile, UnrealVector location,
        UnrealRotation? rotation = null) =>
        PlayerRpcPackets.Build(profile.Rpc(MintServerRpc.ClientSetLocation), writer =>
        {
            writer.Vector(location);
            if (rotation is { ShouldSerialize: true } value)
            {
                writer.Bit(true);
                writer.Rotation(value);
            }
            else
            {
                // Omitted NewRotation uses the reflected zero-initialized parameter.
                writer.Bit(false);
            }
        });
}
