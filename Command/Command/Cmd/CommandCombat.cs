namespace MintServer.Command.Command.Cmd;

[CommandInfo("combat", "管理会话内战斗演练")]
public sealed class CommandCombat : ICommand
{
    [CommandDefault("/combat <start|status|stop> @UID", "开始、查看或结束战斗演练。", 1, 1,
        RequiresUid = true, Permission = "server.manage")]
    public string Combat(CommandArg arg)
    {
        var practice = arg.Target.World.Practice;
        return arg.Arguments[0].ToLowerInvariant() switch
        {
            "start" => practice.Start(),
            "status" => practice.Describe(),
            "stop" => practice.Stop(),
            _ => "用法：/combat <start|status|stop> @UID"
        };
    }
}
