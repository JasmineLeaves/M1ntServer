using System.Globalization;

namespace MintServer.Database;

public sealed record SocialProfile(long Id, string Name, uint Level, string AvatarId, bool IsBot = false);
public sealed record SocialProfileDetails(
    long Id,
    string Name,
    uint Level,
    uint WorldLevel,
    string AvatarId,
    string FrameId,
    string BackgroundId,
    string TitleId,
    string Signature,
    int BirthMonth,
    int BirthDay,
    int CharacterCount,
    bool IsBot = false);
public sealed record ChatMessage(long Id, long SenderId, long RecipientId, string Text, string CreatedUtc);
public sealed record SocialSnapshot(IReadOnlyList<SocialProfile> Friends, IReadOnlyList<SocialProfile> Requests,
    IReadOnlyList<SocialProfile> Blocked);

public static class SocialDefaults
{
    public const long GmAccountId = 0;
    // AHTPlayerState::SyncFriendList rejects entries with entry.Uid <= 0 or summary.Uid <= 0.
    // Keep 0 internally (SQLite NULL sentinel) and expose a positive synthetic UID on the wire.
    public const long GmWireUid = 1_000_000_000L;
    public const string GmName = "MintServer-GMBot";
    public const string GmAvatarId = PlayerData.DefaultAvatarId;
    public const string GmSignature = "MintServer GM 机器人 · 发送 /help 查看帮助";

    public static long ToWireUid(long accountId) => accountId == GmAccountId ? GmWireUid : accountId;
    public static long FromWireUid(long wireUid) => wireUid == GmWireUid ? GmAccountId : wireUid;

    public static SocialProfile Gm { get; } = new(GmAccountId, GmName, 1, GmAvatarId, true);
    public static SocialProfileDetails GmDetails { get; } = new(
        GmAccountId, GmName, 1, 1, GmAvatarId, "1", "1", "None", GmSignature, 0, 0, 1, true);

    public static string BuildBotReply(string text)
    {
        var trimmed = text.Trim();
        var lower = trimmed.ToLowerInvariant();
        if (lower is "help" or "/help" or "帮助")
            return $"我是 {GmName}。好友列表、好友申请和私聊消息已持久化保存到本地服务端；管理员指令（如 account create）请仅在服务端控制台执行。";
        if (lower.StartsWith("/account", StringComparison.Ordinal)
            || lower.StartsWith("account ", StringComparison.Ordinal)
            || lower.StartsWith("/create", StringComparison.Ordinal))
            return "创建账号只允许管理员从服务端控制台执行。私聊消息不会执行 GM 管理指令。";
        if (lower is "ping" or "/ping")
            return $"pong · {GmName} 在线。";
        return $"我是 {GmName}（头像薄荷）。发送 /help 查看帮助，发送 ping 测试回复。";
    }
}

/// <summary>Serializes social transactions on the same connection and lock as account/player storage.</summary>
public sealed class SocialStore : ISocialStore
{
    private readonly MintServerDatabase _database;
    internal SocialStore(MintServerDatabase database) => _database = database;

    public SocialProfile Profile(long id) => _database.Synchronized(() => ReadProfile(id));

    public SocialProfileDetails ProfileDetails(long id) => id == SocialDefaults.GmAccountId
        ? SocialDefaults.GmDetails
        : _database.Synchronized(() => ReadProfileDetails(id));

    public SocialSnapshot Snapshot(long owner) => _database.Synchronized(() => _database.Transaction(() =>
    {
        RequireAccount(owner);
        return new SocialSnapshot(ReadProfiles("SELECT friend_id FROM social_friends WHERE owner_id=$id ORDER BY friend_id", owner),
            ReadProfiles("SELECT sender_id FROM social_requests WHERE recipient_id=$id ORDER BY sender_id", owner),
            ReadProfiles("SELECT blocked_id FROM social_blocks WHERE owner_id=$id ORDER BY blocked_id", owner));
    }));

    public IReadOnlyList<SocialProfile> OutgoingRequests(long owner) => _database.Synchronized(() =>
    {
        RequireAccount(owner);
        return ReadProfiles("SELECT recipient_id FROM social_requests WHERE sender_id=$id ORDER BY recipient_id", owner);
    });

    public IReadOnlyList<SocialProfile> Recommendations(long owner, int limit = 20)
    {
        if (limit is < 1 or > 50) throw new ArgumentException("Recommendation limit must be 1..50.");
        return _database.Synchronized(() =>
        {
            RequireAccount(owner);
            List<long> ids = [];
            using (var command = _database.Command("""
                SELECT a.user_id FROM accounts a
                WHERE a.user_id > 0 AND a.user_id <> $id
                  AND NOT EXISTS (SELECT 1 FROM social_friends f WHERE f.owner_id=$id AND f.friend_id=a.user_id)
                  AND NOT EXISTS (SELECT 1 FROM social_requests r WHERE (r.sender_id=$id AND r.recipient_id=a.user_id)
                      OR (r.sender_id=a.user_id AND r.recipient_id=$id))
                  AND NOT EXISTS (SELECT 1 FROM social_blocks b WHERE (b.owner_id=$id AND b.blocked_id=a.user_id)
                      OR (b.owner_id=a.user_id AND b.blocked_id=$id))
                ORDER BY a.user_id LIMIT $limit
                """, ("$id", owner), ("$limit", limit)))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read()) ids.Add(reader.GetInt64(0));
            }
            return ids.Select(ReadProfile).ToArray();
        });
    }

    public bool IsFriend(long owner, long target) => _database.Synchronized(() => Linked(owner, target));

    public string ChangeRelationship(long owner, long target, string action, bool requireMatch = false) => _database.Synchronized(() => _database.Transaction(() =>
    {
        RequireAccount(owner);
        RequireAccount(target);
        string Unmatched(string message) => requireMatch ? throw new InvalidOperationException(message) : message;
        if (owner == target) throw new ArgumentException("Cannot change a relationship with yourself.");
        switch (action)
        {
            case "request":
                RequireUnblocked(owner, target);
                if (Linked(owner, target)) return "Already friends.";
                RequireRoom("SELECT COUNT(*) FROM social_friends WHERE owner_id=$id", owner, 200, "Friend list");
                RequireRoom("SELECT COUNT(*) FROM social_friends WHERE owner_id=$id", target, 200, "Target friend list");
                if (Exists("SELECT 1 FROM social_requests WHERE sender_id=$a AND recipient_id=$b", owner, target)) return "Request already pending.";
                RequireRoom("SELECT COUNT(*) FROM social_requests WHERE recipient_id=$id", target, 100, "Target request list");
                RequireRoom("SELECT COUNT(*) FROM social_requests WHERE sender_id=$id", owner, 100, "Outgoing request list");
                _database.Execute("INSERT INTO social_requests VALUES($a,$b,$now)", ("$a", owner), ("$b", target), ("$now", Now()));
                return "Friend request sent.";
            case "accept":
                RequireUnblocked(owner, target);
                if (Linked(owner, target)) return "Already friends.";
                if (!Exists("SELECT 1 FROM social_requests WHERE sender_id=$b AND recipient_id=$a", owner, target))
                    throw new ArgumentException("No incoming friend request from that account.");
                RequireRoom("SELECT COUNT(*) FROM social_friends WHERE owner_id=$id", owner, 200, "Friend list");
                RequireRoom("SELECT COUNT(*) FROM social_friends WHERE owner_id=$id", target, 200, "Target friend list");
                _database.Execute("INSERT INTO social_friends VALUES($a,$b),($b,$a)", ("$a", owner), ("$b", target));
                DeleteRequests(owner, target);
                return "Friend request accepted.";
            case "reject":
                return _database.Execute("DELETE FROM social_requests WHERE sender_id=$b AND recipient_id=$a", ("$a", owner), ("$b", target)) > 0
                    ? "Incoming friend request removed."
                    : Unmatched("No incoming friend request from that account.");
            case "remove":
                var removedFriends = DeleteFriends(owner, target);
                var removedRequests = DeleteRequests(owner, target);
                if (removedFriends > 0) return "Friend removed.";
                return removedRequests > 0 ? "Pending friend requests removed." : Unmatched("No friendship or pending request with that account.");
            case "block":
                if (!Exists("SELECT 1 FROM social_blocks WHERE owner_id=$a AND blocked_id=$b", owner, target))
                {
                    RequireRoom("SELECT COUNT(*) FROM social_blocks WHERE owner_id=$id", owner, 200, "Block list");
                    _database.Execute("INSERT INTO social_blocks VALUES($a,$b)", ("$a", owner), ("$b", target));
                }
                DeleteFriends(owner, target);
                DeleteRequests(owner, target);
                return "Account blocked; friendship and pending requests removed.";
            case "unblock":
                return _database.Execute("DELETE FROM social_blocks WHERE owner_id=$a AND blocked_id=$b", ("$a", owner), ("$b", target)) > 0
                    ? "Account removed from your block list."
                    : Unmatched("No matching entry in your block list.");
            default: throw new ArgumentException("Unknown relationship action.");
        }
    }));

    public IReadOnlyList<ChatMessage> Send(long sender, long recipient, string text, string? botReply = null)
    {
        ValidateText(text);
        if (botReply != null) ValidateText(botReply);
        return _database.Synchronized(() => _database.Transaction<IReadOnlyList<ChatMessage>>(() =>
        {
            RequireAccount(sender);
            if (sender == recipient) throw new ArgumentException("Cannot send a private message to yourself.");
            if (recipient != 0)
            {
                RequireAccount(recipient);
                RequireUnblocked(sender, recipient);
                if (!Linked(sender, recipient)) throw new ArgumentException("Private messages require an accepted friendship.");
                if (botReply != null) throw new ArgumentException("Bot replies require the GM recipient.");
            }
            var time = Now();
            List<ChatMessage> messages = [InsertMessage(sender, recipient, text, time)];
            if (botReply != null) messages.Add(InsertMessage(0, sender, botReply, time));
            return messages;
        }));
    }

    public IReadOnlyList<ChatMessage> History(long owner, long target, long before = long.MaxValue, int limit = 50)
    {
        if (limit is < 1 or > 100 || before <= 0) throw new ArgumentException("Use a positive message cursor and a limit of 1..100.");
        return _database.Synchronized(() =>
        {
            RequireAccount(owner);
            if (target != 0) RequireAccount(target);
            using var command = _database.Command("""
                SELECT message_id,COALESCE(sender_id,0),COALESCE(recipient_id,0),text,created_utc FROM social_messages
                WHERE message_id < $before AND ((sender_id=$owner AND recipient_id IS $target)
                    OR (sender_id IS $target AND recipient_id=$owner))
                ORDER BY message_id DESC LIMIT $limit
                """, ("$owner", owner), ("$target", target == 0 ? null : target), ("$before", before), ("$limit", limit));
            using var reader = command.ExecuteReader();
            List<ChatMessage> result = [];
            while (reader.Read()) result.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), reader.GetString(4)));
            return result;
        });
    }

    private ChatMessage InsertMessage(long sender, long recipient, string text, string time)
    {
        _database.Execute("INSERT INTO social_messages(sender_id,recipient_id,text,created_utc) VALUES($a,$b,$text,$time)",
            ("$a", sender == 0 ? null : sender), ("$b", recipient == 0 ? null : recipient), ("$text", text), ("$time", time));
        return new(Convert.ToInt64(_database.Scalar("SELECT last_insert_rowid()")), sender, recipient, text, time);
    }

    private SocialProfile ReadProfile(long id)
    {
        using var command = _database.Command("""
            SELECT a.user_id,COALESCE(json_extract(p.data_json,'$.name'),'Player ' || a.user_id),
                COALESCE(json_extract(p.data_json,'$.level'),1),COALESCE(json_extract(p.data_json,'$.avatarId'),$avatar)
            FROM accounts a LEFT JOIN players p ON p.account_id=a.user_id WHERE a.user_id=$id
            """, ("$id", id), ("$avatar", PlayerData.DefaultAvatarId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new ArgumentException("Account does not exist.");
        return new(reader.GetInt64(0), reader.GetString(1), checked((uint)reader.GetInt64(2)), reader.GetString(3));
    }

    private SocialProfileDetails ReadProfileDetails(long id)
    {
        using var command = _database.Command("""
            SELECT a.user_id,
                COALESCE(json_extract(p.data_json,'$.name'),'Player ' || a.user_id),
                COALESCE(json_extract(p.data_json,'$.level'),1),
                COALESCE(json_extract(p.data_json,'$.worldLevel'),1),
                COALESCE(json_extract(p.data_json,'$.avatarId'),$avatar),
                COALESCE(json_extract(p.data_json,'$.features."player.profile.v1".AvatarFrameId'),''),
                COALESCE(json_extract(p.data_json,'$.features."player.profile.v1".BusinessCardId'),''),
                COALESCE(json_extract(p.data_json,'$.features."player.profile.v1".TitleId'),''),
                COALESCE(NULLIF(json_extract(p.data_json,'$.features."player.profile.v1".Signature'),''),json_extract(p.data_json,'$.signature'),''),
                COALESCE(json_extract(p.data_json,'$.features."player.profile.v1".Birthday'),''),
                COALESCE(json_array_length(p.data_json,'$.characters'),1)
            FROM accounts a LEFT JOIN players p ON p.account_id=a.user_id WHERE a.user_id=$id
            """, ("$id", id), ("$avatar", PlayerData.DefaultAvatarId));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new ArgumentException("Account does not exist.");
        var frameId = reader.IsDBNull(5) ? "" : reader.GetString(5);
        var cardId = reader.IsDBNull(6) ? "" : reader.GetString(6);
        var titleId = reader.IsDBNull(7) ? "" : reader.GetString(7);
        var (month, day) = ParseBirthday(reader.IsDBNull(9) ? "" : reader.GetString(9));
        return new(
            reader.GetInt64(0),
            reader.GetString(1),
            checked((uint)Math.Max(1, reader.GetInt64(2))),
            checked((uint)Math.Max(1, reader.GetInt64(3))),
            reader.GetString(4),
            string.IsNullOrWhiteSpace(frameId) ? "1" : frameId,
            string.IsNullOrWhiteSpace(cardId) ? "1" : cardId,
            string.IsNullOrWhiteSpace(titleId) ? "None" : titleId,
            reader.IsDBNull(8) ? "" : reader.GetString(8),
            month,
            day,
            Math.Max(1, reader.IsDBNull(10) ? 1 : reader.GetInt32(10)));
    }

    private static (int Month, int Day) ParseBirthday(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0);
        var parts = raw.Trim('"', ' ').Split(['-', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var d)
            && m is >= 1 and <= 12 && d is >= 1 and <= 31)
            return (m, d);
        return (0, 0);
    }

    private IReadOnlyList<SocialProfile> ReadProfiles(string sql, long owner)
    {
        List<long> ids = [];
        using (var command = _database.Command(sql, ("$id", owner)))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) ids.Add(reader.GetInt64(0));
        }
        return ids.Select(ReadProfile).ToArray();
    }

    private void RequireAccount(long id)
    {
        if (id <= 0 || _database.FindAccount(id) == null) throw new ArgumentException("Account does not exist.");
    }

    private void RequireRoom(string query, long owner, int maximum, string label)
    {
        if (Convert.ToInt32(_database.Scalar(query, ("$id", owner))) >= maximum) throw new ArgumentException(label + " is full.");
    }

    private bool Exists(string sql, long a, long b) => _database.Scalar(sql, ("$a", a), ("$b", b)) != null;
    private bool Linked(long a, long b) => Exists("SELECT 1 FROM social_friends WHERE owner_id=$a AND friend_id=$b", a, b);
    private void RequireUnblocked(long a, long b)
    {
        if (Exists("SELECT 1 FROM social_blocks WHERE (owner_id=$a AND blocked_id=$b) OR (owner_id=$b AND blocked_id=$a)", a, b))
            throw new ArgumentException("A block prevents this action.");
    }
    private int DeleteFriends(long a, long b) => _database.Execute("DELETE FROM social_friends WHERE (owner_id=$a AND friend_id=$b) OR (owner_id=$b AND friend_id=$a)", ("$a", a), ("$b", b));
    private int DeleteRequests(long a, long b) => _database.Execute("DELETE FROM social_requests WHERE (sender_id=$a AND recipient_id=$b) OR (sender_id=$b AND recipient_id=$a)", ("$a", a), ("$b", b));
    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    private static void ValidateText(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 500 || text.Any(char.IsControl)
            || System.Text.Encoding.UTF8.GetByteCount(text) > 2000)
            throw new ArgumentException("Messages require 1..500 characters (up to 2000 UTF-8 bytes), without control characters.");
    }
}
