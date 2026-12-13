using MintServer.GameServer.Game.MintServer.Player;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("inventory", "背包材料合成与分解")]
public sealed class CommandInventory : ICommand
{
    [CommandMethod("compose", "/inventory compose <产物ID> <次数> <操作ID> @UID", "按已加载配方合成材料。", 3, 3, RequiresUid = true)]
    public string Compose(CommandArg arg) => Execute(arg, decompose: false);

    [CommandMethod("decompose", "/inventory decompose <原料ID> <次数> <操作ID> @UID", "按已加载配方分解材料。", 3, 3, RequiresUid = true)]
    public string Decompose(CommandArg arg) => Execute(arg, decompose: true);

    [CommandMethod("grant", "/inventory grant <物品ID> <数量> <操作ID> @UID", "发放普通背包物品或服务端配方金币。", 3, 3,
        RequiresUid = true, Permission = "server.manage")]
    public string Grant(CommandArg arg)
    {
        var world = arg.Target.World;
        if (!Service(world.Player).Grant(arg.Arguments[0], arg.GetPositiveLong(1), arg.Arguments[2])) return "该操作已完成。";
        world.Mail.SyncInventory();
        return "背包发放已保存。";
    }

    private static string Execute(CommandArg arg, bool decompose)
    {
        var world = arg.Target.World;
        var batches = checked((int)arg.GetPositiveLong(1));
        var applied = Service(world.Player).Execute(decompose, arg.Arguments[0], batches, arg.Arguments[2]);
        if (!applied) return "该操作已完成。";
        world.Mail.SyncInventory();
        return "材料与背包数量已保存。";
    }

    private static InventoryRecipeService Service(MintServerPlayerService player) => player.InventoryRecipes
        ?? throw new InvalidOperationException("背包操作需要当前协议、已登录的持久化账号和库存配置。");
}
