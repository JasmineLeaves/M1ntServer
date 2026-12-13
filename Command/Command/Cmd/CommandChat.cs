using MintServer.Database;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("chat", "私聊与历史记录")]
public sealed class CommandChat : ICommand
{
    [CommandMethod("send", "/chat send <对方UID|gm> <消息> @UID", "以指定账号身份保存一条私聊；给 gm 发消息会收到机器人回复。",
        2, int.MaxValue, RequiresUid = true)]
    public string Send(CommandArg arg) => string.Join(Environment.NewLine,
        arg.Context.Social.Send(arg.RequiredUid, arg.GetOtherUid(0), string.Join(' ', arg.Arguments.Skip(1))).Select(Describe));

    [CommandMethod("history", "/chat history <对方UID|gm> [早于消息ID] [条数] @UID", "读取指定账号与对方的私聊记录，默认50条，最多100条。",
        1, 3, RequiresUid = true)]
    public string History(CommandArg arg)
    {
        var before = arg.Arguments.Count >= 2 ? arg.GetPositiveLong(1) : long.MaxValue;
        var limit = arg.Arguments.Count == 3 ? checked((int)arg.GetPositiveLong(2)) : 50;
        var messages = arg.Context.Social.History(arg.RequiredUid, arg.GetOtherUid(0), before, limit);
        return messages.Count == 0 ? "No messages." : string.Join(Environment.NewLine, messages.Select(Describe));
    }

    private static string Describe(ChatMessage message) =>
        $"#{message.Id} {message.CreatedUtc} {message.SenderId}->{message.RecipientId}: {message.Text}";
}
