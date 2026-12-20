using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class CampPlanNameRpcHandler
{
    private static readonly Logger Logger = new("MintServerCampPlans");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target, requirePossession: false)) return;

        try
        {
            if (!reader.Bit()) throw new InvalidDataException("Missing camp plan index.");
            var planIndex = unchecked((int)reader.U32());
            if (!reader.Bit()) throw new InvalidDataException("Missing camp room ID.");
            var roomId = reader.String();
            if (!reader.Bit()) throw new InvalidDataException("Missing camp plan name.");
            var planName = reader.String();
            CharacterActionWire.End(reader);

            if (world.Profile.ClientVersion == "1.6.5")
                world.Player.SetCampPlanName(roomId, planIndex, planName);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException
            or ArgumentException or OverflowException or System.Data.DBConcurrencyException
            or Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException)
        {
            Logger.Warn($"Rejected ServerSetCampPlanName: {exception.Message}");
        }
    }
}
