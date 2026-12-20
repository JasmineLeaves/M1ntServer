# 异环 UI 栏目解锁条件静态分析

## 2026-12-19 全解锁下进世界强引导 10 秒锁点击修复

在用户授权只读检查本机客户端日志后，确认 1.6.5（及旧 1.5.14）每次进世界主界面显示时，由于 `ShowAllGameUi=true` 提前解锁了都市大亨等功能而 `AHTPlayerState::FinishedGuide` 为空，客户端立即触发 `Guide10041`（都市大亨-功能解锁，`bForceGuide=true`、`bCanRepeat=false`、`bGuard=true`、`GuardTime=10`），在 10 秒保护期间拦截按钮点击（`UHTUI_Button::NativeOnClicked Failed! Can't GuideInteract`），但不影响移动；滑翔等操作还会触发 `Guide10032`（同为 10 秒强制引导）。

离线核对 `UHTGuideSubsystem::CanGuide`（`1.5.6` 分析样本 `0x148d6c430`）确认其首先调用 `0x1499adae0` 检查 `AHTPlayerState::FinishedGuide`，命中即直接跳过引导（`1.6.5 Types.hpp` 中 `FinishedGuide` 偏移 `0x3AC0`、`TrigGuide` 偏移 `0x3AD0`，均为 `TArray<FName>`）。现已在 `GameAssets` 从 `DT_GuideDataTable` 读取非注释的 `bForceGuide && !bCanRepeat` 引导 ID（当前 `Resources` 共 88 条，含 `Guide10041` 与 `Guide10032`，排除全部可重复教学关 `Teach*`）；在 `!UsesReferenceLayouts && ShowAllGameUi` 时，通过 `ClientPlayerProperties` 将 `FinishedGuide` 编码为 `TArray<FName>` 下发，`TrigGuide` 编码为空 `TArray<FName>`。关闭 `ShowAllGameUi` 时两者均为空数组；参考 profile 固定字节不变。

## 2026-11-21 首次解锁通知存档

`ShowAllGameUi` 继续在每次进服时同步全部已采到的功能 ID 和开关。首登仍发原生解锁通知。客户端的 UDP 确认覆盖整批 PlayerState 初始化数据后，服务端将这些功能 ID 写入该账号的 `uiUnlockNotifications`。重登时跳过已发送且确认的通知，新增功能仍可通知一次。没有存档记录的账号会收到一批通知。此记录表示网络送达，教程自身的完成标记是独立状态。

## 2026-11-21：好友入口开关同步

当前资源表中好友配置使用 ID `Friend` 和 `SwitchID=33`。资源加载会收集有取证的非零开关 ID，并在 `ShowAllGameUi=true` 时于原生功能解锁通知前向 PlayerState 发送 `ClientSyncSwitches`（RPC 190）。隔离回归验证开关数组和顺序，当前资源清单中包含 `Friend` 和 33。原生朋友 RPC 的子消息编码与 ChatSDK 仍未接通，所以好友列表与聊天操作不在本次验收内，真实客户端入口仍需复测。


## 2026-11-21 菜单开关同步

当前菜单的 `HTUI_MenuExtension` 在分页前读取 `SimpleConfig.MenuButtonDataTable`。`MenuButtonData` 同时包含 `FuncUnlockID`、`bHideWhenLock`、`SwitchID` 和 `bHideWhenSwithcClose`。原生菜单过滤分别调用旧功能解锁查询和 `HTGameState` 开关查询。有效 `SwitchID` 查不到记录或状态为 0 时视为关闭，该行若设置关闭时隐藏则不会进入列表。

初始化通过所属 PlayerState 的 `Client_SyncSwitches`（字段编号 190）同步当前资源中采到的非零开关 ID。优先读取 `FunctionUnlockDataTable`，有 `DT_MenuButton` 表行时也合并其开关，去重并保持首次出现的顺序。开关快照位于解锁通知之前，避免刷新时读取空开关表。禁用 `ShowAllGameUi` 时跳过快照。旧 1.3.10 口径和字节保持原样。见 [开关同步规格](protocol-update/2026-11-21/ui-unlock/switch-sync.spec.json)。

当前独立回环实测默认发出 113 个旧式 ID、34 个开启的开关和 111 条旧式通知，关闭后均为 0。`injected_20261121_101059_24756` 确认同构建加载了 `DT_MenuButton` 对象，但未导出表行或实际菜单控件，也未取得新功能组件的 RPC 映射。`.local/ui-unlock-fix-20261121/Start-UiFixedServer.cmd` 使用现有工作目录与配置启动隔离构建。需要切到该构建并重新进服复测缺失的菜单项。

## 2026-11-21 补采与原生通知修正

用户补采 `injected_20261121_095230_17672/resources/res_1` 中，实际 PlayerState 已保存 113 个 `FunctionUnlockArray` ID，与当前资源表逐项相符，包括顺序与重复项。这确认旧式解锁数据已进入客户端状态，不能继续把菜单缺项解释为「解锁数组没有发到」。详见 [采集核对](protocol-update/2026-11-21/ui-unlock/capture-review.json)。

服务端初始化此前仅为 `ditu` 发出 `ClientFunctionUnlock`（已取证的 PlayerState RPC 300）。同构建原生实现 `0x1481e1b30` 在插入 ID 后无条件广播两条解锁委托；按钮的 `OnFunctionUnlock` 按 ID 匹配后调用刷新入口。现在默认将每个已采到的真实功能 ID 同步为原生通知：按资源顺序去重，排除 `None`，本机资源共 111 条；保留原有任务/数据层 RPC 的相对次序，所有通知位于初始化完成标记之前。`ShowAllGameUi=false` 同时关闭旧数组与通知。

此次 F10 导出达到 2,000,000 个值的预算并以 `resource value budget exceeded` 结束，已保存的正文仍可逐项使用。该对象清单没有打开后的 MenuPage 或 SystematicGameFeatureButton 实例，也没有实际 DA_SystematicGameFeatures、组件实例及其目标 RPC 缓存。因此仍无法确认缺失栏目的实际绑定与新系统启用条件，不能宣称菜单全部显示已经验收。用户已被告知保持目标菜单打开再补采，无需重启客户端或重复注入。

验证：独立构建零警告、零错误；完整 C# 回归及 22 份固定 Rust 字节快照通过；66 项 Python 单测、18 项基础 TCP/UDP、11 项当前 profile 和 11 项地图传送回环通过。使用当前真实 Resources 的隔离回环确认默认 113 个 ID、111 条通知，关闭后分别为 0、0，并核对所属通道和结束标记。没有停止用户服务或改写本机配置、数据库；修复版尚需切换服务后验证实际菜单。

## MintServer 显示开关（2026-11-21）

用户随后确认症状为「主界面正常，菜单里的栏目缺失」。上一版只增加默认开启的开关，启用状态发送的旧解锁数据与此前相同，不能据此认为新菜单已恢复。

本轮另修正一个已证实的旧属性编码错误：当前 `FunctionUnlockArray` 的反射类型是 `TArray<FName>`，原实现沿用参考 profile 的字符串数组，遗漏每个名字的标记位和 number 字段。现改为当前 profile 使用完整网络 FName 编码，参考 profile 的固定字节保持不变。独立回环在旧二进制解码此属性时失败，修复后二进制逐项解码通过；这项结果只覆盖旧属性，不能作为新菜单验收。来源与未解决项见 [协议规格](protocol-update/2026-11-21/ui-unlock/protocol.spec.json)。

当前阻塞：玩家生成未创建 `SystematicGameFeaturesComponent`；资源 `DT_SystematicComponent` 将它列为 Server 创建策略。2026-11-21 的 `retry_20261121_004626/resources/res_1` 和 `res_2` 定向导出均报告 `actual_DA_SystematicGameFeatures_not_observed` 与 `live_SystematicGameFeaturesComponent_not_observed`，网络元数据中三条目标 RPC 都是 `not_observed`。当前不能安全生成它的激活同步，菜单缺项尚未修复。

运行配置新增 `ShowAllGameUi`，默认 `true`。玩家初始化时，服务端将资源 `FunctionUnlockDataTable` 中读取到的所有 ID 写入旧式 `FunctionUnlockArray`；配置为 `false` 时该数组为空。旧配置未包含此键时也使用默认值，不会自动改写本机配置。

此开关覆盖旧式功能解锁数组。它不构造 `SystematicGameFeaturesComponent` 的激活记录，也不绕过客户端的 `MainFormVisibilityConfig`、菜单隐藏原因或按钮过滤。因此，本功能能开放旧路径管理的栏目，但目前不能保证当前客户端的每个新菜单/场景入口都显示；这些路径缺少已验证的激活协议布局与当前完整功能目录。真实客户端显示未验收。

分析日期：2026-11-20。当前安装 EXE 的 SHA256 为 64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec，与现有离线代码快照的采集来源一致；快照 SHA256 为 7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc。本轮只分析现有资料，没有运行或修改客户端，没有改服务端行为。

## 已确认的结论

**当前 UI 存在两套功能状态以及独立显隐控制。** 菜单的表驱动栏目读取旧式解锁状态和功能开关。另一组控件读取 SystematicGameFeaturesComponent 的激活状态，主界面还会按场景、玩法与可见性表过滤按钮。

证据档位：Confirmed by static analysis。真实客户端验收：未执行。当前判断逻辑已经定位，当前全量配置行仍缺失。以下旧表阈值不代表当前客户端全部栏目条件。

## 当前客户端判断链

1. **旧功能状态**：AHTPlayerState.IsFuncUnlocked 的实际实现位于首选 VA 0x1481ef2a0。旧数据资产存在且能找到功能配置时，检查玩家 FunctionUnlockArray（成员偏移 0x75e0）是否包含该 ID。找不到配置时该旧查询返回 true，数据资产缺失则返回 false；不能把这个默认行为推广到新菜单。
2. **新菜单功能状态**：K2_IsSystematicGameFeatureActivated 调用 0x147bcb060，获取 SystematicGameFeaturesComponent，在组件 +0xe8 的记录数组中查找 ID，返回记录 +0x118 的激活字节。上下文、组件或有效功能记录缺失返回 false。HTUI_MenuPage.FeatureButtonClass 为 HTUI_SystematicGameFeatureButton；主界面也监听新系统激活事件。
3. **新系统激活条件**：DA_SystematicGameFeatures 使用 DT_SystematicGameFeatures 作为一个表键，定义包含 Requires、Actions 和 UI 信息。条件枚举是 None、SpecifiedQuest、PlayerLevel、WorldLevel。在 0x147bb8c80 中逐个比较内部条件 currentValue 与 MaxValue，任何一项 currentValue < MaxValue 都阻止激活，全部满足才设置激活标记；空条件记录可在初始化阶段激活。**新路径是 AND，不能套用旧表的 Or。** 核心比较已单独核对汇编 0x147bb8da0 起的分支。
4. **任务触发**：OnQuestSubmitted 的实现 0x147bd27b0 筛选尚未激活、包含该任务 ID 的记录，再以 SpecifiedQuest 类型、值 1 更新并重新检查。该入口来自任务提交事件，不能仅凭任务目标完成就断言它已触发。具体任务 ID 和阈值仍需当前配置行。
5. **初始同步与增量同步**：ClientGameFeaturesToReadyForActivate(TArray<FName>) 的实现 0x147bc0b30 保存初始 ID 列表，并由 0x147bbbbb0 在定义可用时设置条件值及激活标记、执行动作。ClientOnSystematicGameFeatureActivated(FName) 的实现 0x147bc0b60 设置激活标记、执行 Actions、发出通知/提示。只有旧属性数组不能证明这些步骤已经完成。本报告没有推测 RPC 索引、通道或编码。
6. **按钮显示策略**：HTUI_Button 包含 FunctionUnlockId、FunctionUnlockShowType、SwitchShowType、bOnlineDisabled 等字段。新菜单按钮另有 GameFeatureId、bHiddenOnDeactivated_Menu、bListenForActivated。显示枚举为 Visible、Collapsed、Disable；当前各按钮实例的字段值尚未取得。
7. **主界面额外显隐**：MainFormVisibilityConfig 可以隐藏控件、移除 UIExtension、限定允许显示的按钮。SetConfiguredVisibleButtons 的实际实现 0x149424270 保存过滤开关及按钮集合。HideMenu 的实现 0x1493b8c50 使用隐藏原因位掩码，清除一个原因不代表其他原因已清除。原因枚举包含 Common、AbyssClone、Racing、PrisonBoxing、BeachVolleyball、MotorboatRace、MotorboatCollect、GingerbreadDuel。

要确认全部栏目显示，需要逐项对齐：**当前真实功能 ID 和条件 → 对应旧解锁/新激活状态 → 配置动作与组件 → 按钮显示策略 → 主界面隐藏原因和按钮过滤。** 可见、可以打开、业务可以完成需要分别验证。

## 当前 MintServer 的对应情况

- `GameAssets` 的两种资源加载路径在初始化前校验 `FunctionUnlockDataTable`。缺失、空白或非字符串 ID 会报错，列表计数最多 65,535。已存在的重复 ID 会记录诊断并按表顺序保留。此清单仍没有依据 Requires 过滤。
- GameServer/Server/Packet/Send/Player/PlayerRpcPackets.cs:76 把这些 ID 写入 FunctionUnlockArray；PlayerInitializationSender.cs:31 将其放入初始化 RPC 队列。源代码层面已经发送旧表全部 ID，实际接收和显示尚未验收。
- 本轮在 GameServer、NteProtocol、tools 中搜索 SystematicGameFeature 和 GameFeaturesToActivate 未命中，没有发现新系统的独立同步实现。这是限定目录的源代码检查。
- 旧表共 74 行、73 个唯一 ID。takeorders 和 DelegateMission 两行的实际 ID 都为 DelegateMission，但前者 Requires 为空，后者要求 5 级，不能混用行名与 ID。Test_lock 的实际 ID 为 None。
- 当前既有类默认资产出现旧表没有的 CityTycoon、Tetris 功能 ID，说明旧表覆盖不完整；这些默认值不能替代它们的新菜单配置条件。

## 旧 1.3.10 基线的全部条件

**下表仅转录仓库固定旧参考表的 74 行，不是当前客户端全量 UI 清单。** 读取实际 Requires、MaxValue 和 ConditionType。好友注释写 7 级而字段是 8，聊天注释写 20 级而字段是 8，均以字段为准。Manual 和 Test_lock 的 9999 是表内阈值，不代表正常成长可解锁；部分记录是玩法/任务门控，不对应独立栏目。

| 行名 | 实际 ID | 名称 / 备注 | Requires 条件 | SwitchID | 打开 UI |
| --- | --- | --- | --- | --- | --- |
| juese | juese | 角色 | Requires 为空 | None | CharacterMainForm |
| Inventory | Inventory | 背包 | Requires 为空 | None | Bag |
| Mall | Mall | 商城 | 玩家等级 ≥ 5 或 任务 q110057（阈值 1） | Shop | Mall |
| Menu | Menu | 菜单 | Requires 为空 | None | Menu |
| Group | Group | 编队 | Requires 为空 | None | CharacterMainForm |
| Quest | Quest | 任务 | 任务 q100008（阈值 1） | None | QuestPanel |
| Setting | Setting | 设置 | Requires 为空 | None | Setting |
| ditu | ditu | 地图 | Requires 为空 | None | BigMap |
| Friend | Friend | 好友 | 玩家等级 ≥ 8 | None | Friend |
| likeability | likeability | 羁遇 | 任务 q1100591（阈值 1） | Likeability | LikeabilityMain |
| CityLive | CityLive | 万事板 | 玩家等级 ≥ 5 | None | WB_CityLive |
| Achievement | Achievement | 成就 | 玩家等级 ≥ 5 | None | AchievementMain |
| Online | Online | 多人游戏 | 玩家等级 ≥ 8 | None | None |
| AdventureManual | AdventureManual | 探索指南 | 任务 q110088（阈值 1） 或 玩家等级 ≥ 5 | AdventureManual | AdventureManual |
| teachguide | teachguide | 教学 | Requires 为空 | None | TeachGuideMainForm |
| WorldLevelReward | WorldLevelReward | 猎人奖励 | 玩家等级 ≥ 5 | None | WorldLevelReward |
| AdjustTime | AdjustTime | 时间系统 | 任务 q110056（阈值 1） | AdjustTime | AdjustTime |
| Lottery | Lottery | 集市 | 玩家等级 ≥ 5 或 任务 q110057（阈值 1） | None | LotteryMain |
| Notice | Notice | 公告 | Requires 为空 | None | Notice |
| LikeabilityChat | LikeabilityChat | 消息 | 任务 q1100591（阈值 1） | Likeability | LikeabilityChatMain |
| AdventureClone | AdventureClone | 探索指南 | 任务 q110088（阈值 1） 或 玩家等级 ≥ 5 | AdventureManual | AdventureManual |
| Chat | Chat | 聊天 | 玩家等级 ≥ 8 | Chat | Chat |
| AdventureBoss | AdventureBoss | 探索指南 | 任务 q110088（阈值 1） 或 玩家等级 ≥ 5 | AdventureManual | AdventureManual |
| Store | Store | 开业大吉 | 玩家等级 ≥ 6 | None | StoreBrandManager |
| Gliding | Gliding | 滑翔功能 | 任务 q110027（阈值 1） | None | None |
| DelegateMission | DelegateMission | 今日委托 | 玩家等级 ≥ 5 | TakeOrders | BigMap |
| MyVehicle | MyVehicle | 车库 | 玩家等级 ≥ 5 | None | MyVehicle |
| RealEstateList | RealEstateList | 房产（表内名称误填车库） | 玩家等级 ≥ 9 | RealEstate | RealEstateList |
| RequiemAbility | RequiemAbility | 安魂曲技能首测包默认解锁 | 任务 L110139（阈值 1） | None | None |
| Test_lock | None | 非具体功能，用于临时屏蔽功能用（刘洋添加） | 玩家等级 ≥ 9999 | None | None |
| Feedback | Feedback | 问题反馈 | Requires 为空 | None | None |
| Community | Community | 官方社区 | Requires 为空 | None | None |
| day2 | day2 | 2测测试用第2天解锁 | 玩家等级 ≥ 15 | None | None |
| day3 | day3 | 2测测试用第3天解锁 | 玩家等级 ≥ 20 | None | None |
| CharacterAwaken | CharacterAwaken | 觉醒 | Requires 为空 | None | None |
| CharacterAirDisk | CharacterAirDisk | 空幕 | Requires 为空 | None | None |
| VisionExplore | VisionExplore | 异象委托 | 任务 q110043（阈值 1） | None | None |
| quest_Chapter4 | quest_Chapter4 | 塔吉多恋爱篇任务解锁 | 任务 q110150（阈值 1） | None | None |
| quest_legend_02 | quest_legend_02 | 安魂曲传说任务解锁 | 任务 L110119（阈值 1） | None | None |
| quest_legend_02_b | quest_legend_02_b | 安魂曲传说任务解锁 | 任务 L110111（阈值 1） | None | None |
| sidequest_001 | sidequest_001 | 奥布里日常任务购买按摩椅 | 任务 K110357（阈值 1） | None | None |
| sidequest_002 | sidequest_002 | 薯条兽购买薯条 | 任务 S110715（阈值 1） | None | None |
| takeorders | DelegateMission | 今日委托 | Requires 为空 | None | takeorders |
| ReviewQuest | ReviewQuest | 任务回顾 | 任务 q110027（阈值 1） | None | None |
| Race | Race | 车辆赛事 | 玩家等级 ≥ 8 | None | RacingChooseMode |
| ForkShop_fork_rishi | ForkShop_fork_rishi | 弧盘商店日蚀解锁条件 | 获得 fork_rishi（阈值 1） | None | None |
| ForkShop_fork_mamen | ForkShop_fork_mamen | 弧盘商店玛门解锁条件 | 获得 fork_mamen（阈值 1） | None | None |
| ForkShop_fork_PoliceRat | ForkShop_fork_PoliceRat | 弧盘商店警察鼠鼠解锁条件 | 获得 fork_PoliceRat（阈值 1） | None | None |
| ForkShop_fork_Nakupeda | ForkShop_fork_Nakupeda | 弧盘商店娜库佩达解锁条件 | 获得 fork_Nakupeda（阈值 1） | None | None |
| ForkShop_fork_snowman | ForkShop_fork_snowman | 弧盘商店愚者种春解锁条件 | 获得 fork_snowman（阈值 1） | None | None |
| FonsShop01 | FonsShop01 | 方斯商店功能解锁 | 任务 q110085（阈值 1） 或 玩家等级 ≥ 5 | None | None |
| FonsShop_lv2 | FonsShop_lv2 | 方斯限时商店2阶段解锁 | 方斯商店等级 ≥ 2 | None | None |
| FonsShop_lv3 | FonsShop_lv3 | 方斯限时商店3阶段解锁 | 方斯商店等级 ≥ 3 | None | None |
| FonsShop_lv4 | FonsShop_lv4 | 方斯限时商店4阶段解锁 | 方斯商店等级 ≥ 4 | None | None |
| FonsShop_lv5 | FonsShop_lv5 | 方斯限时商店5阶段解锁 | 方斯商店等级 ≥ 5 | None | None |
| FonsShop_lv6 | FonsShop_lv6 | 方斯限时商店6阶段解锁 | 方斯商店等级 ≥ 6 | None | None |
| FonsShop_lv7 | FonsShop_lv7 | 方斯限时商店7阶段解锁 | 方斯商店等级 ≥ 7 | None | None |
| FonsShop_lv8 | FonsShop_lv8 | 方斯限时商店8阶段解锁 | 方斯商店等级 ≥ 8 | None | None |
| FonsShop_lv9 | FonsShop_lv9 | 方斯限时商店9阶段解锁 | 方斯商店等级 ≥ 9 | None | None |
| FonsShop_lv10 | FonsShop_lv10 | 方斯限时商店10阶段解锁 | 方斯商店等级 ≥ 10 | None | None |
| FonsShop_lv11 | FonsShop_lv11 | 方斯限时商店11阶段解锁 | 方斯商店等级 ≥ 11 | None | None |
| FonsShop_lv12 | FonsShop_lv12 | 方斯限时商店12阶段解锁 | 方斯商店等级 ≥ 12 | None | None |
| Abyss | Abyss | 轨外之境 | 玩家等级 ≥ 20 | None | None |
| AuctionShop | AuctionShop | 惠比寿拍卖行 | 任务 q110394（阈值 1） | AuctionShop | None |
| Wiku | Wiku | 音游我也不知道啥时候解锁 | 任务 L110204（阈值 1） | None | None |
| Activity | Activity | 活动 | 玩家等级 ≥ 5 | None | ActivityMainForm |
| Stamina | Stamina | 通用体力解锁 | 玩家等级 ≥ 5 | None | None |
| Manual | Manual | 索引（图鉴） | 玩家等级 ≥ 9999 | None | ManualMain |
| Wearher_Snow | Wearher_Snow | 雪天 | 任务 S111135（阈值 1） | None | None |
| StorySong1 | StorySong1 | livehouse音游曲目1 | 任务 L110204（阈值 1） | None | None |
| StorySong2 | StorySong2 | livehouse音游曲目2 | 任务 L110210（阈值 1） | None | None |
| StorySong3 | StorySong3 | livehouse音游曲目3 | 任务 L110219（阈值 1） | None | None |
| StorySong4 | StorySong4 | livehouse音游曲目4 | 任务 L110231（阈值 1） | None | None |
| FreeSong1 | FreeSong1 | livehouse音游曲目5 | 任务 L110266（阈值 1） | None | None |


旧 Lottery 记录还带有创建 HTLotteryComponent 的 Action，客户端和服务端标志均为 true，说明功能名称已解锁不等于依赖已经满足。旧表的 SwitchID 还需要实际 SwitchMap/平台策略，只有开关名称不能证明它已开启。

## 证据索引

| 编号 | 位置 | 能确认的内容 |
| --- | --- | --- |
| UI-E01 | Resources/DataAssets/DataAssetSet/FunctionUnlock/FunctionUnlockDataTable.json | 旧基线 74 行及字段 |
| UI-E02 | G:/EbonCore-Dumper/out/sdk/CppSDK/Types.hpp:269201、409314；Enums.hpp:31989 | 当前新组件、定义和四类条件 |
| UI-E03 | .local/ui-unlock-20261120/decomp-147bcb060.txt、decomp-147bb8c80.txt、decomp-147bdfc00.txt | 当前查询、全条件比较和初始化；初始化反编译有栈告警，核心比较另核对汇编 |
| UI-E04 | 同目录 decomp-147bc0b60.txt、decomp-147bbbbb0.txt、decomp-147bbbde0.txt | 激活通知、初始 ID 列表和动作执行 |
| UI-E05 | 同目录 decomp-1493ed710.txt、decomp-149424270.txt、asm-1493b8c50.txt | 主界面配置及显隐过滤 |
| UI-E06 | G:/EbonCore-Dumper/out/resources/original_names_network_layouts_20261115_004927_v2/resource_manifest.jsonl:169、262 | 旧/新解锁资产只有类默认对象登记 |
| UI-E07 | 同资源目录 data/Script/HTGame.Default__SystematicGameFeaturesDataAsset.jsonl:1、data/Script/HTGame.Default__FunctionUnlockDataAsset.jsonl:1 | DataTables/LoadedDataTables 为空、DataTable=null；这些是 CDO 默认值 |
| UI-E08 | 同目录 resource_bodies_state.json:5；原始 G:/EbonCore-Dumper/out/reflection/network_layouts_20261115_004927/resources/res_1/resource_state.json:1 | 原始采集超时失败且覆盖不完整；后续整理成功没有补齐配置 |

本轮字节范围、文件哈希和限制在 .local/ui-unlock-20261120/out/evidence.json；全部旧表字段和源行号在 baseline-conditions.json；状态规格及 unresolved 在 protocol.spec.yaml。上述 UI-E 编号是本地分析索引，不是 REA MCP Evidence 记录。

## 当前尚缺的具体资料

缺少实际使用的 DA_SystematicGameFeatures 及其所有 DataTables（包括 DT_SystematicGameFeatures）行值、当前旧功能表、主界面可见性表、UI 实例的功能和开关绑定。现有资源导出是部分加载对象且采集超时，空 CDO 表不能解释成所有功能无条件开放。因此，**目前不能负责任地给出当前每个栏目的精确任务和等级阈值**。

后续应取得这些具体资产，按当前 profile 验证组件初始化、初始激活列表和增量通知，再验收栏目显示、点击以及真实业务。缺失值应保留为未知，不能用旧表或猜测的 ID 补齐。

## 2026-11-20：默认全 UI 解锁实现请求的离线检查

用户随后要求服务端默认解锁全部 UI，并明确选择仅使用现有离线资料，不进行新的进程读取或采集。本轮没有修改服务端行为；旧表全 ID 初始化下发原本就存在，新菜单默认全解锁尚未实现。

- 递归扩大检查至 30 份对象清单后，在 network_layouts_20261115_004927/network_snapshot_1/objects.jsonl:236684 找到当前旧 FunctionUnlockDataTable 对象身份，地址为 0x2d257ef80；相应离线内存未保存对象及 RowMap 字节。因此修正前述资料覆盖描述：当前旧表的对象名称和地址存在，但当前表内容仍无法恢复。
- 实际 DA_SystematicGameFeatures、DT_SystematicGameFeatures 对象及其行数据、非 CDO 的 SystematicGameFeaturesComponent 实例仍未找到。检索范围及结果保存为 .local/ui-unlock-implementation/feature-evidence/catalog-search.json。
- CppSDK/Network.hpp:1267 至 1269 中，两条客户端激活 RPC 和 ServerSetupSystematicGameFeatures 的运行时字段索引均为 -1（未知）。父类 HTSystematicComponent 的已采到缓存不能替代该子类的实际缓存、字段索引及边界。
- 两个看似可直接全激活的 GM 名称不是可用替代：ActivateAllSystematicGameFeature（0x14692a790）和 ActivateSystematicGameFeatureById（0x143e1b5a0）的反射 flags 均为 0x20601，不含 Net 标志；当前实际函数都跳转或调用 0x1414acc40，而该地址字节 c2 00 00 是空返回实现。

在上述资料范围内，不能构造一个证据完整、能覆盖当前全部功能且索引正确的默认解锁消息。本轮没有把未知索引硬编码为 5/6/7，也没有用旧 74 行配置冒充当前新菜单功能目录。服务端源码和本机运行数据没有因该请求而修改；没有执行构建或客户端验收。

| 验证项 | 本次状态 |
| --- | --- |
| 安装文件指纹与既有代码快照来源 | 已复核 |
| 当前原生旧解锁、新激活及主界面显隐逻辑 | 已静态检查，核心条件核对汇编 |
| 旧表完整 74 行导出 | 已完成，核对行数、唯一 ID 和重复值 |
| 当前全部表行和 UI 绑定恢复 | 未完成，既存资料缺失 |
| 服务端行为修改、构建或网络回归 | 无行为修改，未运行 |
| 真实客户端全部栏目显示、可点击和业务验收 | 未执行 |
