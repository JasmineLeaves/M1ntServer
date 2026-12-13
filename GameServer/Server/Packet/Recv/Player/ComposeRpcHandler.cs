using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class ComposeRpcHandler
{
    public const int ComposeMsgType = 0x63;
    public const int DecomposeMsgType = 0x65;
    private static readonly Logger Logger = new("MintServerCompose");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            var msg = SocialAndGachaWire.ReadHottaRpcMessage(reader);
            var args = msg.Parameters;
            Logger.Debug($"ServerComposeRPC: type={msg.MessageType} (0x{msg.MessageType:X}), params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");

            if (world.Player.InventoryRecipes == null)
                throw new InvalidOperationException("Inventory recipe service is unavailable for this session.");

            if (msg.MessageType is not (ComposeMsgType or DecomposeMsgType) || args.Count != 2)
                throw new InvalidDataException("Expected compose or decompose with an item ID and batch count.");

            var itemId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
            if (string.IsNullOrEmpty(itemId) || itemId.Length > 128 || itemId.Any(char.IsControl))
                throw new InvalidDataException("Invalid compose item ID.");

            var batches = checked((int)SocialAndGachaWire.UnwrapInt64(args[1]));
            if (batches is <= 0 or > 9999)
                throw new InvalidDataException($"Invalid compose batch count {batches}.");

            world.Player.InventoryRecipes.ExecuteRpc(msg.MessageType == DecomposeMsgType, itemId, batches);
            world.Mail.SyncInventory();

            if (world.Profile.TryRpc(MintServerRpc.ClientComposeRPC, out var clientIdx))
            {
                world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx,
                    w => SocialAndGachaWire.WriteHottaRpcMessage(w, new([
                        SocialAndGachaWire.WrapBool(true),
                        SocialAndGachaWire.WrapName(itemId),
                        SocialAndGachaWire.WrapInt32(batches)
                    ], msg.MessageType))));
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected ServerComposeRPC: {ex.Message}");
        }
    }
}
