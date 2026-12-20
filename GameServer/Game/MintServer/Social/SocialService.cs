using System.Text.Json;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Social;

/// <summary>Server-owned friendships, remarks and chat history.</summary>
public sealed class SocialService(ISocialStore store)
{
    public static SocialProfile Gm => SocialDefaults.Gm;

    public SocialSnapshot Snapshot(long accountId)
    {
        var snapshot = store.Snapshot(accountId);
        return snapshot with { Friends = new[] { Gm }.Concat(snapshot.Friends).ToArray() };
    }

    public IReadOnlyList<SocialProfile> OutgoingRequests(long accountId) => store.OutgoingRequests(accountId);

    public IReadOnlyList<SocialProfile> Recommendations(long accountId, int limit = 20) =>
        store.Recommendations(accountId, limit);

    public SocialProfileDetails ProfileDetails(long accountId) =>
        accountId == Gm.Id ? SocialDefaults.GmDetails : store.ProfileDetails(accountId);

    internal static Dictionary<long, string> ReadRemarks(PlayerData? data)
    {
        const string key = "social.remarks.v1";
        if (data?.Features.TryGetValue(key, out var saved) != true) return [];
        return saved.Deserialize<Dictionary<long, string>>() ?? [];
    }

    internal bool IsFriend(long owner, long target) => target == Gm.Id || store.IsFriend(owner, target);

    internal void SetRemark(PlayerPersistence persistence, long target, string remark)
    {
        const string key = "social.remarks.v1";
        if (!IsFriend(persistence.Current.AccountId, target)) throw new InvalidDataException("A remark requires a friend.");
        if (remark.Any(char.IsControl)) throw new InvalidDataException("Invalid friend remark.");
        persistence.Update(data =>
        {
            var remarks = data.Features.TryGetValue(key, out var saved)
                ? saved.Deserialize<Dictionary<long, string>>() ?? throw new InvalidDataException("Invalid friend remarks.")
                : new Dictionary<long, string>();
            if (string.IsNullOrWhiteSpace(remark)) remarks.Remove(target);
            else remarks[target] = remark;
            data.Features[key] = JsonSerializer.SerializeToElement(remarks);
        });
    }

    public string ChangeRelationship(long owner, long target, string action, bool requireMatch = false)
    {
        if (target == Gm.Id)
        {
            _ = store.Profile(owner);
            if (action is "request" or "accept") return $"{Gm.Name} is already your friend.";
            throw new ArgumentException($"The built-in {Gm.Name} friend cannot be removed or blocked.");
        }
        return store.ChangeRelationship(owner, target, action, requireMatch);
    }

    public IReadOnlyList<ChatMessage> Send(long sender, long recipient, string text) =>
        store.Send(sender, recipient, text, recipient == Gm.Id ? SocialDefaults.BuildBotReply(text) : null);

    public IReadOnlyList<ChatMessage> History(long owner, long target, long before = long.MaxValue, int limit = 50) =>
        store.History(owner, target, before, limit);
}
