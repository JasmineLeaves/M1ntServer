using System.Globalization;
using System.Text.Json;
using MintServer.GameServer.Game.MintServer.Activities;

namespace MintServer.Command.Command.Cmd;

[CommandInfo("activity", "活动、委托、体力和邮件的服务端流程")]
public sealed class CommandActivity : ICommand
{
    [CommandMethod("status", "/activity status @UID", "查看签到、日周周期号、进度、体力和邮件；邮件已接入原生记录同步。", RequiresUid = true)]
    public string Status(CommandArg arg) => JsonSerializer.Serialize(Service(arg).Status(), new JsonSerializerOptions { WriteIndented = true });

    [CommandMethod("signin", "/activity signin @UID", "领取当前服务日签到奖励。", RequiresUid = true)]
    public string SignIn(CommandArg arg) => Describe(Service(arg).SignIn());

    [CommandMethod("commission", "/activity commission <委托ID> <周期号> @UID", "领取已完成委托；周期号来自 status。", 2, 2, RequiresUid = true)]
    public string Commission(CommandArg arg) => Describe(Service(arg).ClaimCommission(arg.Arguments[0],
        int.Parse(arg.Arguments[1], NumberStyles.None, CultureInfo.InvariantCulture)));

    [CommandMethod("claim", "/activity claim <活动ID> <里程碑ID> @UID", "领取有效活动的已达成里程碑。", 2, 2, RequiresUid = true)]
    public string Claim(CommandArg arg) => Describe(Service(arg).ClaimActivity(arg.Arguments[0], arg.Arguments[1]));

    [CommandMethod("event", "/activity event <事件ID> <事件类型> <数量> @UID", "记录已核实的服务端事件；重试必须使用原事件ID。", 3, 3,
        RequiresUid = true, Permission = "server.manage")]
    public string Event(CommandArg arg) => Describe(Service(arg).RecordEvent(arg.Arguments[0], arg.Arguments[1],
        long.Parse(arg.Arguments[2], NumberStyles.None, CultureInfo.InvariantCulture)));

    [CommandMethod("settle", "/activity settle <体力玩法ID> <结算ID> @UID", "结算配置中的玩法，原子扣体力、发奖励并推进进度。", 2, 2,
        RequiresUid = true, Permission = "server.manage")]
    public string Settle(CommandArg arg) => Describe(Service(arg).CompleteStaminaAction(arg.Arguments[0], arg.Arguments[1]));

    [CommandMethod("mail-send", "/activity mail-send <模板ID> <投递ID> @UID", "按服务端模板投递邮件；重试必须使用原投递ID。", 2, 2,
        RequiresUid = true, Permission = "server.manage")]
    public string SendMail(CommandArg arg) => Describe(Service(arg).DeliverMail(arg.Arguments[0], arg.Arguments[1]));

    [CommandMethod("mail-read", "/activity mail-read <邮件ID> @UID", "标记未过期邮件已读。", 1, 1, RequiresUid = true)]
    public string ReadMail(CommandArg arg) => Describe(Service(arg).ReadMail(arg.Arguments[0]));

    [CommandMethod("mail-claim", "/activity mail-claim <邮件ID> @UID", "原子领取邮件附件并记录领取凭据。", 1, 1, RequiresUid = true)]
    public string ClaimMail(CommandArg arg) => Describe(Service(arg).ClaimMail(arg.Arguments[0]));

    [CommandMethod("mail-all", "/activity mail-all @UID", "在一次事务中领取所有未过期、未领取的邮件附件。", RequiresUid = true)]
    public string ClaimAllMail(CommandArg arg) => Describe(Service(arg).ClaimAllMail());

    [CommandMethod("mail-delete", "/activity mail-delete <邮件ID> @UID", "删除已领取、已过期或无附件邮件，保留防重记录。", 1, 1, RequiresUid = true)]
    public string DeleteMail(CommandArg arg) => Describe(Service(arg).DeleteMail(arg.Arguments[0]));

    [CommandMethod("mail-star", "/activity mail-star <邮件ID> <true|false> @UID", "收藏或取消收藏邮件；收藏期间不失效且不可删除。", 2, 2, RequiresUid = true)]
    public string StarMail(CommandArg arg) => Describe(Service(arg).StarMail(arg.Arguments[0], bool.Parse(arg.Arguments[1])));

    [CommandMethod("mail-delete-read", "/activity mail-delete-read @UID", "删除未收藏的已过期邮件，以及已读且附件处理完成的邮件。", RequiresUid = true)]
    public string DeleteReadMail(CommandArg arg) => Describe(Service(arg).DeleteReadMail());

    private static ActivityService Service(CommandArg arg) => arg.Target.World.Player.Activities
        ?? throw new InvalidOperationException("活动流程需要已登录的持久化账号和已启用的 Resources/Activities.json。");

    private static string Describe(ActivityResult result) => result switch
    {
        ActivityResult.Applied => "已保存。奖励与状态在同一事务中生效。",
        ActivityResult.AlreadyApplied => "该操作已完成，本次未重复发放或扣除。",
        _ => "没有可领取的邮件。"
    };
}
