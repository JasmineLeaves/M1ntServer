namespace MintServer.Command.Command.Cmd;

[CommandInfo("help", "指令帮助", "h")]
public sealed class CommandHelp : ICommand
{
    [CommandDefault("/help [指令 [子命令]]", "列出所有指令、用法和功能；也可查看单条指令或一组子命令。", 0, 2)]
    public string Help(CommandArg arg) => arg.Manager.HelpText(arg.Arguments, !arg.Sender.IsConsole);
}
