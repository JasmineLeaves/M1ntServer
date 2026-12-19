using System.Collections.Frozen;
using System.Reflection;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Recv;

internal delegate void RpcRouteHandler(MintServerSession session, NetworkGuid actor, NetworkGuid target,
    MintServerRpc rpc, BitReader reader);

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
internal sealed class RpcHandlerAttribute(params MintServerRpc[] rpcs) : Attribute
{
    public IReadOnlyList<MintServerRpc> Rpcs { get; } = rpcs;
}

internal static class RpcHandlerRegistry
{
    public static FrozenDictionary<MintServerRpc, RpcRouteHandler> Create(Type routesType)
    {
        var handlers = new Dictionary<MintServerRpc, RpcRouteHandler>();
        var methods = routesType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        foreach (var method in methods)
        {
            var attributes = method.GetCustomAttributes<RpcHandlerAttribute>(inherit: false).ToArray();
            if (attributes.Length == 0) continue;
            var handler = method.CreateDelegate<RpcRouteHandler>();
            foreach (var rpc in attributes.SelectMany(attribute => attribute.Rpcs))
            {
                if (!Enum.IsDefined(rpc))
                    throw new InvalidOperationException($"RPC route {method.Name} declares undefined value {(int)rpc}.");
                if (!handlers.TryAdd(rpc, handler))
                    throw new InvalidOperationException($"RPC {rpc} has more than one registered handler.");
            }
        }
        if (handlers.Count == 0)
            throw new InvalidOperationException($"No [RpcHandler] routes were found on {routesType.FullName}.");
        return handlers.ToFrozenDictionary();
    }
}