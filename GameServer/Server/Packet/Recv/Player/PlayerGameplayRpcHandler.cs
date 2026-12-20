using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class PlayerGameplayRpcHandler
{
    private static readonly Logger Logger = new("MintServerTPSVehicle");
    private static readonly Logger GaitLogger = new("MintServerGait");
    private static int _loggedGaitRejects;

    public static void HandleSetGait(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        if (rpc != MintServerRpc.ServerSetGaitRPC
            || !RpcGuard.OwnsPlayerState(session, actor, target, requirePossession: false)) return;

        var startPosition = reader.Position;
        var totalBits = reader.Remaining;
        try
        {
            var newGait = CharacterActionWire.EnumParam(reader,
                bits: MintServerProtocolProfiles.GaitBits,
                maxExclusive: MintServerProtocolProfiles.GaitMax);
            var requestMode = CharacterActionWire.EnumParam(reader,
                bits: MintServerProtocolProfiles.GaitRequestModeBits,
                maxExclusive: MintServerProtocolProfiles.GaitRequestModeMax);
            var source = CharacterActionWire.NameParam(reader);
            var priority = CharacterActionWire.Int32Param(reader);
            CharacterActionWire.End(reader);

            session.World.Actions.SetGait(newGait, requestMode, source, priority);
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException
            or ArgumentOutOfRangeException)
        {
            if (Interlocked.Increment(ref _loggedGaitRejects) <= 16)
                GaitLogger.Warn($"Rejected {rpc}: {exception.Message} (bits={totalBits}, hex={GachaRpcHandler.PeekHex(reader, startPosition)})");
            else
                GaitLogger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        if (rpc != MintServerRpc.ServerRequestTPSVehicleLean
            || !session.World.Actions.OwnsPawn(session.Connection.Controller, actor, target)) return;

        try
        {
            if (!reader.Bit()) throw new InvalidDataException("Missing bPressed parameter.");
            var pressed = reader.Bit();
            if (!reader.Bit()) throw new InvalidDataException("Missing RequestID parameter.");
            var requestId = checked((ushort)reader.Read(16));
            CharacterActionWire.End(reader);

            var world = session.World;
            var pawn = world.ActorObject(actor).Layout;
            var vehicle = pawn.Get<NetworkGuid>("current_interact_vehicle");
            var accepted = world.Profile.ClientVersion == "1.6.5"
                && world.Actions.IsInState(CharacterState.Driving)
                && vehicle.Valid && world.Actors.ContainsKey(vehicle) && vehicle != actor;
            if (accepted)
                pawn.Set("tps_vehicle_lean_requested", pressed);
            world.ActorObject(actor).Rpcs.Add(PlayerRpcPackets.Build(
                world.Profile.Rpc(MintServerRpc.ClientConfirmTPSVehicleLean), writer =>
                {
                    writer.Bit(true);
                    writer.Write(16, requestId);
                    writer.Bit(true);
                    writer.Bit(accepted);
                }));
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException
            or ArgumentOutOfRangeException)
        {
            Logger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }

}
