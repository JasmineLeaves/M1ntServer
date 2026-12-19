using System.Collections.Frozen;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv;

public static class RpcDispatcher
{
    private static readonly Logger Logger = new("MintServerRPC");
    private static readonly FrozenDictionary<MintServerRpc, RpcRouteHandler> Handlers =
        RpcHandlerRegistry.Create(typeof(RpcRoutes));

    internal static int RegisteredRpcCount => Handlers.Count;
    internal static void ValidateRoutes() => _ = Handlers.Count;
    internal static bool HasRoute(MintServerRpc rpc) => Handlers.ContainsKey(rpc);

    public static void Dispatch(MintServerSession session, NetworkGuid actor, NetworkGuid target, uint index, BitReader reader)
    {
        var world = session.World;
        var layout = world.Actors.ContainsKey(target)
            ? world.ActorObject(target).Layout.Name
            : world.Objects[target].Layout.Name;
        if (!world.Profile.TryServerRpc(layout, index, out var rpc))
        {
            Logger.Warn($"Unhandled {layout} RPC {index} for profile {world.Profile.Id}");
            return;
        }
        if (!Handlers.TryGetValue(rpc, out var handler))
            throw new InvalidDataException($"Unexpected server RPC mapping: {rpc}");
        RpcGuard.Dispatch(handler, session, actor, target, rpc, reader);
    }
}