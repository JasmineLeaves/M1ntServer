# 服务端架构与重构记录
## 2026-12-18 架构改进方案分批落地进度

- **已落地并验证的切面**：RPC 特性路由与共享 Guard；Send 初始社交同步不再反向依赖 Recv；形成独立 `GameData` 项目并将资源目录/加载器从 `GameServer` 移出；`PlayerFormationService` 承担编队操作；GameServer、WebServer、Command 的持久化消费改用存储端口（`IPlayerStore`、`IAccountStore`、`ISocialStore`）；UDP 收包改为 `ArrayPool<byte>` + 有界 I/O→World `Channel`，并保留单世界线程写入；Patcher HTTP 使用有界请求队列和并发 worker。
- **仍未完成**：P0 roster / movement / teleport 协作类拆分；P1 共享 `GameWorld`、`PlayerInstance` 与领域事件投影闭环；P2 按模块增量校验/序列化、异步位置 Checkpoint 与 SQLite 仓储拆分；P3 DI/`IHostedService` 统一启停。当前 `GameData` 内部分类型仍引用原有 State 模型命名空间；该程序集已物理分离但尚非完全纯静态数据边界。
- **兼容约束**：未改协议号、线缆字节、复制布局、SQLite Schema、配置文件或用户存档。UDP mailbox 有界，队列满时丢弃新入站 datagram，避免阻塞 socket I/O；性能收益尚未量测。
- 本记录描述静态实现范围，不替代下方逐项验证结果。隔离回环和合成客户端测试不代表真实客户端实机验收。
## 2026-12-19 1.6.5 新玩法声明与 cache-backed RPC 增量

- 从最新同构建反射捕获导入 71 个目标 RPC / 24 个 actor-component 类；同构建 `Parameters.hpp`、`Network.hpp`、`runtime_mapping.json`、类型流与其 SHA-256 全部留档。以逐个 RPC owner 的 runtime cache record 验证 41 个目标 FieldNetIndex；其余 30 项没有直接网络索引时保留声明但不绑定。另 6 个同构建补采声明保持目标 scope 外。
- 41 个 direct-index RPC 和 `HTPlayerState.ServerExitGameplay` 锚点加入 generated 1.6.5 profile，另以当前4种已绑定角色 class 的实际 RepLayout 加 12 个 `current_interact_vehicle` / TPS 状态 handle。`ServerSetFormationPersistent` 与 `ServerSetCampPlanName` 复用现有候选存档事务，`ServerSetGaitRPC` 复用状态机；其余 Server RPC 进入限频日志 fail-closed handler。
- `packet_verified=false` 未改变。掩体、摆荡、电精灵、gameplay/trial 流程、载具实体/创建、房间编辑/奖励及 24 类新增 actor 的可实例化网络布局都没有足够服务器业务与序列化证据。本增量不声称其功能已实现；回环不代表实机验收。

## 2026-12-18 RPC路由与收发分层（架构改进 P0 增量）

- `RpcDispatcher` 已从手写 `switch` 改为 UDP 服务启动时由 `[RpcHandler]` 生成的不可变路由表；注册器检查重复/非法 RPC 映射。`RpcGuard` 统一处理 RPC 边界的可拒绝输入异常，并集中校验玩家 State Actor 的归属。各 Handler 原有的业务级日志与特殊校验暂时保留。
- 玩家初始聊天频道与已保存表情的投影移至 `SocialInitializationSender`；`Send` 不再反向引用 `Recv`。`tests/test_architecture.py` 增加该依赖方向守卫，C# 测试核对所有服务端 RPC 枚举都有路由。
- 本增量不改协议编号、复制布局、线缆字节、资源格式或数据库 Schema。`MintServerPlayerService` 的 roster/formation/movement/teleport 职责拆分仍未完成；P1-P3 也尚未开始。

## 2026-12-13 1.5.14 装备、角色成长、地图标记、社交与技能

- `EquipmentCatalog` 只读取清单中与目标构建一致的 `DT_ForkItemData` 和 `DT_Equipment`。本机表中有 53 种弧盘、36 种装备和 38 种装备核心。只使用已解析的行名、物品种类和单件上限，原始 `unresolved` 标记和清单不变。抽卡按 `InventoryCatalog.json` 的 `FORK`、`EQUIP` 容量分配独立实例。新角色沿用初始角色的默认 Actor 武器关联，缺少关联时不分配武器，也不自动改队。
- `EquipmentService` 复用库存实例的槽号和序号编码，角色必须匹配存档里的 `Slot` 和 `Serial`。弧盘转移会移除旧归属，卸下必须匹配当前归属。`equipment.state.v1` 保留原字段，锁定与 `InventoryItemData.Locked` 同事务提交。兼容旧 `backpack` 中类型明确且数量为 1 的实例，首次有效操作时才转入对应容器。旧记录中无实物的编号不能授权操作，旧堆叠不自动拆分。`ForkNetInfo` 和 `EquipmentNetInfo` 非空登记及属性、专属加成还缺同构建字段和回包依据。未登记的实例不会填入角色的 `ForkItemNetId`。
- [角色养成](CHARACTER_CULTIVATION.md) 过滤其他用途的经验物品，返卡返回实际入库实例。[地图标记](MAP_INTERACTION.md) 按地图隔离。[好友](SOCIAL_SYSTEM.md) 查询由 UDP 会话提供在线状态。[战斗](CHARACTER_COMBAT.md) 使用技能等级、冷却曲线和已解析消耗。
- `--gacha` 覆盖实际表、装备归属、错误实例、跨地图拒绝、重连及双会话好友状态。`--inspect-dumper Resources` 核对实际返卡。`tools/verify_map_interaction.py` 还独立校验标记删除通知。客户端界面、完整玩法时序和实机效果仍待验收。

## 2026-12-13 1.5.14 抽卡事务、背包、个人资料和外观同步

- `GachaService` 在同一份候选存档中处理扣费、奖励、保底和 `gacha.v1` 记录。余额不足、条目不合法或 SQLite 写入失败时不发布候选结果。新角色按新增的槽位和序号发送类型 3 登记与编队信息，不重启当前角色。
- `DT_GashaponPoolDataConfig` 经 `ClientDropGroupDataTable`、`DropSequenceDataTable` 关联扭蛋奖品。回收先汇总同名物品，再整批检查未锁定数量。普通背包物品使用 `BackpackStacks` 校验容量和堆叠上限。未纳入普通背包投影的特殊物品与货币沿用服务端记录，统一从 `NextItemId` 分配新实例。
- `DT_GashaponLotteryGlobal` 中同一盲盒可能含多档同名奖励。仅重复 ID 的计数键改为 `物品ID:每份数量`。旧 `DrawnCounts` 缺少档位信息时保守沿用原 ID 的计数，避免重复发奖。支付必须有一种货币覆盖本批全部阶梯。预掷只检查余额，正式掷骰结算。`ValidationDiceRequest` 缺少独立回包证据，拒绝再次抽取。现有概率、重复角色兑换和阶段时序仍待实机核对。
- `player.profile.v1` 与玩家主记录同步保存签名，旧扩展中的非空签名优先用于重登显示。旧记录缺少 `BirthdayType` 时按字符串恢复，新记录保留原请求的生日类型。登录时重发已有的头像框、名片、称号、生日和显示选项。未绑定存档的会话不确认修改成功。
- 换装和染色按已拥有角色及其时装目录校验，提交后刷新对应 Pawn 和类型 43 角色详情。`appearance.masks.v1` 按角色恢复，未设置时使用原默认值。装饰购买和装备缺价格、解锁与归属证据，暂时拒绝，不改写旧装饰记录。
- 1.5.14 生成器和 SDK 证据匹配 119 个 RPC、197 个字段与 17 个上界。启动回环检查文件日志，移动样本包含保存的旋转和速度。`--gacha` 使用临时 SQLite 验证写入失败回滚、完整盲盒、保底角色登记、资料重登和外观同步。命令行与回环测试不代表真实客户端实机验收。

## 2026-11-29 官方传送点数据与技能能量/体力消耗修复

- **官方大世界传送点补齐**：从 `G:\EbonCore-Dumper\out\reflection\injected_20261129_173851_19248` 逐字节导入 `DT_TeleportPoint.jsonl`（126 行、`unresolved=0`，其中大世界 `XL_map_bigworld_test` 60 行、`Maps_4N` 63 行，覆盖 `DT_MiniMapFixedIcons` 中全部 95 条转移图标及迷雾关联），并在 `Resources/resource_manifest.jsonl`、`Resources/resource_state.json` 与 `Resources/dumper_import.json` 中保留真实来源与 `build_sha256`。
- **技能能量与体力消耗补齐**：从同构建 `injected_20261121_212921_27912` 导入 `DT_GameplayAbilityCostData.jsonl`（82 行），并从 `173851` 导入 Adler、Haniel、男主的 `HTAbilityChargeCost_0` / `HTAbilityStrengthCost_0` 消耗子对象。`GameAssets.Combat` 读取 `DT_GameplayAbilityCostData` 解析 `HTAbilityChargeCost`（`Charge`）和 `HTAbilityStrengthCost`（`Strength`），未捕获或不支持的消耗类（如 `HTAbilityHeterochromeCost`）仍显式保留 `UnsupportedCost`。
- **共享体力属性同步**：`CharacterActionService.Initialize` 将 `PlayerState.strength_current` 注册为战斗 `Strength` 并在切换角色时通过 `CombatService.SyncPlayerState` 同步；`CombatService.Publish` 更新 `PlayerState.strength_current` 并同步给共享同一 `PlayerState` 的已生成角色。
- **验证**：Debug 构建（0 警告、0 错误）、`--combat`（17 项）、`--map-interaction`（11 项）、`--inspect-dumper Resources`、`verify_map_interaction.py`（含 `--actual-resources`）、`verify_character_actions.py` 及后续全量 C#/Python 回归验证通过；真实游戏客户端操作仍待验收。

## 2026-11-28 角色养成事务与属性刷新

两条升级入口共用经验上限校验，突破奖励通过 `BackpackStacks` 在候选存档里校验容量、增加数量并记录领取阶段。库存目录生成器用原生数量槽依据纳入 `DiceNormal`。角色养成单独触发库存同步，直接用已提交的属性更新 Combat、AbilitySystem 和 AttributeSet。技能等级变化单独更新 FastArray，基础属性相同时保留场上战斗值。资料范围和回归见 [角色养成](CHARACTER_CULTIVATION.md)。

## 2026-11-28 原生内嵌账号密码面板与 SQLite 账号登录适配

- **客户端补丁 (`HTGameBase.dll`)**：`src/hook/ue_login_hook.*` 通过反射偏移（`current_build.hpp` / `update_20261128_final`）挂钩 `Default__HTUI_Login`（涵盖 `HTUI_Login` 与 `BPUI_Login_C`）、`Default__PSOneLogin`、`Default__PSOneUIManager` 与 `Default__HTOneSDKUtil` 的 `ProcessEvent` 虚表槽 `76`（可通过 `TPGATE_NATIVE_ACCOUNT_UI` 控制，默认开启）：在登录界面构建、OneSDK 初始化回调或主登录按钮点击时压制 `PSOneLogin` 弹窗并直接显示原生 `CanvasPanel_Account` 账号密码面板与入口按钮（尊重用户点击关闭后的隐藏状态，直到再次点击登录/账号入口）；在点击原生面板登录按钮 (`OnBtnClicked_AccountLogin`) 时读取 `EditableText_Account` 与 `EditableText_Pwrd`，在调用期间临时清除 `UHTOneSDKUtil + 0x28` 标志并复原，直接调用 `UHTUI_Login::TryLogin(..., Login_Type_AccountLogin = 0, "", false)` 发起登录。
- **服务端 (`MintServer`)**：`MintServerConfiguration` 新增 `NativeAccountLoginEnabled`、`NativeAccountAutoRegister` 与 `NativeAccountAcceptAnyPassword`（均默认开启）；`MintServerDatabase.EnsureAccountLogin` 在事务内查找或自动创建 SQLite `accounts` 记录（`kind="sso"`，随机盐 + PBKDF2-SHA256，不存明文密码），并在开启 `NativeAccountAcceptAnyPassword` 时放行已注册账号的任意密码重登以恢复既有 `user_id` 与玩家存档；`GameSdkServer.ResolveAccountId` 对 `GatewayClientLoginReq` 中 `auth_type` 为 `0`/`1`/`3` 且账号非空的请求接入上述流程，保留 `auth_type == 2` 本地 token / SDK 凭证校验与沙盒回退；`MintServerRuntime` 在开启 `NativeAccountLoginEnabled` 且缺少旧版 `NativeAccounts.json` 时允许空白账号集启动。
- **验证边界**：服务端单测与 GameSDK TCP + SQLite 回环、补丁库 C++ 合成 UE 对象与 Release/Debug 构建自测通过；尚未在真实受保护游戏客户端进程中完成界面点击与进服全流程验收。

## 2026-11-28 角色默认时装与详情同步

`GameAssets` 加载由两个外观表生成的 ID 目录。当前协议按角色 ID 解析已有存档的外观选择，角色 Actor 和库存详情共用归属判定及默认回退。库存初始化与重载在 `AppearanceEquipData` 发送装备时装，在 `FashionDyeDataArray` 发送时装及其染色。1.3.10 参考 Actor 沿用原有外观值。回归和点击操作的协议证据见 [角色页面修复](CHARACTER_PAGE_FIX.md)。

UDP 会话记录角色物品的首次下发。当前协议重收 `ServerRequestActorItems` 时，用同一库存快照依次构造类型 3 登记和类型 43 重载。旧档的默认标记和 `DyeId = -1` 会查找本角色实际默认时装的已存染色，显式时装继续用存档中的当前染色。恢复逻辑只读取存档。 [角色页面修复](CHARACTER_PAGE_FIX.md)

## 2026-11-28：实际背包奖励与材料配方

从当前构建已解包表生成 `Resources/InventoryCatalog.json`。ActivityCatalog 在启动时核对奖励物品、容器归属和静态堆叠上限。活动领取、邮件和材料配方共享背包堆叠规则，在同一玩家事务中保存库存与防重记录。普通堆叠仍由现有库存通知同步新增、绝对数量及耗尽状态。

合成和分解各加载 45 行，实际运行其中各 30 个有投入或产出的配方。当前入口为持久化账号的 `/inventory` 控制台命令。生成检查、样例和存档兼容规则见 [活动与奖励](ACTIVITIES_REWARDS.md)及[邮件系统](MAIL_SYSTEM.md)。

库存同步按原生 `SETAMOUNT(0)` 的移除行为先处理耗尽实例，再发送新增堆叠。大批领取和重连通过多个更新批次发出。存量物品以目录中的大小写投影，保留原库存实例 ID 与存档。管理员发放沿用配方操作凭据。邮件仅投影已提交的到期状态，收到 UDP 请求和空闲维护时共用 SQLite 失败重试逻辑。离线反查确认了普通配方操作号和包装类型。配方 UI 还需要内部奖励归档和金币同步。 [配方证据](protocol-update/2026-11-28/inventory-recipes/evidence.json)

## 2026-11-22：AES 解包补齐角色养成资源

使用 Dumper 已保存且验证成功的密钥，只读挂载基础包和 `PatchPaks`，按更新包优先级导出角色数据。安装模块指纹与当前 profile 一致；字段映射来自已有反射快照，突破 182 行和经验 80 行与导入 dump 一致。恢复 29 份基础属性包、2236 份等级/突破修改包及 33 个角色技能成本 Map。

新增可选本机 `CharacterCultivationResources.json` 和导入工具，保留原始 dump 正文；加载时只补缺失或 unresolved 字段，已解析值冲突、构建指纹不符和非法来源均终止加载。修正经验卡读取：三种材料来自 `ConsumableItemData.EXP/CostGold`，按每种材料实际费用扣除，保留既有夹具的聚合换算路径。原生升级预览确认目标等级行和逐级剩余经验。缺溢出返卡规则时只阻止需要转换的升级，不扣费。

角色详情检查改为核对已恢复的角色技能目录。合成回归覆盖补充资源冲突与每物品多种货币成本；实际资源配临时 SQLite 回归验证薄荷升级、属性、世界等级门槛、突破、技能成本和重连。真实客户端操作、复杂觉醒/共鸣和完整技能伤害仍未验收，见 [角色养成](CHARACTER_CULTIVATION.md)。

突破包、技能和材料身份按 Unreal 名称忽略大小写；保持已保存等级并在升级时规范技能键，拒绝同名重复记录。真实资源对全部 30 个角色的 210 个阶段上限完成属性计算，修复 Edgar/Shinku 等角色名称大小写造成的漏表。

## 2026-11-22：邮件附件归档边界与多物品同步

修复模板校验与 SDK 归档的附件长度上限不一致：原模板允许 100 项、每项 128 字符的物品 ID，组合后的附件文本可超过发送端 8192 字符预算，已投递邮件会使共享收件箱/地图快照无法发送。`ActivityCatalog` 在投递前校验完整文本，并与 `ActivityService` 的保存投影、容量估算共用相同格式化方法；`MapRecordArchive` 提供同一预算常量。现有 MailRecord、RPC 参数和库存通知的字节格式保持一致。

新增双附件单封/全部领取、已有堆叠与新物品通知、重复领取及重连身份恢复回归，并用独立记录解码检查 8192 字符可完整发送、8193 字符模板被拒绝。网络回环使用已确认的 CloseReason 控制消息结束旧会话后重新准入；删除已领取邮件保留库存。现有 dump 的邮件类默认对象与实际运行配置的区别记录在 [邮件系统](MAIL_SYSTEM.md)。

## 2026-11-22：角色详情重载与技能身份独立读取

原生新增物品路径遇到已注册 UniqueID 会跳过完整加载，养成结果的重复初始化不能更新客户端详情。`UpdateCharacterItems` 改用已核验的类型 43 分支，调用已有物品的同一完整加载器；首次全量角色库存继续使用类型 3。业务提交、GAS 更新、库存详情与外观投影保持同一会话值。

技能目录分别记录身份与升级规则是否完整：未解析成本 Map 不再抹去有 Actor 授予和效果标签依据的主动技能；已解析身份但成本不完整的都市技能可恢复保存等级，升级在扣费前终止。未采集的角色技能不按其他角色补值。新增原生非空数组解码、已有物品更新、冷重连和实际资源检查；详细来源、已执行验证及缺口见 [角色页面修复](CHARACTER_PAGE_FIX.md)。

## 2026-11-22：已有角色换人、武器关联与重新接管

修复 dump 中 Adler 的 `DefaultWeaponList=[]` 丢失可视武器：通过 CurrentWeapon 完整对象路径和武器 Owner/OwnerCharacter 双向归属解析类，不推测名称。资料不足在生成或提交前拒绝；旧存档无装备物品时使用已确认的默认 Actor 武器，不补库存或改写装备。

普通换角与编队切换在旧角色/武器隐藏和新 Actor 属性复制后，依次发送换人、重启、已核对的位置校正，修复回切缓存 Pawn 不再接收首次生成位置的问题。选择同步更新角色及武器位置，保持独立技能组件、清空旧移动确认并等待所选 Pawn 接管。当前角色/武器布局强制具备已确认的隐藏与控制字段。

薄荷、Adler、Haniel、男主的捕获形状与实际资源回归、原有事务失败/重试和 103 项 TCP/UDP 换角检查通过。女主已有 CDO 但缺独立运行复制布局；其余角色按资料缺口保留库存可用性。来源、逐角色判断与实机未验收范围见 [换角修复](CHARACTER_SWITCH_FIX.md)。

## 2026-11-22：角色养成事务与同步

新增 `CharacterCultivationCatalog` / `CharacterCultivationService`，按原生表处理升级、突破、觉醒、逐级技能成本及突破奖励，复用候选存档验证和单事务保存。Recv 校验全部参数与所属 PlayerState 后调用 Game；Send 只投影提交结果。JSON 保存基础技能与觉醒选择，GAS/库存另加觉醒增量，技能变化时递增 FastArray key。属性重算保留受伤比例、能量和临时状态。普通库存同步独立于邮件功能，耗尽实例发送数量 0。

10 个 RPC、四个结构和 59 段字节来自同构建 dump 与离线原生注册，profile 由生成器更新。初次实现仅向本机资源补入成功采集的 33 张缺表，保留正文和 unresolved；随后 AES 解包补齐基础包、技能成本和经验材料。实现及命令行回归不能代替完整原版功能或客户端验收，见 [角色养成](CHARACTER_CULTIVATION.md)。

## 2026-11-22：角色页全量详情与时装染色记录

角色详情保留拥有列表与当前四槽编队的独立投影。新增可选角色 `FashionDyes` 保存各时装染色选择，Game 从同一会话生成当前选择及其他记录的不可变快照，Send 按 dump 已确认的数组元素格式编码全部记录。旧 JSON 缺省兼容，历史映射不会覆盖活动 Actor 的当前外观，不自动授予时装或重写运行数据。

持久化提交前校验原生 int32 等级/经验与外观数据，Send 构造前校验身份唯一和当前选择一致。新增基于保存原生字段注册的独立解码回归，覆盖六角色、未上场角色、突破、多时装、有符号染色、尾部字段、重复初始化、冷重连及事务回滚；见 [角色页面修复](CHARACTER_PAGE_FIX.md)。真实客户端页面仍待验收。

## 2026-11-22：移动时间戳与传送回位

修复首次移动临近 240 秒重置、长时间停留后恢复移动被拒绝的问题，顺序检查改为核对最后已接受样本及其单调接收时间。240 秒来自现存角色移动组件 dump；没有改变移动包格式或增加未知字段。重复、倒序和没有对应接收时间跨度的旧包仍拒绝。

到达移动在事务提交前统一检查传送期限；坐标、场景与原生传送超时均恢复来源并维持严格回位确认，避免迟到目标变为普通移动后写库。原生传送暂存不可变的世界坐标观测，基座变换不在状态退出时重复应用；跨重置样本保留最新到达位置。原有位置、地图、场景、LastTeleport 单事务及世界线程所有权保持。

新增失败路径、基座移除后存档/重连和 UDP 时间戳确认回归；独立源码副本用于排除工作区同时进行的其他改动。验证日志与来源见 [移动恢复修复](MAP_MOVEMENT.md#2026-11-22移动顺序与传送恢复修复)。自动验证不作为真实客户端验收。

## 2026-11-22：原生邮件收件箱与操作协议

复用 `.local` 离线客户端副本与既存 dump，确认 PlayerState 的 ServerMailRPC=679、ClientMailRPC=324，操作 2..8，以及 19 列 MailRecord。证据保存到 `docs/protocol-update/2026-11-22/mail/protocol.spec.json`；profile 生成器校验来源指纹、所有者、字段编号和校验和。未操作已安装客户端、注入或提取新内存。

ActivityService 保留投递/领取墓碑与单事务结算，补收藏、取消收藏、批量删除及有界收件箱；旧邮件新增字段有兼容默认值。MailRpcHandler 先校验所有权、接管和完整参数，再调用世界内 MailService。MailService 只投影已提交快照，合并到既有 SDK 地图快照，避免容量为一的邮箱丢弃另一类记录。维护线程仍为 UDP 接收线程，空闲维护也刷新到期邮件与控制台投递，地图重试无需等客户端发包。

普通堆叠库存按 native ADD=1 / SETAMOUNT=8 同步；更新使用绝对数量。六类复杂物品数组保持空，不据此宣称完整货币、角色、武器或仓库结算。收藏绕过过期；取消收藏按投递模板寿命续期，客户端 ResetMailExpiryTime 资产未采集，服务器续期规则明确单独记录。最多 100 封有效邮件并约束归档预算，不自动清除防重日志。

邮件专用合成协议、事务故障、账号隔离和冷启动回归见 [邮件系统](MAIL_SYSTEM.md)。命令行与离线逆向不代表真实客户端验收；未编造奖励弹窗或 ClientMailRPC 事件载荷。

## 2026-11-22：活动、体力与邮件的事务结算

新增独立 ActivityCatalog/ActivityService，将签到、日周委托、活动里程碑、体力恢复及结算、邮件生命周期放到世界线程。登录加载版本化功能记录，在线维护只在下次恢复点或换日边界运行。普通库存、物品序号、进度、体力及奖励凭据使用 PlayerPersistence 的同一候选快照与 SQLite 事务；重复领取及结算在重连后仍保持幂等，失败不发布候选状态。

管理命令负责受信任事件、固定玩法结算和模板投递，普通领取不能自报奖励数值。内置明确的本地示例规则，未修改协议 profile 或伪造原生 UI 成功回包。Lacrimosa 的任务初始化仅为空数组，无法作为完整任务/奖励闭环依据。实现范围、配置、回归入口和未接通的原生 UI 见 [活动与奖励](ACTIVITIES_REWARDS.md)。

## 2026-11-22：参考 Lacrimosa 修正编队角色同步

此前只补齐了编队表，Client_SetCharacterItems 仍发送全部拥有角色，编辑后不刷新当前角色列表，也缺少成员归属和初始 0→0 队伍索引通知。现在按 Lacrimosa 的 InventoryManager/FormationManager 同步顺序投影当前队伍四槽与空身份，并保留全量拥有角色的独立库存详情通知。

Game 为当前队伍的非空成员建立 Actor，EquippedPlayers 按槽位顺序投影，不再包含其他队伍的缓存 Pawn。受控标记来自已保存的四个角色运行时复制命令，经生成器校验后生成 profile；备用角色隐藏并取消控制。切队与移出当前角色时，先准备布局和消息，再把队伍、角色选择及待存位置提交为一次事务。接收线程在新成员 Actor、PlayerState、Controller 的顺序发送编队变更，最后发送角色切换与接管消息；空队激活与最后成员移出被拒绝。

整队替换保留空槽，单槽替换只在本队换位，不从其他队伍移除重复使用的角色。编队请求的参数省略位表示默认零值；整队替换接受原生 NAME_None。当前索引通知移除重复的首参数标记，按参考的两个参数编码为 66 bits，并用独立固定字节及默认索引 UDP 回环验证。缺少 Actor 能力证据的角色仍属于玩家库存，默认队伍不编入这些角色；旧存档仅修复无效当前队伍及角色选择。完整 C# 回归、69 项 Python 单测、22 个固定 Rust/C# 对象快照差分和两套 TCP/UDP 回环通过。真实客户端编队列表、模型与点击未验收。详见 [编队修复](FORMATION_FIX.md)。

## 2026-11-22：地图记录与原生传送状态链

新增 MapRecordCatalog、世界线程 MapRecordService 和有界 GameSdkMapDelivery。SDK 发放的准入身份与 IP 将不可变地图快照关联到原 TCP 连接，写锁串行化版本、Travel 和当前构建 1649 地图帧。Game 保存版本化探索记录，Send/NteProtocol 投影记录归档和 LevelTransfer；网络线程不直接修改世界。

地图图标与激活 RPC 由 profile 生成器从保存的 owner/index/checksum 生成，不借用 Lacrimosa 旧值。原生传送等待状态退出与目标移动，位置和 LastTeleport 同事务保存；超时退出状态并沿用来源位置校正。已补入的迷雾/图标表只用于确定 ID 和显示数据，尚无真实表的落点不会从 IconTransform 猜测。功能、配置与限制见 [地图交互](MAP_INTERACTION.md)。

## 2026-11-22：统一角色属性计算入口

新增不可变 CharacterAttributes、CharacterVitals 与表驱动 CharacterAttributeCatalog。GameAssets 从当前 JSONL 表绑定基础、等级和突破包；Game 按角色/等级/阶段缓存结果，出生时供 AbilitySystem 与 AttributeSet 使用，库存详情读取同一结果和会话当前生命/能量。突破阶段保存在角色 JSON，完整表模式下的候选存档先通过成长校验再提交。Send 继续只做编码。

缺完整表时统一使用明确标记的服务端默认值并输出缺表诊断，不混用片段成长、类默认零值或其他会话快照。现有静态布局与旧参考字节保持来源；原版属性数值、装备与真实客户端页面仍需补全证据和验收。验证与边界见 [角色属性](CHARACTER_ATTRIBUTES.md)。

## 2026-11-22：编队初始化与 RPC 操作

当前客户端的角色物品身份已完整初始化，但原服务端从未下发 Client_SetCharacterFormations，导致编队页缺少队伍和成员数据。按 SDK 当前 runtime mapping 与结构字段声明新增 profile 生成绑定；新账号创建六支四槽队伍，旧存档在首次加载时迁移。队伍改名、激活、角色编入/换位/移出和批量替换经当前 PlayerState RPC 处理，验证身份与索引后保存，再向 InventoryComponent 同步编队及选中队伍。

同时修复 RPC 分发器对动态 actor 直接读取 NullLayout 的问题：actor RPC 使用其 archetype 布局，组件 RPC 仍使用组件自身布局。回归覆盖初始化字段/空槽、保存迁移、修改存档、切队回包和无效角色拒绝。SDK 字段顺序与 runtime 编号已纳入 profile 生成检查；离线协议回归不代表真实客户端验收。详情见 [编队修复](FORMATION_FIX.md)。

## 2026-11-21 功能解锁通知按账号去重

每次进服继续同步完整解锁数组和开关。角色初始化请求只为账号未记录的功能排入原生解锁事件，同一会话最多排入一次。服务端核对 PlayerState 初始化批次各 UDP 分片的确认位，整批收到确认后使用现有 `player_features` 保存功能 ID。分片缺失、未确认就断开或保存失败时，以后进服仍可重发。没有数据库的会话只做会话内去重。旧协议不新增通知。

隔离 SDK/UDP 回归覆盖首次 111 条通知、缺失分片确认、同会话重复请求、同账号重登与服务端重启、不同账号，以及无通知时仍保留完整的功能和开关快照。参见 [回归脚本](../tools/verify_ui_unlock_notifications.py)。真实客户端的弹窗与界面显示单独验收。

## 2026-11-21：好友入口开关同步

当前资源表中好友配置使用 ID `Friend` 和 `SwitchID=33`。资源加载会收集有取证的非零开关 ID，并在 `ShowAllGameUi=true` 时于原生功能解锁通知前向 PlayerState 发送 `ClientSyncSwitches`（RPC 190）。隔离回归验证开关数组和顺序，当前资源清单中包含 `Friend` 和 33。原生朋友 RPC 的子消息编码与 ChatSDK 仍未接通，所以好友列表与聊天操作不在本次验收内，真实客户端入口仍需复测。


## 2026-11-21 菜单功能开关同步

客户端菜单在分页前用 `HTGameState` 中的开关状态过滤行。`GameAssets` 读取当前 `FunctionUnlockDataTable` 和可选 `DT_MenuButton` 的数值型开关 ID，并按来源顺序去重。初始化发送器在原有任务消息之后、解锁通知之前，将开关快照投影到当前 PlayerState 的 `Client_SyncSwitches`。配置关闭或资源没有可用开关时跳过快照。真实客户端菜单结果待复测。见 [UI 记录](UI_UNLOCK_CONDITIONS.md)。

2026-11-21 新资源快照补齐大世界地图背景与迷雾区块表，并交叉验证 `ClientGameDataRPC` 的运行时字段索引 301；迷雾记录的初始化样本和参数编码仍缺，地图黑屏尚未修复。见 [地图与传送](MAP_TELEPORT.md#2026-11-21地图打开后全黑)。

## 2026-11-21：新账号默认使用薄荷头像

当前客户端 profile 的默认头像 ID 为 `1019`，对应默认角色 `Player_019_Mint`；新建玩家存档、无存档登录回退、好友档案缺省值和虚拟 GM 头像均使用该 ID。旧 1.3.10 参考 profile 保持 `1039` 以维持固定字节；已有存档头像不迁移或覆盖。


## 2026-11-21：补齐全部已知功能的原生解锁通知

新客户端采集确认 `FunctionUnlockArray` 已有完整 113 个资源 ID，初始化却只为地图发送原生解锁委托。`GameAssets.FunctionActivationIds` 保留原始属性列表，单独提供按来源顺序去重、排除 `None` 的通知清单；Sender 将其投影到已验证的 `ClientFunctionUnlock` RPC，在原有数据层/任务消息之后、初始化完成之前发送。当前资源产生 111 条通知，关闭 `ShowAllGameUi` 时数组与通知均为空。参考 profile 保持原字节，不向缺乏映射的新组件猜测发送。

完整 C# 回归、22 份固定 Rust 快照差分、66 项 Python 单测、18 项基础/11 项当前/11 项传送网络回环通过；另用实际 Resources 验证默认和关闭开关的全部 ID、通知、所属玩家及完成顺序。F10 资源导出仍因值预算结束，缺失菜单实例与新组件元数据；真实菜单显示未验收，见 [UI 记录](UI_UNLOCK_CONDITIONS.md)。

## 2026-11-21：基座移动与流式场景

移动解码器补上独立的基座对象和骨名字段；服务端只解析已登记变换，归一化成绝对坐标后再进入时间戳、传送、碰撞和存档链。`WorldMovement` 的基座和物理状态仍由 UDP 世界线程持有；静态基座保持绝对位置，未知骨名不回退根节点。地图配置可声明初始基座，平台业务可在同一线程更新变换。

地图记录新增可选 `Scenes`、`MovementBases`、`Movement`，不改默认资源点位。`/scene` 用已知 WorldDataLayers 属性和 `ClientSetLocation` 切换同一持久世界中的场景，目标层先于位置 RPC 发送；确认位置并完成原子存档后发布新场景。`PositionScene` 随原存档头保存。超时在维护循环恢复来源层并发送严格位置回退，提交失败保留来源状态；不更换 GUID、通道或原初始化顺序。

可选轴对齐盒体扫掠拒绝穿墙，Falling/Jump 重力策略只做样本预测校验。官方点位、其他持久地图、独立副本和完整地图物理仍缺少资源或生命周期证据，不在本次完成声明内。具体配置与边界见 [地图与移动扩展](MAP_MOVEMENT.md)。

验证：隔离 Debug 构建零警告、零错误；完整 C# 回归（含新增 12 组地图/移动与 22 份 Rust 固定字节夹具）和 66 项 Python 单元测试通过。独立回环分别为新增移动/场景 19 项、基础 TCP/UDP 17 项、传送 11 项、位置持久化 9 项，全部通过。布局、协议、profile 生成检查与 Rust 参考指纹检查通过；未执行真实客户端验收。

## 2026-11-21：M 键地图原生解锁同步

离线追踪 `HTPlayerController.Input_Map` → HUD `BigMap` 门控，确认地图检查的是旧式 `IsFuncUnlocked(ditu)`，并读取 `PlayerState.FunctionUnlockArray`，无需为此猜测新菜单组件的激活编号。当前 SDK 缓存已确认 `HTPlayerState.ClientFunctionUnlock` 为客户端 RPC 300，参数为 `FName`；其原生实现把 ID 加入该数组并广播解锁事件。

在当前 profile 的角色初始化队列中，按 `ShowAllGameUi` 与资源 ID 决定是否在 `ClientInitialRpcsFinished` 前追加 `ditu` 通知。已有属性、数据层和任务消息的相对次序不变。RPC 绑定通过证据规格和生成器更新；旧参考 profile 不增发消息、不借用当前编号。工作区同时存在的 `FunctionUnlockArray` 完整 `FName` 编码修复予以保留，并与本次通知组合验证。

完整 Debug 构建零警告、零错误，完整 C# 回归及 22 份 Rust 固定快照、66 项 Python 单元、三项生成/协议检查通过；当前协议初始化回环 11 项、基础 TCP/UDP 回环 17 项、地图传送回环 11 项通过。客户端按键结果未验收，不能据此断言其他场景门控均已解除。规格与验证记录见 [地图证据](protocol-update/2026-11-21/map-unlock/evidence.md)。

## 2026-11-21：旧式游戏功能栏目显示配置

新增默认开启的 `ShowAllGameUi` 配置，并将其接入玩家初始化属性同步：启用时发送资源表里的全部 `FunctionUnlockArray` ID，关闭时发送空数组。该配置不覆盖独立的 SystematicGameFeatures 激活流程或主界面场景显隐规则；对应当前菜单协议布局和全量 ID 目录仍未验证，真实客户端显示尚未验收。

用户报告未生效并确认是菜单缺项后，核对当前反射和离线原生属性读取逻辑，发现 `FunctionUnlockArray` 实为 `TArray<FName>`，原编码仍是参考版字符串数组。仅对当前 profile 修正名字标记与 number 字段，保留参考 profile 字节。回归从比较包长改为经过实际初始化队列、逐项读取名字及 number、核对尾部填充，并验证关闭开关只清空目标属性。独立 UDP 解码在旧二进制上失败、在新二进制上通过。

该修正尚未补齐菜单的新功能激活组件。两轮现有定向导出仍缺实际 SystematicGameFeatures 数据资产、组件实例和三条 RPC 的有效映射；已记录所缺证据，未以父类编号或旧表 ID 猜测成功回包。详见 [UI 栏目状态](UI_UNLOCK_CONDITIONS.md)。

## 2026-11-21 五项服务端修复

- UDP 接收线程按约 50 毫秒的节奏检查空闲会话、传送和定期存档。没有数据报、数据报被丢弃以及单个端点关闭时，都会回到同一维护循环。回收前由世界补存位置，再释放账号占用。
- 换角先检查目标角色所需的布局，再用同一事务提交新选择与待保存的位置，然后生成或复用目标角色并切换控制。写入失败时，原角色、待保存坐标、角色阵容和已打开的通道保持原状态。
- `/friend reject`、`remove`、`unblock` 按事务实际删除的记录反馈结果。双方互相拉黑时，解除一方的记录只修改其自己的列表，历史私聊保留。
- `/maps` 列出每张地图已登记的点位 ID 和坐标，可以复制 ID 或坐标到 `/tp`。点位仍按目标玩家所在地图查询。
- 两种资源加载路径共用功能解锁表校验。缺失、空白、类型错误的 ID 和超出 16 位计数的表在加载时报告错误。有效 ID 原样按表顺序同步，重复 ID 在诊断中注明。

隔离 Debug 构建零警告、零错误。完整 C# 回归、63 项 Python 单元测试和三项协议生成与校验检查均通过。C# 回归包含换角首次生成和复用角色的 SQLite 故障回退，以及 22 份固定 Rust 快照的字节比对。四套本机回环分别通过 16 项基础 TCP/UDP、9 项位置与重连、14 项社交终端和 11 项地图传送。真实客户端未参与验收。

## 2026-11-21：批量动作、角色切换与战斗状态

可选战斗演练在原接收线程上连接预测激活、扫掠命中、伤害公式、投射物、薄荷蓄势、Adler 定时护盾及复活接管。`CombatPractice` 只保存会话业务状态，`CombatRules` 计算几何和伤害，`CombatService` 负责生命、效果和护盾。复用已有生命复制与 `ClientRestart` 编码；投射物和逻辑对手不生成未知的 Actor 通道。`/combat` 通过既有命令队列执行。详情与原版缺口见 [战斗演练](CHARACTER_COMBAT.md#服务端战斗演练)。

补上批量/事件激活、已知 GUID 依赖解析及角色切换 RPC。换人采用同会话的角色实例创建/复用，校验库存身份和实际类布局，切换持久化选择与控制关系，等待新角色接管后才允许动作。新增 `CombatService` 和当前 JSONL 的战斗定义解析，支持服务端最终伤害/护盾/治疗、Buff 生命周期、堆叠、标签、已解析冷却与消耗；定时更新仍在专用接收线程完成。原版自定义伤害公式、完整效果复制、冷却/消耗缺失表与 Elyms 布局没有伪造实现，详见 [具体范围](CHARACTER_COMBAT.md)。

## 2026-11-21：普通移动位置存档与重连恢复

修复普通移动只写会话坐标、退出后重新读取默认出生点的问题。`MintServerPlayerService` 从最后已接受的移动样本保存坐标与地图，UDP 接收线程每 5 秒合并检查，世界释放时在解除账号占用前补存。停止移动后不依赖后续移动包；无账号、无移动和坐标未变时不重复提交。沿用现有事务和修订号，提交失败保留待保存样本并记录警告，未确认传送不覆盖最后有效位置。

移动入口校验有限时间戳与地图坐标范围；保留所属角色、接管、时间戳和传送确认约束。Windows 上已退出 UDP 端点引发的 `ConnectionReset` 不再终止共享接收循环，其他会话继续处理。未修改包编号、ACK、分片、初始化顺序和出生量化；显式出生覆盖与跨地图存档隔离保持原语义。

新增 `PositionPersistenceTests` 与 `tools/verify_position_persistence.py`，使用临时数据库、合成账号和独立回环端口验证保存、退出、重连、重启以及失败路径；没有操作游戏客户端或用户运行数据。真实客户端退出重进仍需单独验收。

验证通过：独立输出目录的完整 Debug 构建零警告、零错误；完整 C# 回归（含新增 6 组位置检查和固定字节夹具）；59 项 Python 单元测试；布局、协议及 profile 生成检查；9 项位置 SDK/UDP 回环、16 项基础 TCP/UDP 回环、11 项传送回环。原服务端与代理进程未停止或替换。检查现有启动配置发现未启用本地认证，另在 `.local/position-persistence-20261121/` 准备启用手机号登录的配置和 `Start-FixedServer.cmd`，指向原目录数据库；原配置未改。使用原只读资源、临时数据库和独立端口完成该启动配置的验证。

## 2026-11-21：角色状态与预测动作生命周期

新增会话内 `CharacterActionService`，由 `CharacterActionRpcHandler` 完成参数解码和归属校验，经 `CharacterActionPackets` 投影状态回执和能力激活结果。接入状态进入/退出、能力激活、HT 动作参数、输入、连段、结束与取消；拒绝未接管、未知/被动能力、旧预测键和不完整参数。主动动作从资源标签、默认段与段名表加载。更新由既有 UDP 接收线程执行，不增加后台世界写入者，不改通道、ACK 或分片算法。

新增 17 组 C# 动作回归、5 组 profile 来源回归和独立 UDP 回环；继续保留 Rust 固定夹具。冷却/消耗数据、完整伤害及 Blueprint 角色逻辑仍有缺口；本次未进行真实客户端验收。实现与限制见 [角色动作链](CHARACTER_ACTIONS.md)。

## 2026-11-21：按 DanhengServer 结构集中 Command 工程

按用户指定参考新增 `Command/Command.csproj`；具体命令分别位于 `Command/Command/Cmd/Command*.cs`。`CommandManager` 自动扫描 `ICommand`、注册命令及别名，`CommandInfo`/`CommandMethod`/`CommandDefault` 提供帮助和分发依据。参数与 UID 上下文由 `CommandArg` 保存，终端/玩家发送者共用权限边界。

移除旧的 `GameServer/Server/MintServer/ConsoleCommands.cs`、`GmCommands.cs`、`WorldCommands.cs` 及 `Common/Util/CommandArguments.cs`；Host 不再包含帮助、账号、社交、传送等逐条分支。`Program → Command → GameServer/Common`，GameServer 不反向引用 Command，只在已有接收线程队列上运行同步调用。命令仍调用原有业务服务，不新增进程或外部包。

保留终端末尾 `@UID`、游戏发送者默认自身、引号解析和长期持久化行为。跨账号需要 `command.others`，建号/绑定/状态/关服需要 `server.manage`。游戏聊天协议入口仍未接通。验证记录见 [命令工程说明](CONSOLE_COMMANDS.md)。

## 2026-11-21：终端统一指令与 UID 选择

早期 `ConsoleCommands` 曾集中定义 22 条指令（现已迁移到独立 Command 工程）、参数个数、目标要求、用法和功能，`/help`、`/help tp`、`/help friend` 使用同一份清单生成帮助。终端玩家操作改为 `/指令 内容 @UID`，即使只有一名玩家在线也必须指定目标；全局状态、列表、帮助和停止指令不接受目标。不带斜杠仍兼容新格式。

`CommandArguments` 保留引号信息，区分末尾目标和正文中的 `@`，支持引号/反斜杠转义。只归一指令名称，密码和正文保留原文。终端长行采用单行横向显示，仍与后台日志共用锁；上下键历史继续排除账号指令。

世界指令按 PlayerState 的角色 `role_id` 匹配，不再使用临时 `9_...` 登录标识。重复角色 UID 或不存在的在线目标均拒绝选择。账号、社交和世界操作继续通过原有有界队列在 UDP 线程执行。

共用解析器允许由游戏入口传入已经认证的发送者 UID；省略目标时默认自身，显式无效目标不回退。实际游戏聊天/GM 入口仍未接通，未开放玩家停止服务器或创建账号等管理权限。测试与限制见 [本轮记录](CONSOLE_COMMANDS.md)。

## 2026-11-21：社交状态与 GM 管理指令

新增 `SocialStore`，与已有仓储共用 SQLite 连接和数据库锁，事务迁移 schema 1→2。好友申请、接受、拒绝、双向删除、拉黑/解禁、私聊历史均持久化；Game 的 `SocialService` 提供虚拟 GM 和帮助回复。管理员控制台通过已有有界命令队列调用命令处理器（现为独立 Command 工程），不开放新网络管理入口，不从聊天文本执行管理指令。

`account create` 复用现有 SSO 登录格式和密码哈希，运行中的认证服务立即可见。账号命令不进入交互历史、不回显密码；`Command/CreateAccount.ps1` 提供隐藏输入。旧 Python 管理工具兼容 schema 1 和 2。

已有好友结构只有占位，文字聊天依赖独立 ChatSDK，本次没有伪造游戏 RPC 或宣称游戏 UI 可用。实现与协议缺口见 [社交说明](SOCIAL_SYSTEM.md)，检查结果见 [验证日志](protocol-update/2026-11-21/social-verification.md)。

## 2026-11-20：更名为 MintServer

解决方案、程序集、C# 命名空间、项目目录、测试工具和发布工作流统一使用 MintServer，原工程划分和单进程架构不变。资源只移动目录，固定线路夹具和原始协议证据保留原字节。新安装采用 MintServer 的配置和数据库名，旧安装可继续使用原文件和账号格式；不主动重命名或重写旧配置与存档。

## 2026-11-20：Recv/Game/Send 模块边界

按模块拆分游戏请求和响应，不改变现有 Unreal 位流、Bunch、RPC、复制布局、ACK、通道和分片编码：

```text
UDP → MintServerSession → Recv/<模块> → Game/<模块> → Send/<模块> → ActorChannel → UDP
```

本次重构的实际边界如下：

- `GameServer/Server/Packet/Recv/Player`、`Movement`、`Session`：解析请求、校验输入和会话上下文，调用 Game 服务或触发 Sender。
- `GameServer/Game/MintServer/Player`：玩家生成、接管、移动状态、改名和持久化入口；返回 `PlayerSpawnState`、`PlayerActorItemsSnapshot` 等业务快照，不构造 RPC 字节。
- `GameServer/Server/Packet/Send/Player`、`Inventory`、`Movement`：玩家生命周期、初始化、库存详情和移动确认的只读协议投影。
- `GameServer/Server/MintServer/MintServerSession`：连接和世界的单会话编排，负责打开 ActorChannel、消费入站 RPC、触发重试/确认并排队出站 Bunch。

`PlayerRpcPackets` 和 `InventoryRpcPackets` 直接按模块组织复杂响应；通用复制编码仍保留在 `ReplicationPackets`。没有引入 protobuf，也没有为未知请求添加成功响应。现有参考 profile 和当前客户端 profile 的字段顺序及字节夹具保持不变。

验证：Debug 解决方案构建通过；参考 profile MintServer 回归 9 项通过；当前客户端回归 17 项通过；Rust/C# 固定对象快照 22 项字节一致；Python 单测 52 项通过。上述结果均为命令行和固定夹具验证，不等同于真实客户端验收。

## 2026-11-20：资源独立与移除 Rust 目录依赖

以原字节迁移 1,515 个发布资源文件至 `Resources/`，参考许可证迁到 `licenses/fadia-rs.LICENSE`。构建和发布的目录布局、默认 `AssetsPath` 及运行配置不变。根目录不再包含 `fadia-rs/`，本地原快照保存在 Git 忽略的 `.local/fadia-rs-reference/`。

常规构建、CI 和回归改用独立资源与固定的 1.3.10 布局、协议、字节夹具；Python 回环默认从服务端构建输出加载资源。需要核对原 Rust 源码时显式指定参考路径，命令见 [移植记录](MINTSERVER_PORT.md#验证方法)。

本地验证通过：Debug 构建、C# 回归（含 22 份字节快照）、52 项 Python 单测、布局与协议基线检查。Windows Release 发布包的资源与许可证逐文件一致，使用默认资源路径通过 16 项 HTTP/TCP/UDP 回环；当前协议、版本入口、原版登录和手机号登录回环也通过。未重新编译 Rust、未运行真实客户端、未提交或推送。

## 2026-11-20：当前角色的移动收发

移除当前协议 `ServerMovePacked` 借用旧参考固定跳过 29 位的路径，改为按同构建原生证据读取长度、主移动与可选补发移动。只对接管后的所属角色接受有限且时间戳有效的绝对坐标；拒绝不支持的相对坐标、截断、重复及过期样本。会话记录最新位置，并在现有角色通道合并发送 `ClientMoveResponsePacked` 确认。参考协议、启动顺序、包头和存档格式不变。

见 [移动协议规格](protocol-update/2026-11-20/character-movement.spec.yaml)。这是会话内客户端预测位置同步，不是权威物理实现。状态进入/退出及预测动作生命周期已在 2026-11-21 接入，见 [角色动作链](CHARACTER_ACTIONS.md)；真实客户端的走路、下坠与长时间移动仍需单独验证。

验证：Debug 构建 0 警告、0 错误；完整 C# 和 52 项 Python 回归通过；现有 22 个 Rust/C# 对象快照字节一致，隔离的 Rust 参考源码指纹一致；旧版回环 16 项、当前回环 10 项通过。新回环覆盖接管前拒绝、接管后的行走与下坠确认，以及丢弃畸形和过期样本。未启动真实客户端，也未重新生成 Rust 夹具。

## 2026-11-15：手机号密码登录与首次自动注册

按用户明确要求新增 `--phone-login`，启用三条已取证的 Global POST/form 接口。getV2 返回手机号 provider 7 和本地公钥；password/exist 的身份字段在网络上仍是 AES/Base64，按任意手机号的本地策略仅返回整数 1 引导密码页，不解密查询、不创建账号或签 token。密码登录的身份是普通 UTF-8，密码为本地 RSA PKCS1/Base64，校验现有账户或首次注册后再返回 Global uid/token。与 SSO userId/authCode响应分开，SDK仍验证已签发的本地 token。

手机号账号单独存储为盐/PBKDF2-SHA256哈希，区号规范化；注册在独占文件租约中读取最新记录、落盘后再签 token，已有账号错误密码不改存储。新增 `NativePhoneLoginEnabled`、`NativePhoneAutoRegister`、`NativePhoneAccountsPath`，保留既有 SSO、SDK绑定、版本默认选择及其他用户运行数据；HTTP/SDK不写游戏世界。Fiddler增加手机号开关，只匹配三个确定路径与游戏/启动器进程，配置未知域名不使用全局通配。

独立 PhoneLogin构建及 Debug 解决方案 restore/build通过，0警告/错误。52项Python、61项C#检查及基础位流/22份Rust-C#现有快照通过；10项手机号账户单元和10项HTTP→SDK→UDP回环通过，原版16项和current8项网络回归通过。Fiddler JScript.NET编译及临时API替身24项检查通过。未运行真正客户端/Fiddler/短信、未关闭用户进程或改客户端，未提交推送。`verify_mintserver_protocols.py`因已有ControlMessageId.CloseReason=23超出参考六项集合而失败，未为手机号功能修改该枚举或放宽检查；布局/向量/双profile生成检查通过。这项既有来源差异与实机接受均不算已通过。

测试产物：系统TEMP `mintserver-mintserver-3vejzbmf`（手机号）、`mintserver-mintserver-vvg8ncge`（原版）、`mintserver-mintserver-8_g274q7`（current）。基线及源码指纹在 `.local/phone-login-implementation/baseline-20261115-144537/`；新独立运行配置不写入或覆盖原 `Config/MintServer.json`。具体命令及功能边界见 [手机号自动注册登录](PHONE_PASSWORD_LOGIN.md)。

## 2026-11-15：当前客户端版本 1.5.6 作为新默认

用户确认新配置切到当前客户端。发布版本继续统一声明在 `MintServerProtocol.ClientVersion=1.5.6`，运行 profile 新增该版本入口并选择已确认的 `NativeClient`；新配置默认 `native-current` 和既有 Adler。启动/只检查日志分开显示客户端发布版本与来源 profile Id，不把构建哈希当版本号。已有配置、账号和运行中的 NativeIdentityBinding 服务没有改写或停止。

预改回环暴露旧参考 profile 借用了当前全局网络常量，导致参考客户端挑战校验失败。该历史问题已通过固定离线测试 profile 隔离，生产运行只保留当前 `NetworkVersion=1039291632` 入口；不再把旧参考 profile 注册到服务端选择器。参考单元/向量仍可在测试中显式使用，不影响运行版本。

验证与回退清单见 [客户端版本更新](CLIENT_VERSION_1_5_6.md)。本次只在 `ClientVersion156` 独立构建目录构建/测试，没有提交、推送、操作客户端或改动实际用户配置。

## 2026-11-15：纠正原生登录 UI 与实际代理范围

用户实机截图显示手机号/下一步页，不能套用启动器 Pwrd 密码输入路径。已核对用户 SAZ、Fiddler 配置/规则和既有静态材料：列表请求确已转到本地，但捕获里没有本地认证接口，SDK 凭据未通过验证。新增 [窗口与代理诊断](NATIVE_LOGIN_UI_DIAGNOSIS.md)，区分 Global 远端 password-exist / loginTypes 与 PS 控件本地初始化；未知当前 provider、域名及正文不造成功回包。本轮只写修正文档和只读分析产物，没有改 C#、放宽 token 验证、修改客户端/代理设置、点击认证窗口或发送短信，未提交或推送。

## 2026-11-15：用户授权的单账号 SDK 凭证绑定

用户提供当前账号截图和拒绝日志，明确要求为显示的 `179774990` 建立凭证。新增仅显式 `--enroll-native-account` 才启用的 10 分钟、精确 UserId、本机连接、类型 2 绑定窗口；首个匹配 SDK 请求将 token SHA-256 与有效期写入独立凭证文件，结束绑定窗口。以后只匹配哈希和未过期凭证，不依据 UserId 单独放行，也不宣称验证官方账号。当前本地密码认证保持，原账号文件、密码及客户端文件没有改写或读取。

新构建为 NativeCredential，避免覆盖运行中的 NativeLogin 进程 PID 38264；准备独立 `MintServer.bind-179774990.json`，当前服务未被停止。真实凭证需用户正常切换新服务后再点登录；本轮未捕获用户 token，只使用合成 token。增加失败诊断类型/数字 UserId/token 长度，token 不打印。

独立 Program/测试构建通过（0 警告/错误）；原 11 项本地认证和新增 9 项凭证单元检查通过，5 项 SDK 绑定回环、10 项原生登录、16 项旧版和 8 项 current TCP/UDP 回归通过。测试只停止自身进程并使用合成 token；当前用户凭证尚待新版服务收到匹配 SDK 请求。备份为 `.local/sdk-binding-20261115-131230/`，没有提交或推送。

## 2026-11-15：原版账号认证与 SDK 路由

根据用户指定 Dump、启动器静态代码、Qt 元数据及公共配置，接入国内 Passport `/sso/api/getLoginData`、`/sso/api/login` 和 `/openApi/third/pwNativeLogin`。密码链为原始 password.text → UTF-8 → RSA PKCS#1 v1.5 → Base64；本地服务正常下发 SPKI 公钥并验证 PBKDF2 密码哈希，签发用户绑定、单次授权码和限时 SDK token。SDK 类型 2 的 UserId/Token 槽 1/2已由原始字段存储、连接回调和 FlatBuffers builder 闭合，启用本地模式时只接受本地已签发身份，不制造未知错误包。

新增 `--native-login` 预设、本地账号与原生模板路径及有效期配置。HTTP 与 SDK 共用独立认证服务，世界状态仍由原 UDP 接收线程写入；认证服务在网络服务退出后回收。HTTP 读取认证正文有长度/时间限制，Stop 取消正在读取的正文再等待退出。原生列表选取公共缓存记录，只投影 IP/Port/SessionName，不猜 Id、DistrictId、Gateway 或版本字段。账号工具只保存盐/密码哈希，登录不改写账号文件。

初次 native 回环以实机 Local NetworkVersion 1039291632输入时检测到旧 current 挑战包仍写 0，新增由 `generate_nte_profile.py` 校验稳定缓存原字节、getter/Hello/RIP 指令关系后生成的 native-current。它共享同构建不可变 RPC/布局映射并选择 1039291632；旧 current/Symphonic 的 0 及参考 1.3.10 不变。这是自建服务的兼容选择，不是官方服务器版本测量。没有改序号、ACK、分片或初始化顺序。

Fiddler 原生账号规则单独开关；CDN 只改已确认的列表路径。新增启动器代理脚本，在用户手动运行时校验原版文件并为子进程设置代理环境，保留公共 SDK 初始化透传。没有安装/执行补丁、启动客户端、读取进程、改 hosts/系统代理/证书或停止已有服务，未提交或推送。静态取证范围、完整流程与尚未复现的 SDK 初始化/其他认证方式见 [原版本地登录](NATIVE_LOGIN.md)。

验证：restore 和 Debug 解决方案构建通过（0 警告/错误），独立 NativeLogin 项目构建通过；52 项 Python 回归、9+14+1+11 项 C# 检查、基础位流及 22 份 Rust/C# 已有快照差分通过。旧版 16 项、current 8 项和 native 10 项 HTTP/TCP/UDP/生命周期回环通过。布局、向量、协议和双 profile 生成检查通过；Fiddler JScript.NET 编译及临时 API 替身 19 项规则检查通过，代理启动脚本仅做语法解析。未重新运行 Rust 生成器、未跑远端 CI，也未进行真实 Fiddler/启动器/客户端验收。

Native 回环产物在系统 TEMP 的 `mintserver-mintserver-jprh_l5q`，旧版/current 产物分别 `mintserver-mintserver-86oha1k0` / `mintserver-mintserver-54atitx2`。最后只读校验原版 DLL、启动器、公共 Client 配置及路由缓存指纹与基线一致；已有 Symphonic 进程 PID 32764 保留。只创建本轮 `.local` 独立配置和原生模板，没有创建用户账号或明文密码；账号需用户通过工具自行设置。

## 2026-11-15：Fiddler Classic HTTP 重定向脚本

新增 `tools/fiddler/CustomRules.js` 和 [使用说明](FIDDLER.md)，将精确匹配域名的 HTTP/HTTPS 内部请求转到配置的本地补丁目录服务。保留路径、查询、方法及正文，支持显式服务器列表路径映射，清除匹配请求的条件缓存并保留服务端 404/405。默认域名来自参考公告资源，当前客户端实际补丁域名和代理采用情况仍需核对；不改写 CONNECT、SDK TCP 或游戏 UDP，不补齐官方账号 HTTP 接口。

验证：使用 Windows JScript.NET 编译器与临时 Fiddler API 替身编译脚本，13 项规则检查通过；使用已有 Symphonic 服务端构建、临时配置和独立端口，5 项 HTTP 检查通过，覆盖列表地址投影、查询/HEAD、公告资源、404/405及正常关服。没有导入真实 Fiddler，也没有客户端验收；API 替身检查不代表 Fiddler 宿主验证。本轮未重新构建 C#、运行 Rust 差分或完整 UDP 回归，因为服务端源码和消息编码没有修改。

额外尝试的既有 `verify_symphonic.py` 在来源检查阶段因 `symphonic/symphonic/src/patches/login_ui.rs` 的 SHA-256 与契约不一致而退出，其网络检查未执行；未为本脚本更新补丁指纹或改动补丁。脚本临时检查目录为系统 TEMP 下 `mintserver-fiddler-c56989dcfd334a788a7d45d081368148`，HTTP 回归目录为 `mintserver-mintserver-skrktpnp`。修改前文档备份在 `.local/fiddler-script-20261115-105156/`。

本轮只写项目脚本和文档，没有安装证书、修改系统代理或操作客户端。服务端协议、资源、运行配置及用户数据未改写，未提交或推送。

## 2026-11-15：记录已实机确认的 Local NetworkVersion

只读核对新 SDK、原始双读缓存和来源指纹，记录当前客户端 Local NetworkVersion `1039291632`（`0x3DF254F0`）。缓存早退先于版本委托，修正此前以返回 0 委托推断客户端版本的表述。当前服务端发送值仍为 0，未将本地缓存观测扩大为服务端版本或包往返验证；既有 97 项 Dumper 回归与 SDK 编译结果按来源记录，本轮未重跑。详见 [版本确认记录](NETWORK_VERSION_EVIDENCE.md)。

## 2026-11-15：Symphonic 补丁连接契约

新增 `--symphonic` 运行预设，选择与补丁指纹匹配的当前协议、已有布局的 Adler 和固定的 HTTP/TCP 地址；UDP、资源及业务配置继续读取用户设置，不改写已有配置。当前 profile 的 HTTP 服务器列表从配置投影 SDK 地址和 MintServer 名称，保留其他模板字段及旧版参考字节。增加补丁来源漂移检查、独立 HTTP/SDK 回归和测试构建路径选项。构建及隔离验证记录见 [Symphonic 适配](SYMPHONIC_ADAPTATION.md)；没有执行真实客户端验收。

## 2026-11-15：实机场景补采后的完整启动链适配

新采集重验 21 个完整复制布局、1,522 个句柄；结合相同构建旧缓存生成 18 个按实际 Owner 区分的投影，覆盖 172 个字段且无缺失绑定。当前 profile 已具备启动条件。新增时间字段 Double/Int64、WeakObject、角色/头像句柄修正，以及技能 nested scope 的独立绑定。

通过离线 native 反编译补齐复杂编码：库存结构、Quest bFromGM、Hotta 两位路由标志、DataLayer=43、空标签和 UniqueID 默认路径。FastArray 当前分支显式选 classic 模式 false，保留初次同步头和 item scope。增加独立当前协议 UDP 解码回归及匹配实际类的启动检查。原有参考字节差分保持独立，详情见 [适配报告](CURRENT_CLIENT_ADAPTATION.md)。


## 2026-11-15：MintServer 命名与当前客户端协议适配

项目自有 Fadia 类型、命名空间、目录、文件、配置、命令行参数与测试工具统一为 MintServer；保留第三方来源名称和真实客户端资产键。重新生成 Rust 差分夹具时只在临时参考副本中归一显示名称，不修改参考项目。

新增按构建选择的 `MintServerProtocolProfile`，Recv、Send 和世界布局均通过所属会话的 profile 取 RPC 编号与复制句柄。当前构建生成 16 个 RPC、30 个精确绑定的属性句柄，原始命令类型覆盖 float/role/object/vector，边界分别为库存 12、属性集 103、控制器 224、GameExperience 3。布局字段按句柄排序，避免新版本 BaseValue/CurrentValue 句柄变化后沿用旧声明顺序。

离线分析证明 GameSDK 初始化路径绑定返回 0 的网络版本委托，原生 RPC 读取使用缓存 exclusive end + 1。新增 GameSDK 登录附加字段和版本通知附加字段的 schema；登录校验接受已确认的 18 字段结构。离线原生代码和运行时记录均可通过 `verify_nte_current_evidence.py` 复核。

完整新 profile 仍缺关键世界布局与复杂序列化，因此不能启动完整游戏世界；`--check-profile` 显示具名缺项。来源、实现与客户端验收分开记录，详见 [本次适配](CURRENT_CLIENT_ADAPTATION.md)。


## 2026-11-14：导入更新后的运行时网络映射并生成迁移清单

新的 Network.hpp（E17）已有 RuntimeFieldIndices / RuntimeRepHandles，而非上一版全缺失的线路字段。导入器分别保留 43 份类缓存的 1649 个字段索引、1203 个 RPC 声明索引、8 份布局的 301 个作用域句柄与属性声明中可直接关联的 27 个句柄，避免把不同统计口径混用。可选的 `--runtime-mapping` 读取用户已有离线导出，核对相同构建、类表连续索引、缓存头计数、字段索引 / checksum 的原始字节、复制命令的 offset / handle / parent / type 字节，以及头文件中的全部记录。

`generate_mintserver_layouts.py --observed-evidence ... --output ...json` 现在可派生确定的迁移清单：16 个关注 RPC 有 10 个编号变化；控制器、属性集和体验组件共 30 个已绑定句柄有 22 个变化，库存布局另记录为空字段候选。属性叶子按具体类、父属性完整路径及 scope 绑定，未将重复 BaseValue 名称合并。原生成模式与 C# 运行元数据不变。

该导出仍缺玩家状态 / 玩家角色 / 技能系统 / GameState / 数据层等布局，未证明派生蓝图类完整 RPC 边界、有效 NetworkVersion 或当前自定义序列化。迁移清单明确标记未激活，保持 1.3.10 运行 profile；PacketMappingVerified=false。新增导入与迁移回归，未操作客户端、修改参考或提交推送。

## 2026-11-14：接入 Network.hpp 网络元数据

扩展 SDK 离线导入器，通过 `tools/nte_sdk_network.py` 校验 RPC、复制属性、ClassNetFields 和 ClassRepRecords 四类记录，核对声明数量、方向 / 可靠性标志、manifest 计数及已校验 RepIndex。新增测试防止将类表 Position、RpcId 或 RepIndex 提升为线路编号，并覆盖缺少网络头文件、来源漂移与不完整数组。

实际输入为 1495 个 RPC、1060 个属性、28 个类的 NetFields 表和 46 个类的复制记录；453 个 RepIndex 标记 validated。全部 FieldNetIndex 与 RepLayoutHandle 均为 -1，HasObservedWireMapping=false。manifest 还报告网络来源反射采集未成功、75 个错误；保留现有可用声明，不将局部成功视为完整线路映射。报告固定 Network.hpp 指纹与采集状态，运行 profile 保持 1.3.10。未操作客户端或修改参考源码，未提交或推送。

## 2026-11-14：接入匹配客户端的 C++ SDK 证据

新增 `tools/inspect_nte_sdk.py`，只读导入用户提供的 CppSDK，校验目标主程序 SHA-256、完整反射路径、参数声明及 sizeof/offsetof，提取 16 个关注 RPC 与 15 个相关结构，记录输入文件指纹并支持 `--check` 检测漂移。新增隔离临时目录中的导入回归，覆盖错误目标、布局断言、参数漂移和缺少调用包装等情况。

SDK 确认任务 RPC 的 bFromGM 位于参数缓冲区 0x30；生成参数区为 0x31，而此前 native 注册大小为 0x38。两种大小分别记录，不作为网络长度。SDK 未提供 RPC 网络编号、复制句柄、有效握手版本和 GameSDK 字段，运行 profile 因此仍保留 1.3.10。未编译或调用 SDK，未操作客户端。来源和具体差异见 [SDK 对照](protocol-update/2026-11-14/docs/evidence/cpp-sdk-compatibility.md)。

## 2026-11-14：当前客户端静态协议取证

定位本机 HTGame.exe 并固定 SHA-256 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`，只在 `.local` 副本上使用 IDA 9.5 库和磁盘元数据分析。新增标准库静态注册提取工具，已从实际文件中提取 5 个类及 16 个关注函数的注册证据。

发现当前 ClientReliableQuestInfo 参数注册含 bFromGM，现有参考初始化未显式编码该参数。RPC 线路索引、完整复制句柄、网络版本和新增参数的实际位编码仍待确认，未把声明排序当成网络索引，未切换当前运行 profile。

用户单独授权的一次管理员只读采集已成功，从目标 PID 15572 读取主模块可执行区并保存 `.local` 离线副本；未写进程、注入、读玩家堆或修改客户端。IDA 9.5 已对副本中的部分网络版本与 `_ClassNetCache` 初始化路径做离线分析。当前有效网络版本、运行时 RPC 索引、复制句柄和 GameSDK 布局仍未确认，因此未更新 1.3.10 运行 profile。证据、规格和状态见 [本轮进度](protocol-update/2026-11-14/TRACKER.md)。

## 2026-11-13：协议工程命名统一为 NteProtocol

按用户要求将协议目录、项目、解决方案名称、工程引用和程序集统一为 `NteProtocol` / `MintServerNteProtocol.dll`，同步校验工具与文档。该工程承载实际的异环 Unreal 与 FlatBuffers 协议；协议内容和控制台样式保持原有行为。

改名后构建 0 警告、0 错误；9 项单元、22 份 Rust/C# 差分、16 项 TCP/UDP 回归及协议来源校验通过。新发布目录中的协议程序集与 schema 验证、服务启动和正常关闭通过，当前构建输出已清理旧协议程序集名称。

## 2026-11-13：独立异环协议工程与原控制台样式

按用户要求恢复独立 `NteProtocol` 工程，承载现有异环位流、Bunch、ACK、GUID、SDK FlatBuffers 编码、真实 SDK schema 和协议消息编号。GameServer / WebServer 显式引用；没有恢复其他游戏的生成协议，也没有为参考未使用的 Google Protobuf 虚构 `.proto` 文件。协议编码代码移动时保留原命名空间和字节行为。

控制台恢复原 MintServer 的 `[HH:mm:ss] [模块] [级别]` 格式、时间 / 模块 / 级别颜色、窗口标题、逐项资源加载与服务监听信息，以及 `> ` 提示和历史 / 光标编辑。日志输出与命令重绘串行化，后台日志不会吞掉当前输入。重定向时只输出普通文本，控制台提供 help / status / stop 等实际可用命令。

已在独立临时配置的 ConPTY 中观察彩色启动、状态与帮助命令、历史恢复、后台日志出现时保留半条输入，并用 Ctrl+C 请求关闭；未操作游戏客户端。本轮构建和协议回归见 [移植说明](MintServer_PORT.md)。

本轮 Debug 构建 0 警告、0 错误；9 项单元、22 份 Rust/C# 快照与相关属性差分、16 项 TCP/UDP 回归通过。独立 NteProtocol 的 schema、消息编号和网络版本来源检查通过。Release 包携带 `MintServerNteProtocol.dll` 与真实 `Protocols/GameSdk.fbs`，独立目录的 help / status / stop 启动关闭检查通过，无第三方 NuGet 包。

## 2026-11-13：仅保留异环服务端

按用户要求删除旧游戏的业务、网络与登录入口、生成协议工程、数据库与账号层、GM、Web 管理、Lua、资源、配置种子、测试、工具和专题文档；入口只启动异环服务。保留 `Program / GameServer / WebServer / Common` 单进程工程架构。

公共日志改为独立的 .NET 控制台实现，移除旧控制台、插件回调及第三方包依赖。解决方案只包含四个服务工程和异环测试工程。默认测试命令运行异环单元与参考差分两套检查；CI 同步改为异环来源检查与 TCP/UDP 回归。

运行配置和用户运行数据不在源码清理范围内。清理后的验证结果见 [异环移植说明](MintServer_PORT.md)。

清理后 Debug 构建 0 警告、0 错误；5 个 C# 工程无第三方 NuGet 依赖。默认测试的 9 项单元检查、22 份 Rust/C# 快照及相关属性差分通过；15 项 TCP/UDP 回归通过。Release 发布目录包含四个当前程序集和异环资源，独立目录启动与正常退出通过。本机已有的异环运行配置保留，未执行真实客户端验收或远端 CI，未提交或推送。

## 2026-11-13：fadia-rs C# 移植

从本地 `fadia-rs` 的异环 1.3.10 参考源码移植 HTTP 补丁目录、TCP GameSDK、UDP Unreal 位流、包序号与 ACK、Bunch / GUID 导出与分片、会话世界、角色 / 武器 / 技能 / 库存复制、接管和初始化 RPC、心跳与改名。

保留 Game 状态 / Recv 适配 / Send 纯投影 / Hosting 生命周期的职责划分，运行期间不启动 Rust。参考未实现的完整玩法与持久化没有通过无依据响应补齐。仅执行源码、字节差分及命令行回归，真实客户端进服仍未验收。

## 2026-11-15：加载 100% 后 PlayerState 通道断开

服务端 Join 后收到 `ContentBlockHeaderNoSubObjectClass`。经用户授权只读解码已有客户端日志，确认两次错误均为 PlayerState 通道 5；保存的运行时 vtable 与离线原生 `OnActorChannelOpen` 明确要求在生成数据后再读 1 位初始化标志，旧 C# 投影遗漏了该位。

Game 为当前 profile 的会话 PlayerState 设置可空的通道开启标志，Send 在首次生成投影中写入它；旧参考 profile 保留 null 和原字节。明确写 true 保持原错误流已经触发的初始化分支，不宣称已确认该参数的完整权限语义。独立 Python 解码器补齐原生读取路径，修复前在子对象包头断言处失败，修复后当前完整回环通过。没有修改分片、ACK、序号、RPC 编号或生成布局。来源、运行切换与验证边界见 [修复记录](LOADING_100_PLAYERSTATE.md)。

Debug/Load100Fixed 构建、52 项 Python 回归、既有 C# 与对象快照差分、当前/原生/手机号/版本默认/旧版网络回环通过。重新生成的 Rust 差分仅有两个 HashMap 名字数组的枚举次序变化，元素及重复计数一致，其余字节一致。协议编号检查保留六项参考编号并单独校验已观测的 CloseReason=23；不删除用于此次定位的客户端断开诊断。修复版运行切换和真实客户端进场景仍待用户复测，旧进程未被停止。

## 2026-11-15：SQLite 账号、长期凭证与玩家存档

按用户要求新增实际使用的 `Microsoft.Data.Sqlite` 依赖，保留 Common / GameServer / WebServer / Program / NteProtocol 工程划分和单进程接收线程。Common 持有可配置 SQLite、版本迁移、账号/凭证表和玩家/角色/武器/背包/扩展状态表；Game 的 `PlayerPersistence` 在事务成功后发布状态，Recv 的现有改名调用它，Send 仅投影已恢复数据。设计参考 Mollyps-new 的独立快照与提交后发布方式，没有复制其 ORM 和游戏模型。

本地 token 与批准的 SDK 绑定不再按时间过期，SQLite 中保存哈希并在重启后验证；旧 SessionMinutes 保留兼容但不控制到期。授权码、人工绑定窗口和世界准入仍限时。原 JSON 来源一次性验证导入且保持原文件；账号新增工具可直接写 SQLite，另有在线一致备份、完整性检查和 token 撤销工具。WAL / FULL 同步、外键、事务及修订号避免部分存档和旧会话覆盖；没有性能改善声明。

SDK 认证身份经原 Travel 槽位中的一次性随机 `9_<numeric>` 标识移交到 UDP 世界，每账号只允许一个活动世界，接收线程回收时释放。恢复稳定账号角色 ID、玩家信息、活动角色/武器和库存身份，不再将所有认证账号指向固定 1337 存档。此新身份关联只有命令行证据，真实客户端尚未验收；尚未实现的移动、通用物品同步、完整战斗/任务/经济和多人世界不因持久化表存在而宣称完成。

Debug 构建零警告、零错误；27 项数据库检查、完整 C# 回归与 22 份既有 Rust/C# 快照、52 项 Python 单元、布局/向量/协议/profile 来源检查通过。独立网络回归通过：参考 16 项、当前 profile 8 项、默认版本 6 项、原生账号及 SQLite 13 项、手机号及 SQLite 10 项、JSON SDK 绑定兼容 5 项。原生回环还确认未批准/重用准入拒绝、两个认证账号隔离、运行中新增账号、WAL 在线备份拒绝覆盖以及显式撤销。没有真实客户端验收。

使用说明见 [DATABASE.md](DATABASE.md)。本轮不关闭现有服务、不修改本机配置/数据库、不操作客户端、不创建提交或推送。

## 2026-11-20：角色页面详情初始化

继续修复“角色页面打开但角色或属性空白”：现有库存通知的 CharacterNetInfo 为空，原生角色物品加载器因此跳过详情。Game 从会话存档构造角色物品快照，Send 为每个已拥有角色编码一条完整的 29 字段详情，包含等级、经验、时装与染色；其余尚未实现字段保留核对过的原生默认值。参考 1.3.10、RPC 编号、生成布局、PlayerState 顺序和存档数据保留现有路径。

五个结构的字段顺序和 71 段原生字节重验通过。独立 Python 回环按保存的注册顺序解码完整详情，验证 Double / bool / 嵌套结构与消息尾部；C# 回归覆盖不同角色的等级、经验、染色以及存档投影不写回。Debug 零警告、零错误，当前 9 项及参考 16 项 TCP/UDP 回环、C#、52 项 Python、22 份既有 Rust/C# 快照差分和全部来源生成检查通过。真实客户端页面、计算属性显示和完整成长尚未验收；没有访问运行中客户端、关闭用户服务或提交推送。详见 [角色页面修复](CHARACTER_PAGE_FIX.md)。

## 2026-11-15：角色库存物品身份与源码整理

继续跟踪加载超时：当前角色 getter 查询真实库存物品，阵容条目和角色 UniqueID 复制不能代替物品注册。新增当前控制器 RPC 133 的类型 3 初始化，按原生 7 位枚举和 HTItemNetInfo 17 字段构造身份数据。Game 从会话存档读取角色 ItemID/slot/serial，Send 不修改状态。生成器从现有 SDK 缓存与新证据导入编号，旧参考协议字节及 PlayerState 初始化顺序保持原路径。详细依据和实机待验收边界见 [库存初始化](LOADING_INVENTORY_IDENTITY.md)。

按用户要求重写简洁 README，补齐 CI 的 Python、登录/持久化回归和退出码传播。本机配置、数据库、凭据、分析目录、构建结果和本机开发约定保留在本地并排除发布；参考源码和构建资源完整纳入仓库，保留第三方许可证。没有停止原运行服务或改写用户存档。

## 2026-11-20：MintServer 独立代理适配

将 `MintServer.Tool.Proxy` 中原 FreeSR 工程统一为 MintServer 项目名、程序集、命名空间及输出名称，继承 .NET 10 / Nullable 设置并加入解决方案 tools 目录。移除旧游戏域名、`query_gateway` 特例和 21000 目标端口；按已有 Fiddler 规则映射异环三条服务器列表路径、公告目录与本地账号认证，默认显式代理为 127.0.0.1:8080 → HTTP 127.0.0.1:10001。支持只读解析服务端 PatcherAddress 和认证开关，命令行覆盖目标地址；手机号认证要求配置精确 SDK 域名，不按路径对所有站点重写。GameSDK TCP 和游戏 UDP 仍由列表及 Travel 下发地址，不由工具代理。

保留原项目已有 Titanium.Web.Proxy 3.2.0 调用。HTTPS 回环发现其生成证书缺少严格校验所需的 AKI，改由 .NET 生成含 SAN/SKI/AKI 的有限域名证书，并为 Windows Schannel 导入临时私钥容器。根证书缓存与当前用户证书信任分离，系统代理和证书安装分别通过参数显式启用。禁用预连接以保证 HTTPS 改到本地 HTTP 前不会连接原站；禁用 socket 复用，避免第二个实例共用同一监听端口。匹配请求保留方法、正文和查询参数并更新 Host/缓存头；日志不输出正文或查询凭据。正常停止使用 Titanium 的原代理设置恢复路径，未实际执行系统代理/证书安装测试。

验证通过：代理及隔离目录完整解决方案 Debug 构建零警告、零错误；42 项路由/参数检查；12 项独立 HTTP/TLS/认证/SDK 回环，包括严格 TLS 校验、缓存 CA 重启复用、POST 保真、透明 CONNECT、404/405、端口占用启动失败、正常停止和本地手机号注册后的 SDK Travel。新增回环加入现有构建工作流，但未执行远端 CI。52 项 Python 单元、布局/协议/profile 来源检查通过；基础 16 项和当前 profile 10 项 TCP/UDP 回环通过。

完整回归未全通过：当前源码的 PlayerState 输出与已有 Rust 夹具在 spawn/PlayerState/15 字节不一致；数据库 C# 回归仍期待旧默认昵称 Molly，而当前 PlayerData 默认值为 MintServer；原生账号回环也在第二个账号的 Molly 昵称断言失败；手机号独立回环在 UDP Welcome 前未得到预期控制消息。其余 C# 分组单独运行通过（基础、当前 profile、版本、Symphonic、原生认证/SDK 绑定、手机号认证及新增代理）。本轮未修改服务端业务、默认玩家数据或参考夹具来处理这些差异，未把部分通过记录为完整通过。详细本机日志位于 `.local/proxy-verification/`。

普通完整构建曾因正在运行的 MintServer PID 11376 占用 Program 输出失败，随后完整构建改用 `--artifacts-path .local/proxy-verification/artifacts`；未关闭该服务。测试仅启动和停止自己创建的进程，使用临时配置、合成身份和独立端口；TLS 测试只在 Python SSLContext 加载临时 CA。没有操作客户端、发送短信、安装证书、启用系统代理、改写用户运行配置/数据库、提交或推送。真实客户端代理采用、页面登录及进服仍未验收。使用方法见 [代理说明](../MintServer.Tool.Proxy/README.md)。
# 2026-11-21 地图与传送

- 地图路径、出生点和数据层集中到 `Resources/Maps/Worlds.json`；现有大世界数据层值不变，Welcome 与世界使用同一条解析记录。
- 新增控制台 `maps` / `players` / `where` / `tp`，通过有界队列交给 UDP 世界线程执行。
- 以既有运行时缓存登记 `ClientSetLocation=13`、`Server_TravalToTeleport=177`，由生成器读取证据生成编号；不手改生成文件。
- 传送等待目标附近的客户端移动样本，隔离旧样本并事务保存坐标和所属地图；超时保留原存档。缺少真实 ConfigID 坐标时明确拒绝。
- 实现范围、验证结果与原有工作区问题见 [地图与传送](MAP_TELEPORT.md)。真实客户端加载和传送验收未完成。


## 2026-11-21：Dumper JSONL 资源与曳尔沐初始角色

- 默认资源目录改为 Resources，保留旧默认 AssetsPath 只读别名；同步构建、HTTP 静态目录及回归脚本。
- GameAssets 直接读取 JSONL，保留角色 ID、类路径、技能枚举和默认武器引用；关键正文损坏时拒绝加载，不回退旧资源。
- 新账号及无数据库会话追加 player_090_elyms（1090），薄荷上场；已有存档保持原状态。缺少的技能和复制布局不会用其他角色替代。
- 三轮采集合并为 4,677 个原正文文件，保留哈希与来源。实际加载 30 个角色、3 个武器定义、113 条功能解锁；原始输入不提交。
- 历史字节回归使用独立临时参考资源，避免最新采集改变固定基线。新增 Dumper/初始角色与导入保全测试。
- 独立端口启动验证不代表客户端显示、切换或战斗验收。详见 DUMPER_RESOURCES.md。

## 2026-11-21：代理默认启动、Clash 诊断与转发日志

用户反馈启动代理后仍连接官服。本机只读检查确认：运行的代理 EXE 未带参数，旧实现只监听 8080；Windows 系统代理仍为 Clash 的 127.0.0.1:7897，Clash TUN 和代理守卫均未开启。此证据说明系统代理没有指向 MintServer，尚不证明游戏客户端会读取系统代理。

Windows 下无参数启动现在采用本地账号路由、系统 HTTP/HTTPS 代理及当前用户证书信任模式；带参数启动继续按显式开关处理，并提供 `--explicit-proxy`。启动打印原/当前系统代理和目标端口连通性；每三秒检查系统代理变化，二十秒无请求时提示检查 Clash 与客户端代理入口。不自动修改 Clash 配置或启动客户端。

新增带时间及请求编号的 REDIRECT / PASS / CONNECT / RESPONSE / ERROR 日志，包含源/目标主机和路径、状态码与耗时，省略查询参数、URL 用户信息及认证正文。Titanium 3.2.0 在上报外层异常前销毁会话数据，因此在 AfterResponse 捕获失败并记录请求编号，外层回调按异常标记去重；没有修改第三方程序集。

Release 代理及隔离完整 Debug 解决方案构建零警告、零错误；59 项路由/启动/系统代理解析/日志脱敏检查通过；14 项独立 HTTP/TLS/认证/SDK 回环通过，包含新日志、目标不可达、无流量与失败请求编号验证。系统代理解析使用合成配置测试，网络回环使用临时 CA 和独立端口，没有安装系统证书、切换实际系统代理或操作游戏客户端。已有 MintServer 与 Debug 代理进程继续运行，修复版输出在 `MintServer.Tool.Proxy/bin/Release/net10.0/`；本轮未提交或推送。

## 2026-11-28：补丁项目的新版 SDK 绑定与代理启动

本轮操作 MintServer-Patch/MintServer-Patch；已有服务端业务修改保留。SDK、成功反射采集及 runtime profile 三方核对后导入本次 HTGame.exe 指纹 c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3，生成精简客户端证据及 C++ 常量头。新增序号 3 的 MintServerPatchGetBuildInfo，只读暴露来源信息，原导出序号 1/2 保持。SDK 绑定未参与保护壳恢复，既有代码节、TLS、导入配方和特殊模块策略没有更新或实机复验。

新增 start-proxy.cmd / tools/start_proxy.py 复用已存在的 C# HTTP/TLS 代理。启动前验证安装 EXE 与 SDK 指纹相符，仅读现有服务端配置，区分 HTTP 10001、GameSDK TCP 30031 和游戏 UDP 30150。计划模式只输出计划；默认运行会启用系统 HTTP/HTTPS 代理和当前用户 CA 信任，显式代理模式不做这两项操作。可选原启动器继承进程局部代理环境；没有客户端文件替换或注入。正常停止只停止此工具创建的代理进程。

原生项目在 G:/EbonCore-Dumper/build-test/mintserver-patch-20261128/native 隔离构建，Release /W4 /WX 通过；11 项原生测试及 verify/disabled/active 三种合成宿主加载卸载检查通过。新增 11 项 Python SDK/配置/HTTP/TLS/关停检查通过；复用的完整 14 项代理集成检查通过，包含严格 TLS、POST 保真、未命中透传、错误状态、端口占用、日志脱敏、本地认证及 GameSDK Travel。完整服务端在隔离目录构建，零警告零错误，仅作为回环测试宿主。

测试使用临时配置、测试身份、临时 CA 和独立端口，没有启用实际系统代理、安装信任、改写运行配置/存档或操作游戏。新版游戏是否采用代理、新版补丁启动和真实登录进服没有验收。构建及日志保存在 .local/patch-update-20261128-185600/；未提交或推送。

## 2026-11-29 异环 1.5.13 协议元数据

本机启动器资源版本为 1.5.13，已安装的 `HTGame.exe` 指纹与本次 SDK 清单和采集一致。生成器将 `Network.hpp` 与运行时缓存、复制命令和握手校验值记录交叉验证。64 个类缓存中包含无自有网络字段的类，缓存总数由运行时记录校验。最新源文件摘要、66 个 RPC、192 个复制字段和 17 个网络类索引上界保存在 [SDK 证据](protocol-update/2026-11-29/sdk-network-evidence.json)。

随后复核 `G:\EbonCore-Dumper\out` 最新采集与现有离线资料：
- `2026-11-29 11:23–11:26` 的 `injected_20261129_112347_30792` 再次确认同构建指纹 `c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3`、`LocalNetworkVersion = 1039291632`（`0x3df254f0`）与 70,939 条静态类型；但该次采集发生在进入世界前（`runtime_mapping_status = not_observed`，无 `runtime_mapping.json`），且其发布的 `out\sdk\CppSDK` 当前对非提权会话返回 `Access is denied`。
- 同一构建的进世界采集 `injected_20261129_103148_32688` 与备份 `out\sdk\CppSDK.previous_20261129_112623_1d2457bc`（以及 `client/two` 的 `net_cache.json` / `rep_layouts.json` / `schema.json` / `native-structs.json`）交叉核对 66 个 RPC、17 个类上界、191 个普通复制句柄、`GameplayAbilitySpecContainer` 等结构 `StructFlags`，以及 `injected_20261128_220923_26568/aes/aes_key.txt` 中的未变更 AES 密钥；除 `HTGameState` 日期字段内存偏移 +8（线句柄 24/25 不变）及 `BP_GameStateBase_C` 外，118 个已捕获玩家/武器/核心蓝图类与 60 个共享类缓存和 1.5.6 一致。
- `generate_nte_profile.py` 新增可选 `--dumper-sdk` 参数，允许显式指向已验证的备份 SDK 目录复核 `1031` 运行时证据，默认仍严格校验 `out/sdk/CppSDK` 并在缺少 `runtime_mapping.json` 时明确报错。
- 当前仍缺同构建 1.5.13 的完整 `.text` 与 `BP_PlayerStateBase_C` 虚表 `+0x490` 代码页证据（`.work\client-update-fix-20261128-175655\HTGame.partial-runtime-code.exe` 仅含网络版本与前 96 项基类虚表），因此 ActorChannel 启动帧、FastArray（启用前还须在 `MintServer1513.Generated.cs` 确认 `GameplayAbilitySpec` 上界与 `FastArraySerializerClassic` 选择）、Hotta/库存/PlayerState 自定义序列化、GameSDK FlatBuffers 与完整 F10 资源仍未解除拦截；默认运行版本保持 1.5.6。

新版接口支持按发布版本、构建指纹或 profile ID 查询。1.5.13 的 ActorChannel 启动帧、自定义序列化和 GameSDK 消息还缺同构建证据，显式选择时会在打开监听前报告缺项。登录预设也须经过同一检查。现有默认运行版本为 1.5.6。 [协议检查](../NteProtocol/README.md)

Debug 构建零警告零错误，C# 回归和 80 项 Python 单测通过。三套独立 HTTP/TCP/UDP 回归覆盖 1.5.6 进服和关停，以及 1.5.13 的诊断和启动拦截。1.3.10 布局、协议与 Rust 参考指纹检查通过。1.5.13 实机进服待验收。

### 1.5.13 薄荷进服试测

启动参数 `--entry-test 1.5.13` 在应用账号预设后选择新版协议，并在打开监听前构造能力容器与技能元素、检查角色和武器资料。技能元素按七个复制句柄编码，Actor 通道单独检查类索引上界。源资料来自同构建 17:38 快照。独立回环使用本地账号和实际资源验证了版本通知、Travel、首次 PlayerState 通道、接管、整条库存详情和移动回执。GameSDK 与首次复制在原版客户端的接受情况由后续实机测试确认。 [运行入口](../README.md)

## 2026-12-13 升级至异环 1.5.14 默认版本

基于 1.5.14（`HTGame.exe` SHA-256 `8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657`，`NetworkVersion = 1039291632`）已完成实机进门验证，本次将整个项目默认与唯一运行时版本升级至 **1.5.14**：

1. **协议与启动门禁升级**：`MintServerProtocol.ClientVersion` 设为 `"1.5.14"`；`NteProtocol/MintServer1514.Generated.cs` 统一提供 `Client1514`、`CurrentClient` 与 `NativeClient`（82 RPC、192 复制字段、17 类布局上界）。`tools/generate_nte_1514_profile.py` 与 `docs/protocol-update/2026-12-05/sdk-network-evidence.json` 新增 `entry_verification` 核对（绑定 2026-12-12 `network_code_evidence.json` 中 `BP_PlayerStateBase_C` `+0x490` 与 `GameplayAbilitySpecContainer::NetDeltaSerialize` 可执行块及实机进门确认记录），使 `Client1514.CanStart` 转为 `true`，`--check-profile` 与常规 `--native-login` 直接通过，同时 `packet_verified` 仍如实保留 `false`，未实机抓包验证的玩法范围列于 `pending_packet_reviews`。
2. **淘汰旧版启动入口**：参照 `1.3.10` 淘汰策略，`MintServerProtocolProfiles.Select` 对 `1.5.6`（`64ed3cae...`）与 `1.5.13`（`c3d9eecfb185...`）直接拒绝启动；`tools/generate_nte_profile.py` 改为生成 `tests/MintServer.Tests/Historical*.Generated.cs` 仅作历史离线回归对照；移除 `--entry-test` 与 `start-entry-*.cmd`，改由 `start-1.5.14.cmd` 直接调用 `--native-login`。
3. **补丁与文档同步**：`Patch/MintServer-Patch/README.md` 同步修正为 1.5.14 指纹、RVA 与默认启动说明（保留当前已实机进门可用的 `HTGameBase.dll` 与 `2026-12-05` 元数据不变）；`Patch/Launcher-Patch` 与 `EbonCore-Dumper` 经核对已处于 1.5.14 / 去哈希自动发现就绪状态。
4. **验证边界**：除本次用户实机 1.5.14 进门确认外，后续抽卡、养成、传送、邮件、社交与多角色切换等玩法仍以离线单测与本地回环验证为准，真实客户端全玩法逐包验收待后续实机抓包补齐。

## 架构改进计划首轮实施与剩余边界

本轮按 `docs/ARCHITECTURE_IMPROVEMENT_PLAN.md` 落地了 P0–P3 的低风险基础项，并补齐 `GameData` 依赖隔离：

- RPC 属性路由、统一 Guard、Send/Recv 依赖守卫；拆出编队、移动、传送与玩家聚合生命周期协作类，修正社交初始同步的层间调用。
- 新建 `MintServerGameData`，资源类型分属 `Catalogs` 与 `Loaders`；目录读取抽为无反向依赖的 JSON helper，`GameData` 仅引用 `Common` 与 `NteProtocol`。静态守卫覆盖 GameData 与 Domain 事件契约的依赖边界。
- 引入领域事件总线、角色获取 Send 投影、`PlayerInstance` 生命周期及共享 `GameWorld` 成员目录；会话释放时取消事件订阅。
- SQLite 已拆出连接主机/迁移器和分域实现，消费端使用存储端口；位置 Checkpoint 走单消费者异步队列，关键事务及离线时执行 Flush。
- Program 通过 `IHost` 托管服务并抽出参数解析器；UDP 接收采用 `ArrayPool<byte>` 与有界 Channel；Patcher 使用有界请求队列和并发 worker。

### 尚未完成的架构目标

- 领域事件目前以角色获取为主，`IPlayerPacketProjection` 仍会返回 `BitBuffer`，`MintServerWorld`/换角逻辑仍保留 Replication 与连接耦合。
- `PlayerPersistence` 仍全量候选校验和保存，尚未实现按领域模块的脏追踪、局部 SQL 写入与增量校验。
- `GameWorld` 共享资产/地图和 PlayerInstance 注册已具备，但 AOI、跨玩家 ActorChannel 广播和多人同屏同步没有实现。
- 这些剩余项涉及事务一致性、现有复制序列与客户端观测，须另行逐项迁移并做专项回归；未以空实现或假成功分支宣称完成。

验证记录以本次交付中实际执行的命令为准。命令行、单测、架构检查和隔离回环均不等价于真实客户端实机验收；本轮未启动真实游戏客户端。
### 本轮隔离验证记录

- `dotnet restore MintServer.sln`：已执行。首轮 UDP 回环在 stale `Program/obj/project.assets.json` 上发现 Hosting 运行时框架未写入 `MintServer.runtimeconfig.json`；restore 后重新 Debug 构建，框架列表正确，服务器启动恢复正常。
- `dotnet build MintServer.sln -c Debug --no-restore`：0 警告、0 错误。
- `dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build`：全量退出码 0；随后补充 SQLite 失败时角色获取事件不发布的断言，并重建后再次运行 `--gacha`，4 组通过；`--mintserver` 11 项通过。
- `python -m unittest discover -s tests -p "test_*.py" -v`：98 项通过。`tests/test_architecture.py` 单独运行 8 项通过。
- 布局生成检查、协议固定检查、历史/当前 profile 检查均通过；`--check-profile` 报告 1.5.14 可启动。
- 独立 loopback：`verify_mintserver` 18、`verify_current_client` 13、`verify_client_version` 8、`verify_native_login` 13、`verify_phone_login` 10、`verify_mintserver_proxy` 14、`verify_entry_1514` 9、`verify_character_switch` 103、`verify_map_movement` 19、`verify_map_teleport` 17、`verify_map_interaction` 8、`verify_position_persistence` 9 项全部通过。
- `git diff --check` 通过；`Config/`、`PlayerData/` 未改动。

以上回环均为临时身份/配置和合成协议客户端；未操作真实客户端，因此不构成真实客户端实机验收。