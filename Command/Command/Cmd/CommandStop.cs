namespace MintServer.Command.Command.Cmd;

[CommandInfo("stop", "关闭服务", "exit", "shutdown")]
public sealed class CommandStop : ICommand
{
    [CommandDefault("/stop", "正常停止服务端，回收会话和网络监听。", Permission = "server.manage")]
    public string Stop(CommandArg arg)
    {
        arg.Context.RequestStop();
        return "Shutdown requested.";
    }
}
