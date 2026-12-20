# 当前客户端适配（2026-11-15）

本页记录最初的 Adler 适配证据。后续源码已默认薄荷 `Player_019_Mint`，当前生成结果为 18 个投影、180 个字段和 17 个 RPC；库存初始化另增加控制器通知 133。PlayerState 包头与严格加载等待修正分别见 [包头记录](LOADING_100_PLAYERSTATE.md)、[库存身份](LOADING_INVENTORY_IDENTITY.md)。以下历史数量与验证命令保留其当时范围。

目标模块 SHA-256：`64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。当前构建的启动链适配已接入原项目，可使用 `--player-character player_033_adler` 启动；真实客户端接受情况仍待验收。没有改动已安装客户端、重新采集或注入。

## 2026-12-19 晚间同构建增量

较新的同构建 reflection capture（`injected_20261219_205219_31136`）增加 RPC/类声明的运行时缓存记录。71 个目标 RPC 声明和 24 个新增 replicated actor/component 成员另保存在 [完整参数与缓存补录](NEW_GAMEPLAY_RPC_165.md)。41 个目标项可按 `Network.hpp` + 24-byte owner cache record 直接绑定，另有 1 个 `ServerExitGameplay` 同构建锚点；剩余 30 项不具备直接 RPC `FieldNetIndex`，不会借用 ClassNetFields 位置。这里仍不是数据包抓包证据，profile `packet_verified` 继续为 `false`。

### 2026-12-19 战斗属性与世界复制表补齐

`replication-layout-evidence.json` 固定了该构建的 24 个 ClassNetCache 和 25 个 RepLayout 元数据项（23 个原始记录、2 个明确标注的 derived 布局）。`GameplayAttributeSet` 为 `198/397`，ClassNetCache 的 `FieldNetIndex` 范围为 0–197；完整展开 396 个 `BaseValue`/`CurrentValue` 浮点叶子，并与 `client/one`、`client/two` 中各 103 个属性对照，确认新增 95 个属性。Profile 中 198 项统一使用原始叶路径 `Parent.BaseValue` / `Parent.CurrentValue`，不再并入旧 snake_case 别名；FieldHandle 共 620 项。缺少养成来源值的新属性按 0 初始化，运行时 GameplayEffect 仍更新 `CurrentValue`。

另固定 `HTAbilitySystemComponent` (`65/21` cache、`37/108` layout)、`AbilitySystemComponent` (`3/48` cache)、`HTPlayerAttributeSet` (`7/1` cache、`8/10` layout)、`GameExperienceComponent` (`2/1` cache、`3/4` layout)、`HTGameState` (`18/23` cache) 与 `BP_GameStateBase_C` (`39/158` layout)。UGC 赛车字段的缓存索引为 28、31、33，对应 RepLayout handle 为 36、50、54。`DamageTriggerActor` 的三项属性、`HTAbilitySpawnActor` 的四项属性和 `DamageActor_OneiroiSkill_Traction_C` 的 `19/40` layout 也已纳入生成证据；复杂结构字段当前只记录可复核 handle，不宣称已实现其序列化器。

`MulticastShowBuffReactionText` 的索引 72 来自 `HTAbilityCharacter` ClassNetCache，profile 将 RPC 投影到 `HTPlayerCharacter` actor layout；`NetMulticast_NotifyOracleStoneOpen` 索引 16 是可靠 multicast。`HTVehicleComponent.maintainDiscountFromCitySkill` 的 ClassNetCache `FieldNetIndex=2` 有原始缓存记录，其 handle 3 是依据 `FieldNetIndex + 1` 推导，并与已观测的 `GameExperienceComponent`、`HTInventoryComponent`、`HTCharacterStateManagerComponent` 中 `ActorComponent` 继承 handle 1/2 交叉核对。`HTAchievementComponent` 没有自身 cache，只登记继承的 `bReplicates`/`bIsActive` handle 1/2。两项布局计数分别为 `3/4`、`2/3`；profile 与证据均将其标为 derived、`packet_verified=false`，未伪造原始 command bytes。后续 capture `injected_20261219_223735_33764` 标记 `sdk_validated_subset=false`，且没有 `runtime_mapping.json`，没有将其作为布局证据。完整映射与回环仍不代表真实客户端逐包验收。

## 采集覆盖和字段绑定

用户新补采：`G:/EbonCore-Dumper/out/reflection/network_layouts_20261115_004927/network_snapshot_1`。离线重新核对 Owner、Parents、Cmds、内层 FProperty 和原始内存，确认 21 个完整布局、1,522 个非 Return 句柄。

| 对象 | Parents / Cmds |
| --- | --- |
| BP_PlayerStateBase_C | 152 / 343 |
| player_046_male_C、player_033_adler_C、Player_019_Mint_C、Player_020_Haniel_C | 各 83 / 143 |
| HTAbilitySystemComponent | 37 / 108 |
| BP_GameStateBase_C | 36 / 119 |
| WorldDataLayers | 15 / 29 |

新采集缓存只有 3 类，因此使用同构建旧快照中经原始内存重验的缓存补充 RPC 边界；共享字段索引和 checksum 交叉核对。空蓝图缓存保留实际继承边界，未将未知边界换成旧版值。场景全局反射的 12 个动态蓝图错误不视为全局成功，当前结论限于逐记录验证通过的网络布局。

实现生成 18 个独立投影、172 个精确字段绑定、0 个缺失字段绑定；包含四个角色和四个武器各自的类路径。嵌套 GameplayAbilitySpec 使用独立 scope 13；其内部句柄与父数组句柄、自定义字段索引分开保存。ActivatableAbilities 的字段网络索引为 7，Items 的复制句柄为 8，二者不互换。

| 重要变化 | 当前实现 |
| --- | --- |
| Character ServerReady / Fashion / Dye / Appearance / SavedPlayerState | 94 / 95 / 96 / 97 / 104 |
| PlayerState Avatar.ID | 129；旧 131 是背景 ID，不能沿用 |
| PlayTimeSeconds、PlayerWorldTimeSecondsDelta、SatietyChangeTime | Double，8 字节 |
| GameState 时间 | Int64，8 字节 |
| AbilitySpec.SourceObject | WeakObject，经 PackageMap 的对象 GUID 路径 |
| PlayerState / Character / ASC / GameState / WorldDataLayers / StateManager / Weapon 缓存 end | 882 / 213 / 86 / 38 / 16 / 7 / 13 |

对应来源：[扩展布局证据](protocol-update/2026-11-15/out/expanded-layout-evidence.json)、[新 SDK 导入](protocol-update/2026-11-15/out/cpp-sdk-layout-evidence.json)。新增 `tools/nte_expanded_layouts.py` 能针对原始保存文件重复生成/检查这些绑定，输入目录只读。

## 复杂编码修正

Confirmed by offline native analysis，离线代码副本 SHA-256 为 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`；原始机器码、地址和 SHA-256 保存于 [复杂编码证据](protocol-update/2026-11-15/out/custom-wire-evidence.json)。

- NativeBool 写 1 位；Double 写 8 字节；Class/WeakObject 走同一 PackageMap 对象序列化路径。
- Inventory RPC：参数 presence、UInt16 数量、各项 FName 与两个 UInt32，结构无自定义 NetSerialize。
- Quest 初始化：空数组、四个空 FName presence 位，末尾新增的 false bFromGM 只有值位；没有多加一个 presence 位。
- Hotta 属性容器：2 位 flags=0、UInt32 bUseCharacterForNetID=0、Owner GUID，再写 Int32 属性数量和每项 Name / 字节数组 / UInt32 压缩标志。旧实现少写了一位路由标志。
- DataLayer 初始化的当前枚举 `SetActiveDataLayers=43`，字段保持 ParameterWrappers / ReadParameterIndex / Type 的反射顺序。
- 空 GameplayTagContainer 写一个 true 位。UniqueID flags=0 + FString 是当前解码器的默认类型路径，依赖默认在线子系统类型可解析，尚未以真实客户端验收。
- FastArray 首次同步显式写 **false** 的 bSupportsFastArrayDelta，选择当前已还原的 classic 路径；原实现的 true 会请求 delta 结构模式。后接 4 个 Int32 头、item ID、一个被普通接收路径忽略的校验位和嵌套字段句柄。未脏变的完整快照仍保留头部，不能只发送模式位后结束。
  - **2026-12-19 实机修正（1.6.5）**：上述 `false` 假设经 1.6.5 实机 `F10` 快照（`injected_20261219_174303_9872`）与 `sub_1450A6270` 反编译证实相反。写 `false` 会使 `DeltaFlags=3` 并落入非 delta 原始结构读取路径（无校验位、无属性句柄），导致薄荷 `ActivatableAbilities` 被错位解析为 2 条 `Ability=None` 废项；官服全部角色均为 `DeltaFlags=7`。1.6.5 profile 已改为 `FastArraySerializer<GameplayAbilitySpec>`（写 `true`，走 `sub_1450A9060` delta-struct 路径），历史 `1.5.x` 冻结快照保留原样。

FastArray 支持本次新建角色的初次同步、普通网络连接；没有宣称支持已处于 delta 模式的旧容器、InternalAck/replay、非空动态标签或任意技能更新/删除。原 1.3.10 路径保留其来源字节，不用当前分支改变参考差分。

原生 RPC 编码上界为 FieldsBase + Num + 1。GameSDK 扩展登录 18 字段、版本通知可选尾字段以及 Travel 的 14 字段保持此前独立 profile 实现。

**后续版本证据修正：** 同哈希客户端的 Local NetworkVersion 已由双读缓存确认是 `1039291632`（`0x3DF254F0`）。SDK 初始化安装返回 0 委托的静态事实仍成立，但 getter 会先返回已初始化缓存，故不能据此认定实机本地版本为 0。当前服务端 profile 仍发送 0；服务端版本、包往返及两者兼容性未验证。此次只记录新证据，不替换运行值；详见 [版本确认记录](NETWORK_VERSION_EVIDENCE.md)。

## 使用与范围

```powershell
.\Program\bin\Debug\net10.0\MintServer.exe --check-profile
.\Program\bin\Debug\net10.0\MintServer.exe --player-character player_033_adler
```

检查模式返回 0 表示本次启动链需要的 codec 已具备，列出已观测角色类，不打开端口或改配置。正常启动还会检查所选角色和武器的实际类路径；Adler 与现有资源目录匹配并通过完整回环。其他已采集类需使用对应资源配置，不能将 Mint 原参考武器自动冒充为补采的 Mint_2。默认 Player_039_Fadia 未包含在本轮四个角色内，因此不会被当作已支持角色。

16 个关注 RPC 已按当前编号分发与投影；世界、角色、属性、技能、武器、库存、接管、初始化、心跳与改名均走所属 profile。已有行为范围内没有新增持久化、完整战斗、多人共享世界或任务推进。

## 复核与验证

```powershell
python tools/nte_expanded_layouts.py --check
python tools/generate_nte_profile.py --check
python tools/verify_nte_current_evidence.py --image .local/current-client-adaptation/native/HTGame.analysis.exe --capture G:/EbonCore-Dumper/out/reflection/focused_live_f10_32768_20261114_231312/network_snapshot_1
python -m unittest discover -s tests -p "test_*.py" -v
dotnet build MintServer.sln -c Debug --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build
python tools/verify_mintserver.py
python tools/verify_current_client.py
```

本轮最终验证：Debug 构建通过（0 警告、0 错误）；48 项 Python 回归、9 项参考 C# 与 14 项当前 C# 通过；基础位流和 22 份 Rust/C# 对象快照差分一致；旧版 16 项及当前 8 项 TCP/UDP 回归通过。当前 profile 检查退出 0，未创建配置和端口。原始证据复核覆盖 43 段 native 字节以及旧来源 34 条缓存/命令记录；新 21 个布局和 172 个投影字段由 nte_expanded_layouts 完整重验。

`verify_current_client.py` 使用独立 Python 位流解码器、临时配置与端口，检查当前 RPC/句柄/时间宽度、classic 技能数组、两位 Hotta 标志、任务新增 bool、角色接管和关服。回环、代码字节重验和客户端验收为不同证据。

回滚基线及 SHA-256 位于 `.local/current-layout-adaptation/baseline/`。只恢复本轮实际修改并核对后续用户变化，不批量删除分析目录或用户配置。没有提交或推送。


### 2026-12-19 角色与 TPS 增量

最新同构建 SDK 还固定了 `HTPlayerCharacter` 的 `base=87`、135 条 `FieldNetIndex`，以及五个玩家角色 `87/152` 和五把武器 `13/19` 的 RepLayout，新增 `Player_073_Chiichan` / `Weapon_Female073_Player`。`ChiiChanLogicObj` 的五项缓存索引为 `CurrentCoin=0`、`LoanedCoin=1`、`LoanCoinMax=2`、`CoinMax=3`、`ClientUpdateStockMarket=4`。TPS aim RPC 仍保留声明证据，但因缺少 `FVector2D` NetSerialize 数据包证据继续 fail-closed。
