# 活动与奖励服务端流程

2026-11-22：新增可配置的签到、每日/每周委托、限时活动里程碑、体力恢复与结算、邮件领取和持久化防重。入口为已登录账号的世界线程及 `/activity` 控制台指令。需要启用数据库；不允许无持久化账号领取后靠重连重置记录。

邮件已接当前原生收件箱记录和操作 RPC。普通背包奖励发送新增与绝对数量更新，实际客户端界面待验收。签到、委托、活动和体力使用服务端控制台。内置示例发放雏鸟的希冀（`SkillUpMaterial_01_lv1`）。邮件配置与协议证据见 [邮件系统](MAIL_SYSTEM.md)。

## 规则配置

`Resources/Activities.json` 随资源目录加载，字段拼写错误、未知字段、重复 ID、负奖励、无效周期及体力成本会阻止加载。缺文件或 `Enabled=false` 时不开放入口。配置在启动时完整读取，修改后需要正常重启服务。构建继续采用现有资源复制规则；维护规则请修改源资源目录，避免仅修改输出目录后被下次构建覆盖。

内置示例已启用，使用固定 UTC+8 时区、凌晨 04:00 换日，周一同一时间换周。体力上限 120，每 360 秒恢复 1 点。所有这些数值都是明确的本地示例，可配置，不代表原版数值。

| 字段 | 作用 |
| --- | --- |
| `UtcOffsetMinutes` / `ResetHour` | 固定时区及日周边界；不采用宿主机时区或夏令时 |
| `StaminaCapacity` / `StaminaRecoverySeconds` | 体力上限及单点恢复间隔 |
| `SignInRewards` | 每个数组对应一次签到奖励；按累计签到次数轮换，漏签不清零 |
| `Commissions` | 唯一 ID、`daily`/`weekly`、事件类型、目标数及奖励 |
| `Activities` | 唯一活动 ID、含起点不含终点的 UTC 时间窗、事件类型及里程碑 |
| `StaminaActions` | 受信任玩法结算 ID、固定体力成本及固定奖励 |
| `MailTemplates` | 邮件模板 ID、标题、正文、有效秒数及附件 |

奖励条目使用 `TemplateId` 和正整数 `Quantity`。ID 必须与 `Resources/InventoryCatalog.json` 中的普通堆叠物品完全匹配。可选 `Container` 默认为 `backpack`，也可以填写该物品的原生容器名，例如 `CONSUMABLE` 或 `STORE`。服务端在加载时校验奖励定义，发放时再校验容器剩余格数和物品总量。超过容量或 `MaxAmount` 时整笔领取回滚，整理背包后可以重新领取。

目录由同一客户端构建的六份已解包表生成，包含 2,192 条物品、28 个容器和配方。当前普通库存范围取自 `CONSUMABLE`、`STORE` 和 `HOME` 三类容器中的常驻数量物品。自动使用、限期、绑定、动态限额以及自定义物品类需要对应的专用处理。可通过下列命令核对生成结果。

```powershell
python tools/import_inventory_packages.py --source .local/character-growth-20261122 --check
```

首次读取旧账号时仅初始化新增功能记录，不改变已有角色、物品或其他功能数据。服务端日历策略保存在存档中，更改时区/重置时刻需要明确迁移；降低体力上限至低于已有体力也会拒绝加载，避免隐式改档。上线后不要复用委托 ID 为另一种周期，也不要将活动 ID、结算 ID、投递 ID 复用于不同业务。新增一轮活动应使用新活动 ID。

## 操作入口

账号必须已登录并加入世界。先执行 `/activity status @UID` 查看当前委托 `PeriodId`、可领取状态、体力和邮件。领取指令不接受客户端提供的奖励、成本或目标数，所有数值来自服务端规则。

```text
/activity signin @10001
/activity status @10001
/activity commission local-daily-login <status中的PeriodId> @10001
/activity claim local-signin-2026 first @10001
/activity settle local-practice battle-0001 @10001
/activity mail-send local-welcome welcome-0001 @10001
/activity mail-read welcome-0001 @10001
/activity mail-claim welcome-0001 @10001
/activity mail-all @10001
/activity mail-delete welcome-0001 @10001
```

`event`、`settle`、`mail-send` 需要 `server.manage` 权限。普通账号只能操作自己的领取流程，不能自行报完成事件、执行任意结算或投递邮件。游戏聊天协议本身尚未接通，当前实际入口为服务端控制台。

`login` 事件由首次登录或在线跨日自动触发，每个服务日一次；不会因重连加进度，也不补计离线天数。`signin` 只在成功签到时触发。体力结算在同一事务内触发 `stamina.spend`（按实际成本计数）和 `action.<玩法ID>`（一次）。其他已核实业务事件可由世界线程调用 `RecordEvent`，或由管理员执行 `/activity event <稳定事件ID> <事件类型> <正数量> @UID`。当前未自动连接原版战斗、副本或完整任务链；管理指令用于本地规则验证和受信任结算。

重试必须携带同一个结算/事件/投递 ID。服务端拒绝将已使用 ID 改绑另一种动作、事件参数或邮件模板。不能以每次请求重新生成 ID 的方式实现重试。

## 合成与分解

已登录并加入世界的持久化账号可以执行以下控制台指令。

```text
/inventory grant SkillUpMaterial_01_lv1 3 material-1 @10001
/inventory grant gold 100 gold-1 @10001
/inventory compose SkillUpMaterial_01_lv2 1 compose-1 @10001
/inventory decompose SkillUpMaterial_01_lv2 1 decompose-1 @10001
```

`/inventory grant` 需要 `server.manage` 权限。普通物品发放使用邮件附件同一套堆叠与容量校验。对 `gold` 的发放计入配方读取的服务端金币余额，客户端货币栏同步待补。

`DT_ComposeItem` 和 `DT_DeComposeItem` 各有 45 行，其中各 30 行具有非空 `PieceItems`。每次示例合成消耗 3 个一级材料和 100 金币，产出 1 个二级材料。每次示例分解消耗 1 个二级材料，返还 3 个一级材料。发放、扣料、产出和对应操作凭据各在同一事务内保存。重复提交同一操作 ID 和参数会返回已完成，操作 ID 改绑会拒绝。扣料可跨未锁定的已有堆叠。背包先同步耗尽实例的绝对数量 0，再发送新堆叠，满格时可复用刚腾出的格子。重连按批次恢复普通堆叠的实例 ID 和绝对数量。

## 一致性和生命周期

- `ActivityService` 在 `Game/MintServer/Activities` 执行业务；登录时绑定 `PlayerPersistence`，现有 UDP 线程维护下一次恢复点和日周边界。没有网络消息编码或 Send 层发奖。
- 功能记录位于玩家 `Features["activities.v1"]`。候选快照中的库存、物品序号、体力、进度、邮件状态及领取凭据一起交给现有 SQLite 事务。保存成功后才发布会话状态。存储异常、数量溢出或旧修订号冲突时不会部分发奖。
- 签到按服务日、委托按定义及周期、活动按活动及里程碑、邮件按投递 ID 去重。委托领取显式携带周期号，跨周期的旧请求不能领取新周期。
- 恢复体力保留不足一个周期的秒数；满体力停留时间不能储存成额外恢复量。离线恢复使用同一计算，封顶后不累计溢出体力。扣体力、发奖励、进度和结算凭据共用一次事务。
- 时间采用服务端 `TimeProvider`，以已提交的观察时间作为下界；时钟回退不会退回旧周期或再次生成已领取奖励。
- 邮件投递保存附件快照，后续模板改动不修改已有邮件。到期边界拒领；一键领取全部有效邮件是一次事务。存在未过期未领附件时禁止删除，删除后保留投递墓碑，阻止重投。
- 回执、事件及邮件日志各上限 10000 条，达到上限后拒绝继续追加，不自动清除旧记录以重新开放奖励。长期运营需要另行设计带防重约束的归档迁移。没有承诺无限日志或无限邮件容量。

## 参考及协议缺口

参考 `Lacrimosa/GameServer/Game/Inventory/InventoryManager.cs` 的角色库存管理和 `Lacrimosa/GameServer/Game/Quest/QuestManager.cs` 的初始化职责；其中任务同步只有空数组，本副本没有可直接移植的签到、活动进度、体力或邮件结算。这里沿用 MintServer 的事务快照和世界线程约定。

签到、活动和体力使用控制台。1.5.14 的 `ServerComposeRPC` 与 `ClientComposeRPC` 绑定见 [SDK 证据](protocol-update/2026-12-05/sdk-network-evidence.json)。当前处理器保留已有合成、分解子类型，要求物品 ID 和正整数批次。未知类型、缺失批次和溢出在扣料前拒绝。可靠通道按序号去重。请求没有已确认的业务操作 ID，因此不写入控制台的操作凭据表，跨序号或跨连接的相同请求无法据此判定为重试。

[旧构建配方证据](protocol-update/2026-11-28/inventory-recipes/evidence.json) 记录了请求 97、98 与响应 113（`FAwardInfo` 数组），与当前处理器的子类型不同。未将这些旧构建编号迁入 1.5.14。新版客户端实际子类型、奖励弹窗归档和金币栏同步仍需验证。

客户端通过已认证的 SDK 连接接收收件箱记录，背包通过 UDP 库存通知更新。邮件奖励弹窗待确认独立事件载荷。

## 验证

专用回归：`dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --activities`。使用临时 SQLite、独立资产副本和可控制时钟，包含日周边界、重连/回退防重、体力余秒、活动时间窗、邮件全部领取、删除重投、整数溢出、SQLite 故障注入、旧写者冲突、线程及账号隔离、指令权限和登录绑定。

`python tools/verify_activities.py` 通过独立 TCP SDK/UDP 客户端获得账号和世界，再将实际控制台指令送入接收线程，检查持久化状态及冷启动重放。只使用临时配置、资产、数据库和回环端口，正常 stop 回收自己创建的进程，不读取真实客户端密钥。

活动流程初次实现的验证结果：Debug 构建零警告零错误；全量 C# 回归通过，包含已有 22 个对象固定字节夹具比对；69 项 Python 单测通过；布局、协议和当前 profile 生成检查通过；现有网络回环 18 项和当前 profile 回环 13 项通过。最终活动代码另经 14 组专用场景及 8 项 SDK/UDP 活动回环验证。该阶段未重新生成可选 Rust 差分夹具，也未进行真实客户端操作或 UI 验收。后续原生邮件实现与重新运行的 Rust 差分见 [邮件系统](MAIL_SYSTEM.md)。

命令行和数据库回归不代表真实客户端验收。
