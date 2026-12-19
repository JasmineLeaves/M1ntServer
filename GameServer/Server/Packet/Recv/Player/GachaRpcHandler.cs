using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.GameServer.Server.Packet.Recv;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class GachaRpcHandler
{
    private static readonly Logger Logger = new("MintServerGacha");
    private static int _loggedRejectPayloads;

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target)) return;

        var startPosition = reader.Position;
        var totalBits = reader.Length - startPosition;
        try
        {
            switch (rpc)
            {
                case MintServerRpc.ServerGashaponRPC:
                {
                    // FRepLayout::ReceivePropertiesForRPC (1.5.14 0x1447eb63d..0x1447eb6b2):
                    // non-bool RPC parameters are preceded by a bHasParam bit (0 => default 0).
                    var msgType = reader.Bit() ? unchecked((int)reader.U32()) : 0;
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerGashaponRPC.");
                    world.Gacha.HandleGashapon(world.Player.StateGuid, msgType, args);
                    break;
                }
                case MintServerRpc.ServerGashaponLotteryRpc:
                {
                    var msgType = (GashaponLotteryMsgCTS)(reader.Bit() ? reader.Read(3) : 0UL);
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerGashaponLotteryRpc.");
                    world.Gacha.HandleGashaponLottery(world.Player.StateGuid, msgType, args);
                    break;
                }
                case MintServerRpc.ServerMonopolyRpc:
                {
                    var msgType = (MonopolyRpcMsgCToS)(reader.Bit() ? reader.Read(4) : 0UL);
                    var args = SocialAndGachaWire.ReadWrapperArray(reader);
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerMonopolyRpc.");
                    world.Gacha.HandleMonopoly(world.Player.StateGuid, msgType, args);
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException
            or System.Text.Json.JsonException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Interlocked.Increment(ref _loggedRejectPayloads) <= 16)
                Logger.Warn($"Rejected gacha RPC {rpc}: {ex.Message} (bits={totalBits}, hex={PeekHex(reader, startPosition)})");
            else
                Logger.Warn($"Rejected gacha RPC {rpc}: {ex.Message}");
        }
    }

    internal static string PeekHex(BitReader reader, int startPosition, int maxBytes = 64)
    {
        var saved = reader.Position;
        try
        {
            reader.Position = startPosition;
            var bits = Math.Min(reader.Remaining, maxBytes * 8);
            var bytes = new byte[(bits + 7) / 8];
            for (var i = 0; i < bits; i++)
                if (reader.Bit()) bytes[i / 8] |= (byte)(1 << (i % 8));
            return Convert.ToHexString(bytes);
        }
        finally { reader.Position = saved; }
    }
}
