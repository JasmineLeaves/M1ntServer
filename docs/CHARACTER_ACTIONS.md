# 角色状态与能力动作链

后续批量激活、换人、战斗状态以及当前剩余缺口已更新到 [角色战斗状态](CHARACTER_COMBAT.md)。本文件保留首轮动作链的范围说明；服务端合成测试始终不能代替实机验收。

## 已实现范围

当前 1.5.6 profile 根据保存的同构建 FieldNetIndex，接入 `StateManagerComponent` 和 `AbilitySystemComponent` 的请求分发。`CharacterActionService` 随 UDP 会话创建，持有角色状态、活动能力、输入状态、动作段和预测键；只有接收线程通过 Recv 处理器修改这些数据。

| 请求 | 服务端处理 |
| --- | --- |
| `SendEnterStateRequestToServer` / `SendBreakStateRequestToServer` | 状态进入/退出、时间顺序检查；已预测成功不重复回显，失败进入请求通过 break 回滚 |
| `ServerTryActivateAbility` / `ServerTryActivateAbilityWithEventData` | 校验已接管角色、组件归属、已授予的主动能力和预测键；事件激活成功时返回 `ClientActivateAbilitySucceedWithEventData`（19），普通激活返回 `ClientActivateAbilitySucceed`（18） |
| `HTServerTryActivateAbilityWithData` | 校验目标、段名、方向、位置、播放速率和时间；支持数据先于激活到达 |
| `ServerTriggerAbilityNextSection` | 只更新活动能力中资源已定义的段，拒绝过期时间和未知段名 |
| `ServerSetInputPressed` / `ServerSetInputReleased` | 更新活动能力输入状态 |
| `ServerSetReplicatedEvent` / `ServerSetReplicatedEventWithPayload` | 以原始预测键关联输入/取消事件，验证载荷后再更新 |
| `ServerEndAbility` / `ServerCancelAbility` | 仅结束匹配预测键的活动实例；旧结束包不能结束后续施放 |
| `ServerCurrentMontage*` / `ServerMontage_*` / `ServerMulticastMontage` / `ServerStopAnimMontage` | 校验归属并更新活动能力当前蒙太奇段，避免客户端动画同步 RPC 触发未处理丢弃 |
| `ServerSetReplicatedTargetData` / `Cancelled`、`ServerTriggerRootMotionNotifyArgs`、`ServerAbilityFunction_HybridMode` / `ServerAbilityFunction`、`ServerFinishAutoFire` | 按 1.5.14 二进制/反射布局解码（含 `FSkillRootMotionForRepParam::NetSerialize` `0x793d380` 与 `FParameterWrapperArray::NetSerialize` `0x6bdc980`）并做归属与数值边界校验 |
| `ServerSetCurrentWeaponHoldState` / `ServerCheckEquipWeapon` / `ServerOnSkillEffectEnd` / `Server*GameEffectsWithClass*` | 在 `HTPlayerCharacter` 上更新并复制 `WeaponHoldState`（1.6.5 为 3 位 `EWeaponHoldStateType`，`HoldWeapon_Max = 5`，取值 `0..4`，handle 57；1.5.14 为 2 位）；`AbilitySystemComponent` 出生时同步 `SpawnedAttributes`（handle 15）指向角色 `AttributeSet` |
| `HTPlayerState.ServerSetGaitRPC` (827) → `NetMulticastSetGaitRPC` (493) | 1.6.5 冲刺/步态请求与确认：依据 `replication-layout-evidence.json` 绑定 `PlayerState` 的 `Gait`（handle 149，3 位 `HTConstGait`）、`DesiredGait`（handle 150，3 位 `HTConstGait`），处理 `Desired`/`Hold`/`ReleaseHold`（含优先级与后到顺序覆盖），校验归属并拒绝非法枚举或尾随位后回发 `NetMulticastSetGaitRPC(Gait, DesiredGait)` |

`MintServerConfiguration.InfiniteStamina` 默认值为 `true`（兼容旧配置文件缺省值），在非参考 profile 下：
- `CombatService` 跳过 `Strength` 消耗检查与扣除，`SetBase(..., "Strength", ...)` 与 `Tick()` 均保持体力满值（`100`）；即使服务端数值不变，也每 250 ms 重发一次 `strength_current`，纠正客户端本地预测扣减造成的技能/冲刺误判。设为 `false` 时保留原有扣费与 2.0 秒延迟恢复逻辑。
- 接受的移动包从 `MovementMode=3`（Falling）回到 `MovementMode=1`（Walking）时，服务端执行一次落地恢复：清理 `Falling/Flying/Jumping/Gliding/GlideLaunch/Surmount` 与残留 `UseAbilities`，向客户端补发 `ClientCancelAbility` 和 `SendBreakStateRequestToClient`，并把 gait/desired gait 恢复为 Running，避免空中攻击漏掉结束包后永久锁住技能栏和冲刺。
- 1.6.5 `BP_PlayerStateBase` 初始化并复制 `StrengthMax`（handle 64，`100F`）与 `StrengthConsumeReduceParam`（handles 66..69：`DodgeConsumeCoe`、`GlideConsumeCoe`、`SwimingConsumeCoe`、`VinesConsumeCoe`；依据 1.5.x 离线反汇编 `0x1483191a0` / `0x148327ed4` 消耗乘数为 `1 + clamp(coe, -0.9, 20.0)`，默认无限体力时置 `-0.9F`，否则置 `0F`）。

普攻、闪避、技能、终结技优先按 `AbilityTags` 前缀（含 `Ability.Skill.*`、`Ability.GSkill`、`Ability.JumpSkill`）分类，并在标签未覆盖时按 `ESkillInputIDType`（含 `InputID_GSkill = 35`、`InputID_JumpSkill = 41`）回退；默认段优先从 `HTMontageSelect_Default.PlayMontageName` 中按主段规则确定性选取，无选择器时从 `MontageToPlays` 确定性回退。被动能力（`InputID == 255`）仍不通过主动激活接口放行。

同一活动能力和预测键的重复激活只重复确认；已结束键拒绝重放。服务维护有界历史和正 int16 键回绕顺序。当 `ServerEndAbility` 的 `ActivationInfo.PredictionKey` 为空时回退至显式结束键；当同句柄收到严格更新的有效客户端预测键且满足所有释放条件时，会先清理未收到结束包的旧活动实例以避免槽位永久死锁。未消费的 HT 动作数据最多暂存 5 秒，这是服务端暂存窗口，不是技能冷却。状态退出 `UseAbilities` 清理该会话中的活动能力。

当前非参考 profile 下，`HTPlayerCharacter` 依据官方服实机内存快照以服务端 `Role = ROLE_Authority (3)`、`RemoteRole = ROLE_AutonomousProxy (2)` 复制（UE 客户端接收交换后为 `Role = AutonomousProxy`、`RemoteRole = Authority`），1.3.10 参考 profile 保持原有夹具不变。`CombatService.Tick()` 补充耐力（`Strength`）有界恢复（受 `State.Property.ZeroPauseRecoverStrength` 暂停标签约束），避免多次闪避后耐力耗尽无法恢复。

## 实现边界

- 这是客户端预测动作的服务端生命周期，不包含原生 Blueprint 执行器。完整伤害、碰撞、Buff、投射物和角色专属逻辑仍未实现。
- 当前资源缺少完整冷却曲线和继承的消耗默认值，服务端不以猜测数值扣费或宣称完成冷却还原。
- 状态管理维护会话内标志，不代表已移植所有原生状态子类、状态关系表或物理逻辑。客户端不能自行置入 `Dead`、`HitStun`；存活与模态状态阻止无效激活。
- 已按 1.5.14（`0x6bdc980` / `0x6bdc2f0`）与 1.5.6（`0x146bdc7c0` / `0x146bdc130`）二进制反汇编修正 `FParameterWrapperArray::NetSerialize` 线缆格式（32 位元素计数 + `FParameterWrapper::NetSerialize` 元素流，不序列化 `ReadParameterIndex`），`SendEnterStateRequestToServer`（含 `UseAbilities = 12`）与 `EnterLevelTransfer` 均支持空与非空 `ParameterWrappers`；`VarList` 支持空值、布尔、整数、浮点、字符串、对象引用、向量/旋转参数，`NetId`、`Transform`、`Text` 仍拒绝。`HTServerTryActivateAbilityWithData` 遵循原生 `0x14790ee40` 速率钳制（超出 `[0.42, 1.3]` 归 `1.0`）并允许客户端局部未跟踪 `SelectedActor` 置空；压缩 `GameplayTag` 字典与非空 `TargetData` 仍待字典/具体结构证据。
- 网络请求不改变动作数据中的坐标为玩家实际位置，不持久化活动能力、预测键或输入状态。
- `StateFlagBits` 原生复制条件为 simulated-only。当前单会话世界通过拥有者的状态 RPC 同步，不把该数组当成无条件拥有者属性发送。

协议声明、结构、数值来源和未解决项见 [规格](protocol-update/2026-11-21/character-actions/protocol.spec.json)与[证据清单](protocol-update/2026-11-21/character-actions/evidence-inventory.md)。本次只读取已有 SDK、反射缓存和离线分析副本，未运行、修改或注入游戏客户端。

## 验证

```powershell
dotnet build MintServer.sln -c Debug --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --character-actions
python -m unittest discover -s tests -p "test_character_actions.py" -v
python tools/verify_character_actions.py
```

定向 C# 测试覆盖独立位流夹具、完整生命周期、身份隔离、键回绕、重复请求、旧结束包、每个截断位置、未知句柄及段名。Python profile 测试校验来源、方向和 Owner；UDP 回环通过真实 socket 验证组件投递、确认/拒绝和坏包后的继续使用。测试使用独立端口与临时配置，不读真实客户端密钥或存档。

原 1.3.10 固定夹具保留；当前动作绑定不回填旧 profile。参考角色签名恢复为参考源码中的值，避免当前品牌文本污染 Rust 字节对照。

这些是服务端和合成客户端测试。真实客户端需再验收：连续普攻、闪避打断、短按/长按技能、终结技、状态切换后重新施放，以及断线重进后的动作状态清空。
