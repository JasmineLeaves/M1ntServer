# 好友、聊天与账号指令

## 2026-12-19 1.6.5 好友系统、`MintServer-GMBot` 与私聊文本更新

### 证据来源（不含真实玩家 UID/昵称/聊天正文）

- `1.6.5` 实机反射与 `FieldNetIndex`：`Client_Friend_RPC = 165`、`Server_Friend_RPC = 509`、`Server_UserCache_RPC = 551`（`MintServer165.Generated.cs` 已有记录；运行时从 `fieldNetIndices` 派生接入 `RpcRoutes`）。
- 实机 `friend-capture-v3` 采样（`Server_Friend_RPC` / `Client_Friend_RPC` / `Server_UserCache_RPC` / `HTLocalPlayer::OnCustomData` `type=3/4`）与 `HTGame_unpacked.exe` 静态交叉核对：
  - `Server_Friend_RPC`：`RefreshList=51 [Int32(0)]`、`SendRequest=52 [Int64(uid)]`、`ReplyRequest=53 [Int64(uid), Bool(accept)]`、`RemoveFriend=54 [Int64(uid), Bool(addBlack)]`、`RecommendList=59 []`。
  - `Client_Friend_RPC`：`RefreshDelegate=46 [Int32(kind)]`、`RequestReply=48 [UInt64(uid), Bool(accept), Bool(isSelfReply)]`、`RemoveResult=49 [UInt64(uid), Bool(addBlack)]`、`RemarkUpdate=50 [Int64(uid), String(remark)]`、`OnlineState=51 [Int64(uid), Bool(isOnline), Bool(isOffline)]`、`RecommendRefresh=54 []`。
  - `Server_UserCache_RPC`：`ReadData=72 [Int64(uid), Enum(readType)]`（`100` 为详细资料，`103` 为来申请通知）。
  - `OnCustomData`（`type=3 FriendList`、`type=4 UserCache`）：FlatBuffers + LZ4 block + 末尾 4 字节小端解压长度（对齐 `0x9b086c0`）；`UserSummary` 头部版本标记 `0x01352894`、以 `UnlockMedalRecords` 计数 `0` 结束（对齐 `FUserSummary::Serialize` `0x8363550..0x8363a78`），无尾部版本标记；`UserDetail` 为 UE5.4+ tagged property 归档，以 `FString("None")` 结束，无尾部 `8`。
  - `Gateway_*` 枚举表与静态反汇编（`HTGame_unpacked.exe` `0x6b5a631` / `0x6b5b9f0`）：`Gateway_ServerCustomMsg = 1110` 是通用键值消息，`Gateway_ServerCustomMsgData = 1112` 才是 `OnCustomData(dataType, dataPtr, dataLen)` 通道，线路格式为 `[FlatBuffer(slot0=dataType, slot1=dataLen)][raw payload]`。
  - `AHTPlayerState::SyncFriendList`（`0x8205ad5..0x8205b07`）校验 `entry.Uid > 0 && summary.Uid > 0 && entry.Uid == summary.Uid`；因此服务端内部保持 `GmAccountId = 0`，线上协议统一映射为正整数 `SocialDefaults.GmWireUid = 1_000_000_000`（并在 `SocialRpcHandler` 中双向转换）。
  - `FriendList` 内部 FlatBuffers verifier（`0x6be8a40` / `0x6bce4a0`）将 `entry` 的 `slot 0 (state)` 按 4 字节校验、将 `slot 2 (remark)` 按标准 FlatBuffers `string` 校验（长度不含 `\0`，且必须在缓冲区内保留尾随 `\0`）；空备注若只写 `CreateByteVector([])` 会导致 `VerifyString` 越界并整包丢弃 `FriendList`，已改为 `FbBuilder.CreateString` 且 `state` 使用 `I32`。

### 本次改动

- 内置虚拟好友统一由 `SocialDefaults`（`Common/Database/SocialStore.cs`）提供：UID `0`、名称 **`MintServer-GMBot`**、头像薄荷 **`"1019"`**（`PlayerData.DefaultAvatarId`），并共享安全回复文本 `SocialDefaults.BuildBotReply`（不执行管理指令）。
- `SocialStore` / `ISocialStore` 补齐 `OutgoingRequests`、`Recommendations` 与 `ProfileDetails`（读取 `player.profile.v1` 签名、生日、头像框、名片、称号与角色数）。
- `NteProtocol/GameSdk/SocialCustomDataArchive.cs` 实现零依赖 FlatBuffers + 原始 LZ4 block 编码器（`FriendList`、`UserCache` 单条与推荐列表），通过 `GameSdkMapDelivery` 有界独立通道（`CustomDataReader`）交给 `GameSdkServer` 单写者发出。
- `SocialRpcHandler` / `SocialInitializationSender`：
  - 登录进入世界后发布初始 `FriendList`（始终包含在线的 `MintServer-GMBot`）。
  - 按实测编号处理 `51/52/53/54/59` 与 `Server_UserCache_RPC(72)`，并在双方在线时双向推送请求通知、同意结果与删除结果；拒绝删除/拉黑 `MintServer-GMBot`。
- `ChatSdkServer`（私聊文本）：
  - 统一使用 `SocialDefaults.GmName`（`MintServer-GMBot`）、头像 `"1019"` 与 `SocialDefaults.BuildBotReply`。
  - ChatSDK 对外使用好友列表 UID `1000000000` 表示 GM，而社交存储内部使用 ID `0`；统一映射收发消息、实时推送、会话、用户资料、在线查询与历史记录。未映射时，发送会因查找不到 ID 为 `1000000000` 的账号而回失败 ACK。
  - `/session/rest/getsessionsV2` 返回头像字段；`/msg/rest/historymsgs` 支持 `before` 游标并限制 `limit` 为 `1..100`。
  - 修复严格鉴权（`NativeLoginEnabled=true` 且 `NativeAccountAcceptAnyPassword=false`）下空 token 绕过登录的问题；非好友/拉黑/非法正文返回失败 `SendMsgAck` 而不是断开 TCP。
  - `ChatSdkEnabled` 默认启用；TCP/HTTP 地址仍默认绑定本机回环 `127.0.0.1:30032` 和 `127.0.0.1:30033`。需要停用时可在配置中显式设为 `false`。已启动进程不会热加载此默认值，需重启服务后生效。

### 尚未闭环的边界

- `GameSdkServer` 下发 `Gateway_ServerCustomMsgData (1112)` 已按 `HTGame_unpacked.exe` 静态反汇编与 `1.6.5` `OnCustomData` 样本对齐，但尚未完成重启后的真实游戏客户端实机验收。
- `Server_Friend_RPC` 的备注修改、解除拉黑、搜索与在线状态查询子消息编号尚未在实机采样中捕获，当前未猜测实现。
- 实机 `1.6.5` 捕获样本来自解包镜像 `HTGame_unpacked.exe`（`94e38635...`）之外的客户端版本，虽然 `OnCustomData` 内层载荷逐字节对齐 `1.6.5` 采样，仍需在 `1.6.5` 客户端上确认 `Gateway_ServerCustomMsgData (1112)` 外层帧及 `MintServer-GMBot` 头像 `"1019"` 渲染表现。
- 游戏客户端 ChatSDK（`WPChatSDK_64.dll` → `mxcore_64.dll`）默认连接的路由地址、请求头与固定头加密校验尚未完成实机重定向/抓包验收；服务端本地 `ChatSdkServer` 已通过环回测试。

## 2026-12-20 ChatSDK 默认启动修复

运行日志显示当前服务实例只启动了 UDP、GameSDK 和 HTTP，没有 ChatSDK 监听；该实例加载的配置未包含 `ChatSdkEnabled`，而此前 `bool` 默认值为 `false`，所以游戏好友列表能由 GameSDK 显示 GM，但独立文字聊天服务根本没有启动。现已将代码默认值改为 `true`，并添加缺省字段反序列化回归。既有运行配置文件未改动，正在运行的进程也不会热加载；重新构建并正常重启后才会启动本机 ChatSDK 端口。

这修复了服务端确定的首个阻塞点。ChatSDK 客户端路由、HTTP 请求头和固定头加密仍缺少同版本运行证据；本地合成环回通过不代表真实游戏文字发送已验收。

## 2026-12-13 好友状态

`Server_Friend_RPC` 只处理已有映射。`OnlineState` 仅允许查询自己、内置 GM 和已建立关系的好友。UDP 接收线程检查同一服务的活动会话，已建立 PlayerState 且未请求关闭或释放的账号视为在线。GM 保持在线。未确认的子消息既不发起申请也不回显。申请仍可使用现有 `/friend request` 指令。

接受、拒绝、删除和拉黑沿用 `SocialStore` 的双向关系事务。拒绝、删除和解除拉黑没有匹配记录时不确认成功。备注仅允许给已有好友设置，空白备注移除记录。`--gacha` 用两个合成会话验证加入、关闭、拉黑和备注。当前列表分支只同步数量，完整 `FHTFriendInfo`、申请子消息和 ChatSDK 聊天窗口仍未验收。已知证据见 [1.5.14 好友及 ChatSDK 资料](protocol-update/2026-12-13/friend-and-chatsdk-evidence.md)。

## 2026-11-21 初始实现

| 项目 | 服务端实现 | 自动验证 | 游戏客户端 |
| --- | --- | --- | --- |
| 本地 SSO 账号创建 | 唯一性、盐和密码哈希、运行中认证可见 | 密码→授权码→SDK token 测试 | 未操作客户端 |
| 好友状态 | 申请、接受、拒绝、双向删除、拉黑/解禁、持久化 | 事务、回滚、隔离验证 | 未接入 |
| GM 好友 | 所有账号的服务端好友列表包含虚拟 GM（ID 0） | 列表、机器人私聊隔离 | 尚不会出现在游戏 UI |
| 私聊 | 好友文字记录、分页历史、离线存储 | Unicode、双方隔离、拉黑、回滚 | ChatSDK 未接入，无游戏推送 |

指令见 [Command/README.md](../Command/README.md)。管理员命令经过已有有界 UDP 命令队列，由专用接收线程执行；不开放新 HTTP 管理接口、不修改玩家世界对象。

## 证据与限制

Confirmed by static analysis：`G:/EbonCore-Dumper/out/sdk/CppSDK_NetworkLayouts_20261115_004927/Parameters.hpp` 的 `Server_Friend_RPC` 和 `Client_Friend_RPC` 只暴露一个 `FHottaRpcMessage` 参数。`Types.hpp` 中该结构继承 `FParameterWrapperArray`，带整数 `Type`；数组元素带类型标签和原始字节。这些内存结构不能直接当线路编码。

同一 `Types.hpp` 的 `FHTFriendInfo` 只有 `std::byte Pad_0000[0x270]`，没有成员字段；多个保存的 SDK 同样只有占位。`Network.hpp` 有 RPC 索引，但不能确定子消息语义和自定义序列化。参考 `fadia-rs` 只有空聊天缓存及社交设置，没有好友/聊天处理器可移植。

Confirmed by static analysis：文字发送为 `ChatSDKWrapper.SendTextMessage` / `ChatCommunitySDK.SendChatMessage`，属于独立 ChatSDK；现有声明没有给出其认证、路由、消息或推送格式。游戏表情 RPC 不能代替通用文字聊天。

契约见 [social.spec.yaml](protocol-update/2026-11-21/social.spec.yaml)。本次不生成未经确认的好友 RPC，不修改 RPC profile、ACK、分片或初始化顺序，不操作已安装或运行中的客户端。

## 存储与业务

`MintServerDatabase` 事务迁移到 schema 2，只增加 `social_friends`、`social_requests`、`social_blocks`、`social_messages`。原有账号、角色、背包和扩展状态数据不重写。社交仓储与已有仓储共用一个 SQLite 连接、锁和事务机制。

GM 是 Game 层合成的档案，不占用真实账号 UID、没有密码或 token。消息表的空 sender/recipient 表示 GM，其他值通过账号外键校验；不能双方都为空。好友接受、删除、拉黑以及 GM 收信/回复均原子提交；保存失败不产生单向关系或半条对话。

普通聊天文字不进入管理员指令解释器。控制台是受信管理员边界；将来接客户端时必须使用已认证会话身份，不能让客户端指定任意发送者 UID。

创建账号复用现有 SSO 的 uppercase-invariant 身份、PBKDF2-SHA256（600000 次、16 字节随机盐、32 字节哈希）和登录验证。辅助脚本使用 `getpass`；控制台不记录密码；两种方式均拒绝覆盖已有账号。

## 下一步所需证据

- 好友子消息 `Type` 与参数类型标签的对应关系。
- `FParameterWrapperArray` / `FHTFriendInfo` 的线路序列化或完整请求/响应字节。
- ChatSDK 端点、认证、文本/历史格式和推送协议。
- 同一构建上的好友申请→接受→列表，以及发消息→接收→重连历史验收。

在此之前应标为“服务端状态可用，客户端未接入”。本轮检查结果见 [验证日志](protocol-update/2026-11-21/social-verification.md)。
