# 编队角色显示来源清单

- E1：Lacrimosa 源码静态参考（M1/M8）。InventoryManager 区分全量角色物品与当前四槽 CharacterItems；FormationManager 同步编队、归属和索引；PlayerInstance 按队伍成员创建 Pawn 并同步 EquippedPlayers。没有观察 Lacrimosa 的客户端运行结果。
- `Lacrimosa/GameServer/Game/Inventory/InventoryManager.cs`: SHA-256 `574a6386e6851a958a059407a7d668c5a930a819f29cc9be453017fbf65b13d9`.
- `Lacrimosa/GameServer/Game/Inventory/FormationManager.cs`: SHA-256 `c6cf5c58e20bc71a2e8349f7bd589e854f93b91584809eea2f7e787894cae26e`.
- `Lacrimosa/GameServer/Game/Player/PlayerInstance.cs`: SHA-256 `b8bdd669fc8aaf33492b6c6eb2be4fe99ac9ae7cb974d9bc260e40799d1ecf14`.
- E2：同一客户端构建的保存 SDK/runtime mapping（M4）。消息编号、方向和字段来自 `docs/protocol-update/2026-11-21/formation/protocol.spec.json` 及它引用的固定 SDK 来源；没有修改这些编号。
- E3：`bIsControlledCharacter` 的四个 Actor 复制命令来自 `G:/EbonCore-Dumper/out/reflection/network_layouts_20261115_004927/network_snapshot_1/runtime_mapping.json`。原文件 SHA-256 `54bd89d58db91e683a5e9fe2ed0c0823ebc198d1d525d8660064d951bbcb07df` 与既有 expanded-layout-evidence.json 的 new mapping 完全一致；完整命令已收录到本目录规格。复制 handle 91 来自 command.relative_handle，而不是 RPC index；type 21 为已保存证据中的 native bool。
- E4：本轮 C# 与 Python 回归（服务端自动验证）。包括独立 66-bit 初始索引夹具、四槽与空位、角色 Actor 身份与控制标记、事务失败前不发布/创建、恢复重试。日志位于 `.local/formation-display-20261122/`。

以上字段与状态判断属于静态来源和服务端自动验证。真实客户端编队列表、模型加载和操作尚未验收，未访问客户端进程、采集新数据或修改已安装客户端。运行和常规检查只读取仓库固定证据，不依赖 E3 原始外部文件。

- E5：Lacrimosa 的编队 Recv 处理器明确把 int32 参数的缺省位解码为零，并在整队替换中识别硬编码 NAME_None。FormationManager.SyncCurrentIndex 分别写 Old/New 两个参数，合计 66 bits；此前 MintServer 的 Build 首参数标记与显式 Old 参数标记重复，已移除一位。C# 使用独立一位请求、66-bit 固定通知字节和硬编码空角色身份回归；UDP 回环覆盖默认零索引。
