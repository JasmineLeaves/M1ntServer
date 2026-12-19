using System.Text.Json;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv;

internal static class RpcGuard
{
    private static readonly Logger Logger = new("MintServerRPC");

    public static bool OwnsPlayerState(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        bool requirePossession = true)
    {
        var player = session.World.Player;
        if (requirePossession && !player.PossessionAcknowledged) return false;
        var stateGuid = player.StateGuid;
        return stateGuid.Valid && actor == stateGuid
            && session.World.Actors.TryGetValue(stateGuid, out var state)
            && target == state.Archetype;
    }

    public static void Dispatch(RpcRouteHandler handler, MintServerSession session, NetworkGuid actor,
        NetworkGuid target, MintServerRpc rpc, BitReader reader)
    {
        try
        {
            handler(session, actor, target, rpc, reader);
        }
        catch (Exception exception) when (IsRejectedInput(exception))
        {
            Logger.Warn($"Rejected {rpc} RPC: {exception.Message}");
        }
    }

    private static bool IsRejectedInput(Exception exception) => exception is InvalidDataException
        or InvalidOperationException or ArgumentException or OverflowException or JsonException
        or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException;
}