# 角色养成

## 2026-12-13 角色经验材料和溢出返卡

`DT_ItemConfig` 中有多类 `ConsumableItemData`。按 `ItemType` 区分角色经验卡与装备、弧盘、`MovablePlayer`，不再把其他用途的 `EXP` 加入角色消耗和返还目录。旧版精简补充表仍可读取。当前三档角色材料由 `tools/import_cultivation_packages.py` 和本机构建的物品行交叉核对。

觉醒选择按同一角色的 `EffectID`/`resonance_*` 阶段互斥；已捕获的 `AwakenUnlockQuest` 会检查玩家 `Features` 中的 `quests.completed`、`CompletedQuests`、`finishedQuests` 数组或 `quest:<id>=true` 标记。静态永久 Buff 的属性修改继续进入角色属性快照，执行型 Buff 保留引用并在角色生成或养成刷新时安装到 `CombatService`；带条件、未知执行器或无法解析的效果仍在扣费前拒绝。`AwakenAwards` 中已解析的 `drop_BusinessCard_Characterawaken_*` 会在同一事务发放对应名片，其他掉落保持拒绝。

`CharacterExperienceRules.json` 的 `ReturnOverflowCards` 默认为 `false`。启用后，使用卡片和存量经验升至阶段上限时都按面额从大到小返还整卡。服务端保留不足一张卡的余量，供突破后继续使用。仅对本次实际返卡覆盖的经验按本次材料费比例减免金币，使用存量经验不返金币。此余量和费用策略仍待原版操作核对。返卡沿用背包容量、堆叠和实例序列校验，`ClientCharacterUpgrade` 引用实际加量的实例。入库失败时等级、物品和费用一起回滚。

`--character-cultivation` 校验返卡堆叠、存量经验及失败回滚。`--inspect-dumper Resources` 用本机真实表核对错误材料拒绝、整卡与余量之和、金币和入库身份。

## 2026-11-28 基础养成修复

角色升级和使用存量经验共用等级上限与溢出校验。经验恰好达到阶段上限时正常提交。需要返还经验卡时，保留原等级、经验和库存。

`ServerWorldLevelRPC` 已接入：读取原生 `MsgType:int + ParameterWrapperArray`，按已捕获突破表的最高 `NeedMaxWorldLevel` 限制提升，提交 `WorldLevel`/`MaximumWorldLevel` 后发送 `ClientNotifyWorldLevelChange` 和 `ClientWorldLevelRPC`。

突破奖励 `DiceNormal` 复用普通堆叠入库。现有物品表显示它采用 `HTItem` 和数量槽，归属 `IMPORTANT`，上限 999999999，容器容量 1000。奖励数量与已领取阶段一并提交，容量或堆叠超限时可整理背包后重试。经验卡、突破材料和 `gold` 余额沿用同一背包通知；金币费用写入存档并会在当前会话排入金币栏库存同步，真实客户端 UI 仍待验收。

缺失的觉醒成本或等级字段只影响相应的觉醒入口。角色成长后从提交结果同步场上属性、技能和角色详情，补齐最大生命、能量上限、饱食上限等已有复制字段。基础属性未变的技能升级保留场上战斗值，旧存档中大小写不同的觉醒键可恢复解锁显示。

本轮 Debug 构建零警告、零错误。20 组养成 C# 回归和完整 C# 套件通过，实际资源覆盖 30 个角色、210 个阶段上限，并用临时 SQLite 核对了薄荷的经验卡、金币、突破材料、技能费用和重连。养成 SDK/UDP/SQLite 回环通过 16 项，当前协议回环通过 13 项，基础服务回环通过 18 项。79 项 Python 回归、库存目录生成检查及 Rust/C# 基础类型与 22 份对象快照差分通过。真实客户端养成操作尚未验收。

## 2026-11-22 资源与实现基线

2026-11-22：AES 解包已补齐基础/成长属性、技能成本和经验材料。升级、突破、技能扣费及属性计算已通过真实资源配临时数据库的验证；等级上限溢出返卡、复杂觉醒/共鸣和奖励掉落仍缺执行规则，完整原版养成与真实客户端操作未验收。

## 实现与规划

`CharacterCultivationService` 在世界接收线程处理升级、已有经验再升级、突破、觉醒、技能升级和突破奖励。在候选存档中汇总全部材料与金币，检查门槛并计算属性，通过已有 `PlayerPersistence.Update` 保存后才发布结果。不足、锁定、未知物品、非法字段、溢出或数据库版本冲突不扣费、不发布成功。

经验卡通过实际 slot/serial 找到所属背包实例，不采信客户端经验值。原版三种材料读取 `ConsumableItemData.EXP` 和各自 `CostGold`，不是通用 `ItemToolData_Exp`；多种材料的货币成本逐项累加，已有合成夹具保留聚合换算路径。模板成本可跨多个未锁定堆叠；耗尽实例从存档移除，再用既有 SETAMOUNT=8 同步绝对数量 0。普通库存同步独立于邮件启用状态。

突破要求当前等级达到已保存阶段上限，存档 `MaximumWorldLevel` 满足下一阶段 `NeedMaxWorldLevel`。账号等级不代替世界进度。`WorldLevel` 与 `MaximumWorldLevel` 缺省为 0，旧存档不自动授予世界进度；绑定账号后的初始化发送同一存档值。无数据库沙盒和 1.3.10 差分保留既有默认。

技能采用原生 `0x147b68df0` 的来源等级语义：消费 `current <= row.Level < target` 的全部行，累计成本并逐行检查突破、觉醒要求。主动技能初值 1，被动/都市技能初值 0。已达到的目标等级、已领取的突破奖励重复请求不再次保存或发奖。对于没有业务请求 ID 的养成 RPC，世界线程增加短窗口请求签名去重；跨重启的永久幂等仍依赖已保存等级、觉醒选择和奖励领取记录。

Unreal 名称按不区分大小写处理：突破包前缀、经验行、技能、效果与材料身份保持同一名称语义。已有技能键仅改变大小写时读取保存等级，升级后写回目录的规范名称；同名大小写重复记录在提交前拒绝，避免重置等级或重复扣费。解包与 dump 的 Edgar/Shinku 行以及部分 ModifyPackID 正是此类差异。

觉醒选择本角色表内 EffectID，保存已解锁效果和数量。支持已解析的技能等级增量、阶段互斥共鸣、任务 Feature 前置、永久静态属性以及执行型 Buff 引用。缺原生执行器、复杂条件或掉落证据时拒绝相应解锁，不以空效果代替。已解析的觉醒名片掉落与觉醒选择在同一事务提交。

持久字段仍在玩家 JSON 内，没有新增 SQL 表。`SkillLevels` 保存基础等级，详情与 GAS 另加觉醒增量，重连不重复叠加。FastArray 使用稳定物品 ID 和递增 ArrayReplicationKey。统一属性快照包含觉醒修改，重算保留当前血量比例、能量、临时效果及冷却；不会因养成复活死亡角色。

详情补齐 `SkillLevelData`、`AwakenEffectDataLists`、`PassiveSkillData`、`CityAbilityLevelData` 和已领取突破阶段。RPC 参数各自带存在位，嵌套结构按原生注册顺序编码，bool 为一位，无内存 padding。Send 只投影已提交值。

## 来源与缺口

安装 HTGame.exe SHA-256 已核对为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。反汇编使用已有离线镜像，SHA-256 为 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`。没有启动客户端、注入、修改安装文件、提升权限或读取新的进程内存。

[protocol.spec.json](protocol-update/2026-11-22/character-cultivation/protocol.spec.json) 保存 10 个 RPC 的同构建 FieldNetIndex/checksum、参数和四个嵌套结构，记录 59 个原生字节区域。静态注册次序不代替 RPC 编号。

从成功采集 `injected_20261121_212921_27912/resources/res_1` 补入 33 张缺失养成表：逐字节复制正文，追加本机 manifest，保留来源、SHA-256 和 unresolved。原有正文未覆盖，导入前索引在 `.local/character-growth-20261122/resource-index-before-import/`。客户端正文不进入版本控制。

后续在 Dumper 找到四份同一密钥的成功结果，本轮使用 `G:\EbonCore-Dumper\out\aes-final-verified-20261122\aes_key.txt`。只读挂载 `HT/Content` 下的基础包与 `PatchPaks`，按照更新包优先级加载。仅基础包的技能表为空、基础包仅 21 份；正确挂载更新包后分别恢复 33 个角色和 29 份，避免把旧资产当当前数据。CUE4Parse 仅在 `.local/character-growth-20261122/reader` 的离线工具中使用；服务端仍只依赖框架。

字段映射来自已有 `injected_20261122_165347_20368/types.jsonl` 的反射字段、容器内层类型和枚举，排除 transient/editor-only/skip-serialization 字段。导出数据通过 `tools/import_cultivation_packages.py` 生成本机 `Resources/CharacterCultivationResources.json`，包含模块指纹、包路径、导出文件 SHA-256 与行数。它只在加载时补齐缺失或 unresolved 字段；已解析字段不一致、构建指纹不符或非法来源使加载失败。原始 dump 正文保留不动。

| 输入 | 当前结果 |
| --- | --- |
| DT_CharacterUpgradeDataTable | 已导入，80 个经验需求行 |
| DT_CharacterBreakthroughDataTable | 已导入，182 行阶段、材料、金币及奖励；成本为逗号分隔的 ItemID:Amount，空字符串/None/0 为空成本 |
| 角色觉醒表 | 已导入，保留技能、Buff、任务与奖励引用 |
| DT_CharacterAbilityConfig | 更新包 33 个角色的主动、被动及都市技能 Map 已解析，恢复成本与逐级门槛 |
| DT_PlayerPackData | 更新包 29 份完整基础属性包 |
| DT_PlayerModifyPackData | 更新包 2236 份等级与突破修改包，保留运算与 SortKey |
| ConsumableItemData 经验材料 | 1000/5000/20000 经验，分别消耗 gold:250/1250/5000 |
| 经验行索引 | `0x1491590e0` 预览使用 current level + 1 行并逐级减去 NeedExp，保存剩余经验 |
| 等级上限溢出返还 | 见上方 1.5.14 返卡逻辑，旧资料缺规则时保留拒绝路径 |
| 技能伤害曲线与角色专属觉醒 | 仍需相应资源与 native/Blueprint 执行验证 |

可选 `CharacterExperienceRules.json` 字段为 `ModuleSha256`、`Source`、`UsesTargetLevelRow`、`CurrencyId`、`CurrencyNumerator`、`CurrencyDenominator`、`RetainOverflow`。本轮本机文件使用已核验的目标行规则，实际材料费用从材料数据读取。若 `RetainOverflow=false` 且缺少 `ReturnOverflowCards=true`，非零溢出在扣费前终止。合成测试的保留经验政策不是原版溢出规则。新增 [economy.spec.json](protocol-update/2026-11-22/character-cultivation/economy.spec.json) 保存经验预览与材料费用两个原生区域的指纹及三种材料数值。

早先两个 AES 文件失败的问题已由后续成功密钥解决。早期 216 个觉醒效果中仅 6 个具备完整静态规则，已用真实资源验证 1046/Effect1 的觉醒、材料扣除和重连。剩余工作是原版返卡细节验收、复杂觉醒和共鸣选择、任务条件、觉醒奖励掉落及技能伤害曲线/原生执行器，再进行真实客户端操作验收。当前缺执行器的效果仍在扣费前终止，不用空效果替代。

## 验证

隔离产物位于 `.local/character-growth-20261122/artifacts/`，测试只操作临时数据库及自己创建的进程，未停止其他服务或改用户配置、玩家存档。

```powershell
dotnet build MintServer.sln -c Debug --artifacts-path .local/character-growth-20261122/artifacts
dotnet .local/character-growth-20261122/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --character-cultivation
python tools/verify_character_cultivation.py --image .local/map-records-20261122/HTGame.analysis.exe
python tools/generate_nte_profile.py --check
python -m unittest discover -s tests -p "test_character_cultivation_profile.py" -v
```

12 组 C# 养成回归通过：多级经验与突破后经验使用、重连、材料拒绝与溢出、逐级技能成本、被动和觉醒加成、奖励重复领取、数据库冲突、非法线路、Actor/GAS/库存一致、跨堆叠扣费及数量归零、世界等级投影、中间觉醒奖励缺失拒绝。4 项 Python 来源/schema 回归、完整 Python 73 项、59 个原生区域重验通过。养成专用 13 项 SDK/UDP/SQLite 检查覆盖升级、突破、技能、觉醒、奖励、完整非空数组解码及重启；当前 profile 13 项和基础服务 18 项独立 TCP/UDP 回环通过。Rust 在临时源码副本重新导出，primitive 与 22 份对象快照一致，两份无序解锁数组按元素比较。这些验证不能代替当前缺数据客户端的完整养成验收。

AES 补齐后产物位于 `.local/cultivation-aes-20261122/artifacts/`。17 组养成 C# 回归、完整 C# 回归和 79 项 Python 回归通过；完整 Debug 构建零警告、零错误。实际 `Resources` 覆盖 30 个角色、210 个突破阶段上限的属性计算，配临时 SQLite 验证薄荷低级经验卡使等级 1→3、剩余 250 经验、扣 250 金币，HP/攻击/防御为 1160/83/70；验证突破扣除 25000/50000 金币及真实材料、主动技能成本与门槛、一次性奖励和数据库重连。独立养成 SDK/UDP/SQLite 回环 14 项、当前 profile 回环 13 项通过；59 个既有原生区域、两个新增经验/费用区域及 Rust/C# primitive+22 份快照差分通过。上述结果均为离线或命令行验证，未运行真实客户端养成操作。

```powershell
python tools/import_cultivation_packages.py --source .local/character-growth-20261122 --resources Resources --output Resources/CharacterCultivationResources.json --image "C:\Program Files\Neverness To Everness\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe"
dotnet .local/cultivation-aes-20261122/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --inspect-dumper Resources
```
