using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Server.MintServer;
using MintServer.GameServer.Server.Packet.Send.Player;
using MintServer.NteProtocol;
using MintServer.NteProtocol.Wire;
using MintServer.Util;

namespace MintServer.GameServer.Server.Packet.Recv.Player;

public static class SocialRpcHandler
{
    private const string EmojisFeatureKey = "social.emojis.v1";
    private const string RemarksFeatureKey = "social.remarks.v1";
    private static readonly Logger Logger = new("MintServerSocial");

    public static void QueueInitialState(MintServerWorld world, NetworkGuid stateGuid)
    {
        if (world.Profile.UsesReferenceLayouts || !stateGuid.Valid) return;
        var target = world.ActorObject(stateGuid).Rpcs;
        if (world.Profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var chIdx))
        {
            target.Add(PlayerRpcPackets.Build(chIdx, w =>
            {
                w.Bit(true);
                w.String(ChannelIdFor(world));
            }));
        }
        if (world.Profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var emojiIdx))
        {
            var emojis = LoadSavedEmojis(world);
            target.Add(PlayerRpcPackets.Build(emojiIdx, w => SocialAndGachaWire.WriteSaveChatEmojis(w, emojis)));
        }
    }

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!world.Player.PossessionAcknowledged || !world.Player.StateGuid.Valid || actor != world.Player.StateGuid
            || target != world.Actors[world.Player.StateGuid].Archetype)
            return;

        try
        {
            switch (rpc)
            {
                case MintServerRpc.Server_Friend_RPC:
                    HandleFriendRpc(world, SocialAndGachaWire.ReadHottaRpcMessage(reader));
                    break;

                case MintServerRpc.ServerSendChatEmojiMessage:
                {
                    var emojiText = SocialAndGachaWire.ReadChatEmojiMessage(reader);
                    if (world.Database != null && world.AccountId is { } accountId)
                    {
                        var social = new SocialService(world.Database.Social);
                        social.Send(accountId, SocialService.Gm.Id, $"[emoji] {emojiText}");
                    }
                    if (world.Profile.TryRpc(MintServerRpc.ClientSendChatEmojiMessage, out var clientIdx))
                    {
                        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx,
                            w => SocialAndGachaWire.WriteClientChatEmojiMessage(w, unlocked: true, emojiText)));
                    }
                    break;
                }

                case MintServerRpc.ServerReCreateChatChannel:
                {
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerReCreateChatChannel.");
                    if (world.Profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var clientIdx))
                    {
                        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx, w =>
                        {
                            w.Bit(true);
                            w.String(ChannelIdFor(world));
                        }));
                    }
                    break;
                }

                case MintServerRpc.ServerUpdateSaveChatEmojis:
                {
                    var emojis = SocialAndGachaWire.ReadSaveChatEmojis(reader);
                    world.Player.Persistence?.SetFeature(EmojisFeatureKey, JsonSerializer.SerializeToElement(emojis));
                    if (world.Profile.TryRpc(MintServerRpc.ClientUpdateSaveChatEmojis, out var clientIdx))
                    {
                        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx,
                            w => SocialAndGachaWire.WriteSaveChatEmojis(w, emojis)));
                    }
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException
            or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected social RPC {rpc}: {ex.Message}");
        }
    }

    private static void HandleFriendRpc(MintServerWorld world, HottaRpcEnvelope msg)
    {
        var args = msg.Parameters;
        Logger.Debug($"Server_Friend_RPC received: type={msg.MessageType}, params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");
        var social = world.Database != null ? new SocialService(world.Database.Social) : null;
        var accountId = world.AccountId;
        switch (msg.MessageType)
        {
            case FriendRpcType.SyncList:
            case FriendRpcType.RefreshList:
            {
                var friendCount = 1; // Includes built-in GM friend when DB is unavailable.
                if (social != null && accountId is { } id)
                    friendCount = social.Snapshot(id).Friends.Count;
                QueueFriendReply(world, FriendRpcType.SyncList, [SocialAndGachaWire.WrapInt32(friendCount)]);
                break;
            }

            case FriendRpcType.RequestResult:
            {
                if (args.Count < 2) throw new InvalidDataException("Friend accept/reject requires target ID and flag.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var accept = SocialAndGachaWire.UnwrapBool(args[1]);
                var tips = args.Count >= 3 && SocialAndGachaWire.UnwrapBool(args[2]);
                if (social != null && accountId is { } ownerId)
                    social.ChangeRelationship(ownerId, targetId, accept ? "accept" : "reject");
                QueueFriendReply(world, FriendRpcType.RequestResult, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapBool(accept),
                    SocialAndGachaWire.WrapBool(tips),
                ]);
                break;
            }

            case FriendRpcType.BlockResult:
            {
                if (args.Count < 2) throw new InvalidDataException("Friend block update requires target ID and flag.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var block = SocialAndGachaWire.UnwrapBool(args[1]);
                if (social != null && accountId is { } ownerId)
                    social.ChangeRelationship(ownerId, targetId, block ? "block" : "unblock");
                QueueFriendReply(world, FriendRpcType.BlockResult, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapBool(block),
                ]);
                break;
            }

            case FriendRpcType.RemarkUpdate:
            {
                if (args.Count < 2) throw new InvalidDataException("Friend remark update requires target ID and string.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var remark = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                if (world.Player.Persistence is { } persistence)
                {
                    var remarks = persistence.Snapshot.Features.TryGetValue(RemarksFeatureKey, out var el)
                        ? el.Deserialize<Dictionary<long, string>>() ?? []
                        : [];
                    remarks[targetId] = remark;
                    persistence.SetFeature(RemarksFeatureKey, JsonSerializer.SerializeToElement(remarks));
                }
                QueueFriendReply(world, FriendRpcType.RemarkUpdate, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapString(remark),
                ]);
                break;
            }

            case FriendRpcType.OnlineState:
            {
                if (args.Count >= 1 && args[0].Type is ParameterWrapperType.Int64 or ParameterWrapperType.Int32)
                {
                    var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                    var isOnline = targetId == SocialService.Gm.Id || targetId == accountId;
                    QueueFriendReply(world, FriendRpcType.OnlineState, [
                        SocialAndGachaWire.WrapInt64(targetId),
                        SocialAndGachaWire.WrapBool(isOnline),
                    ]);
                }
                else
                {
                    QueueFriendReply(world, FriendRpcType.OnlineState, args);
                }
                break;
            }

            case FriendRpcType.RemoveOrReject:
            {
                if (args.Count < 1) throw new InvalidDataException("Friend removal requires target ID.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                if (social != null && accountId is { } ownerId)
                    social.ChangeRelationship(ownerId, targetId, "remove");
                QueueFriendReply(world, FriendRpcType.RemoveOrReject, [SocialAndGachaWire.WrapInt64(targetId)]);
                break;
            }

            default:
                // Request friend if sender passes targetId in another message code
                if (social != null && accountId is { } senderId && args.Count >= 1
                    && args[0].Type is ParameterWrapperType.Int64 or ParameterWrapperType.Int32)
                {
                    var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                    if (targetId != senderId)
                        social.ChangeRelationship(senderId, targetId, "request");
                }
                QueueFriendReply(world, msg.MessageType, args);
                break;
        }
    }

    private static void QueueFriendReply(MintServerWorld world, int type, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (world.Profile.TryRpc(MintServerRpc.Client_Friend_RPC, out var idx))
        {
            world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(idx,
                w => SocialAndGachaWire.WriteHottaRpcMessage(w, new(args, type))));
        }
    }

    private static string ChannelIdFor(MintServerWorld world) =>
        world.AccountId is { } id ? $"mint-world-{id}" : "mint-world-local";

    private static IReadOnlyList<string> LoadSavedEmojis(MintServerWorld world)
    {
        if (world.Player.Persistence?.Snapshot.Features.TryGetValue(EmojisFeatureKey, out var el) == true)
            return el.Deserialize<string[]>() ?? [];
        return [];
    }
}
