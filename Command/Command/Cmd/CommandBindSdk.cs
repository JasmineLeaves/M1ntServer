using System.Globalization;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("bind-sdk", "绑定 SDK 凭证")]
public sealed class CommandBindSdk : ICommand
{
    [CommandDefault("/bind-sdk <身份SHA256> @UID", "为指定 UID 开启一次性本机 SDK 凭证绑定；需要原生登录模式。",
        1, 1, RequiresUid = true, Permission = "server.manage")]
    public string Bind(CommandArg arg)
    {
        arg.Context.BindSdk(arg.RequiredUid.ToString(CultureInfo.InvariantCulture), arg.Arguments[0]);
        return $"SDK binding armed for UID {arg.RequiredUid}.";
    }
}
