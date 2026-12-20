# MintServer 指令

## 工程结构

参考 `D:/Private_Server/DanhengServer-Beta-master-NEW/Command` 的分层实现。实际命令代码编译在独立的 `Command.csproj` 中：

```text
Command/
  Command.csproj
  Command/
    CommandManager.cs       # 自动发现命令、注册别名、分发和终端输入
    CommandArg.cs           # 参数、目标 UID、发送者与执行上下文
    CommandInfoAttribute.cs # 命令/子命令描述、参数约束、权限
    CommandSender.cs        # 终端和游戏发送者
    CommandContext.cs       # 执行时的服务与在线世界
    ICommand.cs
    Cmd/
      CommandAccount.cs
      CommandHelp.cs
      CommandFriend.cs
      CommandChat.cs
      CommandTp.cs
      CommandWhere.cs
      CommandPlayers.cs
      CommandMaps.cs
      CommandStatus.cs
      CommandBindSdk.cs
      CommandStop.cs
```

`CommandManager` 扫描本程序集的 `ICommand` 类，通过 `[CommandInfo]` 注册主命令，通过 `[CommandMethod]` 和 `[CommandDefault]` 绑定实际方法。命令实现与帮助说明在同一个类中维护；添加命令类不需要修改总 switch 或在 Host 添加分支。`/h` 是 `/help` 的别名；`/exit`、`/shutdown` 统一使用 `CommandStop`。

Program 只装配管理器；GameServer 只提供既有接收线程上的执行队列。命令的参数解释、帮助、账号/社交/世界操作适配均在此目录中，具体业务仍调用已有 Game/Database 服务。


在服务端终端的 `> ` 提示符后输入，按 Enter 执行。支持中文、引号、长行横向滚动、上下键历史与左右键编辑；后台日志输出后会恢复正在输入的内容。创建账号指令不进入历史记录。使用新构建后，启动提示也会指向 `/help`。

## 统一格式

```text
/指令 内容 @UID
```

终端中的玩家指令必须在末尾给出一个 `@UID`，即使只有一名玩家在线也不自动选人。`/help`、`/status`、`/maps`、`/players`、`/stop`、`/exit`、`/shutdown` 为全局命令，不接受目标。斜杠可省略，但目标规则相同。

`UID` 是游戏内显示的角色/账号编号，正整数；不是 `9_...` 临时准入标识。先用 `/players` 查看在线角色 UID。创建账号时，`@UID` 是准备创建的新编号；好友和私聊中，末尾 UID 表示执行者，正文中的对方 UID 表示另一方。

游戏发送者省略 `@UID` 时默认已认证发送者自身；显式 `@UID` 选择其他账号需要 `command.others` 权限。账号创建、SDK 绑定、状态和关服需要 `server.manage` 权限。发送者由可信入口提供，权限在解析和执行时检查。该规则已经测试，但当前游戏聊天/GM 入口尚未接通。

```text
/help
/help tp
/help friend
/players
/where @10001
/combat status @10001
/tp 1000 2000 3000 @10001
/friend request 10002 @10001
/chat send gm "你好 @GM" @10001
```

含空格或以 `@` 开头的正文请放入引号，避免被当成目标；引号内可用反斜杠转义同种引号和反斜杠。大小写转换只作用于指令名称，不改变密码和正文。无效 UID、重复目标和参数错误在执行前拒绝。

## 完整清单

`/help` 从代码中的同一份指令清单生成，打印全部命令、用法与功能；`/help <指令>` 可筛选。

`/combat <start|status|stop> @UID` 由管理员控制台管理在线玩家的战斗演练。开始演练需要 `CombatPracticeEnabled=true` 和已确认接管的薄荷或 Adler。详见 [战斗演练](../docs/CHARACTER_COMBAT.md#服务端战斗演练)。

| 用法 | 功能 |
| --- | --- |
| `/help [指令 [子命令]]` | 列出所有指令、用法和功能；也可查看单条指令或一组子命令。 |
| `/status` | 查看服务端监听地址和配置角色。 |
| `/maps` | 列出地图、默认出生点，以及已登记传送点的 ID 和坐标。可复制带引号的 ID 到 `/tp`。 |
| `/players` | 列出已进入世界的玩家及其角色 UID、地图、坐标和接管状态。 |
| `/where @UID` | 查看指定在线玩家的位置和待确认传送。 |
| `/inventory <compose\|decompose> <物品ID> <次数> <操作ID> @UID` | 按当前背包目录合成或分解材料，重试沿用原操作 ID。详见 [活动与奖励](../docs/ACTIVITIES_REWARDS.md#合成与分解)。 |
| `/give <物品ID\|all> [数量] @UID` | 管理员发放物品；`all` 覆盖公开角色、角色默认武器、空幕、弧盘、资源目录物品、食物/烹饪物品、货币/兑换券、外观、头像和骰子皮肤。非普通物品的服务端存档已写入，客户端专用物品投影仍以已验证协议为准。 |
| `/tp <spawn\|传送点ID\|x y z> @UID` | 传送指定在线玩家；spawn 为当前场景默认出生点，传送后等待客户端确认。 |
| `/scene <场景ID\|world> @UID` | 在当前持久世界的已配置流式场景间切换；world 返回父场景。需真实数据层与出生坐标，见 [地图与移动扩展](../docs/MAP_MOVEMENT.md)。 |
| `/account create <账号名> <密码> @UID` | 创建指定 UID 的本地 SSO 账号；拒绝覆盖已有账号，需要数据库。 |
| `/friend list @UID` | 查看指定账号的服务端好友列表，包含虚拟 GM。 |
| `/friend requests @UID` | 查看指定账号收到的好友申请。 |
| `/friend blocked @UID` | 查看指定账号的拉黑列表。 |
| `/friend request <对方UID> @UID` | 以指定账号身份向对方发送好友申请。 |
| `/friend accept <对方UID> @UID` | 为指定账号接受对方的好友申请，建立双向关系。 |
| `/friend reject <对方UID> @UID` | 为指定账号拒绝对方的好友申请。 |
| `/friend remove <对方UID> @UID` | 删除双方好友关系和未决申请。 |
| `/friend block <对方UID> @UID` | 由指定账号拉黑对方，删除关系并阻止双方发起私聊或申请。 |
| `/friend unblock <对方UID> @UID` | 为指定账号解除拉黑；不会自动恢复好友。 |
| `/chat send <对方UID\|gm> <消息> @UID` | 以指定账号身份保存一条私聊；给 gm 发消息会收到机器人回复。 |
| `/chat history <对方UID\|gm> [早于消息ID] [条数] @UID` | 读取指定账号与对方的私聊记录，默认50条，最多100条。 |
| `/bind-sdk <身份SHA256> @UID` | 为指定 UID 开启一次性本机 SDK 凭证绑定；需要原生登录模式。 |
| `/stop` | 正常停止服务端，回收会话和网络监听。 |
| `/exit` | 与 /stop 相同。 |
| `/shutdown` | 与 /stop 相同。 |

账号、好友和私聊指令需要 `DatabaseEnabled=true`；全局帮助和世界查询不要求数据库。当前好友和聊天只实现了服务端状态与控制台操作，**没有接通游戏内好友列表或聊天窗口**。GM 已作为虚拟好友出现在服务端好友列表中；它没有可登录账号，普通私聊不能执行管理指令。

## 创建账号

先启动服务端一次，初始化数据库，然后在项目目录执行隐藏输入密码的脚本：

```powershell
.\Command\CreateAccount.ps1 -Username Alice
.\Command\CreateAccount.ps1 -Username Bob -UserId 10002
```

脚本两次提示密码，向已有数据库写入盐和 PBKDF2-SHA256 哈希；运行中的认证服务立即可见，不需要重启。它读取项目根目录的 `Config/MintServer.json`（兼容旧 EbonCore 默认路径），不改配置。若服务端从其他目录启动或使用其他配置，请明确指定实际数据库：

```powershell
.\Command\CreateAccount.ps1 -Username Alice -DatabasePath 'D:\ServerData\MintServer.sqlite3'
```

也可在服务端控制台输入：

```text
/account create Alice "Example-Password-123" @10001
/account create Bob "Another-Password-456" @10002
```

账号名不区分大小写，密码区分大小写；含空格可用单引号或双引号包围，引号内部按原样读取。账号或指定 UID 重复时拒绝，不覆盖原密码。终端创建必须用 `@UID` 指定新编号；隐藏输入脚本仍可自动分配 UID。密码长度为 1–245 个 UTF-8 字节，与现有 RSA 登录链一致。

控制台密码在输入时可见，但账号指令不进入上下键历史，执行结果和服务器日志不回显密码；优先用隐藏输入脚本。

这是 **SSO 用户名/密码账号**，登录需要启用本地 `NativeLoginEnabled`（或 `--native-login`）及已有的本地登录路由。它不是手机号账号，手机号页面不会自动识别为手机号账号。本命令不自动登录或操作客户端。

## 好友

参数中的账号 ID 使用创建结果的 UID；`gm` 或 `0` 表示虚拟 GM。

```text
/friend list @10001
/friend request 10002 @10001
/friend requests @10002
/friend accept 10001 @10002
/friend reject 10001 @10002
/friend remove 10002 @10001
/friend block 10002 @10001
/friend blocked @10001
/friend unblock 10002 @10001
```

申请由末尾 `@UID` 指定的账号发送给正文中的对方；接受/拒绝由接收者执行。接受后建立双向关系。删除或拉黑会删除双向关系和双方未决申请；拉黑双向禁止申请和发送私聊。解除拉黑后需要重新申请。每个账号上限 200 个普通好友、200 个拉黑账号、100 个收件及发件申请；GM 不占普通好友名额且不能删除或拉黑。

`reject` 只清除收到的申请，并在找不到该申请时提示无匹配记录。`remove` 会区分已删除好友、仅清除未决申请和无匹配记录。`unblock` 只移除执行账号的拉黑记录，并报告自己的列表是否发生变化。双方都拉黑时，需要各自解除，才能重新申请好友。

没有角色存档的账号显示为 `Player <UID>`；有存档时使用保存的角色名、等级和头像，不泄露登录名，不伪造在线状态。

## 私聊与 GM

```text
/chat send 10002 "你好，Bob" @10001
/chat history 10001 @10002
/chat send gm /help @10001
/chat history gm @10001
```

普通账号需先成为好友。正文不超过 500 个 UTF-16 字符和 2000 个 UTF-8 字节，不允许空白消息或控制字符。GM 自动回复；`/help` 显示帮助，账号创建只由管理员在控制台执行。

历史按消息 ID 从新到旧返回，默认 50 条；可指定“早于该 ID”和条数（1–100）：

```text
/chat history 10002 150 20 @10001
```

消息提交成功后立即保存，离线接收者之后可查到记录。删除好友或拉黑不删除旧记录。本地 `ChatSdkServer` 提供 ChatSDK 路由、TCP 私聊、在线推送和历史接口；但游戏客户端实际路由、HTTP 请求头及固定头加密尚未实机验收，因此本地服务回环通过不代表原生聊天 UI 已打通。控制台可指定双方账号查询或模拟发送，不能暴露给普通玩家。

## 待接入部分

原版 `FHTFriendInfo` 完整字段及部分好友子消息仍缺少实机线路证据；ChatSDK 客户端路由和加密固定头也尚未确认。服务端好友状态与本地 ChatSDK 实现可用性不等同于真实客户端验收。详见 [协议和状态说明](../docs/SOCIAL_SYSTEM.md)。

## 活动与奖励入口

使用 `/activity status @UID` 查看已登录账号的签到、日周委托周期号、活动进度、体力和邮件。`/activity signin @UID` 领取签到；`/activity commission <委托ID> <周期号> @UID` 领取委托；`/activity claim <活动ID> <里程碑ID> @UID` 领取活动奖励。

邮件支持 `/activity mail-read <ID> @UID`、`mail-claim <ID>`、`mail-all` 和 `mail-delete <ID>`。管理员可用 `/activity mail-send <模板ID> <投递ID> @UID`、`/activity settle <玩法ID> <结算ID> @UID`、`/activity event <事件ID> <类型> <数量> @UID`。三种管理操作需要 `server.manage`；重试沿用原 ID，不能每次换新 ID。

邮件另支持 `/activity mail-star <ID> <true|false> @UID` 收藏/取消收藏，及 `/activity mail-delete-read @UID` 删除可删除的已读或过期邮件。规则来自 `Resources/Activities.json`，内置内容是本地示例。邮件已接原生记录及操作 RPC，普通背包堆叠物品发送新增/数量更新；实际客户端验收待执行。签到/委托/活动/体力 UI 和聊天入口仍未接通。详见 [邮件系统](../docs/MAIL_SYSTEM.md)及[活动与奖励](../docs/ACTIVITIES_REWARDS.md)。
