namespace MintServer.Command.Command.Cmd;

[CommandInfo("status", "查询服务状态")]
public sealed class CommandStatus : ICommand
{
    [CommandDefault("/status", "查看服务端监听地址和配置角色。", Permission = "server.manage")]
    public string Status(CommandArg arg)
    {
        var config = arg.Context.Config;
        return $"UDP {config.UdpAddress}; GameSDK TCP {config.GameSdkAddress}; HTTP {config.PatcherAddress}; character {config.PlayerCharacter}";
    }
}
