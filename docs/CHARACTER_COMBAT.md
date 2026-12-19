# 角色操作与战斗状态（2026-11-21）

## 2026-12-13 技能等级、消耗与效果

`MintServerPlayerService.AbilityLevel` 按来源 Pawn 和技能名读取已授予的 `GameplayAbilitySpec.level`。带曲线的冷却按此等级求值。`DT_SkillDamageData` 中带等级数组的执行器按 `GAName` 查找来源技能，将第一级映射到数组第一项，保留显式零值。缺少来源技能或等级越界时拒绝应用该效果。持续效果保存应用时解析出的倍率。技能和觉醒升级仍通过已提交的 FastArray 刷新等级。该映射由表结构和现有一级值推断，待原版逐级数值核对。

同一资源的多笔消耗汇总后检查。带标签却缺少冷却、消耗金额未解析或资源不足时拒绝激活。薄荷 QTE 的 `HTAbilityHeterochromeCost` 子对象只有空字段，暂不按零费用放行。效果恢复的体力和已知上限的能量进行限幅。伤害执行中 `UnbalValue` 写入目标。服务端演练的命中和伤害规则仍独立，完整原版伤害与特效尚未验收。

## 服务端战斗演练

在当前协议的配置中设置 `"CombatPracticeEnabled": true`（默认关闭）。玩家接管角色后，管理员在服务端控制台用 `/players` 查 UID，再用 `/combat start @UID` 开始、`/combat status @UID` 查看、`/combat stop @UID` 结束。系统在角色面前 240 cm 放置一个会反击的逻辑对手，控制台显示其位置和血量。对手和飞行体只存在于本会话服务端，客户端不会生成对应模型或特效。

- **命中**：接管后的已知技能激活安排服务端前摇，按已接受的移动朝向扫掠。检查范围、前后方向、目标球体和已配置的地图障碍。重复的预测键不会安排第二次攻击。取消、换角、传送和倒地会清理相应的待结算攻击。
- **伤害**：攻击力 × 招式倍率 × 增伤 × 暴击 × 防御系数 × 抗性系数。防御系数为 `100 / (100 + max(0, 防御))`；抗性限制在 −100% 至 90%。暴击由服务端掷骰，护盾优先吸收，剩余伤害扣血。属性与伤害数值均由服务端计算，客户端事件不提供伤害或敌方目标。
- **投射物和角色机制**：薄荷普攻命中后累积最多 3 层蓄势，技能释放时消耗，每层增加 20% 演练倍率。Adler 技能提供 4 秒、相当于最大血量 15% 的护盾；终结技在前摇后发射单次碰撞的投射物，按飞行路径连续检查命中或遮挡，到达射程即消失。Adler 的技能和终结技使用当前 JSONL 中唯一的可播放 `Default` 条目；普攻有多个条目且当前未捕获到默认选择器，演练不启用该招式。
- **死亡与复活**：倒地结算一次，清空效果和护盾，结束活动技能并拒绝移动。对手 4 秒后恢复，玩家 3 秒后原地回满血，使用现有 `ClientRestart` 流程重新确认接管；没有增加原版复活 RPC，也不把演练状态保存到账户。

演练使用 MintServer 明确定义的规则，独立于原版 `DamageExecutionCalculation`、冷却表和角色蓝图。碰撞只覆盖已配置的服务端盒体。原版怪物生成、战斗 UI、技能脚本、伤害公式及实机表现仍需当前版本证据与验收。

隔离 Debug 构建通过；完整 C# 回归含 16 组战斗检查。`tools/verify_combat_practice.py` 用独立 UDP 客户端通过 11 项验证，覆盖空闲时结算、血量复制、倒地后拒绝过早确认、原地复活及再次接管。基础 TCP/UDP 回环 18 项、角色动作回环 14 项、Python 单测 66 项通过。重生成的 Rust 差分夹具与固定基线一致；两份由 Rust 哈希表生成的无序解锁列表按元素核对。未运行游戏客户端。

## 这轮修复

1. `ActorChannel` 原先遇到 `HasMappedGuids` 就丢弃整个 Bunch。现在先消费已知 GUID 依赖，再处理其中的 RPC；未知依赖仍拒绝。
2. 接入 `ServerAbilityRPCBatch`（35）、`ServerTryActivateAbilityWithEventData`（50），并保留普通激活（49）。批量数据的 TargetData 含 UniqueId 与 Count 两个字节，Started 为 RepSkip；当前支持空目标数组，不猜测未知目标结构。
3. 接入 `HTPlayerCharacter.ServerChangeCharacter`（188）与 `HTPlayerController.ClientChangeCharacter`（119）。检查物品 Slot/Serial/CharacterID、已拥有角色、当前状态和独立复制布局；创建/复用角色、保存活动选择、隐藏旧角色和武器、更新 PlayerState 与 Controller、发送 ClientRestart，再等待新角色的 possession acknowledgement。
4. 从当前 JSONL 资源读取效果持续时间、周期、堆叠、标签、属性修饰器、技能事件映射和冷却/消耗描述。旧 1.3.10 字节夹具仍保留，不用旧技能数值替代当前缺失资料。

这些是已核对的代码缺口；尚未证明它们是用户实机所有异常的唯一原因。

## 已执行的战斗逻辑

`CombatService` 与角色世界共用接收线程。支持已给定服务端伤害的护盾吸收、血量边界、死亡事件、治疗和重复命中幂等；Instant/Infinite/Timed 效果、周期伤害/治疗、堆叠上限、按来源/目标聚合、到期移除/减层/刷新、标签免疫与技能阻断、属性修饰回收。已解析冷却到期和资源消耗以服务端值检查并提交。

已解析的技能开始/结束效果与活动能力连接；`ServerReceiveGameplayEventToActor`（81）只接受活动预测键下已绑定的施法者自身事件，同一招式中同名事件只执行一次。客户端 EventMagnitude、目标、段号和循环数不能驱动敌方伤害或重复应用效果。压缩 Tag 字典、非空目标数据和复杂 Context 尚未解出。

`Damage` API 接受的是已经由服务端逻辑计算的最终伤害，**并不表示已恢复原版 DamageExecutionCalculation 的伤害公式**。当前测试中的伤害/冷却/消耗数值属于测试夹具，没有写入运行角色配置。

## 仍缺少的原版内容

| 内容 | 当前事实与影响 |
| --- | --- |
| 完整伤害公式 | 当前 GE 调用 `/Script/HTGame.DamageExecutionCalculation`；原版倍率、减伤、属性反应、命中/投射物和 Context 未完全恢复。普通伤害 API 不能替代它。 |
| 薄荷技能冷却 | 已从 `Resources/CurveTables.json` 加载 `CoolDwonCurveTable`。其他缺失曲线不使用猜测时长。 |
| 终结技/闪避消耗 | `DT_GameplayAbilityCostData` 支持已确认的能量和体力消耗。部分特殊消耗类仍缺规则。 |
| 全部 Buff 表现 | 可执行已支持的持续/周期/标签/修饰器；未知自定义计算、GameplayCue、完整 ActiveGameplayEffects 网络复制和角色脚本仍未完成。 |
| Elyms 切换 | 1.5.14 回环已覆盖薄荷与 Elyms 互切。独立布局和实机表现仍需复核。 |
| 其他角色 | 当前实际资源和布局均有依据的角色可通过统一换人入口；已验证薄荷 ↔ Adler 的服务端切换和重新接管。其余需要同样的资源、复制布局和客户端验收。 |

完整请求不能在这些缺口仍存在时宣称完成。没有执行客户端、没有提取新运行进程，也没有修改用户存档补角色。

## 前一轮验证

- Debug 解决方案构建通过，0 警告、0 错误。
- 完整 C# 回归通过；新增 12 组战斗/换人/真实资源解析回归。
- Python 单测 63 项通过；profile 与基线检查通过。
- `verify_character_actions.py` 使用当前 Resources 的薄荷，在独立 socket、临时配置下通过 14 项动作回环检查；覆盖批量攻击。
- `verify_mintserver.py` 保留参考资源，16 项 HTTP/TCP/UDP 生命周期回归通过。
- Rust 的固定 22 份对象快照继续通过；没有重新编译 Rust。
- 真实客户端的普攻动画、技能施放、角色切换及完整战斗均尚未验收。

记录与规格见 `protocol-update/2026-11-21/combat/`，详细原始命令输出保存在 `.local/combat-20261121/`。没有创建提交或推送。
