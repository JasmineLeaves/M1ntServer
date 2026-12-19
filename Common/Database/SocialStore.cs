using System.Globalization;

namespace MintServer.Database;

public sealed record SocialProfile(long Id, string Name, uint Level, string AvatarId, bool IsBot = false);
public sealed record ChatMessage(long Id, long SenderId, long RecipientId, string Text, string CreatedUtc);
public sealed record SocialSnapshot(IReadOnlyList<SocialProfile> Friends, IReadOnlyList<SocialProfile> Requests,
    IReadOnlyList<SocialProfile> Blocked);

/// <summary>Serializes social transactions on the same connection and lock as account/player storage.</summary>
public sealed class SocialStore : ISocialStore
{
    private readonly MintServerDatabase _database;
    internal SocialStore(MintServerDatabase database) => _database = database;

    public SocialProfile Profile(long id) => _database.Synchronized(() => ReadProfile(id));

    public SocialSnapshot Snapshot(long owner) => _database.Synchronized(() => _database.Transaction(() =>
    {
        RequireAccount(owner);
        return new SocialSnapshot(ReadProfiles("SELECT friend_id FROM social_friends WHERE owner_id=$id ORDER BY friend_id", owner),
            ReadProfiles("SELECT sender_id FROM social_requests WHERE recipient_id=$id ORDER BY sender_id", owner),
            ReadProfiles("SELECT blocked_id FROM social_blocks WHERE owner_id=$id ORDER BY blocked_id", owner));
    }));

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
