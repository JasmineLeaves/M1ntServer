using System.Text.Json;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.State;

namespace MintServer.GameServer.Game.MintServer.Social;

/// <summary>Server-owned friendships, remarks and chat history.</summary>
public sealed class SocialService(ISocialStore store)
{
    public static SocialProfile Gm { get; } = new(0, "GM", 1, PlayerData.DefaultAvatarId, true);

    public SocialSnapshot Snapshot(long accountId)
    {
        var snapshot = store.Snapshot(accountId);
        return snapshot with { Friends = new[] { Gm }.Concat(snapshot.Friends).ToArray() };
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
            if (action is "request" or "accept") return "GM is already your friend.";
            throw new ArgumentException("The built-in GM friend cannot be removed or blocked.");
        }
        return store.ChangeRelationship(owner, target, action, requireMatch);
    }

    public IReadOnlyList<ChatMessage> Send(long sender, long recipient, string text) =>
        store.Send(sender, recipient, text, recipient == Gm.Id ? Reply(text) : null);

    public IReadOnlyList<ChatMessage> History(long owner, long target, long before = long.MaxValue, int limit = 50) =>
        store.History(owner, target, before, limit);

    private static string Reply(string text)
    {
        return text.Trim().ToLowerInvariant() switch
        {
            "help" or "/help" or "帮助" => "我是 MintServer GM。好友和私聊记录已在本地服务端保存；游戏内好友与 ChatSDK 接入仍待完成。创建账号请由管理员在服务端控制台使用 account create，普通私聊没有管理员权限。",
            _ when text.TrimStart().StartsWith("/account", StringComparison.OrdinalIgnoreCase)
                || text.TrimStart().StartsWith("account ", StringComparison.OrdinalIgnoreCase)
                || text.TrimStart().StartsWith("/create", StringComparison.OrdinalIgnoreCase) =>
                "创建账号只允许管理员从服务端控制台执行。私聊消息不会执行 GM 管理指令。",
            _ => "我是 MintServer GM 机器人。发送 /help 查看帮助；当前回复可通过服务端 chat history 查看，尚未接入游戏内聊天窗口。"
        };
    }
}
