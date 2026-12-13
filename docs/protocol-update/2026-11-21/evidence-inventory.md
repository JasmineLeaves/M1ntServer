# 证据清单

- `docs/protocol-update/2026-11-14/out/cpp-sdk-evidence.json`：既有运行时字段缓存，`Controller.ClientSetLocation=13`、`HTPlayerController.Server_TravalToTeleport=177`。构建摘要与当前 profile 相同；未经过真实数据包验收。
- `G:/EbonCore-Dumper/out/sdk/CppSDK_NetworkLayouts_20261115_004927/Parameters.hpp`：定位参数 `FVector NewLocation`、`FRotator NewRotation`；传送请求参数 `FName ConfigID`。省略旋转字段，使用零初始化值。
- 现有 `PropertyVector` 与 RPC 参数编码：FVector 为三个 double，非 bool 参数有 presence bit。由固定字节及独立 UDP 解码器验证投影。
- 原 `MintServerWorld.cs` 与角色服务：大世界路径、八个激活数据层、一个加载数据层、默认出生坐标。已迁入清单，未扩大实际地图覆盖。
- `G:/EbonCore-Dumper/out/reflection/gameplay_20261121_001153/resources/res_1/resource_state.json`：资源仅声明 loaded objects 的部分覆盖，不建立完整地图或未加载分块覆盖。
- `G:/EbonCore-Dumper/out/resources/original_names_network_layouts_20261115_004927_v2/data/Script/HTGame.Default__TeleportDataAsset.jsonl`：`is_default=true`，`TeleportData` 与 `TransferDataTable` 均为 null。不能用于推断任何真实传送点坐标。

实现、自动验证和客户端验收分别记录在 `TRACKER.md`；命令行测试不构成真实客户端验收。
