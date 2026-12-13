using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class GachaRpcHandler
{
    private static readonly Logger Logger = new("MintServerGacha");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            var ownedBefore = world.Player.Persistence?.Current.Characters.Count ?? 0;
            switch (rpc)
            {
                case MintServerRpc.ServerGashaponRPC:
                {
                    var msgType = unchecked((int)reader.U32());
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerGashaponRPC.");
                    world.Gacha.HandleGashapon(world.Player.StateGuid, msgType, args);
                    break;
                }
                case MintServerRpc.ServerGashaponLotteryRpc:
                {
                    var msgType = (GashaponLotteryMsgCTS)reader.Read(3);
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerGashaponLotteryRpc.");
                    world.Gacha.HandleGashaponLottery(world.Player.StateGuid, msgType, args);
                    break;
                }
                case MintServerRpc.ServerMonopolyRpc:
                {
                    var msgType = (MonopolyRpcMsgCToS)reader.Read(4);
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerMonopolyRpc.");
                    world.Gacha.HandleMonopoly(world.Player.StateGuid, msgType, args);
                    break;
                }
            }
            if (world.Player.Persistence?.Current.Characters.Count > ownedBefore)
                PlayerInitializationSender.QueueNewCharacters(world, session.Connection, ownedBefore);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException
            or System.Text.Json.JsonException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected gacha RPC {rpc}: {ex.Message}");
        }
    }
}
