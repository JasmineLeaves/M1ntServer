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
    private static long _operationSeq;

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

            if (args.Count < 1)
                throw new InvalidDataException("Compose RPC requires an item ID parameter.");

            var itemId = SocialAndGachaWire.UnwrapNameOrString(args[0]).Trim();
            if (string.IsNullOrEmpty(itemId) || itemId.Length > 128 || itemId.Any(char.IsControl))
                throw new InvalidDataException("Invalid compose item ID.");

            var batches = 1;
            if (args.Count >= 2 && args[1].Type is ParameterWrapperType.Int32 or ParameterWrapperType.Int64 or ParameterWrapperType.UInt32 or ParameterWrapperType.UInt64)
                batches = checked((int)SocialAndGachaWire.UnwrapInt64(args[1]));
            if (batches is <= 0 or > 9999)
                throw new InvalidDataException($"Invalid compose batch count {batches}.");

            var decompose = msg.MessageType == DecomposeMsgType;
            var opId = $"rpc-compose-{(decompose ? "dec" : "cmp")}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Interlocked.Increment(ref _operationSeq)}";
            var applied = world.Player.InventoryRecipes.Execute(decompose, itemId, batches, opId);
            if (applied) world.Mail.SyncInventory();

            if (world.Profile.TryRpc(MintServerRpc.ClientComposeRPC, out var clientIdx))
            {
                world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx,
                    w => SocialAndGachaWire.WriteHottaRpcMessage(w, new([
                        SocialAndGachaWire.WrapBool(applied),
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
