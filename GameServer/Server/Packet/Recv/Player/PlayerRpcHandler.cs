using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class PlayerRpcHandler
{
    private static readonly Logger ActionLogger = new("MintServerActions");

    public static void HandleChangeCharacter(MintServerSession session, NetworkGuid actor, BitReader reader)
    {
        if (actor != session.World.Player.PawnGuid) return;
        try
        {
            if (!reader.Bit()) throw new InvalidDataException("Missing character item identity.");
            var slot = reader.U32();
            var serial = reader.U32();
            if (!reader.Bit()) throw new InvalidDataException("Missing character ID.");
            var name = reader.Name();
            CharacterActionWire.End(reader);
            if (name.Text is not { } id || string.IsNullOrWhiteSpace(id)) return;
            if (!session.World.Player.ChangeCharacter(session.Connection, slot, serial, id, out var result))
                ActionLogger.Warn(result);
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException
            or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            ActionLogger.Warn($"Rejected character change: {exception.Message}");
        }
    }

    public static void HandleAcknowledgePossession(
        MintServerWorld world,
        MintServerConnection connection,
        NetworkGuid actor,
        BitReader reader)
    {
        if (!world.Profile.UsesReferenceLayouts)
        {
            if (actor != connection.Controller || !reader.Bit()) return;
            var pawn = new NetworkGuid(reader.Packed());
            if (reader.Remaining == 0) world.Player.AcknowledgePossession(connection.Controller, pawn);
            return;
        }

        _ = reader.Bit();
        world.Player.AcknowledgePossession(connection.Controller, new(reader.Packed()));
    }

    public static void HandleSetLockDirection(MintServerWorld world) => world.Player.SetLockDirection();

    public static void HandleHeartbeat(MintServerWorld world, NetworkGuid actor) =>
        PlayerLifecycleSender.QueueHeartbeatResponse(world, actor);

    public static void HandleRename(MintServerWorld world, BitReader reader)
    {
        _ = reader.Bit();
        world.Player.Rename(reader.String());
    }
}
