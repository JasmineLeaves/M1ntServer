namespace MintServer.Command.Command.Cmd;

[CommandInfo("players", "查询在线玩家")]
public sealed class CommandPlayers : ICommand
{
    [CommandDefault("/players", "列出已进入世界的玩家及其角色 UID、地图、坐标和接管状态。")]
    public string Players(CommandArg arg)
    {
        var players = arg.Context.Sessions.Where(session => session.Connection.Controller.Valid).ToArray();
        return players.Length == 0 ? "No players have joined."
            : string.Join(Environment.NewLine, players.Select(CommandContext.DescribePlayer));
    }
}
