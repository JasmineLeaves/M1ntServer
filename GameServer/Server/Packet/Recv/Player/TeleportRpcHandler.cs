using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol.Wire;
using MintServer.Util;
using MintServer.NteProtocol;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class TeleportRpcHandler
{
    private static readonly Logger Logger = new("MintServerTeleport");

    public static void HandleMap(MintServerSession session, NetworkGuid actor, NetworkGuid target, MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        var expected = rpc == MintServerRpc.ServerMapIconTransfer ? world.Player.StateGuid : session.Connection.Controller;
        if (!expected.Valid || actor != expected || target != world.Actors[expected].Archetype) return;
        try
        {
            if (!reader.Bit()) return;
            string id;
            if (rpc == MintServerRpc.ServerMapIconTransfer)
            {
                id = reader.String();
                var mode = reader.Bit() ? reader.Read(8) : 0;
                if (mode != 0) return; // SellingIndulgences has separate business rules.
                id = world.Maps.ResolveIcon(id);
            }
            else
            {
                if (!TryReadTeleportName(reader, out id)) return;
            }
            if (reader.Remaining != 0 || string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl)) return;
            if (rpc == MintServerRpc.ServerActivateTeleport) world.Maps.Activate(id);
            else world.Maps.Travel(session.Connection.Controller, id);
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException
            or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        { Logger.Warn($"Map request rejected: {exception.Message}"); }
    }

    public static void Handle(MintServerSession session, NetworkGuid actor, BitReader reader)
    {
        if (actor != session.Connection.Controller || !actor.Valid) return;
        try
        {
            if (!reader.Bit()) return;
            if (!TryReadTeleportName(reader, out var id)) return;
            if (reader.Remaining != 0 || id.Length is 0 or > 128) return;
            if (session.World.Assets.MapRecords.Teleports.TryGetValue(id, out var point) && point.FromNativeTable)
            {
                session.World.Maps.Travel(actor, id);
                return;
            }
            if (!session.World.Map.Teleports.ContainsKey(id)
                && !session.World.Map.Scenes.Values.Any(scene => scene.Teleports.ContainsKey(id)))
            {
                Logger.Warn($"Teleport '{id}' has no verified coordinates for map '{session.World.Map.Id}'.");
                return;
            }
            var accepted = session.World.Player.TeleportTo(actor, id, out var result);
            if (accepted) Logger.Info(result);
            else Logger.Warn(result);
        }
        catch (InvalidDataException)
        {
            // Reject truncated names without changing the session or its saved position.
        }
    }

    private static bool TryReadTeleportName(BitReader reader, out string id)
    {
        id = "";
        if (reader.Bit()) return false; // Only observed text FNames are supported here.
        var text = reader.String();
        var number = reader.U32();
        if (text.Length == 0 || number > int.MaxValue) return false;
        id = number == 0 ? text : $"{text}_{number - 1}";
        return id.Length is > 0 and <= 128 && !id.Any(char.IsControl);
    }
}
