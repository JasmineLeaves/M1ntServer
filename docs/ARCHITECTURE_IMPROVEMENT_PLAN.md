# MintServer C# 服务端架构改进方案

本文档结合开源 C# 游戏私服常见工程实践（DanhengServer、Shittim-Server、同仓参考项目 `Lacrimosa` 及现代 .NET 10 Actor/Channel 服务端模式）与 `MintServer` 当前源码实测体检，给出一套**面向 Unreal 协议特性、可分阶段无痛落地**的服务端结构改进蓝图。

> **适用范围与硬性约束**
> - 仅涉及服务端 C# 架构与工程分层演进，**不改动任何 1.5.14 线缆字节格式、RPC 编号、复制布局与 `Resources/` 资源格式**。
> - 不修改本机运行配置（`Config/*.json`）与用户存档数据库（`PlayerData/*.sqlite3`），并保持 SQLite `SchemaVersion = 2` 及旧版 JSON 存档的向后兼容。
> - 所有重构阶段均以现有编译、架构守卫、C#/Python 回归和隔离回环作为门禁；**离线回归与回环测试通过不代表真实游戏客户端实机验收**。

---

## 一、业界 C# 私服架构参考与 NTE 协议特殊性

### 1. 主流 C# 私服架构的共性实践

开源 C# 二次元/在线游戏私服（如 DanhengServer、Shittim-Server、GeekServer 等）在可维护性上普遍收敛到以下四项原则：

1. **模块化单体（Modular Monolith）**：单进程内按程序集严格拆分 `Protocol`、`GameData`、`Common`、`WebServer(SDK/Gate)`、`GameServer`、`Command`，兼顾低部署成本与未来拆服弹性。
2. **玩家聚合根 + 独立业务模块（`PlayerInstance` + `IPlayerModule`）**：按玩法领域拆分为独立子系统（角色、编队、背包、养成、抽卡、战斗、活动、邮件、社交），共享统一生命周期钩子（`OnLoaded` / `OnEnterWorld` / `OnTick` / `OnLeaveWorld`）。
3. **特性路由 + 统一中间件管线**：启动期扫描 `[RpcHandler]` 构建不可变路由表（`FrozenDictionary`），将权限/接管态校验、输入完整性检查与异常捕获收拢到分发层（类似本项目已落地良好的 `Command/Command/CommandManager.cs`）。
4. **网络 I/O 与逻辑执行解耦（`System.Threading.Channels` Mailbox）**：网络层专注收发包与握手，业务状态写入限制在单线程 World/Instance 队列内无锁串行执行，持久化慢 I/O 与实时网络循环隔离。

### 2. MintServer（UE 协议）与 Protobuf 私服的本质区别

崩铁/原神类私服属于 **Protobuf Request/Response** 协议，而异环（Neverness to Everness）采用 **Unreal Engine Actor Replication + Component RPC + World Partition DataLayers + GAS（GameplayAbilitySystem）** 协议。

因此改进 `MintServer` 不能生搬 Protobuf 私服的“收请求-回响应”模型，必须抓住 UE 服务端特有的三层切分：
- **Transport 层**：UDP 握手、包序、ACK、分片与重传；
- **Replication 层**：`NetGuid` 导出链、`ActorGraph`、`ReplicatedLayout` 脏属性与 `ActorChannel` 同步编排；
- **Domain 层**：纯业务规则、事务状态与领域事件——**领域层不触碰 `BitBuffer`、`ActorChannel` 或 `MintServerConnection`**。

---

## 二、MintServer 现状体检（基于当前源码）

### 1. 现有代码规模快照

| 程序集 | 文件数 | 代码行数 | 当前职责 |
| --- | ---: | ---: | --- |
| `Program` | 3 | 335 | 单进程装配、CLI 解析、启停与监控 |
| `Common` | 11 | 1,572 | 配置、日志、认证桥接、`MintServerDatabase` 与存储接口 |
| `GameServer` | 85 | 13,398 | UDP 传输、ActorChannel、世界/玩家/玩法业务与资产加载 |
| `WebServer` | 8 | 1,776 | HTTP 目录/认证（`PatcherServer`）、GameSDK TCP、ChatSDK |
| `Command` | 21 | 717 | 特性自动注册的终端/GM 指令程序集 |
| `NteProtocol` | 18 | 3,098 | 零依赖位流、Bunch、Wire 编解码与 1.5.14 生成 Profile |
| `MintServer.Tool.Proxy` | 7 | 652 | 独立 HTTP/HTTPS 代理工具 |

### 2. 必须保留的 4 大既有优势

1. **清晰的程序集依赖拓扑与自动化守卫**：`NteProtocol`（零第三方依赖）← `Common`（仅 `Microsoft.Data.Sqlite`）← `GameServer` / `WebServer` / `Command` ← `Program`，且已有 `tests/test_architecture.py` 进行静态门禁。
2. **证据驱动的协议与布局代码生成**：`MintServer1514.Generated.cs` 与 `MintServerLayouts.Generated.cs` 统一由 Python 生成器维护与 `--check` 校验，禁止手改生成物。
3. **原子候选存档模型**：`PlayerPersistence.Update(Action<PlayerData>)` 遵循“候选验证 → SQLite 事务提交 → 成功再发布”的一致性保障。
4. **单线程世界写约束**：`MintServerUdpServer` 独占世界写入，控制台指令经有界 `Channel` 切入接收线程执行，`PlayerPersistence.EnsureOwner()` 提供运行期线程归属断言。

### 3. 源码暴露的 7 个结构性痛点

| 编号 | 痛点 | 源码锚点 | 具体问题与演化风险 |
| --- | --- | --- | --- |
| **P1** | **巨石业务类过度膨胀** | `GameServer/Game/MintServer/Player/MintServerPlayerService.cs`（1,247 行）+ `.Customization.cs`（110 行）；`GachaService.cs`（750 行）；`CombatService.cs`（653 行） | `MintServerPlayerService` 同时承担 Spawn/Channel 管理、换角复用、6 队 4 槽编队、移动时间戳校验、位置存盘、原生 LevelTransfer/场景传送状态机、UI 解锁去重、属性缓存 8 类职责，任何改动都易产生副作用。 |
| **P2** | **世界与单玩家混为一体** | `GameServer/Game/MintServer/MintServerWorld.cs`（292 行）；`GameServer/Server/MintServer/MintServerUdpServer.cs` | 每次 UDP 握手都 `new MintServerWorld(...)`，且 World 直接持有 `Player`/`Mail`/`Gacha`/`Maps`/`Combat`。共享地图/DataLayers 态与单人玩家态未拆分，跨玩家查询靠 `MintServerSession` 传 `peers` 扫描，阻碍后续多人同屏/联机演进。 |
| **P3** | **分层穿透与伪隔离** | `Server/Packet/Send/Player/PlayerInitializationSender.cs`；`Game/MintServer/Player/IPlayerPacketProjection.cs`；`Server/Packet/Recv/Player/GachaRpcHandler.cs` | ① **Send 反向调用 Recv**：`PlayerInitializationSender.QueueActorItems` 直接调用 `Recv.Player.SocialRpcHandler.QueueInitialState`；② **Game 层耦合传输层**：`MintServerWorld.ExportForChannel` 依赖 `ActorChannel`，`MintServerPlayerService.ChangeCharacter` 接收 `MintServerConnection`；③ `IPlayerPacketProjection` 仍返回 `(uint Index, BitBuffer Data)`，业务层继续直接写入 `world.Objects[...].Rpcs`；④ `GachaRpcHandler` 靠外部比较 `ownedBefore` 旁路判断是否补发新角色。 |
| **P4** | **百行静态 `switch` 路由与重复样板** | `GameServer/Server/Packet/Recv/RpcDispatcher.cs`（126 行）及各 `*RpcHandler.cs` | 50+ 个 `MintServerRpc` 硬编码在一个 `switch` 中；各 Handler 参数签名不统一，且每个 Handler 都要重复编写接管检查、Actor 归属检查与冗长 `catch (...) when (...)` 异常过滤。 |
| **P5** | **全量深拷贝与同步落盘阻塞 UDP 线程** | `GameServer/Game/MintServer/State/PlayerPersistence.cs`；`Common/Database/MintServerDatabase.cs` | 每次 `Update()`（包括每 5 秒位置 Checkpoint）都会执行 **2 次全量 `PlayerData` JSON 深拷贝** + **遍历全部角色重算属性与技能校验** + 在单 UDP 接收线程上争抢全局 `lock (_gate)` 执行 `PRAGMA synchronous=FULL` 同步磁盘写盘。在线人数上升或磁盘抖动时会拖慢全服 UDP 收发。 |
| **P6** | **静态资产系统过重且被锁在 `GameServer`** | `GameServer/Game/MintServer/Assets/GameAssets*.cs`（21 个文件，2,500+ 行） | 只读查询目录与 Dumper JSONL / Legacy JSON / OfflineSupplement 解析逻辑混写在同一类簇中；且归属 `GameServer` 程序集，`WebServer`/工具无法直接复用；冷启动后需在 `MintServerRuntime` 手动调用 `GC.Collect(..., Aggressive)` 回收临时解析对象。 |
| **P7** | **手工装配、直接依赖具体 DB 与单循环 HTTP** | `Program/Hosting/MintServerRuntime.cs`；`Program/Hosting/MintServerHost.cs`；`WebServer/MintServer/PatcherServer.cs` | 依赖链全靠 6-7 参数手工 `new` 透传；虽已在 `Common/Database/DatabaseStores.cs` 定义 `IPlayerStore`/`IAccountStore` 等端口，但 `MintServerUdpServer`、`GameSdkServer`、`MintServerWorld` 仍直接耦合具体类 `MintServerDatabase`；`PatcherServer` 使用单循环 `HttpListener`，并发与路由扩展受限。 |

---

## 三、目标架构设计

### 1. 总体分层与数据流

核心设计约束：**网络 I/O 异步收发 → World/Instance 单线程逻辑执行 → 领域层仅修改状态并发领域事件 → UE 复制投影器统一操作布局/RPC/Channel → 持久化按脏模块落盘**。

```mermaid
flowchart TB
    subgraph Entry["接入与宿主层 (Program / Command)"]
        DI["DI 组合根 + IHostedService 生命周期"]
        CLI["Command 独立程序集 (Console / In-Game 共用)"]
    end

    subgraph Edge["多协议接入层"]
        HTTP["WebServer.Http (Kestrel / 并发路由)"]
        SDK["WebServer.GameSdk / ChatSdk (TCP)"]
        UDP["GameServer.Transport (UDP Socket / Handshake / Connection / ACK)"]
    end

    subgraph Runtime["并发调度层"]
        MB["World / Instance Mailbox (Channel 单线程消费)"]
        SM["SessionManager (在线表 / 路由 / 心跳回收)"]
    end

    subgraph Protocol["协议适配与 UE 复制层"]
        Router["Attribute RpcRouter + RpcGuard 中间件"]
        Proj["DomainEventProjector (领域事件 -> 复制/RPC 投影)"]
        Rep["UeReplicationEngine (ActorGraph / NetGuid / ReplicatedLayout / ActorChannel)"]
    end

    subgraph Domain["纯净玩法领域层 (GameServer.Domain)"]
        World["GameWorld / SceneInstance (地图 / DataLayers / 共享实体)"]
        Player["PlayerInstance (玩家聚合根 + DomainEventBus)"]
        Mods["IPlayerModule 子系统群 (Roster / Formation / Movement / Teleport / Inventory / Cultivation / Combat / Gacha / ActivityMail / Social)"]
    end

    subgraph Infra["数据与基础设施层"]
        Data["GameData (独立只读静态表 + 分离 Loader)"]
        Uow["PlayerUnitOfWork (按模块脏追踪 + 强事务 / 异步 Checkpoint)"]
        DB["Common.Persistence (仓储接口 + 拆分后的 SQLite 实现)"]
        Proto["NteProtocol (零依赖: BitStream / Bunch / Wire / Profile)"]
    end

    HTTP --> DB
    SDK --> DB
    SDK <--> SM
    UDP --> MB
    CLI --> MB
    MB --> Router
    Router --> Player
    Player --> Mods
    Mods <--> World
    Mods -- "Domain Events" --> Proj
    Proj --> Rep
    Rep --> UDP
    Mods --> Data
    Mods --> Uow --> DB
    Router & Rep & SDK --> Proto
```

### 2. 优化后的 Solution 程序集与目录结构

在现有 7 个工程基础上，仅新增 1 个高内聚的 `GameData` 静态数据程序集，重点将 `GameServer` 内部理顺为 4 个严格单向的子域：

```text
MintServer.sln
├── NteProtocol/                      # 【零外部依赖】位流、Bunch、NetGuid、Wire、Generated Profile
│   ├── Wire/                         # BitStream, Bunch, PacketNotify, 各业务 Wire 编解码
│   ├── Unreal/                       # ControlMessageId, UE 常量
│   ├── GameSdk/ & ChatSdk/           # FlatBuffers & PWIM 协议
│   └── Profiles/                     # MintServerProtocolProfile + *.Generated.cs
│
├── Common/                           # 【基础设施契约与实现】配置、日志、存储接口、SQLite/认证实现
│   ├── Configuration/                # 按领域分组的 Options (Network / Auth / Gameplay / Database)
│   ├── Logging/                      # 控制台与文件日志 + 结构化扩展
│   ├── Persistence/                  # 仓储端口 (IPlayerStore, IAccountStore, ISessionStore, ISocialStore...)
│   │   └── Sqlite/                   # 拆分 MintServerDatabase：ConnectionHost / Migrator / AccountRepo / PlayerRepo / SocialRepo
│   └── Messaging/                    # 跨服务端口 (IGameAdmission, IMapRecordPublisher)
│
├── GameData/                         # 【新增：纯只读静态资产程序集】供 GameServer / WebServer / Command / Tools 共用
│   ├── Catalogs/                     # FrozenDictionary 只读目录 (Character / Weapon / Gacha / Combat / Map / Inventory...)
│   └── Loaders/                      # 解析器与只读目录分离 (DumperJsonlLoader / LegacyJsonLoader / SupplementMerger)
│
├── GameServer/                       # 【核心游戏服】内部划分为 4 个单向子域
│   ├── Transport/                    # 仅 UDP 网络传输：UdpTransport, StatelessHandshake, Connection, PacketNotify
│   ├── Replication/                  # 仅 UE 复制引擎：ActorGraph, ActorChannel, ReplicatedObject, LayoutRegistry
│   ├── Protocol/                     # 协议适配层（取代原 Recv/Send 交叉耦合）
│   │   ├── Routing/                  # RpcRouter, [RpcHandler], RpcGuard, 统一异常/日志拦截
│   │   ├── Handlers/                 # 薄 Handler：仅解包 -> 调用 Domain
│   │   └── Projectors/               # 订阅 Domain Events -> 写入 Replication / 排队 RPC
│   └── Domain/                       # 【零传输依赖、零 BitBuffer】纯业务规则与会话状态
│       ├── World/                    # WorldManager, GameWorld, SceneInstance, MovementCollision, WorldEntity
│       ├── Player/                   # PlayerInstance, IPlayerModule, DomainEventBus, DomainEvents
│       └── Modules/                  # 从 MintServerPlayerService 等拆出的高内聚子模块（目标每文件 150~350 行）
│           ├── RosterModule.cs       # 角色拥有、切换、外观/染色、属性快照
│           ├── FormationModule.cs    # 6 队 4 槽编队管理
│           ├── MovementModule.cs     # 移动序列校验、基座变换、位置脏标记
│           ├── TeleportModule.cs     # 普通传送、场景切换、LevelTransfer 状态机
│           ├── InventoryModule.cs    # 背包堆叠、装备/弧盘、合成/分解
│           ├── CultivationModule.cs  # 升级、突破、技能、觉醒
│           ├── CombatModule.cs       # 动作预测链、GAS 消耗/冷却、伤害与演练
│           ├── GachaModule.cs        # 扭蛋/盲盒/大富翁
│           ├── ActivityMailModule.cs # 活动、体力、邮件、UI 解锁去重
│           └── SocialModule.cs       # 好友、拉黑、私聊
│
├── WebServer/                        # HTTP 目录/认证 + GameSDK TCP + ChatSDK
│   ├── Http/                         # 并发请求分发 / 轻量 ASP.NET Core Minimal API 路由
│   ├── GameSdk/                      # TCP 帧解析 + 登录/保活/地图推送
│   └── ChatSdk/                      # ChatSDK 协议服务
│
├── Command/                          # 沿用现有 DanhengServer 风格独立指令程序集
└── Program/                          # 组合根：DI 容器装配、CLI 解析、IHostedService 顺序启停
```

### 3. 强化的自动化架构守卫规则

在现有 `tests/test_architecture.py` 基础上补充以下机械门禁，防止重构后架构再次腐化：

1. `GameServer/Domain/**` 禁止引用 `GameServer.Transport`、`GameServer.Replication`、`GameServer.Protocol`、`MintServer.WebServer`、`MintServer.Program`、`MintServer.Command` 以及 `NteProtocol.Wire` 的编码器（`BitReader`/`BitWriter`/`BitBuffer`）。
2. `GameServer/Protocol/Projectors/**` 禁止引用 `GameServer/Protocol/Handlers/**`（杜绝 Send 反向调用 Recv）。
3. 除 `Program/` 组合根与 `Common/Persistence/Sqlite/` 实现层外，禁止直接引用具体类 `MintServerDatabase`，统一通过 `IPlayerStore`、`IAccountStore`、`IAuthenticationStore`、`ISdkCredentialStore`、`ISocialStore` 端口交互。

---

## 四、五大核心改造模式与落地骨架

### 模式 1：分离 `GameWorld` 与 `PlayerInstance`，用 `IPlayerModule` 拆解 1,247 行巨石类

- `GameWorld` 仅持有地图、流式场景、DataLayers、共享世界实体及在线 `PlayerInstance` 集合（单人模式为 1 人世界；未来多人联机只需将多名玩家加入同一 `GameWorld`）。
- `PlayerInstance` 作为玩家聚合根，通过强类型模块属性组合各个子系统，既保持零字典查找开销，又具备统一生命周期管理：

```csharp
public interface IPlayerModule
{
    void OnLoaded(PlayerSaveAggregate save) { }
    void OnEnterWorld(GameWorld world) { }
    void OnTick(TimeSpan delta, long nowTimestamp) { }
    void OnLeaveWorld() { }
}

public sealed class PlayerInstance
{
    public long AccountId { get; }
    public GameWorld World { get; private set; }
    public PlayerUnitOfWork Persistence { get; }
    public DomainEventBus Events { get; } = new();

    public RosterModule Roster { get; }
    public FormationModule Formations { get; }
    public MovementModule Movement { get; }
    public TeleportModule Teleport { get; }
    public InventoryModule Inventory { get; }
    public CultivationModule Cultivation { get; }
    public CombatModule Combat { get; }
    public GachaModule Gacha { get; }
    public ActivityMailModule Activities { get; }

    private readonly IPlayerModule[] _modules;

    public void Tick(TimeSpan delta, long nowTimestamp)
    {
        foreach (var module in _modules)
            module.OnTick(delta, nowTimestamp);
    }
}
```

### 模式 2：特性驱动 `RpcRouter` + `RpcGuard` 中间件管线

参考 `CommandManager` 模式，在启动期一次性扫描程序集并构建 `FrozenDictionary<MintServerRpc, RpcRoute>`（运行时零反射、零额外堆分配）：

```csharp
[Flags]
public enum RpcGuard
{
    None = 0,
    RequirePossession = 1 << 0,
    RequireStateActor = 1 << 1,
    RequirePawnActor  = 1 << 2,
    RequirePersistent = 1 << 3
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class RpcHandlerAttribute(MintServerRpc rpc, RpcGuard guard = RpcGuard.RequirePossession) : Attribute
{
    public MintServerRpc Rpc { get; } = rpc;
    public RpcGuard Guard { get; } = guard;
}

public readonly record struct RpcContext(
    MintServerSession Session,
    PlayerInstance Player,
    NetworkGuid Actor,
    NetworkGuid Target,
    MintServerRpc Rpc,
    BitReader Reader);

public sealed class GachaRpcHandler
{
    [RpcHandler(MintServerRpc.ServerGashaponRPC, RpcGuard.RequirePossession | RpcGuard.RequireStateActor)]
    public void HandleGashapon(in RpcContext ctx)
    {
        var msgType = unchecked((int)ctx.Reader.U32());
        var args = SocialAndGachaWire.ReadWrapperArray(ctx.Reader);
        RpcWireGuards.EnsureFullyConsumed(ctx.Reader);
        ctx.Player.Gacha.HandleGashapon(msgType, args);
    }
}
```

`RpcRouter.Dispatch` 统一承担：
1. Profile RPC 编号反查与 `FrozenDictionary` 查表；
2. 根据 `RpcGuard` 自动执行接管状态、Actor/Archetype 归属、持久化账号前置检查；
3. 统一拦截 `InvalidDataException`、`ArgumentException`、`OverflowException`、`DBConcurrencyException`、`SqliteException` 并结构化输出日志。

### 模式 3：领域事件驱动 `ReplicationProjector`（根治伪解耦）

用语义化领域事件替代当前的 `IPlayerPacketProjection`（返回底层 `BitBuffer`）和外层 `ownedBefore` 旁路判断：

```csharp
// 1. Domain 层纯语义事件（不依赖 Wire / Transport）
public sealed record CharacterAcquiredEvent(IReadOnlyList<CharacterData> AddedCharacters);
public sealed record ActiveCharacterSwitchedEvent(string PreviousKey, string CurrentKey, uint Slot, uint Serial);
public sealed record InventoryStacksChangedEvent(IReadOnlyList<InventoryDelta> Deltas);
public sealed record TeleportRequestedEvent(TeleportKind Kind, UnrealVector Target, SceneDefinition? Scene, MapTeleportDefinition? NativePoint);

// 2. Protocol/Projectors 层单向订阅，统一编排 UE 复制与 RPC
public sealed class InventoryReplicationProjector
{
    public void Subscribe(PlayerInstance player, PlayerReplicationContext rep)
    {
        player.Events.On<CharacterAcquiredEvent>(e => rep.QueueNewCharacters(e.AddedCharacters));
        player.Events.On<InventoryStacksChangedEvent>(e => rep.QueueStackUpdates(e.Deltas));
    }
}
```

收益：
- 抽卡、活动、邮件、GM 指令任何入口新增角色或变更库存，都会通过同一事件链路自动同步客户端，彻底消除漏发或重复投影代码；
- 领域层单测不再需要构造伪 `ActorChannel` 或 `PlayerPacketProjection`，只需断言发布的领域事件即可。

### 模式 4：按模块脏追踪的持久化 + 强事务/异步 Checkpoint 分离

针对 `PlayerPersistence.Update()` 全量 JSON 拷贝与单 UDP 线程同步落盘问题，做三项改进：

1. **强类型模块状态缓存**：保留 SQLite `player_features` 表结构向后兼容，但在 `PlayerUnitOfWork` 内按模块缓存已反序列化的强类型状态对象，修改哪个模块只序列化并更新对应的表/行（如仅改 `gacha.v1` 时不重写 27 个角色行与全量背包）。
2. **局部增量校验**：修改单个角色养成数据时，只对该目标角色执行属性与技能前置校验，不再每次 `Update` 全量重算 27 个角色。
3. **双轨写盘策略**：
   - **关键事务（抽卡、养成、编队、换角、邮件领奖、消费）**：继续保持“候选校验 → 事务提交 → 成功发布”，确保严格原子性与失败回滚；
   - **高频低敏状态（每 5 秒移动位置 Checkpoint、UI 解锁已读）**：在世界线程提取几十字节的不可变记录，写入后台单消费者 `Channel<CheckpointJob>` 异步落盘；会话断开或关服时执行同步 `FlushAsync` 保证不丢数据；
   - **SQLite 调优与拆分**：将 `MintServerDatabase` 拆为 `SqliteConnectionHost`、`SqliteSchemaMigrator` 与各域 Repository；在 WAL 模式下评估使用 `PRAGMA synchronous=NORMAL` 显著降低 fsync 抖动。

### 模式 5：DI 组合根 + UDP 零分配 I/O 解耦 + WebServer 并发化

1. **DI 与统一服务托管**：在 `Program` 引入轻量 `Microsoft.Extensions.DependencyInjection`（或 `Microsoft.Extensions.Hosting`），将 `MintServerUdpServer`、`GameSdkServer`、`ChatSdkServer`、`PatcherServer` 统一纳入 `IHostedService`（保持 `UDP → SDK → HTTP` 顺序启动与逆序优雅关闭），取代手工 `Stack<IDisposable>` 与 250ms 轮询。
2. **UDP 收发零分配与 Mailbox 分离**：在 `MintServerUdpServer` 中以 `ArrayPool<byte>.Shared` 替代每包 `buffer.AsSpan(0, count).ToArray()`；将 Socket 接收线程与世界 20Hz（50ms）逻辑循环解耦为 `I/O → Channel → WorldLoop`，为后续按地图/副本分片多线程打下基础。
3. **WebServer 并发路由升级**：将 `PatcherServer` 的顺序 `HttpListener` 循环改为并发派发或迁至 .NET 10 内置 ASP.NET Core Minimal API（路由模块化、原生支持并发、超时与 HTTPS）。

---

## 五、分阶段渐进式重构路线图

为保障 1.5.14 现有实机进门基线与全套夹具零破坏，按**低风险 → 高收益**分为 4 个独立可验收阶段推进：

### 阶段 P0：拆解巨石类与路由升级（优先落地，风险最低）

- **核心任务**
  1. 将 `MintServerPlayerService` 内部按职责拆分为 `PlayerRosterState`、`PlayerFormationService`、`PlayerMovementService`、`PlayerTeleportService` 四个协作类（对外先保留转发属性/方法，零破坏现有调用点）。
  2. 修复 `PlayerInitializationSender` 反向调用 `Recv.Player.SocialRpcHandler.QueueInitialState` 的越界依赖，将社交初始同步下沉到 `Send` 层。
  3. 将 `RpcDispatcher` 126 行 `switch` 升级为 `[RpcHandler]` + `RpcGuard` 自动注册路由表，收拢各 Handler 重复的前置校验与异常处理。
- **不触碰红线**：不改 `NteProtocol`、不改 `ActorChannel`、不改 SQLite Schema、不改任何协议字节。
- **验证门禁**
  ```powershell
  dotnet build MintServer.sln -c Debug --no-restore
  python -m unittest tests/test_architecture.py -v
  dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build
  python tools/verify_entry_1514.py
  ```

### 阶段 P1：领域层与 UE 复制层彻底解耦

- **核心任务**
  1. 引入 `DomainEventBus` 与 `Protocol/Projectors`，把业务层中直接调用 `world.Objects[...].Rpcs.Add`、`MintServerConnection` 和 `ActorChannel` 的代码迁移到 `Projectors` 与 `Replication` 子域，逐步退役返回 `BitBuffer` 的 `IPlayerPacketProjection`。
  2. 将 `MintServerWorld` 拆分为 `GameWorld`（共享世界/地图/DataLayers）与 `PlayerInstance`（单玩家聚合根 + `IPlayerModule` 列表）。
  3. 扩充 `tests/test_architecture.py`，以静态规则锁死 `Domain` 对 `Transport`/`Replication`/`Protocol` 的零依赖。
- **不触碰红线**：不改 UDP 线缆编码与 `Resources/` 格式。
- **验证门禁**：全量 `MintServer.Tests` + 全量 `tests/test_*.py` + 全部核心回环（`verify_mintserver.py`、`verify_current_client.py`、`verify_entry_1514.py`、`verify_character_switch.py`、`verify_map_movement.py`、`verify_map_teleport.py`）。

### 阶段 P2：资产独立与持久化提速

- **核心任务**
  1. 将 `GameServer/Game/MintServer/Assets/` 独立为 `GameData` 程序集，分离 `Catalogs`（只读查询）与 `Loaders`（Dumper/Legacy 解析器），确保解析临时对象在加载函数退出后自然可回收。
  2. 重构 `PlayerPersistence` 为按模块脏追踪 + 局部规则校验的 `PlayerUnitOfWork`，并将 5 秒移动位置 Checkpoint 接入后台单消费者异步写队列（断线/关服强制 Flush）。
  3. 按职责拆分 `MintServerDatabase.cs` 为连接主机、迁移器与各域仓储，全面替换 `GameServer`/`WebServer` 对具体类 `MintServerDatabase` 的直接引用为接口端口。
- **不触碰红线**：保持 SQLite `SchemaVersion = 2` 与现有数据库、旧 JSON 账号的完全兼容。
- **验证门禁**：`--database`、`--gacha`、`--position-persistence`、`--character-cultivation`、`--dumper-assets` 及对应 Python 回环全量通过。

### 阶段 P3：DI 宿主、并发管线与多人世界就绪

- **核心任务**
  1. `Program` 接入 DI 容器与统一 `IHostedService` 启停管理，拆分 CLI 参数解析器。
  2. `MintServerUdpServer` 引入 `ArrayPool<byte>` 与 I/O/逻辑双阶段 `Channel` Mailbox。
  3. `PatcherServer` 升级并发请求处理（或轻量 ASP.NET Core Minimal API）。
  4. 基于 P1 拆出的 `GameWorld`，规划多 `PlayerInstance` 共享世界与 AOI/ActorChannel 广播同步原型。
- **不触碰红线**：保持 `start-1.5.14.cmd`、`Config/MintServer.json` 键名与 `--check-profile` 语义兼容。
- **验证门禁**：`--check-profile` + 全套 C#/Python 单测与回环脚本全部通过；多人同屏与完整玩法需后续安排真实客户端实机验收。

---

## 当前实施状态（按本轮源码核对）

以下状态区分已落地代码与仍待完成的架构目标；“骨架/首轮”不代表该阶段全部完成。

| 阶段 | 当前状态 | 已落地 | 剩余边界 |
| --- | --- | --- | --- |
| P0 | 首轮完成，业务拆分仍是渐进式 | `RpcHandler` 自动路由与共享 `RpcGuard`；社交初始同步移入 Send；编队、移动、传送抽到协作服务； | `MintServerPlayerService` 仍保留网络/角色生命周期门面与部分复杂职责，继续拆分需维持现有换角/生成行为。 |
| P1 | 部分完成 | `DomainEventBus`、角色获取事件及 Send 层投影；`PlayerInstance` 生命周期和 `IPlayerModule`；共享 `GameWorld` 持有会话成员；事件投影在会话释放时退订。 | 事件尚未覆盖活动/邮件/库存等全部变更；`IPlayerPacketProjection` 仍暴露 `BitBuffer`，`MintServerWorld` 和换角路径仍耦合复制/连接，未达到 Domain 与 Replication 完全隔离。 |
| P2 | 部分完成 | 新 `MintServerGameData` 程序集及独立 `Catalogs`/`Loaders` 命名空间；SQLite 连接主机、迁移器、分域 partial 与存储端口；单消费者位置 Checkpoint 队列与 Flush。 | `PlayerPersistence` 仍以完整快照校验/保存为主，没有按模块脏追踪、局部 SQL 更新或增量规则校验。 |
| P3 | 首轮就绪 | `IHost`/`IHostedService` 按服务注册顺序启停，独立 CLI 参数解析；UDP `ArrayPool<byte>` 与有界 I/O→World 队列；Patcher 有界并发 worker。 | `GameWorld` 目前只有共享目录/成员注册，没有 AOI、跨会话 `ActorChannel` 广播或多人同屏原型；这些需要单独的协议与实机验收设计。 |

本轮仍遵守 SQLite `SchemaVersion = 2`、已有线缆编码和资源格式，不把离线回归/本地回环表述为真实客户端验收。后续 P1 深化、P2 脏追踪与 P3 AOI 应作为独立架构切面实施，避免在同一变更中重写现有 ActorChannel 与持久化事务。

---
## 六、风险控制与执行原则

1. **一次只动一个架构切面**：每个阶段（乃至阶段内每个子任务）保持可独立编译、可全量跑通回归，不在单次改动中同时混改协议编码与业务分层。
2. **优先补契约测试再重构**：拆分 `MintServerPlayerService` 或替换 `PlayerPersistence` 前，先核对现有 `MintServer.Tests` 覆盖边界；遇缺失断言先补测试再动代码。
3. **如实标注验证层级**：任何阶段完成后，汇报均严格区分“编译/单测/协议夹具/本机回环通过”与“真实客户端实机未验收”，不得将回环通过等同于实机可用。
