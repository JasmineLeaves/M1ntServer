using System.Text.Json;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Server.Packet.Recv;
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
            case FriendRpcType.SyncList:
            case FriendRpcType.RefreshList:
            {
                if (args.Count != 0) throw new InvalidDataException("Unexpected friend list arguments.");
                var friendCount = social.Snapshot(accountId).Friends.Count;
                QueueFriendReply(world, FriendRpcType.SyncList, [SocialAndGachaWire.WrapInt32(friendCount)]);
                break;
            }

            case FriendRpcType.RequestResult:
            {
                if (args.Count is < 2 or > 3) throw new InvalidDataException("Friend accept/reject requires target ID and flag.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var accept = SocialAndGachaWire.UnwrapBool(args[1]);
                var tips = args.Count >= 3 && SocialAndGachaWire.UnwrapBool(args[2]);
                social.ChangeRelationship(accountId, targetId, accept ? "accept" : "reject", requireMatch: true);
                QueueFriendReply(world, FriendRpcType.RequestResult, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapBool(accept),
                    SocialAndGachaWire.WrapBool(tips),
                ]);
                break;
            }

            case FriendRpcType.BlockResult:
            {
                if (args.Count != 2) throw new InvalidDataException("Friend block update requires target ID and flag.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var block = SocialAndGachaWire.UnwrapBool(args[1]);
                social.ChangeRelationship(accountId, targetId, block ? "block" : "unblock", requireMatch: true);
                QueueFriendReply(world, FriendRpcType.BlockResult, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapBool(block),
                ]);
                break;
            }

            case FriendRpcType.RemarkUpdate:
            {
                if (args.Count != 2) throw new InvalidDataException("Friend remark update requires target ID and string.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                var remark = SocialAndGachaWire.UnwrapNameOrString(args[1]);
                social.SetRemark(persistence, targetId, remark);
                QueueFriendReply(world, FriendRpcType.RemarkUpdate, [
                    SocialAndGachaWire.WrapInt64(targetId),
                    SocialAndGachaWire.WrapString(remark),
                ]);
                break;
            }

            case FriendRpcType.OnlineState:
            {
                if (args.Count != 1) throw new InvalidDataException("Online state requires one friend ID.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                if (targetId != accountId && !social.IsFriend(accountId, targetId)) return;
                var isOnline = targetId == SocialService.Gm.Id || session.IsAccountOnline(targetId);
                QueueFriendReply(world, FriendRpcType.OnlineState, [
                    SocialAndGachaWire.WrapInt64(targetId), SocialAndGachaWire.WrapBool(isOnline)
                ]);
                break;
            }

            case FriendRpcType.RemoveOrReject:
            {
                if (args.Count != 1) throw new InvalidDataException("Friend removal requires target ID.");
                var targetId = SocialAndGachaWire.UnwrapInt64(args[0]);
                social.ChangeRelationship(accountId, targetId, "remove", requireMatch: true);
                QueueFriendReply(world, FriendRpcType.RemoveOrReject, [SocialAndGachaWire.WrapInt64(targetId)]);
                break;
            }

            default:
                Logger.Debug($"Ignoring unverified friend message type {msg.MessageType}.");
                break;
        }
    }

    private static void QueueFriendReply(MintServerWorld world, int type, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (world.Profile.TryRpc(MintServerRpc.Client_Friend_RPC, out var idx))
        {
            var writer = new BitWriter();
            SocialAndGachaWire.WriteHottaRpcMessage(writer, new(args, type));
            world.ActorObject(world.Player.StateGuid).Rpcs.Add((idx, writer.Buffer));
        }
    }

}
