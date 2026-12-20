# 编队角色显示与操作修复

## 2026-12-19：1.6.5 `FCharacterFormationData` 新增字段

对比 1.5.14 与 1.6.5 的 `CppSDK/Types.hpp`（`FCharacterFormationData` 从 `0x30` 增至 `0x40`），确认 `UgcId` 与 `FormationItems` 之间新增了两个字段：
- `bool Persistent`（偏移 `0x20`，原生网络布尔 1 bit，默认 false，按已保存值投影）
- `int64 PersistentOrder`（偏移 `0x28`，8 字节，按已保存的最大顺序分配；native 排序公式尚未由代码证据确认）

旧版 `InventoryRpcPackets.CharacterFormations` 缺少这两个字段，导致 1.6.5 实机快照（`injected_20261219_174303_9872`）中 `BP_PlayerStateBase_C_2147480928.InventoryComponent.CharacterFormations` 全部 6 队被解码为空（`FormationName=""`、`UgcId=""`、`FormationItems=[None,None,None,None]`），而 `Client_SetCharacterItems` 正常（`FFormationItemInfo` 未变）。

已更新 [InventoryRpcPackets.cs](../GameServer/Server/Packet/Send/Inventory/InventoryRpcPackets.cs) 与编队回归：每个槽位投影已保存的 `Persistent` 和 `PersistentOrder`；新增 `HTPlayerState.ServerSetFormationPersistent`（profile RPC `825`），按玩家存档候选事务保存标志与顺序，写库成功后才刷新。旧存档缺少字段读取为 `false/0`。目前顺序采用服务端本地 max+1 策略，不能当作已验证的官服排序算法；实现和 RPC Wire 测试见 [新玩法 RPC 补录](NEW_GAMEPLAY_RPC_165.md)。

## 2026-11-22 本轮定位

用户反馈编队界面仍不显示角色。上一轮只补齐 Client_SetCharacterFormations 和编辑请求；本轮参考 Lacrimosa 的 InventoryManager、FormationManager 及 PlayerInstance，核对了以下服务端差异。结论来自静态源码与已保存的协议证据，不能单独证明游戏界面问题已消失。

- Client_SetCharacterItems 是当前队伍四槽，此前却发送全部拥有角色，编队编辑后也不刷新。
- 缺少 Client_SetCharacterEquipedFormation；索引为零时不发送 Client_SetCurrCharacterFormationIndex，初始队伍选择事件缺失。
- 初始 EquippedPlayers 只有操控 Pawn；换角色后又包含其他队伍缓存的 Pawn，与当前队伍槽位不一致。
- 空队可以被激活；单槽替换从其他队伍搬走角色，整队替换压缩掉空槽。
- Recv 把省略的零队伍/槽位参数当成缺字段，拒绝原生 NAME_None；队伍索引回包重复首参数标记，多写一位。

## 当前实现

全量拥有角色仍通过 Controller 的 ClientInventoryNotifyMessage 初始化。InventoryComponent 随后按顺序发送编队表、当前四槽角色列表、各拥有角色的队伍归属事件和当前索引通知，包括初始 0→0。空槽使用 None/0/0，角色身份与库存一致。默认零索引按参数省略位解码，整队替换接受原生 NAME_None；当前索引通知只有两个参数标记，显式值共 66 bits。

当前队伍每个非空成员都有独立 Pawn 与 ActorChannel。EquippedPlayers 只包含当前队伍成员，保持槽位相对顺序；备用 Pawn 隐藏、使用 SimulatedProxy 并清除控制关系。bIsControlledCharacter 来自同一客户端构建的四个已保存复制命令，未复用 RPC field index 充当 handle，未访问正在运行的客户端。新字段由 tools/generate_nte_profile.py 生成，运行与常规回归不依赖 Dumper 输出目录。

切队时保留仍在队伍内的当前角色，否则选择第一名非空成员。提交队伍、角色选择与待存位置后才生成新 Actor 或改变接管。网络顺序先发布新增 Actor，再发布 PlayerState 队伍数据，最后发布 Controller 的角色切换与 ClientRestart；新操控角色继续等待所属角色确认后就绪。存储失败不发布候选状态，允许恢复后重试。

拒绝激活空队和移出最后一名当前成员。同一角色可用于多个队伍；单槽替换只在本队交换已有成员，整队替换保留空槽。只有表数据而缺完整 Actor 能力证据的角色仍保留库存，但不放入初始队伍，尝试激活含这些角色的队伍会被拒绝。加载旧存档时修复无效当前队伍与角色选择，不更改拥有角色、装备或玩家位置。

依据见 [规格](protocol-update/2026-11-22/formation-display/protocol.spec.json)、[来源清单](protocol-update/2026-11-22/formation-display/evidence-inventory.md)及[验收状态](protocol-update/2026-11-22/formation-display/TRACKER.md)。Lacrimosa 仅为源码参考，没有把它的历史客户端表现计入本项目验收。

## 本轮验证

- 完整 Debug 构建通过，0 警告、0 错误。
- 完整 C# 回归通过；编队专项覆盖四槽空位、初始通知字节与顺序、成员 Actor 身份、备用角色、整队空槽、切队接管、空队恢复及数据库失败回滚/重试。
- Python 69 项单测通过；新 profile 测试拒绝错误来源、缺失/重复 Actor owner 和不一致复制命令。
- 22 个固定 Rust/C# 对象快照逐字节差分及 Rust 参考源码指纹检查通过，未重新生成夹具。
- 当前协议 TCP/UDP 回环 13 项、通用 TCP/UDP 回环 18 项通过。测试使用临时配置、独立端口与临时数据，自己启动的服务均通过 stop 正常退出。
- 布局、协议编号及当前 profile 来源检查通过。
- 真实客户端编队列表、模型与点击操作未执行验收；用户本轮报告的空白问题仍需复测。

修复版默认入口是 `Program/bin/Debug/net10.0/MintServer.exe`，可在原工作目录按原方式启动。开始工作时运行的 PID 2860 随后已退出；本轮未停止它，只在确认默认输出不再被占用后完成默认目录构建。构建前后现有配置文件哈希不变，默认输出也完成完整 C# 回归与两套网络回环。未替用户启动正式服务。隔离构建与日志另存于 `.local/formation-display-20261122/`。

本轮初始文件快照与 SHA-256 在 `.local/formation-display-20261122/baseline/` 和 `baseline-sha256.json`；回退时只应用本轮文件差异，保留其他既有改动。未创建提交、推送或修改 Lacrimosa 副本。
