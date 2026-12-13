using System.Globalization;
using MintServer.NteProtocol.Wire;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("tp", "传送玩家")]
public sealed class CommandTp : ICommand
{
    [CommandDefault("/tp <spawn|传送点ID|x y z> @UID", "传送指定在线玩家；spawn 为地图默认出生点，传送后等待客户端确认。",
        1, 3, RequiresUid = true, AllowedArgumentCounts = new[] { 1, 3 })]
    public string Teleport(CommandArg arg)
    {
        var session = arg.Target;
        if (arg.Arguments.Count == 1)
        {
            session.World.Player.TeleportTo(session.Connection.Controller, arg.Arguments[0], out var reply);
            return reply;
        }
        if (!double.TryParse(arg.Arguments[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            || !double.TryParse(arg.Arguments[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            || !double.TryParse(arg.Arguments[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            throw new ArgumentException("Coordinates must be numbers, using a dot for decimals.");
        session.World.Player.Teleport(session.Connection.Controller, new UnrealVector(x, y, z), out var result);
        return result;
    }
}
