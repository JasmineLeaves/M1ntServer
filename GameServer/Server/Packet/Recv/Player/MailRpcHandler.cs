using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class MailRpcHandler
{
    private static readonly Logger Logger = new("MintServerMail");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype) return;
        try
        {
            var request = MailWire.Read(reader); // Validate the complete request before changing durable state.
            world.Mail.Execute(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException
            or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected mail request: {exception.Message}");
        }
    }
}
