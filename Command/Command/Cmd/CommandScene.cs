namespace MintServer.Command.Command.Cmd;

[CommandInfo("scene", "切换流式场景")]
public sealed class CommandScene : ICommand
{
    [CommandDefault("/scene <场景ID|world> @UID", "切换当前持久世界内已配置的场景；等待客户端位置确认后保存。",
        1, 1, RequiresUid = true)]
    public string Travel(CommandArg arg)
    {
        var session = arg.Target;
        session.World.Player.TravelToScene(session.Connection.Controller, arg.Arguments[0], out var result);
        return result;
    }
}
