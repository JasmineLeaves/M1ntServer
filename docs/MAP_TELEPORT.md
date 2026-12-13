# 地图加载与传送

2026-11-22 后续已接入地图记录 TCP 同步与 LevelTransfer，详见 [地图交互](MAP_INTERACTION.md)。下文“仍无已验证 GameDataFirstSync 格式”保留为此前调查记录；当前已通过离线分发/解码器确认 1649 压缩入口并完成服务端合成验证，真实地图显示仍待验收，官方传送落点仍缺。

2026-11-21。当前支持大世界 `bigworld` 的配置加载、出生位置覆盖、坐标传送和位置存档；后续补上已配置流式场景的切换与存档，以及基座坐标和可选运动约束，详见 [地图与移动扩展](MAP_MOVEMENT.md)。客户端实测尚未完成。

## 2026-11-21：M 键地图初始化

当前客户端的 `M` 键通过 HUD 检查 `IsFuncUnlocked(ditu)`。服务端默认开放旧式 UI 时，在属性、数据层和任务初始化后、`ClientInitialRPCsFinished` 前，向所属 PlayerState 发送 `ClientFunctionUnlock(FName(ditu))`，开放地图界面并广播功能解锁事件。该路径使用当前 RPC 编号 300。

仅当 `ShowAllGameUi=true` 且资源表包含 `ditu` 时发送。关闭配置、资源中没有地图 ID、旧参考 profile 均不增加通知；地图干扰、模态 UI、钓鱼、电梯等客户端门控仍按原逻辑处理。更新后重启服务端并重新进服，再验证按 `M` 打开地图。

地图回归新增完整 106 bit 参数、固定字节、所属通道、配置开关、current/native-current 以及旧基线不变的检查；完整地图/传送套件现有 12 组通过。当前协议 UDP 回环确认通知位于初始化完成之前。以上是服务端与合成解码验证，尚未观察真实客户端按键结果。原生证据和具体检查见 [证据记录](protocol-update/2026-11-21/map-unlock/evidence.md)。

## 2026-11-21：地图打开后全黑

用户报告 `M` 已能打开地图，但地图内容全黑。离线分析确认客户端从 `MiniMapFogRecord` 的首列读取已解锁的地图块 ID，相关实现位于 `0x14821d480` 和 `0x148224680`。`ClientUnlockFog` 的当前实现位于 `0x1482176d0`，只记录通知并在启用动画时打开解锁展示。

2026-11-21 12:39 的新资源快照 `injected_20261121_123917_11568` 对应模块 SHA-256 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`，资源导出状态为 `complete_with_unresolved`。地图类别仍标记为 `observed_partial`，但所需的静态表行已经导出：`DT_LevelMiniMap` 含 37 行，`XL_map_bigworld_test` 行有 3,370 个背景瓦片图像引用并启用 `bShowFog`；`DT_MiniMapFogBlock` 含 16 行，其中大世界 10 个区块，`Trinity` 标记 `DefaultUnlock=true`。同一快照的运行时 PlayerState 仍有 `FunctionUnlockArray` 中的 `ditu`，而 `bMapExploreDataChecked=false`。这些证据确认地图背景和雾区数据存在，但没有记录同步内容。

同构建运行时 FieldNetCache 已交叉验证 `ClientGameDataRPC` 是 PlayerState 字段 301；反射参数是 `int InMsgID` 和 `ParameterWrapperArray InParameters`。这确认了可调用入口和字段索引，但不包含 `MiniMapFogRecord` 的记录名、行数据或参数字节。快照中的 GameSDK 版本信息标记 `packet_mapping_verified=false`；参考服务端只声明 `GameDataFirstSync = 1652`，没有该消息的处理实现或样本。`PlayerInAreaID`、`PlayerInGameplayAreaID` 和世界数据层不能替代迷雾记录。

结论：新 dump 足以补齐地图静态背景、区块 ID 和默认开放区块；仍不足以修复客户端区域状态。当前没有 `MiniMapFogRecord` 初始化样本，也没有已验证的 `GameDataFirstSync` 包格式或 `ClientGameDataRPC` 参数编码。本轮没有改变服务端行为；要继续实现，仍需一份同构建、可验证的迷雾记录初始化数据与消息字节证据。真实客户端地图显示尚未验收。

## 使用

启动已构建的服务端：

```powershell
.\Program\bin\Debug\net10.0\MintServer.exe --map bigworld
```

需要指定本次启动的出生位置时：

```powershell
.\Program\bin\Debug\net10.0\MintServer.exe --map bigworld --spawn -79551.5 158422.4 4939.1
```

`--map` 接受资源清单中的别名或完整地图路径。`--spawn x y z` 只影响此次启动，不改写配置文件；它优先于该地图的存档位置。坐标使用客户端 Unreal 世界坐标。

玩家进入并完成角色接管后，在服务端控制台输入：

```text
/maps
/players
/where @10001
/tp -79551.5 158422.4 4939.1 @10001
/tp spawn @10001
```

`/maps` 列出可用地图、默认出生点，以及每张地图已登记的传送点 ID 和坐标。`/players` 显示已加入玩家的角色 UID，`/where @UID` 查看位置、接管状态和待确认传送。终端执行玩家指令时必须明确给出末尾 `@UID`，只有一名玩家在线时也不例外；这里使用游戏内角色/账号 UID，不使用 `9_...` 临时准入标识。目标离线或同一角色 UID 匹配多个会话时拒绝操作。

`/tp spawn @UID` 返回当前场景的默认出生点；没有进入子场景时返回父地图出生点。`/scene 场景ID @UID` 和 `/scene world @UID` 用于已配置流式场景的进入与返回。游戏内共用解析器允许省略目标并使用发送者自己的 UID，但实际聊天指令入口尚未接通。全部终端指令见 `/help` 和 [Command/README.md](../Command/README.md)。

要使用登记点，从 `/maps` 输出中复制点位 ID（含引号）。例如，当前地图登记了 `"Market North"` 时，输入 `/tp "Market North" @10001`。服务端在目标玩家所在的地图查找 ID，且区分大小写。同一张地图内，也可以将箭头后的三个坐标用于 `/tp x y z @UID`。含控制字符的 ID 在交互终端中可通过坐标使用。

## 资源和协议

`Resources/Maps/Worlds.json` 为每张地图定义 `Id`、`Path`、`Spawn`、`ActiveDataLayers`、`LoadedDataLayers` 和 `Teleports`。当前内置一张地图：`/Game/Maps/Map_bigworld/XL_map_bigworld_test`。大世界的原有八个激活数据层和一个加载数据层保持原值。

使用自定义 `AssetsPath` 的部署也需要复制这份新增的 `Maps/Worlds.json`。

新增地图必须提供对应客户端版本的真实路径、出生坐标和数据层。启动时，Welcome 中的地图路径、会话世界和持久关卡引用使用同一条已解析的清单记录。可选 `Scenes` 只定义同一持久世界中的区域；在线跨持久地图 travel 和独立副本状态机仍未实现。

`Teleports` 将传送点 ID 映射到三维坐标数组，内置清单当前为空。控制台可使用自定义清单中的已知坐标。若需要客户端按 ConfigID 请求传送，清单 ID 应与客户端的实际 ConfigID 对应。`Server_TravalToTeleport` 的已观察编号为 177，接收已登记的文本 FName。未知 ID、数字形式 FName、带编号后缀的 FName、截断参数及尾随数据均拒绝。`spawn` 是保留的控制台别名。

坐标传送通过所属控制器上的 `ClientSetLocation`（编号 13）发送。当前使用已知 FVector 编码，省略 `NewRotation`，因此客户端采用零旋转；不支持指定朝向。地图分块加载与原版物理仍由客户端处理；服务端可选盒体碰撞与重力预测约束见扩展文档，不等于完整地形模拟。未配置几何时，任意坐标仍可能没有可站立地面。

传送命令执行在 UDP 世界线程。发包后，旧位置的移动样本不会覆盖或确认目标；客户端回报目标 500 Unreal 单位以内的位置后，服务端在一个数据库事务中保存 `Position` 与 `PositionMap`。10 秒内未确认则取消等待并保留原存档。存储失败不会发布新的会话位置，可在后续确认样本中重试。

位置持久化要求启用数据库；本地认证账号和沙盒 GameSDK 登录都会绑定到稳定的玩家账号。`DatabaseEnabled=false` 的临时会话不保存位置。普通移动按最后一个已接受的样本，每 5 秒合并保存 `Position` 和 `PositionMap`；停止移动后即使没有新包，接收线程也会执行检查。收到客户端关闭控制包、会话空闲超时和正常关服时会在释放账号前立即补存，随后重连或重启读取同一地图的位置。未接管、其他角色、过期时间戳、非有限值和越界坐标不写入存档。

未确认的传送目标不参与普通移动存档；等待确认期间最多保存传送前已接受的位置。数据库提交失败保留最后移动样本、记录警告并在下个周期重试；修订冲突不会覆盖较新的存档。坐标未改变时不重复写库。强制结束进程或断电可能丢失最后一个保存周期内的位置。旧存档没有 `PositionMap` 时，其坐标只对原始大世界适用，其他地图使用各自默认出生点。出生包沿用现有 0.1 Unreal 单位量化。

## 验证

C# 地图与传送回归覆盖 10 组，包括资源校验、固定字节编码、出生覆盖、请求边界、旧移动包、传送存档与重连、存储失败回滚、多玩家选择、世界线程命令投递，以及从 `/maps` 复制带空格和引号的登记点 ID 执行 `/tp`。独立 Python UDP 联调覆盖 11 项；原有 TCP/UDP 集成回归 16 项通过，Python 回归 52 项通过。

```powershell
dotnet run --project tests/MintServer.Tests -- --map-teleport
python tools/verify_map_teleport.py
python tools/verify_mintserver.py
```

普通移动存档另有 6 组 C# 回归，覆盖断线重连、数据库重开、无效/过期移动、未确认传送、提交失败重试、修订冲突与账号隔离。独立 SDK/UDP 回环验证定时保存、会话超时后的重连、正常关服补存和重启恢复：

```powershell
dotnet run --project tests/MintServer.Tests -- --position-persistence
python tools/verify_position_persistence.py
```

2026-11-21 位置修复验证：上述 6 组 C# 和 9 项位置 SDK/UDP 回环通过；完整 C# 回归、59 项 Python 单元、16 项基础 TCP/UDP 回环以及 11 项传送回环均通过。新构建使用独立输出目录；下面列出的地图功能初次实现时工作区问题为历史记录，不代表本次仍有构建失败。

当前工作区已有三个与本次修改无关的问题：`licenses/fadia-rs.LICENSE` 被删除，导致标准整包构建的复制阶段失败；Rust 差分的默认签名与现有实现不同；数据库测试期望默认名 `Molly`，当前模型默认名为 `MintServer`。后两项已在修改前源码副本中重现，未覆盖现有改动。完整编译使用 `.local/map-teleport-20261121/verify.targets` 从 Git 基线的许可证内容构建，未恢复工作区被删除的文件。

本次记录、基线和日志位于 `.local/map-teleport-20261121/`。协议依据见 `docs/protocol-update/2026-11-21/map-teleport.spec.json`。

仍需真实客户端验证：进入大世界、可见地形与可控制角色、执行一次坐标传送后正确分块加载、传送完成后重新登录到保存位置。自动测试使用模拟客户端，不能代替这四项验收。
