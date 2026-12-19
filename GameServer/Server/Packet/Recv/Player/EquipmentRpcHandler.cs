using System.Text.Json;
using MintServer.GameServer.Game.MintServer.Player;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class EquipmentRpcHandler
{
    private static readonly Logger Logger = new("MintServerEquipment");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target)) return;

        try
        {
            var service = new EquipmentService(world.Player.Persistence
                ?? throw new InvalidOperationException("Equipment requires a player save."), world.Assets);
            var item = ReadItemNetId(reader);
            switch (rpc)
            {
                case MintServerRpc.ServerCharacterForkChange:
                case MintServerRpc.ServerCharacterForkUnequiped:
                    var fork = ReadItemNetId(reader);
                    CharacterActionWire.End(reader);
                    service.Equip(item, fork, rpc == MintServerRpc.ServerCharacterForkUnequiped);
                    break;
                case MintServerRpc.ServerEquipmentItemLocked:
                case MintServerRpc.ServerForkItemLocked:
                    var locked = reader.Bit();
                    CharacterActionWire.End(reader);
                    service.SetLocked(item, rpc == MintServerRpc.ServerForkItemLocked, locked);
                    break;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or JsonException or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected {rpc}: {ex.Message}");
        }
    }

    private static CharacterItemId ReadItemNetId(BitReader reader) =>
        reader.Bit() ? new(reader.U32(), reader.U32()) : throw new InvalidDataException("Missing item identity.");
}
