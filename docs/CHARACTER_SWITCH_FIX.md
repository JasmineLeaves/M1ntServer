# 已有角色换人修复

2026-11-22，基于现存 dump 与 1.5.6 复制布局修复已有角色的武器关联和往返换角。薄荷与 Adler 的服务端换角、旧角色及武器隐藏、对象复用与重新接管已通过命令行和 TCP/UDP 回归；真实客户端模型、动画和输入仍待验收。

## 缺口与处理

Adler 的活动 Actor 中 `DefaultWeaponList=[]`，`CurrentWeapon` 指向已捕获的 `Weapon_Player_Adler`，该武器的 `Owner` 与 `OwnerCharacter` 都指回 Adler。旧加载器只读取默认列表，因此当前 dump 的 Adler 会失去武器。现在使用完整对象路径查找武器体，并校验双向归属后取得真实类路径；不会从 Actor 名称或对象索引猜类。默认列表仍保持首项顺序，未解析首项不会跳到另一把武器。武器体缺失、引用未解析或归属不符会标记资料不完整，并在保存或生成 Actor 前拒绝上场。

已有存档的 `WeaponId=null` 保留原值；生成角色时可使用 dump 确认的默认 Actor 武器。这是角色可视武器关联，不授予武器物品、不生成库存 NetID，也不改写旧存档的装备选择。已有库存装备继续使用其已保存的模板。

换回缓存角色时，原代码只更新服务端 `WorldActor.Position`，已打开通道不会再发送 Actor 的首次生成位置。现在普通换角与当前编队变化共用 `SelectCharacterPawn`，同时更新所选角色和武器位置，并依次排队 `ClientChangeCharacter=119 → ClientRestart=42 → ClientSetLocation=13`。位置校正复用已经核对的 FVector 三个 Double 与缺省旋转编码；该编码会使用零旋转，尚未支持换角时保留非零朝向。

复制顺序沿用已有编队流程：先发布各角色和武器的隐藏、控制权及角色状态，再发布 PlayerState 当前角色身份与编队成员，最后发送控制器换角、重启和位置消息。切换清除旧角色的就绪标志、移动确认与技能执行，绑定新角色独立的 AbilitySystem/StateManager。只有当前所选 Pawn、正确控制器的接管确认才能重新置就绪；迟到的旧角色确认、未接管时的移动或再次换角不能改变选择。

当前 profile 的角色 `hidden` / `is_controlled_character` 和武器 `hidden` 成为必需字段。缺失映射会在生成布局时给出明确错误，避免悄悄跳过隐藏。未新增或手改生成字段编号，现有四种 Actor/武器布局来源保持原样。

## 按资料完整度判断

| 角色 | 角色与武器证据 | 本轮结论 |
| --- | --- | --- |
| 薄荷 1019 / `Player_019_Mint` | 活动 Actor、4 主动 + 4 被动能力、`Weapon_Player_Mint_2`、独立复制布局 | 支持已有角色换角与往返复用，TCP/UDP 回归通过 |
| Adler 1033 / `player_033_adler` | 活动 Actor、4 主动 + 4 被动能力、CurrentWeapon 双向归属、`Weapon_Player_Adler`、独立复制布局 | 修复空默认列表导致的武器丢失，往返换角与接管回归通过 |
| Haniel 1020 / `Player_020_Haniel` | 活动 Actor、4 主动 + 4 被动能力、`Weapon_Player_Haniel_2`、独立复制布局 | 同一换角流程已通过 TCP/UDP 回归 |
| 男主 1046 / `player_046_male` | 活动 Actor、4 主动 + 4 被动能力、dump 实际关联 `Weapon_Female051_Player`、独立复制布局 | 按实际关联使用武器，换角 TCP/UDP 回归通过 |
| 女主 1051 / `Player_051_Female` | 补充 dump 有 CDO、能力与默认武器；当前及最新保存网络映射没有该蓝图的完整复制布局 | 尚不能上场，不借用男主的布局 |
| Elyms 1090 及其余角色 | 已导入目录共 30 个角色定义，其中除上述四个活动角色外，26 个缺导入 Actor 能力及匹配运行布局 | 保留已拥有的库存资料；资料不足不能进入当前编队或换人 |

该判断只涵盖换角所需的 Actor、能力列表、武器归属与复制布局。战斗公式、成本、成长表和实机表现有各自的缺口，不能由换角回归推断为完整支持。源文件、SHA-256、四角色字段观测、其余角色列表、女主 CDO 与最新网络映射清单见 [资料证据](protocol-update/2026-11-22/character-switch/character-evidence.json)。

## 验证

```powershell
dotnet build MintServer.sln -c Debug --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --character-switch Resources
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --character-switch-persistence --formations
python tools/verify_character_switch.py --assets Resources
```

新增 C# 回归使用临时 SQLite 与捕获形状夹具，并可额外加载实际 `Resources` 在临时账号中重验。覆盖空 Adler 默认列表、缺失武器体、错误归属、旧存档无装备时的 Actor 武器、往返对象/通道复用、位置与武器更新、组件切换、接管门槛及编队触发换角。原有事务失败/重试测试继续验证：失败时保存、Actor、通道、RPC 与待保存移动全部保留。

TCP/UDP 工具只向临时资源目录复制并核验四角色、四武器及功能表原始字节，配置临时端口和服务进程。独立解码检查六次薄荷与 Adler、Haniel、男主往返，103 项通过；包含控制器消息到达时旧角色已隐藏、所选角色已展开、武器归属不变以及迟到确认无效。仅停止本工具创建的进程，正常 `stop` 回收所有监听器。

本轮未访问运行中游戏客户端、未注入或产生新 dump，也未修改运行配置、账号库或存档。修改前基线位于 `.local/character-switch-fix-20261122/baseline/`；未创建提交或推送。
