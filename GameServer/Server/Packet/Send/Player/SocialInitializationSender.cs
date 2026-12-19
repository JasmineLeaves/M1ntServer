using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;

namespace MintServer.GameServer.Server.Packet.Send.Player;

public static class SocialInitializationSender
{
    public static void QueueInitialState(MintServerWorld world, NetworkGuid stateGuid)
    {
        if (world.Profile.UsesReferenceLayouts || !stateGuid.Valid) return;
        var target = world.ActorObject(stateGuid).Rpcs;
        if (world.Profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var channelIndex))
        {
            target.Add(PlayerRpcPackets.Build(channelIndex, writer => writer.String(ChannelIdFor(world))));
        }
        if (world.Profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var emojiIndex))
        {
            var emojis = LoadSavedEmojis(world);
            var writer = new BitWriter();
            SocialAndGachaWire.WriteSaveChatEmojis(writer, emojis);
            target.Add((emojiIndex, writer.Buffer));
        }
    }

    internal static string ChannelIdFor(MintServerWorld world) =>
        world.AccountId is { } id ? $"mint-world-{id}" : "mint-world-local";

    private static IReadOnlyList<string> LoadSavedEmojis(MintServerWorld world)
    {
        if (world.Player.Persistence?.Snapshot.Features.TryGetValue(SocialFeatureKeys.Emojis, out var value) == true)
            return value.Deserialize<string[]>() ?? [];
        return [];
    }
}