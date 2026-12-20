# 1.6.5 新玩法 RPC 与复制声明补录

## 来源和绑定规则

本记录针对 `HTGame.exe` SHA-256 `6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3`、`NetworkVersion=665400085`。采用本轮较新的同构建 dump：`G:\EbonCore-Dumper\out\reflection\injected_20261219_205219_31136` 与 `G:\EbonCore-Dumper\out\sdk\CppSDK`。Dumper 的完整性位、同构建 capture 与 runtime mapping 均通过生成器校验；`packet_verified=false` 仍保留，说明本项没有把类型/缓存证据冒称为已完成的真实客户端逐包验收。

`docs/protocol-update/2026-12-19/gameplay-rpc-evidence.json` 保存了用户所列的 **71 个 RPC 声明**、24 个复制类的全部反射成员及属性元数据，并逐项抄录了 `Parameters.hpp` 参数类型、偏移、大小和入参/const-ref 标志。另包含一个同构建 `HTPlayerState.ServerExitGameplay` 锚点，以及 6 个本轮 dump 额外发现、但不属于这 71 项目标的声明；额外项保持独立，不隐式加入目标接口。

新增 71 项里，**41 项**具有相同 owner 的 `Network.hpp` `RuntimeFieldIndices`，并逐字节通过 `runtime_mapping.json` 缓存记录交叉验证；helper 锚点另提供 1 项。对应缓存有证据的 profile 项已去重后写入生成文件，与 119 项基线合并；目前生成 164 个唯一 RPC 绑定，继承函数以活动角色布局作为发送目标，避免重复 enum 键。剩余 30 项的 runtime `FieldNetIndex` 为 null，或没有同 owner 缓存记录。生成器将其保留为声明和完整参数证据，但不拿 `ClassNetFields` 的表位置、`RepIndex`、函数元数据编号或参数偏移代替 RPC 网络索引。`HTPlayerCharacter` 的 12 个新增属性句柄同样来自所记录构建的 4 个既有玩家角色复制布局。

## New character, TPS and ChiiChan dump record

`HTPlayerCharacter` ClassNetCache is now `base=87` with 135 `FieldNetIndex` entries. The five player RepLayouts (`Player_019_Mint`, `Player_020_Haniel`, `player_033_adler`, `player_046_male`, `Player_073_Chiichan`) are each `87 parents / 152 cmds`; the five weapon layouts are each `13 / 19`, including `Weapon_Female073_Player`. `ChiiChanLogicObj` has `base=0` and five cache entries: `CurrentCoin=0`, `LoanedCoin=1`, `LoanCoinMax=2`, `CoinMax=3`, `ClientUpdateStockMarket=4`.

TPS RPC owners and indices are `ClientConfirmTPSVehicleLean=142`, `ServerRequestExitTPSHipFire=203`, `ServerRequestTPSVehicleLean=205`, and `ServerUpdateTPSVehicleAim=213`. The four new character properties are `bTPSVehicleLeanRequested=109`, `ReplicatedTPSVehicleAimAngles=110`, `bTPSAbilityFacing=111`, and `bTPSHipFireFacing=116`, with RepLayout handles `113/114/115/120`. `ServerUpdateTPSVehicleAim` remains fail-closed: the dump confirms its owner/index and `FVector2D` parameter shape, but no packet capture confirms its NetSerialize bytes.

## 战斗属性与 derived 组件布局

`GameplayAttributeSet` 的 198 个属性全部使用原始叶路径 `Parent.BaseValue` / `Parent.CurrentValue`，不保留旧 snake_case 别名叠加。新增 95 项在缺少养成来源值时按 0 初始化；CombatService 仍将运行时 GameplayEffect 变更投影到相应 `CurrentValue`。`Fist` 保留为独立命名项，不据此推断为通用近战类型。

`HTVehicleComponent` 缓存自有区间为 `base=2, own=7`，`maintainDiscountFromCitySkill` 的原始 `FieldNetIndex=2` 可直接核验。因同构建快照缺少该类原始 RepLayout command bytes，handle 3 按 `FieldNetIndex + 1` 推导；`bReplicates` / `bIsActive` handle 1/2 与观测到的 GameExperience/Inventory/CharacterStateManager 父类布局交叉。`HTAchievementComponent` 没有自身 cache，按授权只登记 ActorComponent 继承的 `bReplicates` / `bIsActive` handle 1/2，并保留 `2/3` 计数声明。两个 layout 的 evidence 均标注 `derived`、`packet_verified=false`，不伪造缺失的 command 记录字节。

## PlayerState 缓存、RepLayout 与 Hello 校验

同一快照中 `HTPlayerState` 自有 ClassNetCache 的 `FieldNetIndex` 连续覆盖 `[29, 907)`，即 **878 项**；父类缓存继续记录 `Engine.PlayerState` 的 11 项与 `HottaPlayerState` 的 7 项。`BP_PlayerStateBase_C` 的运行 `RepLayout` 为 **155 parents / 355 commands**。完整缓存条目、原始记录字节、继承关系与布局原始记录保存在 [replication-layout-evidence.json](protocol-update/2026-12-19/replication-layout-evidence.json)，生成 profile 校验这些条数和连续区间；不同概念的 `RepIndex`、RepLayout 句柄和 RPC `FieldNetIndex` 不互相替代。

新增四个 `PlayerState` 字段投影：

| 字段 | RepIndex | RepLayout 句柄 | 类型 |
| --- | ---: | ---: | --- |
| `Engine.PlayerState.Score` | 11 | 17 | `PropertyF32` |
| `HottaPlayerState.CreateRoleUtcTime` | 22 | 28 | `PropertyI64` |
| `HTPlayerState.CurrentSpiritResource` | 29 | 35 | `PropertyI32` |
| `HTPlayerState.CampPlanNames` | 105 | 138 | `PropertyArray<CampPlanNameData>` |

`CampPlanNameData` 的嵌套项在同一 RepLayout 中逐项绑定：`RoomId` 是 handle 1 / `FName`，`PlanIndex` 是 handle 2 / `int32`，`PlanName` 是 handle 3 / `FString`。七个有效 `RoomId` 来自同构建 `DT_RoomDiyData`；三个 `PlanIndex` 槽位来自 `HTRoomDataAsset.CampPlanDefaultNames` 数组长度，三个 `FText` 名称仍保持 `unresolved`，服务端不借用猜测值。用户列出的 22 个 PlayerState RPC 都以同 owner `runtime_mapping.json` 缓存记录及 `Network.hpp` 交叉核对，固定数值见测试和生成文件；本条目中其他未取得精确缓存索引的 RPC 仍不推导绑定。

控制通道 `Hello` 不再丢弃版本字段：会话按选定 profile 的 `NetworkVersion` 比较，匹配才排入 `Challenge`，不匹配则请求关闭连接。默认 `native-current` 预期 `665400085`；明确选择仍使用 0 的 `current` profile 时只接受其自身配置值，不混淆两个 profile。

## 当前实现边界

- `HTPlayerState.ServerSetFormationPersistent`（profile 索引 825）现复用 `CharacterFormationRpcHandler` 与 `PlayerFormationService`：按归属检查后，在既有玩家存档单次候选提交中保存 `Persistent` / `PersistentOrder`，随后重投编队表。`PersistentOrder` 使用服务端当前已持久化的最大顺序加一；移除持久标志时归零。这是服务端本地顺序策略，并非 dump 已证实的官服排序算法。旧 JSON 缺失字段按 `false/0` 读取，不触碰数据库 schema。
- `HTPlayerState.ServerSetCampPlanName`（812）按玩家 State 归属校验，解析 `PlanIndex / InRoomId / InName`，将改名以 `camp.plan_names.165.v1` 在候选存档事务中保存，提交成功后更新 `CampPlanNames` ReplicatedProperty 数组。房间限定为同构建导出的七个 ID，索引限定为 0..2；没有返回未证实的客户端 RPC 回包。
- `HTPlayerState.ServerSetGaitRPC`（827）读取同构建确认的两个枚举字节、`FName Source` 和 `int32 Priority`，调用现有 `CharacterActionService.SetGait` 处理 desired/hold/release hold，并投影已 cache-backed 的 gait 属性和通知。
- `HTPlayerCharacter.ServerRequestTPSVehicleLean`（205）验证当前 pawn 的 controller/possession 后，只有存在服务端持有的活动载具引用、且角色处于驾驶状态时才更新 lean 状态并确认请求；否则返回拒绝。当前服务端没有载具进场/生成及该引用的可信赋值链，因此普通会话会被安全拒绝，不会伪造“载具探身功能已通”。`current_interact_vehicle`、`bTPSVehicleLeanRequested`、`bTPSHipFireFacing` 的 12 个角色句柄按四份既有角色 profile 注册。
- 其他新 Server RPC 已生成枚举/profile 映射（仅存在精确 FieldNetIndex 的项目）并注册 fail-closed 路由：只限频记录为未实现，不读取猜测参数、不回复成功、不修改状态。客户端和 multicast RPC 只记录接口，不宣称服务端可发送。
- 24 个新 actor/component 类型保存完整 `Types.hpp` 成员、大小和 RepIndex 验证标志，供后续独立加构造/投影器。多数类仍没有本会话可用的原始 `FRepLayout` 或网络缓存证据；Vehicle/Achievement 的两项布局只作有限 derived handle 登记，不认作原始包字节或完成布局序列化。

## 可复现检查

```powershell
python tools/nte_165_gameplay.py --check
python tools/generate_nte_165_replication.py --check
python tools/generate_nte_165_profile.py --check
python -m unittest tests.test_165_gameplay_evidence -v
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --formations
```

以上验证的是同构建 dump 的声明、网络字段缓存证据、代码生成及本地合成测试。**命令行构建和回环不代表真实客户端实机验收。**掩体、摆荡、电精灵、TPS 瞄准/退出、游戏试用与活动退场、营地命名、装备 RPC、画作、追击波次、房内 NPC、世界机关和新增 actor 仍缺专属业务状态、信任/归属验证、回包/NetSerialize 或 actor 复制创建链；在这些证据补齐前不会将对应路由报告为功能完成。


Supplemental capture recheck: [latest dump cross-check](protocol-update/2026-12-19/latest-gameplay-dump-crosscheck.md).
