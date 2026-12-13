using MintServer.Database;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("friend", "好友关系管理")]
public sealed class CommandFriend : ICommand
{
    [CommandMethod("list", "/friend list @UID", "查看指定账号的服务端好友列表，包含虚拟 GM。", RequiresUid = true)]
    public string List(CommandArg arg) => Describe(arg.Context.Social.Snapshot(arg.RequiredUid).Friends);

    [CommandMethod("requests", "/friend requests @UID", "查看指定账号收到的好友申请。", RequiresUid = true)]
    public string Requests(CommandArg arg) => Describe(arg.Context.Social.Snapshot(arg.RequiredUid).Requests);

    [CommandMethod("blocked", "/friend blocked @UID", "查看指定账号的拉黑列表。", RequiresUid = true)]
    public string Blocked(CommandArg arg) => Describe(arg.Context.Social.Snapshot(arg.RequiredUid).Blocked);

    [CommandMethod("request", "/friend request <对方UID> @UID", "以指定账号身份向对方发送好友申请。", 1, 1, RequiresUid = true)]
    public string Request(CommandArg arg) => Change(arg, "request");

    [CommandMethod("accept", "/friend accept <对方UID> @UID", "为指定账号接受对方的好友申请，建立双向关系。", 1, 1, RequiresUid = true)]
    public string Accept(CommandArg arg) => Change(arg, "accept");

    [CommandMethod("reject", "/friend reject <对方UID> @UID", "为指定账号拒绝对方的好友申请。", 1, 1, RequiresUid = true)]
    public string Reject(CommandArg arg) => Change(arg, "reject");

    [CommandMethod("remove", "/friend remove <对方UID> @UID", "删除双方好友关系和未决申请。", 1, 1, RequiresUid = true)]
    public string Remove(CommandArg arg) => Change(arg, "remove");

    [CommandMethod("block", "/friend block <对方UID> @UID", "由指定账号拉黑对方，删除关系并阻止双方发起私聊或申请。", 1, 1, RequiresUid = true)]
    public string Block(CommandArg arg) => Change(arg, "block");

    [CommandMethod("unblock", "/friend unblock <对方UID> @UID", "为指定账号解除拉黑；不会自动恢复好友。", 1, 1, RequiresUid = true)]
    public string Unblock(CommandArg arg) => Change(arg, "unblock");

    private static string Change(CommandArg arg, string action) =>
        arg.Context.Social.ChangeRelationship(arg.RequiredUid, arg.GetOtherUid(0), action);

    private static string Describe(IReadOnlyList<SocialProfile> profiles) => profiles.Count == 0 ? "No entries."
        : string.Join(Environment.NewLine, profiles.Select(profile =>
            $"{profile.Id}: {profile.Name}; level={profile.Level}{(profile.IsBot ? "; GM bot (server-side)" : "")}"));
}
