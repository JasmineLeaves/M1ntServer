# 角色属性统一计算与投影

2026-11-21 开始，2026-11-22 完成命令行验证。代码已接入统一计算入口；真实客户端角色页面与属性显示仍待验收。

`GameAssets.CharacterAttributes` 保存角色基础包、等级修改包和突破表。`MintServerPlayerService` 按角色、存档等级和已保存突破阶段缓存不可变属性快照，供出生时的 AbilitySystem、AttributeSet 和库存角色详情共同使用；战斗从同一场上值注册。Send 只编码快照，不计算成长、不修改玩家或存档。

库存详情发送存档中的等级、经验、突破阶段，以及该会话的血量百分比、最大生命、能量和饱食值。已生成角色重复同步时读取当前 CombatService 血量/能量，不会把受伤角色重置为满血；尚未生成的角色采用同一属性快照的出生值。临时生命、能量、效果和计算结果不写入数据库。饱食消耗、死亡存档和角色升级请求不在本轮范围内。

角色页面使用现有完整 `CharacterItemNetInfo` 和已确认的字段顺序。该结构没有直接的攻击力/防御力数值字段，客户端相关页面仍可能按自身表计算；本轮没有猜测增加属性 RPC。服务端快照一致与真实客户端所有页面一致是两项独立验收。

计算所需资源为 Dumper JSONL 的三个确切表对象：

| 表 | 用途 |
| --- | --- |
| `DT_PlayerPackData` | `DT_Character.ElementData.value.PropModifyID` 指向的基础属性包 |
| `DT_PlayerModifyPackData` | `UpgradeModifyPackId_等级` 和突破表选中的属性修改包 |
| `DT_CharacterBreakthroughDataTable` | `BreakthroughPackId_阶段` 对应的等级上限和 ModifyPackID |

采用 Lacrimosa 参考实现的累计包语义：复制基础包后，只应用当前等级的一行，再应用当前突破阶段的一行，不重复累加 1 到当前等级的累计包。修改按稳定的 SortKey 顺序执行，支持加、减、覆盖和最大值。HP/攻击/防御为 `Base × (1 + Up) + Add`，暴击与暴击伤害为 Base + Add。原版装备、觉醒、完整临时效果公式和全部属性复制字段尚未接入；这不是完整原版伤害公式。

阶段来自新添的 `CharacterData.BreakthroughLevel`，旧 JSON 缺省为 0；不依玩家账号等级或角色等级自动授予突破。数据仍存于现有角色 JSON，不增加 SQL 表或结构版本。三表齐全时，缺行、阶段超过等级上限、未知操作、非空条件、非法数值均拒绝，候选存档验证在提交前执行。阶段 0 的缺失 delta 行沿用参考的空增量语义，非零阶段的修改包必须存在。启用完整表前，旧高等级存档仍需具有真实的突破阶段，不能推断阶段来掩盖缺数据。

当前本机 `Resources` 缺这三个表的完整组合，仍使用明确标为 `server-defaults` 的同一份服务端初值，并输出缺表诊断。生命 1000、攻击 75、防御 60 等沙盒值集中管理；能量当前值与上限统一为 100，修正此前当前值 100、上限 30 的矛盾。此模式不会把零值类默认对象或运行时角色快照充当原版基础属性，也不混入部分成长行。

离线 Dumper 中虽然存在等级修改行，但该较早资源采集整体状态为 failed；另一个同构建的完成采集含突破表，却仍没有基础包完整组合。本轮未导入这些片段、覆盖 Resources 或重新采集客户端。完整资源经已有导入流程进入 manifest 后，加载器才启用表计算；不需要修改生成的网络布局。

现有协议字段集合只覆盖部分数值型属性。统一结果通过这些字段同步；没有为缺失的 Up/Add 或其他复杂字段猜测 handle。旧 1.3.10 固定字节保留原值以便差分，不作为当前客户端的运行回退。

验证使用隔离构建：

```powershell
dotnet build MintServer.sln -c Debug --no-restore --artifacts-path .local/character-attributes-20261121/artifacts
dotnet .local/character-attributes-20261121/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --character-attributes
```

新增 7 组回归覆盖不同角色与等级、累计包、突破、运算顺序、非法数据和缺表、存档提交前拒绝、Actor/Combat/库存一致、受伤后的重复同步、切换角色及存档不被投影改写。完整 C# 回归通过；Python 66 项通过；当前协议 13 项、基础服务 18 项、动作 14 项及战斗演练 11 项独立 TCP/UDP 检查通过。布局、schema、profile 和参考指纹检查通过。Rust 在临时源码副本重新导出：primitive 与 22 份对象快照一致；其中两项由 Rust HashMap 产生的无序解锁数组按元素一致核对。

全套回归首次暴露既有 Dumper 测试夹具删除角色后仍保留编队引用的问题；本轮只修正该临时测试数据，使其同时移出编队，没有放宽运行时存档校验。

规范及来源见 [character-attributes/protocol.spec.json](protocol-update/2026-11-21/character-attributes/protocol.spec.json)。既有 MintServer 进程继续运行，隔离产物在 `.local/character-attributes-20261121/artifacts/bin/Program/debug/MintServer.exe`。未覆盖默认运行产物或用户配置、数据库、存档，未提交或推送。
