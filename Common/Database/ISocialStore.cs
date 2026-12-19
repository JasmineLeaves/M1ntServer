namespace MintServer.Database;

public interface ISocialStore
{
    SocialProfile Profile(long id);
    SocialSnapshot Snapshot(long owner);
    bool IsFriend(long owner, long target);
    string ChangeRelationship(long owner, long target, string action, bool requireMatch = false);
    IReadOnlyList<ChatMessage> Send(long sender, long recipient, string text, string? botReply = null);
    IReadOnlyList<ChatMessage> History(long owner, long target, long beforeId = long.MaxValue, int limit = 50);
}