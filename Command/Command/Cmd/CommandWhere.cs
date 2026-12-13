namespace MintServer.Command.Command.Cmd;

[CommandInfo("where", "查询玩家位置")]
public sealed class CommandWhere : ICommand
{
    [CommandDefault("/where @UID", "查看指定在线玩家的位置和待确认传送。", RequiresUid = true)]
    public string Where(CommandArg arg) => CommandContext.DescribePlayer(arg.Target);
}
