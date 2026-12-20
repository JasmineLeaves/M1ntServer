using MintServer.GameServer.Game.MintServer.Player;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("give", "发放物品、角色、皮肤饰品或全部资源")]
public sealed class CommandGive : ICommand
{
    [CommandDefault("/give <物品ID|all> [数量] @UID",
        "发放指定物品/角色/装备/皮肤饰品/头像（数量默认1）；/give all 一次性获取全部公开角色、角色武器、空幕、弧盘、物品、食物、货币、时装、头像与骰子皮肤。",
        1, 2, RequiresUid = true, Permission = "server.manage")]
    public string Give(CommandArg arg)
    {
        var world = arg.Target.World;
        var service = new ItemGrantService(world);
        var id = arg.Arguments[0];
        if (string.Equals(id, "all", StringComparison.OrdinalIgnoreCase))
        {
            if (arg.Arguments.Count != 1)
                throw new ArgumentException("用法：/give all @UID（不接受额外数量参数）。");
            return service.GiveAll().Format();
        }
        var quantity = arg.Arguments.Count == 2 ? arg.GetPositiveLong(1) : 1L;
        return service.GiveOne(id, quantity);
    }
}
