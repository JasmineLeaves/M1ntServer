using System.Text.Json;
using MintServer.Database;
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
    private const string EmojisFeatureKey = SocialFeatureKeys.Emojis;
    private static readonly Logger Logger = new("MintServerSocial");

    public static void Handle(MintServerSession session, NetworkGuid actor, NetworkGuid target,
        MintServerRpc rpc, BitReader reader)
    {
        var world = session.World;
        if (!RpcGuard.OwnsPlayerState(session, actor, target)) return;

        try
        {
            switch (rpc)
            {
                case MintServerRpc.Server_Friend_RPC:
                    HandleFriendRpc(session, SocialAndGachaWire.ReadHottaRpcMessage(reader));
                    break;

                case MintServerRpc.Server_UserCache_RPC:
                    HandleUserCacheRpc(session, SocialAndGachaWire.ReadHottaRpcMessage(reader));
                    break;

                case MintServerRpc.ServerSendChatEmojiMessage:
                {
                    var emojiText = SocialAndGachaWire.ReadChatEmojiMessage(reader);
                    if (world.SocialStore != null && world.AccountId is { } accountId)
                    {
                        var social = new SocialService(world.SocialStore);
                        social.Send(accountId, SocialService.Gm.Id, $"[emoji] {emojiText}");
                    }
                    if (world.Profile.TryRpc(MintServerRpc.ClientSendChatEmojiMessage, out var clientIdx))
                    {
                        var writer = new BitWriter();
                        SocialAndGachaWire.WriteClientChatEmojiMessage(writer, unlocked: true, emojiText);
                        world.ActorObject(world.Player.StateGuid).Rpcs.Add((clientIdx, writer.Buffer));
                    }
                    break;
                }

                case MintServerRpc.ServerReCreateChatChannel:
                {
                    if (reader.Remaining != 0) throw new InvalidDataException("Trailing data in ServerReCreateChatChannel.");
                    if (world.Profile.TryRpc(MintServerRpc.ClientUpdateChatChannelId, out var clientIdx))
                    {
                        world.ActorObject(world.Player.StateGuid).Rpcs.Add(PlayerRpcPackets.Build(clientIdx,
                            w => w.String(SocialInitializationSender.ChannelIdFor(world))));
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
            or JsonException or OverflowException or System.Data.DBConcurrencyException or Microsoft.Data.Sqlite.SqliteException)
        {
            Logger.Warn($"Rejected social RPC {rpc}: {ex.Message}");
        }
    }

    private static void HandleFriendRpc(MintServerSession session, HottaRpcEnvelope msg)
    {
        var world = session.World;
        var args = msg.Parameters;
        Logger.Debug($"Server_Friend_RPC received: type={msg.MessageType}, params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");
        if (world.SocialStore == null || world.Player.Persistence is not { } persistence) return;
        var accountId = persistence.Current.AccountId;
        var social = new SocialService(world.SocialStore);
        switch (msg.MessageType)
        {
            case ServerFriendRpcType.RefreshList:
            {
                if (args.Count > 1) throw new InvalidDataException("Unexpected friend list arguments.");
                if (args.Count == 1) _ = SocialAndGachaWire.UnwrapInt32(args[0]);
                SocialInitializationSender.PublishFriendList(session, accountId);
                SocialInitializationSender.QueueFriendRpc(world, ClientFriendRpcType.RefreshDelegate,
                    [SocialAndGachaWire.WrapInt32(0)]);
                break;
            }

            case ServerFriendRpcType.SendRequest:
            {
                if (args.Count != 1) throw new InvalidDataException("Friend request requires target ID.");
                var targetId = SocialDefaults.FromWireUid(SocialAndGachaWire.UnwrapInt64(args[0]));
                social.ChangeRelationship(accountId, targetId, "request");
                SocialInitializationSender.PublishFriendList(session, accountId);
                if (targetId != SocialService.Gm.Id && session.FindOnlinePeer(targetId) is { } peer)
                {
                    SocialInitializationSender.PublishUserCacheSingle(
                        peer, targetId, accountId, ServerUserCacheRpcType.ReadTypeIncomingRequest, result: 1);
                    SocialInitializationSender.PublishFriendList(peer, targetId);
                    SocialInitializationSender.QueueFriendRpc(peer.World, ClientFriendRpcType.RefreshDelegate,
                        [SocialAndGachaWire.WrapInt32(1)]);
                }
                break;
            }

            case ServerFriendRpcType.ReplyRequest:
            {
                if (args.Count != 2) throw new InvalidDataException("Friend accept/reject requires target ID and flag.");
                var targetId = SocialDefaults.FromWireUid(SocialAndGachaWire.UnwrapInt64(args[0]));
                var accept = SocialAndGachaWire.UnwrapBool(args[1]);
                social.ChangeRelationship(accountId, targetId, accept ? "accept" : "reject", requireMatch: true);
                SocialInitializationSender.QueueFriendRpc(world, ClientFriendRpcType.RequestReply, [
                    SocialAndGachaWire.WrapUInt64(checked((ulong)SocialDefaults.ToWireUid(targetId))),
                    SocialAndGachaWire.WrapBool(accept),
                    SocialAndGachaWire.WrapBool(true),
                ]);
                SocialInitializationSender.PublishFriendList(session, accountId);
                if (accept && session.FindOnlinePeer(targetId) is { } peer)
                {
                    SocialInitializationSender.QueueFriendRpc(peer.World, ClientFriendRpcType.RequestReply, [
                        SocialAndGachaWire.WrapUInt64(checked((ulong)accountId)),
                        SocialAndGachaWire.WrapBool(true),
                        SocialAndGachaWire.WrapBool(false),
                    ]);
                    SocialInitializationSender.PublishFriendList(peer, targetId);
                }
                break;
            }

            case ServerFriendRpcType.RemoveFriend:
            {
                if (args.Count != 2) throw new InvalidDataException("Friend removal requires target ID and addBlack flag.");
                var targetId = SocialDefaults.FromWireUid(SocialAndGachaWire.UnwrapInt64(args[0]));
                var addBlack = SocialAndGachaWire.UnwrapBool(args[1]);
                social.ChangeRelationship(accountId, targetId, addBlack ? "block" : "remove", requireMatch: true);
                SocialInitializationSender.QueueFriendRpc(world, ClientFriendRpcType.RemoveResult, [
                    SocialAndGachaWire.WrapUInt64(checked((ulong)SocialDefaults.ToWireUid(targetId))),
                    SocialAndGachaWire.WrapBool(addBlack),
                ]);
                SocialInitializationSender.PublishFriendList(session, accountId);
                if (targetId != SocialService.Gm.Id && session.FindOnlinePeer(targetId) is { } peer)
                {
                    SocialInitializationSender.QueueFriendRpc(peer.World, ClientFriendRpcType.RemoveResult, [
                        SocialAndGachaWire.WrapUInt64(checked((ulong)accountId)),
                        SocialAndGachaWire.WrapBool(false),
                    ]);
                    SocialInitializationSender.PublishFriendList(peer, targetId);
                }
                break;
            }

            case ServerFriendRpcType.RecommendList:
            {
                if (args.Count != 0) throw new InvalidDataException("Recommend list takes no arguments.");
                SocialInitializationSender.PublishRecommendList(session, accountId);
                SocialInitializationSender.QueueFriendRpc(world, ClientFriendRpcType.RecommendRefresh, []);
                break;
            }

            default:
                Logger.Debug($"Ignoring unverified Server_Friend_RPC message type {msg.MessageType}.");
                break;
        }
    }

    private static void HandleUserCacheRpc(MintServerSession session, HottaRpcEnvelope msg)
    {
        var world = session.World;
        var args = msg.Parameters;
        Logger.Debug($"Server_UserCache_RPC received: type={msg.MessageType}, params={args.Count} [{string.Join(",", args.Select(a => a.Type))}].");
        if (world.SocialStore == null || world.AccountId is not { } accountId) return;
        if (msg.MessageType != ServerUserCacheRpcType.ReadData)
        {
            Logger.Debug($"Ignoring unverified Server_UserCache_RPC message type {msg.MessageType}.");
            return;
        }
        if (args.Count != 2) throw new InvalidDataException("UserCache ReadData requires target ID and read type.");
        var targetId = SocialDefaults.FromWireUid(SocialAndGachaWire.UnwrapInt64(args[0]));
        var readType = SocialAndGachaWire.UnwrapInt32(args[1]);
        var result = readType == ServerUserCacheRpcType.ReadTypeDetail ? 2 : 1;
        SocialInitializationSender.PublishUserCacheSingle(session, accountId, targetId, readType, result);
    }
}
