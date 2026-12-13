namespace MintServer.Command.Command.Cmd;

[CommandInfo("account", "本地账号管理")]
public sealed class CommandAccount : ICommand
{
    [CommandMethod("create", "/account create <账号名> <密码> @UID", "创建指定 UID 的本地 SSO 账号；拒绝覆盖已有账号，需要数据库。",
        2, 2, RequiresUid = true, Permission = "server.manage")]
    public string CreateAccount(CommandArg arg)
    {
        var id = arg.Context.Database.CreatePasswordAccount(arg.Arguments[0], arg.Arguments[1], arg.RequiredUid);
        return $"Created local SSO account {id}. Its password hash is saved; password login is available when NativeLoginEnabled=true. This does not create a phone account.";
    }
}
