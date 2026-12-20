using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace MintServer.Database;

public sealed partial class MintServerDatabase
{
    public SocialProfile Profile(long id) => Social.Profile(id);
    public SocialProfileDetails ProfileDetails(long id) => Social.ProfileDetails(id);
    public SocialSnapshot Snapshot(long owner) => Social.Snapshot(owner);
    public IReadOnlyList<SocialProfile> OutgoingRequests(long owner) => Social.OutgoingRequests(owner);
    public IReadOnlyList<SocialProfile> Recommendations(long owner, int limit = 20) => Social.Recommendations(owner, limit);
    public bool IsFriend(long owner, long target) => Social.IsFriend(owner, target);
    public string ChangeRelationship(long owner, long target, string action, bool requireMatch = false) =>
        Social.ChangeRelationship(owner, target, action, requireMatch);
    public IReadOnlyList<ChatMessage> Send(long sender, long recipient, string text, string? botReply = null) =>
        Social.Send(sender, recipient, text, botReply);
    public IReadOnlyList<ChatMessage> History(long owner, long target, long beforeId = long.MaxValue, int limit = 50) =>
        Social.History(owner, target, beforeId, limit);
}
