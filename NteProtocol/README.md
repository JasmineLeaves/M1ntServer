# NteProtocol：异环协议

这是异环 C# 服务端实际使用的协议层，生成程序集 `MintServerNteProtocol.dll`，仅依赖 .NET 10。

本工程包含异环实际使用的 Unreal 位流 / 复制 / RPC 协议，以及 GameSDK 的 FlatBuffers 定义和编码。

| 位置 | 内容 |
| --- | --- |
| `Schemas/GameSdk.fbs` | 原参考项目的 GameSDK FlatBuffers schema，保留字段、类型、顺序与默认值 |
| `GameSdk/GameSdkMessageId.cs` | 参考 GameSDK 消息编号 |
| `Unreal/ControlMessageId.cs` | Unreal 控制通道消息编号 |
| `MintServerProtocol.cs` | 当前客户端发布版本 `1.6.5` 与网络校验值 `665400085` |
| `MintServerProtocolProfile.cs` | `1.6.5` 的 `current` / `native-current` 模式选择与旧版（`1.3.10`、`1.5.6`、`1.5.13`、`1.5.14`）显式拒绝 |
| `MintServer165.Generated.cs` | 从 `1.6.5` SDK 与同构建运行映射交叉验证生成的 `Client165`、`CurrentClient` 与 `NativeClient`（164 个直接 RPC 绑定（运行时另有 1 个 FieldNetIndex 回退绑定） / 620 个复制字段句柄 / 17 个通道上界；记录 24 个 ClassNetCache 和 25 个 RepLayout（23 个 observed、2 个 derived））；无精确缓存条目的声明不绑定 |
| `Wire/InventoryPayloadCodec.cs` | 1.6.5 `ClientInventoryNotifyMessage` 的 `ItemPayload`（版本 3 + `FCrc::MemCrc32`）编解码 |
| `Wire/BitStream.cs` | Unreal 位流、FString / FName、向量与旋转编码 |
| `Wire/Bunch.cs` | Unreal 通道 Bunch |
| `Wire/NetworkGuid.cs` | 网络 GUID 与导出链编码 |
| `Wire/PacketNotify.cs` | 包序号和 ACK 历史 |
| `Wire/FlatTable.cs` | GameSDK FlatBuffers 表编码与有边界检查的读取 |

`GameServer` 和 `WebServer` 显式引用本工程；配置与控制台日志保留在 `Common`。角色复制布局与可变属性仍在 `GameServer/Game/MintServer/State`，由 `tools/generate_mintserver_layouts.py` 对照参考源码生成。

SDK 复杂响应构造仍在 `WebServer/MintServer/GameSdkPackets.cs`。消息编号的声明范围与实际实现范围不同，不能据此把尚未处理的消息宣称为已实现。

`Schemas/GameSdk.fbs` 随构建 / 发布复制为 `Protocols/GameSdk.fbs`，用于对照和开发；运行时使用本工程的 C# 编码实现，不依赖 flatc 或 Rust。校验当前协议来源：

```powershell
python tools/verify_mintserver_protocols.py
```

1.5.6（`64ed3cae...`）、1.5.13（`c3d9eecfb1854cb22e83c05ac592786123a06a573e3b73eea6f3a4dbc7bd0ff3`）与 1.5.14（`8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657`）运行时启动入口已随本次升级一并淘汰，历史生成结果仅保留在 `tests/MintServer.Tests/Historical*.Generated.cs` 中供离线回归对照，并通过以下命令核对历史生成器一致性：

```powershell
python tools/generate_nte_profile.py --check
python tools/generate_nte_1514_profile.py --check
```

各 profile 记录各自的发布版本 `ClientVersion`。UDP 使用 `NetworkVersion`，现有 GameSDK 使用 `20200704` 协议通知标识。固定 1.3.10、1.5.6、1.5.13 与 1.5.14 历史数据仅用于离线字节与协议回归对照。

### 1.6.5 协议证据与变更摘要

2026-12-19 核对的构建为 `6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3`，`NetworkVersion = 665400085`。SDK 与运行缓存由同构建 `injected_20261219_205219_31136` 校验；profile 绑定仍以已固定证据为依据。基线服务映射为 **119 个 RPC、17 个通道上界和 197 个字段**（相对 1.5.14 有 75 项 RPC 索引和 84 项字段句柄偏移）。合并 PlayerState、gameplay 与复制布局扩展后，profile 含 **164 个唯一直接 RPC 绑定（运行时 TryRpc 另有 1 个 FieldNetIndex 回退绑定）、620 个复制字段句柄、24 个 ClassNetCache 及 25 个 RepLayout （23 个 observed，2 个 derived）**。其中 `GameplayAttributeSet` 有 198 个属性、397 条复制命令和 396 个 `BaseValue`/`CurrentValue` 叶子；相对两份固定客户端基线的 103 个属性新增 95 项。`packet_verified=false` 未变：生成映射和回环并不代表真实客户端逐包验收。详见 [1.6.5 SDK 证据](../docs/protocol-update/2026-12-19/sdk-network-evidence.json)、[PlayerState / gameplay RPC 证据](../docs/protocol-update/2026-12-19/gameplay-rpc-evidence.json)、[完整运行缓存与布局证据](../docs/protocol-update/2026-12-19/replication-layout-evidence.json) 与 [1.6.5 角色物品结构证据](../docs/protocol-update/2026-12-19/character-item-evidence.json)。

相对 1.5.14 的关键线格式变更：
- `ClientInventoryNotifyMessage` 第 3 参数由 `TArray<FHTItemNetInfo>` 改为 `TArray<uint8> ItemPayload`（`0x8a3d9f0` 反序列化：10 字节头 `version=3`、`compressed=0|1`、`int32 bitCount`、`uint32 FCrc::MemCrc32(body, bitCount)` + `FNetBitReader` 负载）。
- `FCharacterItemNetInfo`（288 → 360 字节）：`StolenAbility` 改为 `FStolenAbilityNetInfo`（`TSoftClassPtr AbilityClass` + `TSoftClassPtr TargetAvatarClass` + `float TargetAtk`；`0x8a3d9f0` 以 `EngineNetVer=28 < 29` 反序列化，每个 `TSoftClassPtr` 走 `0x18f6290 -> 0x17e2630 -> 0x1794c30 -> 0x17e25a0 -> 0x1507480` 读取单个 `FString`，空路径写 `int32(0)`），并在 `DecorationEquipData` 后新增 `TArray<FDecorationEmojiEquipData> DecorationEmojiEquipData`；经验字段在反射类型中为 `EXP`。
- 枚举位宽：`EAppearanceMsgCToS` 上界升至 9（位宽由 3 位增至 **4 位**）；`ENotifyItemType` 与 `EAppearanceMsgSToC` 仍保持 7 位与 3 位。

在仓库根目录运行以下检查（第二行需要本机 1.6.5 原始快照和 SDK；入口回环使用临时账号、临时 SQLite 和独立端口）：

```powershell
python tools/generate_nte_165_profile.py --check
python tools/generate_nte_165_profile.py --check --dumper-out G:\EbonCore-Dumper\out
python tools/verify_entry_165.py
.\Program\bin\Debug\net10.0\MintServer.exe --check-profile 1.6.5
```

`--check-profile` 与 `--check-profile 1.6.5` 当前均预期退出码为 **0**。服务端默认发布版本已升级至 **1.6.5**（`MintServerProtocol.ClientVersion = "1.6.5"`）。`sdk-network-evidence.json` 中的 `packet_verified` 仍诚实保留 `false`，`entry_verification.status` 为 `code_evidence_verified_pending_real_client`：1.6.5 真实 `HTGame.exe` 进服以及抽卡、养成、传送、邮件与角色切换等完整玩法逐包抓包仍待实机验收。

### 2026-12-19 同构建新玩法 RPC 与复制声明

较新的同构建 dump 补录了 71 个目标 RPC 和 24 个新增复制类。完整 `Parameters.hpp` 参数元数据、类成员、来源 SHA-256 和逐 RPC 网络缓存校验见 [新玩法 RPC 补录](../docs/NEW_GAMEPLAY_RPC_165.md) 与 `docs/protocol-update/2026-12-19/gameplay-rpc-evidence.json`。在目标 RPC 中仅 41 个取得与 owner 精确匹配的 `RuntimeFieldIndices` 及缓存记录，其余 30 项不填造 wire index；profile 另加同构建 `ServerExitGameplay` 锚点。后续并入 `NetMulticast_NotifyOracleStoneOpen` 及两条有缓存依据的 gait RPC，Buff 反应 RPC 在两个证据集间去重后，profile 共 164 个唯一直接绑定，`packet_verified=false` 保持不变。完整布局证据另记录 95 个新战斗属性和 3 个 UGC 赛车字段。`HTVehicleComponent.maintainDiscountFromCitySkill` 的原始 FieldNetIndex=2 已固定；因缺少 raw RepLayout command bytes，handle 3 标记为 derived。`HTAchievementComponent` 没有自身 cache，只登记 ActorComponent 继承 handle 1/2；这两项布局纳入 Profile，但不伪造 raw bytes，保持 `packet_verified=false`。22:37 的 `injected_20261219_223735_33764` 捕获虽完成对象反射，但 `sdk_validated_subset=false` 且没有 `runtime_mapping.json`，没有将其当作网络布局证据。`packet_verified=false` 保持不变。

目前实现 `ServerSetFormationPersistent` 和 `ServerSetCampPlanName` 存档事务、cache-backed `ServerSetGaitRPC` 状态机；TPS lean; `ServerUpdateTPSVehicleAim` remains fail-closed 只在驾驶态与有效载具引用同时成立时接受。其余新 Server RPC fail-closed；新增 actor 声明尚未全部变成可构造复制对象。RPC 映射、build、合成回环不代表真实客户端实机验收。

### 1.5.14 历史协议证据（已归档）

2026-12-12 核对的构建为 `8cc26492f4d76a8cf4761eb8b13f853582b5feb02b86eeaca692a48c1f640657`，`NetworkVersion = 1039291632`。本机 `G:\EbonCore-Dumper\out\sdk\CppSDK` 的类型来自 `injected_20261212_164351_23304/sdk_snapshot_1`，网络映射来自同构建 `injected_20261206_005055_30360`。后者有 60 个类缓存，两个来源共有的 21 个复制布局一致。SDK 标记为 `observed_partial`，1497 个 RPC 中仍有 293 个没有观测到运行时索引。服务端当前需要的 **119 个 RPC、17 个布局上界和 197 个字段**已绑定。详见 [SDK 证据](../docs/protocol-update/2026-12-05/sdk-network-evidence.json)。

在仓库根目录运行以下检查。第二行需要本机两份原始快照和 SDK。入口回环使用临时账号、临时 SQLite 和独立端口。

```powershell
python tools/generate_nte_1514_profile.py --check
python tools/generate_nte_1514_profile.py --check --dumper-out G:\EbonCore-Dumper\out
python tools/verify_entry_1514.py
.\Program\bin\Debug\net10.0\MintServer.exe --check-profile 1.5.14
```

`verify_entry_1514.py` 检查本地登录、GameSDK 1120/1106/1117/1649、UDP Join、PlayerState、薄荷的八个能力元素、角色接管、库存登记与重载（3、43）、首次移动和薄荷 → 曳尔沐 → 薄荷。角色与武器通道根据本次连接的 archetype 导出识别。1.5.14 现有代码对未独立观测的子类使用薄荷模板，曳尔沐的回环不证明她的独立布局。旧版本只向会话显示有复制布局的队员，保留其余角色的库存和已保存的编队槽。

`--check-profile` 与 `--check-profile 1.5.14` 均已解除启动阻断，当前预期退出码为 **0**。服务端默认发布版本已升级至 **1.5.14**（`MintServerProtocol.ClientVersion = "1.5.14"`）；`1.3.10`、`1.5.6` 与 `1.5.13` 启动入口已按淘汰策略拒绝，历史协议绑定仅保留于 `tests/MintServer.Tests/Historical*.Generated.cs` 供离线单测对照。

当前依据包括：`NetworkVersion = 1039291632` 双读校验、119 RPC / 197 字段 / 17 上界全部对齐、同构建 `2026-12-12` `network_code_evidence.json`（含 `BP_PlayerStateBase_C` `+0x490` 虚表函数块 `0x81f3c30` 与 `GameplayAbilitySpecContainer::NetDeltaSerialize` 块 `0x5010610`），以及 2026-12-13 实机 `HTGame.exe` 进门验证（已验证登录、GameSDK 与进门进入大世界）。`sdk-network-evidence.json` 中的 `packet_verified` 仍诚实保留 `false`：抽卡、养成、传送、邮件与角色切换等完整玩法逐包抓包审查，以及 `DT_Character` 超出薄荷回退模板外的独立子类布局，仍待后续实机抓包补齐。

#### 验收记录

[生成器](../tools/generate_nte_1514_profile.py) 首先核对 `sdk-network-evidence.json` 中的 `entry_verification`（绑定同构建 `network_code_evidence.json` 的 `BP_PlayerStateBase_C` `+0x490`、`GameplayAbilitySpecContainer::NetDeltaSerialize` 可执行块与实机进门确认记录），通过后即解除常规启动门禁（`CanStart = true`）。此外支持从同目录读取可选的 `entry-acceptance.json` 和 `custom-wire-evidence.json` 完整实机逐包审核报告：前者记录原版客户端全玩法观测，后者记录原生线格式审核；在未补充这两份完整抓包报告前，`packet_verified` 仍诚实保留为 `false`。`exporter_packet_verified` 保留 SDK 自身声明，`packet_verified` 取决于独立的完整逐包验收。生成器检查报告一致性和来源绑定，原始材料仍需人工审核。

两个报告共用 `release`、`module_sha256`、`network_version`、`projection_sha256`、`evidence_kind` 和 `checks`。`projection_sha256` 由上面的 `--check` 输出，覆盖来源指纹、比对结果及协议绑定。`REVIEW_FILES` 中列有各报告的必需检查名和来源类别。每项的 `file` 必须是 `review/` 下的相对路径，`sha256` 是对应脱敏 JSON 的文件哈希。每份 JSON 包含构建、协议投影指纹、来源类别、检查名 `check`、审核结果 `result` 和具体观测 `observations`。入口报告需覆盖实包映射、八个能力元素、两种库存通知、GameSDK 消息及玩法验收。线格式报告还需核对 `inventory_property_counts`。本地回环日志只用于排查服务端，不能作为实机报告。
