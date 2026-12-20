using System.Text.Json;
using MintServer.Authentication;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.GameServer.Server.MintServer;
using MintServer.NteProtocol;
using MintServer.NteProtocol.GameSdk;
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

    public static void PublishInitialFriendList(MintServerSession session)
    {
        var world = session.World;
        if (world.Profile.UsesReferenceLayouts || world.SocialStore == null || world.AccountId is not { } accountId) return;
        PublishFriendList(session, accountId);
    }

    public static bool PublishFriendList(MintServerSession session, long accountId)
    {
        var world = session.World;
        if (world.SocialStore == null) return false;
        var social = new SocialService(world.SocialStore);
        var snapshot = social.Snapshot(accountId);
        var outgoing = social.OutgoingRequests(accountId);
        var remarks = SocialService.ReadRemarks(world.Player.SavedData);
        var entries = new List<SocialFriendEntry>(snapshot.Friends.Count + snapshot.Requests.Count + outgoing.Count + snapshot.Blocked.Count);

        void Append(SocialProfile profile, EFriendState state)
        {
            var detail = social.ProfileDetails(profile.Id);
            var remark = remarks.GetValueOrDefault(profile.Id, "");
            var online = profile.IsBot || session.IsAccountOnline(profile.Id);
            var wireUid = SocialDefaults.ToWireUid(profile.Id);
            entries.Add(new(state, wireUid, remark, SocialCustomDataArchive.DefaultFriendTimestampSeconds, ToSummary(detail, online, wireUid)));
        }

        foreach (var friend in snapshot.Friends) Append(friend, EFriendState.Friend);
        foreach (var request in snapshot.Requests) Append(request, EFriendState.BeApply);
        foreach (var pending in outgoing) Append(pending, EFriendState.Apply);
        foreach (var blocked in snapshot.Blocked) Append(blocked, EFriendState.Blacklist);

        var payload = SocialCustomDataArchive.BuildFriendList(accountId, entries);
        return world.PublishCustomData(new((int)CustomDataType.FriendList, payload));
    }

    public static bool PublishUserCacheSingle(MintServerSession session, long viewerId, long targetId, int readType, int result)
    {
        var world = session.World;
        if (world.SocialStore == null) return false;
        var social = new SocialService(world.SocialStore);
        var details = social.ProfileDetails(targetId);
        var online = details.IsBot || session.IsAccountOnline(targetId);
        var summary = ToSummary(details, online, SocialDefaults.ToWireUid(targetId));
        SocialUserDetail? userDetail = readType == ServerUserCacheRpcType.ReadTypeDetail
            ? new(
                WorldLevel: (int)Math.Max(1, details.WorldLevel),
                PlayDay: 1,
                FigureNum: 1,
                CharacterNum: Math.Max(1, details.CharacterCount),
                AchievementNum: 0,
                ForkNum: 0)
            : null;
        var payload = SocialCustomDataArchive.BuildUserCacheSingle(viewerId, readType, result, summary, userDetail);
        return world.PublishCustomData(new((int)CustomDataType.UserCache, payload));
    }

    public static bool PublishRecommendList(MintServerSession session, long viewerId, int limit = 20)
    {
        var world = session.World;
        if (world.SocialStore == null) return false;
        var social = new SocialService(world.SocialStore);
        var list = social.Recommendations(viewerId, limit)
            .Select(profile => ToSummary(social.ProfileDetails(profile.Id), session.IsAccountOnline(profile.Id),
                SocialDefaults.ToWireUid(profile.Id)))
            .ToArray();
        var payload = SocialCustomDataArchive.BuildUserCacheRecommend(viewerId, list);
        return world.PublishCustomData(new((int)CustomDataType.UserCache, payload));
    }

    public static void QueueFriendRpc(MintServerWorld world, int type, IReadOnlyList<ParameterWrapperEntry> args)
    {
        if (world.Profile.TryRpc(MintServerRpc.Client_Friend_RPC, out var idx))
        {
            var writer = new BitWriter();
            SocialAndGachaWire.WriteHottaRpcMessage(writer, new(args, type));
            world.ActorObject(world.Player.StateGuid).Rpcs.Add((idx, writer.Buffer));
        }
    }

    internal static SocialUserSummary ToSummary(SocialProfileDetails details, bool isOnline, long wireUid) => new(
        Uid: wireUid,
        Name: details.Name,
        AvatarId: string.IsNullOrWhiteSpace(details.AvatarId) ? PlayerData.DefaultAvatarId : details.AvatarId,
        FrameId: details.FrameId,
        BackgroundId: details.BackgroundId,
        TitleId: details.TitleId,
        Signature: details.Signature,
        BirthMonth: details.BirthMonth,
        BirthDay: details.BirthDay,
        Level: (int)Math.Max(1, details.Level),
        WorldLevel: (int)Math.Max(1, details.WorldLevel),
        LastTimeTicks: DateTime.UtcNow.Ticks,
        Platform: 2,
        IsOnline: isOnline,
        AccountLabel: details.IsBot ? "gm_0" : $"1_{details.Id}",
        IsAcceptFriend: true);

    internal static string ChannelIdFor(MintServerWorld world) =>
        world.AccountId is { } id ? $"mint-world-{id}" : "mint-world-local";

    private static IReadOnlyList<string> LoadSavedEmojis(MintServerWorld world)
    {
        if (world.Player.Persistence?.Snapshot.Features.TryGetValue(SocialFeatureKeys.Emojis, out var value) == true)
            return value.Deserialize<string[]>() ?? [];
        return [];
    }
}
