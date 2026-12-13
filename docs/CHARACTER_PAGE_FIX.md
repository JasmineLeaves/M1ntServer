# 角色页面空白：补齐角色物品详情

## 2026-12-13 换装、染色和外观选项

`EquipReq`、`EquipDyeReq` 先核对已拥有角色和角色专属时装目录。切换前保留原时装的染色，切回时恢复该时装的历史值。提交后只刷新目标角色已生成的 Pawn，并重载该角色的库存详情。外观显示选项按角色 ID 保存在 `appearance.masks.v1`，未上场角色的修改不会影响当前 Pawn。缺少购买价格、装饰解锁或归属规则时拒绝购买和装饰装备。染色解锁、收费和实际界面表现仍待验证。

本地资源核对使用 `python tools/generate_character_appearances.py --source Resources/data/DataTable/Character/Appearance --check`。1.5.14 快照记录了 27 个默认时装、111 个角色时装与 19 个其他外观。

## 2026-11-28 默认时装与角色归属

当前协议通过 `Resources/CharacterAppearances.json` 为 27 个角色解析实际默认时装，例如薄荷为 `Fashion_1019_0`，Adler 为 `Fashion_1033_0`，曳尔沐为 `Fashion_1090_0`。目录从已保存的 `DT_AppearanceData` 和 `DT_DefaultAppearanceData` 导出，记录两份源文件的 SHA-256。129 条外观中有 110 条角色时装和 19 条滑翔外观。运行时只读取 ID、角色归属和默认关系。 [服务端外观目录](../Resources/CharacterAppearances.json)

Actor 出生、角色库存初始化（类型 3）和已有详情重载（类型 43）使用同一套外观规则。目录覆盖的角色在 `AppearanceEquipData` 发送当前时装，`FashionDyeDataArray` 以实际时装 ID 同步默认时装和有效的已存染色记录。27 条默认时装的模型都在 `DT_DefaultAppearanceData`。按 Lacrimosa 的 `AppearanceManager.GetFashionName` 处理，Actor 和 `AppearanceEquipData` 使用 `DefaultFashion` 触发默认模型查表，具体时装 ID 用于匹配染色。非默认装备使用自身 ID。数组字段与 FName 类型以已保存的原生字段注册为依据。 [原生字段证据](protocol-update/2026-11-20/character-item-evidence.json)

符合角色归属的当前选择和染色优先于历史记录。旧档只有 `DefaultFashion` 标记和 `DyeId = -1` 时，优先按实际默认时装 ID 恢复已存染色，再查旧标记对应的染色。显式选择具体时装时使用存档中的当前染色，含 `-1`。非法当前选择回到本角色默认时装，使用该默认时装的已存染色或 `-1`。缺默认表项的角色沿用旧值，同时过滤表中已知的滑翔外观和其他角色的时装。这些规则在投影时生效，旧存档无需迁移。

首次 `ServerRequestActorItems` 发送类型 3 登记全部拥有角色。同一会话重复请求时，依次发送类型 3 和类型 43，使两条原生路径分别补登记缺失物品、重载已登记详情。两条消息使用同一份快照和原 slot/serial。养成操作成功时，类型 43 仍只包含变更角色。 [原生分派证据](protocol-update/2026-11-22/character-page-sync/evidence.json)

同构建 RPC 表已定位 `ServerAppearanceRpc`（555）和 `ClientAppearanceRpc`（219）。SDK 声明的操作包括 `Equip_Req`、`EquipDye_Req` 和 `Equip_Rsp`。点击时 `FParameterWrapperArray` 内的具体参数及回包流程仍需验证。 [RPC 索引证据](protocol-update/2026-11-14/out/cpp-sdk-evidence.json)

```powershell
python tools/generate_character_appearances.py --source .local/character-growth-20261122 --check
dotnet build MintServer.sln -c Debug --artifacts-path .local/character-page-repair-20261128/artifacts
dotnet .local/character-page-repair-20261128/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --character-page
$env:MINTSERVER_TEST_BINARY = (Resolve-Path .local/character-page-repair-20261128/artifacts/bin/Program/debug/MintServer.exe).Path
python tools/verify_character_cultivation_loopback.py
python tools/verify_current_client.py
```

独立 Debug 构建、全量 C# 回归（包含 8 项角色页面回归）、79 项 Python 单元、16 项养成回环、13 项当前协议回环、18 项基础回环及 22 份 Rust/C# 快照差分通过。独立解码覆盖未上场的曳尔沐、升级后的等级/经验/生命上限、同会话重新请求与冷重连，以及只存历史的默认时装染色。实际资源的薄荷和曳尔沐详情也已解码，原生 29 字段及 77 段字节已复核。真实客户端页面与点击操作仍待验收。

## 2026-11-22：已有角色详情更新与技能正文缺口

后续核对已保存原生代码，发现养成处理器把改变后的角色再次作为 `NOTIFY_INIT_ITEMS=3` 发送。`0x147A41070` 查到已注册 UniqueID 后跳过物品工厂和完整详情加载，因此服务端存档与 GAS 已更新并不证明客户端库存详情已更新。类型 7 在当前原生分派表中进入默认分支，也不能用于详情刷新。

新增 `UpdateCharacterItems` 使用原生 `NOTIFY_ROLESEX_CHANGE_ITEMNETINFO=43` 分支：该分支遍历完整 HTItemNetInfo，`0x147A5DAA0` 查找已有 UniqueID 后调用虚表 `0x2B8` 的完整加载器 `0x148687AA0`。首次连接继续使用类型 3；养成成功只重载改变角色的完整详情，覆盖等级、经验、突破、主动/都市技能、被动、觉醒、时装染色和奖励记录，不新增或移除其他角色。Send 只投影已提交的会话快照。

来源见 [更新分支证据](protocol-update/2026-11-22/character-page-sync/evidence.json)：记录六段原生字节、分派表、加载器槽位和 2026-11-22 最新 SDK 来源指纹。使用已有离线镜像，没有新增客户端采集。

技能身份与升级成本分开读取。升级 Map 未解析时，已保存 Actor 授予的输入能力与技能效果表中实际匹配的 GameplayTag 可以建立主动技能详情；没有匹配标签的闪避、通用和辅助能力不推定为页面技能。实际 Resources 的薄荷现有三项确证记录为 `GA_Mint019_Melee`、`GA_Mint019_Skill`、`GA_Mint019_UltraSkill`。完整技能定义已有身份但嵌套成本未解析时，同样保留已保存等级，升级请求因缺成本在扣费前终止。缺省主动等级沿用已核验的原生初值 1，保存等级不被重置。

当前资源里的曳尔沐没有可用 Actor 技能正文，部分都市/被动技能 Map 仍未解析。这些字段仍为空，不能宣称所有角色技能均已补齐；其余已拥有角色详情继续同步，不授予未拥有角色、时装或染色。新校验在编码前检查各技能/觉醒身份唯一及原生 int32 范围。

回归独立读取原生字段注册，完整消费非空主动/都市技能、被动、觉醒和多时装数组，以及尾部奖励字段；覆盖已有物品类型 43 重载、未上场角色、旧 JSON、六个拥有角色冷重连和实际 Resources 投影。养成回环检查类型 43 更新与冷启动类型 3 的最终详情一致。产物和日志使用 `.local/character-page-sync-20261122/`，避开被其他回归占用的常规测试输出。

```powershell
dotnet build MintServer.sln -c Debug --artifacts-path .local/character-page-sync-20261122/artifacts
dotnet .local/character-page-sync-20261122/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --character-page
dotnet .local/character-page-sync-20261122/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --character-cultivation
python tools/verify_character_items.py --image .local/character-page-fix/HTGame.analysis.exe
```

独立 Debug 构建为 0 警告、0 错误；6 项角色页面场景、14 组 C# 养成场景、全量 C# 回归、76 项 Python 单元、14 项养成 TCP/UDP 回环、13 项当前 profile 与 18 项参考入口回环、77 段页面原生区域重验通过。实际 Resources 的两个初始拥有角色详情完成独立解码。重新在临时 Rust 源码副本导出夹具，C# 原始类型与 22 份对象快照差分通过；布局、协议、profile 来源检查通过。

真实客户端角色列表、详情页及预览尚未复测。原生映射、独立解码和回环结果不等同于页面验收。

## 2026-11-22：全量角色与多时装染色同步

本轮核对当前工作区与已保存 dump：全量拥有角色的 `ClientInventoryNotifyMessage` 和 29 字段角色详情已有实现，不能把“只发当前四槽队伍”当成拥有列表的修复。当前四槽由独立的 `Client_SetCharacterItems` 维护；拥有详情包含未上场、未生成 Pawn 的角色。

本轮补齐的是原先固定单条 `FashionDyeDataArray` 的限制。`CharacterData.FashionDyes` 保存时装 ID 到染色 ID 的可选映射，当前 `FashionId` / `DyeId` 先发送，其余已保存时装按 ID 排序发送；同名历史值不覆盖当前 Actor 选择。缺少新字段的旧 JSON 使用空映射，继续发送原有单条时装及有符号 `-1` 默认染色，不迁移数据库、不授予额外时装、不修改运行存档。

依据是 `G:/EbonCore-Dumper/out/sdk/CppSDK_WireMappings/Types.hpp` 中的 `FCharacterItemNetInfo.FashionDyeDataArray` 与 `FCharacterItemFashionDyeData`，以及仓库保存的 [原生字段证据](protocol-update/2026-11-20/character-item-evidence.json)：数组为 uint16 个数，每条为 FName 时装 ID 和 int32 染色 ID。字段注册与 71 段原生字节已在现存离线分析镜像上重验，不使用结构体内存 padding，没有采集新客户端数据。

数据库提交前校验原生 int32 等级/经验范围及外观数据；Send 在构造消息前校验角色身份唯一、有效 slot/serial、染色记录唯一且包含当前选择，避免错误数据进入初始化消息。历史染色与活动 Actor 的值来自同一会话快照，投影不保存或改变业务数据。

`CharacterPageTests` 从保存的原生注册 JSON 读取字段顺序和类型，独立解码完整库存消息，覆盖六个拥有角色但仅一个当前成员、不同等级/经验/突破、多个时装及中文 ID、尾部突破奖励数组、重复初始化、数据库冷重开、旧 JSON 缺省、Actor 外观一致与非法值事务回滚。

```powershell
dotnet build MintServer.sln -c Debug --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --character-page
python tools/verify_character_items.py --image .local/character-page-fix/HTGame.analysis.exe
```

本轮 5 项角色页面场景、全量 C# 回归、73 项 Python 单元、原生字段重验、当前 profile 13 项与默认入口 18 项 TCP/UDP 回环通过；Debug 构建为 0 警告、0 错误。在临时 Rust 源码副本重新导出参考夹具后，C# 原始类型与 22 份对象快照差分通过，布局、协议与 profile 来源检查通过。真实客户端角色列表、外观预览和页面操作仍待复测，服务端独立解码不代表实际页面已验收。

以下为初版修复记录，其功能和验证范围以对应日期为准。

2026-11-22 后续已将角色详情、出生和战斗初值接入统一属性快照，并投影会话当前生命/能量；见 [角色属性](CHARACTER_ATTRIBUTES.md)。下文“战斗值保持构造默认值”是初版范围，已由该后续实现更新；真实页面验收仍未执行。

2026-11-20，继续处理用户已确认的“页面打开，但角色或属性空白”。当前控制器 RPC 133 已初始化角色物品身份，但每个 HTItemNetInfo 的 CharacterNetInfo 数量仍为 0。

保存的原生实现 `0x148687aa0` 先加载 ItemID / UniqueID，随后检查 CharacterNetInfo 数量；数量为 0 时直接返回，不加载角色等级、经验等详情。只发送阵容列表和物品身份不能建立完整的角色页面数据。这个分支是已确认的服务端数据缺口；实际页面症状是否全部由它造成仍需客户端复测。

## 改动与来源

当前 profile 为每个已拥有角色发送一条完整 CharacterItemNetInfo，等级、经验、时装和染色来自同一会话的角色存档。无数据库的测试会话使用现有新角色默认值。角色物品 ID、slot 和 serial 与阵容和当前角色复制保持一致；投影不写入存档。

29 个角色详情字段及四个嵌套结构按已有离线代码的原生注册顺序编码，与保存的 C++ SDK 类型和偏移交叉核对。数组元素的注册记录不计作额外线路字段。详情包含 Double 时间、1 位死亡标志、空技能和装备数组、默认 StolenAbility、时装染色数组以及尾部角色计数器；不写入结构体内存 padding。

尚未持久化的战斗值保持原生构造默认值，包括 SaveSatietyMaxValue=100；空 StolenAbility 保留原生默认的两个字节枚举 15 / 2 和缩放 1。没有用活动 Actor 的临时数值冒充已保存的角色属性，也没有发送未注册的武器物品 NetID。完整成长、技能详情、武器库存和战斗存档仍未实现。

来源见 [协议规格](protocol-update/2026-11-20/character-items.spec.yaml)与 [字段和字节证据](protocol-update/2026-11-20/character-item-evidence.json)。证据使用此前保存的分析镜像，SHA-256 为 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`；本轮未访问运行中客户端或修改安装文件。RPC 编号、生成布局、参考 1.3.10 字节和 PlayerState 初始化顺序保持现有来源。

## 使用与验证

```powershell
dotnet build MintServer.sln -c Debug --no-restore
.\Program\bin\Debug\net10.0\MintServer.exe
```

使用已有工作目录、配置和登录参数启动最新 Debug 输出。若已有服务在运行，先在它的控制台输入 `stop`，再启动新版并重新连接；旧连接不会自动更新。构建不覆盖本机配置、账号或存档。

```powershell
python tools/verify_character_items.py --image .local/character-page-fix/HTGame.analysis.exe
python tools/verify_current_client.py
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build
```

Debug 构建通过，0 警告、0 错误。71 段原生字节和五个结构的字段顺序重验通过；当前 profile 9 项 TCP/UDP 回环完整消费角色详情消息，C# 16 项当前协议检查包含两个不同等级、经验和染色的角色以及多角色存档投影且不改存档。52 项 Python 单元、9 项参考 C#、22 份 Rust/C# 对象快照差分、16 项参考 TCP/UDP 回环以及布局、向量、协议、profile 来源检查通过。

以上证明服务端已补齐并正确编码这部分详情；真实客户端角色页面、计算属性显示和所有页面操作仍待复测。原生字段来源重验和独立解码回归不等同于客户端验收。

修改前基线保存在 `.local/character-page-fix/continuation-20261120/baseline/`。没有创建提交或推送，没有停止用户服务或改写运行数据。
