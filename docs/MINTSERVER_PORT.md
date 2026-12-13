# fadia-rs 异环服务端 C# 移植

2026-11-13。按用户要求将本地 fadia-rs 移植为 C#，随后清理为仅包含异环的服务端；保留 MintServer 现有工程架构。工作区为 `G:\MintServer`，未创建提交、推送或修改其他服务端副本。

## 运行与配置

默认 `MintServer.exe` 启动异环 C# 服务。`--mintserver` 是显式别名；`--mintserver-config <path>` 选择配置文件。首次启动创建当前工作目录的 `Config/MintServer.json`。

| 配置 | 默认值 / 语义 |
| --- | --- |
| `UdpAddress` | `127.0.0.1:30150`，Unreal UDP 游戏传输 |
| `GameSdkAddress` | `127.0.0.1:30031`，TCP GameSDK |
| `PatcherAddress` | `127.0.0.1:10001`，HTTP 参考静态文件 |
| `AdvertisedGameAddress` | `127.0.0.1:30150`，GameSDK Travel 地址 |
| `AssetsPath` | `Resources`，相对可执行文件目录；也支持绝对目录 |
| `PlayerCharacter` | `Player_039_Fadia`，角色配置键 |
| `Map` | `/Game/Maps/Map_bigworld/XL_map_bigworld_test` |
| `GameName` | `/Game/Blueprints/GameMode/BP_HTGameMode.BP_HTGameMode_C` |
| `RedirectUrl` | ` -HybridMode=1` |
| `SessionIdleSeconds` | `120`，无数据的会话世界回收时间 |

构建和发布从项目根目录的 `Resources/` 复制到输出的同名目录。资源从参考 `assets/` 原样迁入，不含参考 README 图片。已存在的本地配置不被构建覆盖。静态 `patchersdk/serverlist_hhtest.json` 保持参考字节；调整 GameSDK 地址时，运行者需同步调整自己的输出文件。重新构建可能更新复制的静态资源，自定义目录可通过 `AssetsPath` 指定。

入口仅启动异环服务；不再提供其他游戏模式、GM 手册或数据库入口。输入 `stop` / `exit` / `shutdown` 或 Ctrl+C 退出。

## 工程与源码对应

继续使用现有 `.NET 10` 解决方案，无新服务进程或 Rust 运行依赖；没有将两种游戏的协议伪装成同一条 Handler 链。

| fadia-rs 参考源码 | C# 落点 |
| --- | --- |
| `lib/engine/src/util`、`vector.rs`、`rotator.rs` | `NteProtocol/Wire/BitStream.cs` |
| `lib/engine/src/net/packet_notify.rs`、`bunch.rs` | `NteProtocol/Wire/PacketNotify.cs`、`Bunch.cs` |
| `lib/engine/src/net_guid.rs`、`package_map.rs` 的服务端导出部分 | `NteProtocol/Wire/NetworkGuid.cs` 与 `Server/MintServer/ActorChannel.cs` |
| `lib/config`、`game-server/src/assets.rs` | `GameServer/Game/MintServer/Assets/GameAssets.cs` |
| `lib/codegen` 中复制布局与 1.3.10 句柄映射 | `tools/generate_mintserver_layouts.py`、`Game/MintServer/State/MintServerLayouts.Generated.cs` |
| `game-server/src/logic/object.rs`、布局状态 | `Game/MintServer/State/ReplicatedLayout.cs` |
| `game-server/src/logic/mode`、`scope.rs`、世界初始化 | `Game/MintServer/MintServerWorld.cs`、`MintServerPlayerService.cs` |
| `game-server/src/net` 的连接、通道与握手 | `GameServer/Server/MintServer/` |
| 控制消息、Server RPC 参数解析 | `Server/Packet/Recv/` |
| 属性、FastArray、对象与 Client RPC 编码 | `Server/Packet/Send/` |
| `gamesdk-server`、`data.fbs` | `WebServer/MintServer/GameSdkServer.cs`、`GameSdkPackets.cs`、`NteProtocol/Wire/FlatTable.cs` |
| `patchersdk-server` | `WebServer/MintServer/PatcherServer.cs` |
| 三个 Rust `main.rs` 的服务装配 | `Program/Hosting/MintServerRuntime.cs`、`MintServerHost.cs` |

传输链：UDP → `MintServerConnection` → `ControlDispatcher` / `RpcDispatcher` → 会话所属 `MintServerWorld` / `MintServerPlayerService` → `ReplicationPackets` / `RpcPackets` → `ActorChannel` → UDP。HTTP、GameSDK 与游戏服务在同一进程，依赖方向为 `Program → GameServer / WebServer / Common`，`GameServer / WebServer → Common / NteProtocol`。独立 NteProtocol 工程承载异环 Unreal 位流、GameSDK FlatBuffers schema / 编码和消息编号；C# 工程仅依赖 .NET 10 框架，无第三方 NuGet 包。

业务与可变属性存放在 `Game/MintServer`；Send 仅构造消息。每个 UDP 会话单独持有世界、角色和 RPC 队列；一个专用接收线程拥有所有异环世界的写入，不在 HTTP / SDK 线程修改世界。服务按 UDP → SDK → HTTP 启动，按逆序关闭；部分启动失败同样回收。UDP 关闭后等待接收线程退出，TCP 关闭其接受循环和连接处理任务。后台服务异常由宿主监测并触发退出。

## 协议工程与启动输出

`NteProtocol/NteProtocol.csproj` 只包含异环协议，不使用 Google Protobuf。`Schemas/GameSdk.fbs` 是参考中的真实 schema；复制 / RPC 布局仍由 GameServer 中的状态和 Send 投影配合完成。`tools/verify_mintserver_protocols.py` 校验 schema、SDK / 控制通道消息编号及网络版本。

控制台恢复原 MintServer 的时间 / 模块 / 级别颜色、服务分步启动信息、窗口标题及 `> ` 交互提示，支持编辑和历史命令。重定向日志不输出 ANSI 控制序列。资源数量来自成功加载的实际目录，只在对应服务启动成功后记录监听状态。

## 已移植行为与兼容细节

- GameSDK `1120` 版本通知、`1106 → 1117` 登录与 Travel、`1121` KeepAlive 解析；长度边界、TCP 精确读取和顺序发送。GameSDK 沙盒 `player_uid` 是字符串，默认 `Molly`，SDK `player_role_id` 默认 `1337`；当前客户端 PlayerState 的游戏内 `role_id` 是 64 位整数，沙盒默认值为 `1204`。当前 profile 的玩家显示名默认 `Molly`，初始/最大血量为 `1000` 并与 `HTAttributeSet` 最大血量对齐；参考 profile 保留基线值。
- UDP IPv4 StatelessConnect、HMAC-SHA1 cookie、协议版本 `2566650454`、2 位 Session / 3 位 Client、14 位包序号及 256 位 ACK 历史、10 位通道序号、Bunch 与 GUID 导出、必须映射 GUID、7616 位分片边界、双终止位。
- `Hello → Challenge → Login → Welcome → Join` 控制链；GameMode / GameState / GameExperience / WorldDataLayers；控制器、角色、PlayerState、属性集、技能、武器和库存子对象。
- 15 个参考复制布局，含 weather / debugger / generic actor 的描述符。后三者与参考实现一样未加入默认世界生成链。反射布局按源码声明顺序编码，应用参考 1.3.10 句柄映射。
- 默认角色位置、角色 / 武器角色权限、DefaultFashion / 染色、Character NetID、技能 FastArray 与 Hotta 自定义属性容器。
- 控制器 RPC `69` 接管确认、`197` 初始库存 / 玩家数据、`203` PlayerState 就绪；PlayerState RPC `479 → 167` 心跳、`676` 改名；角色 RPC `42` 仅沿用参考的不完整移动观察，不应用移动状态。
- 初次 `ClientRestart` 在等待接管确认前发送；每秒在收到后续数据时重试，收到所属角色确认后再置角色 Ready。初始化保持 `470 → 262 → 369 → 368 → 168` 的 PlayerState RPC 顺序，并发送库存 RPC `6`。
- 时间字段保留参考 `unix_utc_timestamp_ms()` 减 3 小时的实际行为，未擅自“纠正”协议数值。

C# 生命周期增加空闲世界回收和重复握手响应幂等；非法输入作为单连接 / 单包错误处理。可靠通道分片包括最后一片，并按模 1024 处理回绕，避免照搬参考实现中排除最后一片的半开区间与普通整数比较。对象 / 资源遍历使用确定性顺序；Rust 的 HashMap / HashSet 遍历本来没有稳定顺序。静态 HTTP 路径限制在资源目录内，拒绝 reparse point 越界。

## 验证方法

```powershell
dotnet restore MintServer.sln
dotnet build MintServer.sln -c Debug --no-restore
python tools/generate_mintserver_layouts.py --check
python tools/verify_mintserver_protocols.py
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build
python tools/verify_mintserver.py
```

`MintServerTests` 覆盖位偏移、量化向量、ACK 双周回绕、包含最后一片的通道回绕重组、GameSDK 字段、无效输入、所有布局编码、世界隔离与响应构造无副作用。

常规检查使用 `tests/MintServer.Tests/Fixtures/` 中的固定 1.3.10 布局、协议定义和 Rust 差分夹具，不读取 Rust 工程，也不调用 Cargo。需要把基线与完整原始快照重新对照时，显式指定外部目录：

```powershell
$reference = 'G:\path\to\fadia-rs'
python tools/generate_mintserver_layouts.py --check --reference $reference
python tools/verify_mintserver_protocols.py --reference $reference
python tools/generate_mintserver_vectors.py --check --reference $reference
```

向量指纹检查不运行 Rust；有原快照和离线 Cargo 依赖时，可去掉向量命令的 `--check` 重新生成。生成器仅在临时源码副本添加导出测试，不修改参考源文件。Rust 编译输出位于 `.local/fadia-reference-target`。夹具记录固定时间与 UID 下的初次生成和初始 ActorItems 两个阶段，含 11 个对象 × 2 阶段的属性、自定义技能数组与 RPC 字节。Hotta RPC `470` 单独比较容器地址和每个属性；头像与功能解锁数组按值集合比较，以允许 Rust HashMap 的任意遍历顺序。该对照不验证客户端解码。

夹具同时记录参考 Rust / 配置 / schema / JSON 资源的 SHA-256 汇总，`--check` 可不启动 Rust 验证来源未漂移。本次指纹：`e61f5f75f2aec44661108f781b53a8e06f17f56eefcf2580a791de654fd13701`。

Python 回环测试独立编码 / 解码 TCP、FlatBuffers、Unreal 位流、Bunch、导出 GUID、属性和 RPC。使用临时配置、独立回环端口，覆盖三服务启动、分片 / 合包、角色入场消息、接管、技能、初始库存、改名、心跳、双会话、错误包、在线关服、冷重启、启动失败回收及资源损坏。只停止测试自身启动的进程；强制关闭使测试失败。

### 本次执行结果

| 检查 | 结果 |
| --- | --- |
| .NET restore / Debug build | 通过，0 警告、0 编译错误；C# 工程无第三方 NuGet 包 |
| `generate_mintserver_layouts.py --check` / 参考指纹检查 | 通过，15 个复制布局与当前参考一致 |
| `MintServer.Tests --mintserver` | 9 项通过，含两次完整包序号回绕 |
| `MintServer.Tests --mintserver-vectors` | 基础位流、22 个对象快照、自定义技能数组和已覆盖 RPC 与 Rust 一致；Hotta 属性逐项通过 |
| `verify_mintserver.py` | 16 项通过，新增启动日志顺序与重定向输出检查 |
| Rust 原 workspace 测试 | 移植阶段 5 项通过；本轮清理未重跑，不当作 C# 验收 |
| Release publish / 独立发布目录启动与正常关闭 | 通过，包含异环资源、许可证、四个服务程序集与独立异环协议程序集，无旧协议与数据库依赖 |


## 边界

参考源码自称实验性服务端，面向其本地 1.3.10 Windows profile。C# 移植未操作或验证真实异环客户端，不能继承 Rust 项目的历史进服结论。未安装补丁、启动游戏、注入、登录、抓包或 dump。

参考实现未提供异环持久化、完整战斗权威校验、任务推进、掉落、经济或多人共享世界。此处保留其能力范围，每次重启 / 会话重建都创建新世界；未增加未知 RPC 的成功回包。没有测量吞吐量、延迟或 CPU 改善，也未执行 Linux 或真实客户端验收。

来源为参考 README 标注的原作者仓库及本地 fork，详见 [第三方来源](MINTSERVER_THIRD_PARTY.md)。
