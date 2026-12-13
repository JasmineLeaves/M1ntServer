using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Inventory;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class CharacterCultivationRpcHandler
{
    private static readonly Logger Logger = new("MintServerCultivation");
    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[actor].Archetype || world.Player.Cultivation == null) return;
        try
        {
            var request = CharacterCultivationWire.Read(rpc, reader);
            var result = world.Player.Cultivation.Execute(rpc, request);
            if (!result.Changed) return;
            world.Player.RefreshCharacterCultivation(result);
            world.Mail.SyncInventory();
            var details = world.Player.GetActorItemsSnapshot();
            world.ActorObject(session.Connection.Controller).Rpcs.Add(InventoryRpcPackets.UpdateCharacterItems(
                details.Inventory, details.Details.Where(item => item.Slot == result.After.Slot && item.Serial == result.After.Serial).ToArray(), world.Profile));
            if (CharacterCultivationPackets.Result(result, world.Profile) is { } response) world.ActorObject(actor).Rpcs.Add(response);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or OverflowException
            or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected {rpc}: {exception.Message}");
        }
    }
}
