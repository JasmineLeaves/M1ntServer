# 地图记录、迷雾与 LevelTransfer

## 2026-12-13 自定义地图标记

`MapRecordService` 从当前账号的 `map.custom_marks.v1` 按需读取标记。新增时接受当前地图 ID、完整路径或关卡短名，未传关卡名时使用当前地图。存档统一写入地图 ID。修改、删除和清空仅作用于当前地图，其他地图的旧记录保留。每张地图沿用服务端原有的 100 条限制。无存档、重复删除、未知 ID 或提交失败均不发送删除通知。

`MapMarkSender` 在提交后逐条发送现有 `ClientDeleteMiniMapCustomMarkIcon`。`python tools/verify_map_interaction.py` 和 `--actual-resources` 模式均检查实际 UDP 请求、SQLite 内容与删除通知。服务端重连读取由 `--gacha` 覆盖。新增和修改回显、重登时客户端全量列表仍缺同构建记录格式。未把标记追加到未核实的 GameSDK 归档。

2026-11-22。服务端已接入地图记录下发、传送点激活与地图点击请求，以及同一持久世界的 LevelTransfer 状态流程。命令行与合成客户端验证通过，真实客户端地图绘制、点击传送和加载表现仍待验收。

## 地图仍黑时先核对运行构建

2026-11-22 本机排查确认：运行中的 PID 2860 使用 `Program/bin/Debug/net10.0/MintServer.exe`，其 GameServer、WebServer、NteProtocol DLL 均为 11 月 21 日构建，分别缺少新增的 MapRecordService、SendMaps、MapRecordArchive；该输出目录也没有 `Resources/data/DataTable/MiniMap/DT_MiniMapFogBlock.jsonl`。此前地图验证运行的是 `.local/map-records-20261122/artifacts/bin/Program/debug/` 中的独立构建，未更新上述常规输出。因此，源码及隔离回归通过并不代表用户启动的实例已具备地图记录下发。

重新构建到 `.local/map-black-screen-20261122/artifacts/` 后，新的 Program 输出包含地图代码及原字节迷雾表。本机启动脚本 `.local/map-black-screen-20261122/Start-MintServer.ps1` 在原运行目录作为工作目录时启动新程序，并读取原有配置；相对数据库、账号路径保持原解析位置，资源从新程序目录读取。脚本遇到端口占用会退出，不关闭现有进程。先在旧服务端窗口输入 `stop` 正常退出，再启动新构建并重新建立 SDK 登录与 UDP 会话；已经连接的客户端不会自动接收更换后的构建。

这次确认的是运行构建和资源缺失。新的构建、资源一致性和网络回归不能替代真实客户端地图绘制验收；重新进服后仍黑时，再核对 SDK 连接及实际记录接收结果。

## 资源与地图进度

当前本机资源已原样补入完成采集中的 `DT_MiniMapFogBlock` 与 `DT_MiniMapFixedIcons`：共 16 个迷雾区块、612 行地图图标；当前大世界只发送所属的 10 个迷雾区块。资源保留原字节、来源和 SHA-256，属于本机忽略的数据文件，不纳入提交。图标表中的 Transfer 扩展只用于图标 ID 到 TeleportID 的映射。**IconTransform 是显示位置，不作为传送落点。当前仍缺 DT_TeleportPoint 的真实目的地数据，默认没有补造官方传送点。**

`UnlockAllMapRecords` 默认 `true`，用于当前沙盒：初始化时合并开放当前地图全部已知迷雾和已登记的真实传送点。设为 `false` 后，只合并资源中 `DefaultUnlock=true` 的迷雾，保留已有探索记录；传送点通过已验证的激活请求解锁。该开关不删除已保存的探索进度，不改变其他地图的记录。已有本机配置不会自动重写。

地图进度在现有 `player_features` 中以 `mapRecords:<map id>` 保存，格式版本为 1，包含 Teleports、Fog、LastTeleport。初始化不重复写相同状态；未知扩展字段保留，未来版本拒绝降级读取。只有世界线程修改地图状态；TCP 线程不持有玩家或世界的可变引用。

请求与发送链：

| 入口 | 行为 |
| --- | --- |
| ServerRequestActorItems | 初始化并保存应开放的记录，投影原有角色初始化，排入所属 TCP 连接的地图快照 |
| PlayerController.Server_ActivateTeleport（156） | 校验所属控制器、有限且合法的文本 FName、当前地图与角色接管/存活；要求位于激活点 500 单位内，再保存传送点及关联迷雾并同步 |
| PlayerState.ServerMapIconTransfer（680） | 解析 FString 和 8 位模式；只处理 Normal=0。解析已知图标别名后，检查传送点已解锁、允许传送且属于当前地图 |
| PlayerController.Server_TravalToTeleport（177） | 真实表中点位走 LevelTransfer；原有手工配置点和 GM 坐标传送保持既有 ClientSetLocation 流程 |
| 当前 GameSDK 1649 | 首次/完整地图快照：LZ4 block + LE uint32 解压长度，解压后为 RoleId/Data 两槽 FlatBuffer，Data 中有 TeleportRecord 与 MiniMapFogRecord |

离线当前构建的 SDK 分发器确认 1649 调用压缩 first-sync 入口，1652 调用不压缩入口。项目原有 GameSdkMessageId 中的 1652 是固定参考声明，继续用于基线核对；本次当前客户端发送器明确使用 1649，不篡改旧枚举来掩盖差异。协议 schema 增添独立 CurrentGameDataFirstSync，原表与旧字段保持不变。

地图快照按 SDK 发放的一次性准入身份和来源 IP 投递到对应 TCP 会话，RoleId 使用实际角色 UID。一个有界、容量为 1 的邮箱合并未发送的完整快照；世界线程只投递不可变副本。SDK 同一连接上的版本、Travel 和地图帧共用写锁，断线释放订阅，关服等待写任务退出。发包不在世界锁内等待网络。网络线程失效不会写入世界。

地图 TCP 同步要求启用数据库（默认开启），通过 SDK 登录取得稳定账号及一次性 UDP 准入，并保持该 SDK TCP 连接。`DatabaseEnabled=false` 的既有独立 UDP 沙盒仍可做测试和坐标传送，但没有认证身份桥，不能宣称该模式已经同步游戏内地图记录。SDK 断开后应重新建立完整登录/UDP 会话以重新关联。

原生传送流程：

1. 解析 `DT_TeleportPoint` 的 BelongsLevel、bCanTeleport、Transform、TeleportTransformOverride、CameraRotation 和 UnlockFogID。目的地遵守覆盖开关；激活距离采用原始 Transform，避免把覆盖后的落点误当激活位置。若配置中的同名点与真实表坐标冲突则拒绝加载。
2. 校验当前角色已接管、存活、没有待确认传送，坐标有限且符合已配置碰撞。停止演练中的待结算攻击，并进入会话内 LevelTransfer 阻断技能。
3. 先投影目标与来源的数据层，再在角色所属 StateManager 通道发送状态 24 的进入请求，并在控制器通道伴随发送带目标位置与旋转的 `ClientSetLocation`（编号 13）。VarList 包含地图名、`Translation|Rotator|Scale` 字符串、加载淡出模式 1、空媒体行和镜头旋转；`FParameterWrapperArray` 使用 `uint32 count = 0`。离线逆向当前构建 `UHTCharacterLevelTransferState` 确认：联网客户端（`IsServer()=false`）在 `FadeMode=1` 下仅执行遮罩与 `TeleportStreamingLoader` 分块预加载，不本地调用 `DoPlayerTeleportToLocation`，必须在进入 `LevelTransfer` 时由服务端同步发送 `ClientSetLocation` 移动角色，以便流式加载完成时的 `FindFloor` 与状态退出均落在目的地。
4. 等待所属角色的状态退出确认和目标范围内的有效移动，两者到达顺序均支持。先到的移动仅暂存，不改变已接受位置，不存档。状态先退出时仍保留服务端动作阻断，直到位置确认完成。
5. 位置、地图、场景和 LastTeleport 在同一事务保存；提交失败保留待确认状态，可重试。普通位置检查点和关服补存不会提前写 LastTeleport。保存成功后再发布会话位置、最终数据层和新地图快照。
6. 10 秒未完成时取消状态、恢复来源层，并通过原有位置校正流程回到最后接受的位置。超时、未知 ID、锁定点、其他持久地图、SellingIndulgences 模式及不支持的输入均不猜测成功。

原生状态五参数流程参考 Lacrimosa，当前结构编码、状态编号和 RPC 来源另按本项目保存证据核对；这些静态与合成验证不代表已经证明所有原版客户端视觉语义。跨持久地图 travel、剧情媒体、收费传送、完整地形物理及未捕获目的地仍未实现。

本次把 `DT_TeleportPoint` 读取路径接好，但未从客户端新采集该表。服务端配置已有 `Maps/Worlds.json.Teleports` 的显式坐标也可供地图图标请求使用；点位 ID 应为当前客户端真实 TeleportID。用显示用坐标生成一批“官方落点”会掩盖缺少证据的问题，未采用。

验证与可重跑命令：

```powershell
dotnet build MintServer.sln -c Debug --no-restore --artifacts-path .local/map-records-20261122/artifacts
dotnet .local/map-records-20261122/artifacts/bin/MintServer.Tests/debug/MintServer.Tests.dll --map-interaction
$env:MINTSERVER_TEST_BINARY = (Resolve-Path .local/map-records-20261122/artifacts/bin/Program/debug/MintServer.exe).Path
python tools/verify_map_interaction.py
python tools/verify_map_interaction.py --actual-resources
python tools/verify_map_interaction_evidence.py --image .local/map-records-20261122/HTGame.analysis.exe
```

协议、原始来源摘要和资源指纹见 [规格](protocol-update/2026-11-22/map-interaction/protocol.spec.json)。构建及测试日志使用 `.local/map-records-20261122/`，源码修改前基线也保存在其中；没有修改用户配置、数据库、存档或运行进程，没有创建提交或推送。

本轮结果：隔离 Debug 构建零警告、零错误；新增 8 组 C# 地图检查与完整 C# 回归通过，Python 66 项通过；新增 TCP/UDP 地图联调 6 项、实际资源迷雾下发 2 项通过。原有基础服务 18 项、当前协议 13 项、坐标传送 11 项、移动/场景 19 项和位置存档 9 项网络回归通过。6 段离线原生解码区域指纹与 profile/schema 检查通过；临时 Rust 副本重新导出的 primitive 和 22 份对象快照一致，两份无序解锁列表按元素一致核对。实际资源测试使用临时账号、配置及数据库，未运行游戏客户端。
