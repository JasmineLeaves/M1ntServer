# 好友、聊天与账号指令（2026-11-21）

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
