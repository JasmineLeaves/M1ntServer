# 好友 RPC 与 ChatSDK 静态逆向证据（2026-12-13）

本文件记录对 1.5.14 客户端解包镜像与 ChatSDK 原生库的只读静态逆向结果，用于补齐 [docs/SOCIAL_SYSTEM.md](../../SOCIAL_SYSTEM.md) 中列出的协议缺口。

## 1. 证据来源

| 目标 | 文件路径 | 说明 |
| --- | --- | --- |
| 游戏主程序（解包镜像） | `G:\EbonCore-Dumper\out\HTGame_unpacked.exe` | 完整 `.std` 代码段（ImageBase `0x140000000`） |
| 反射枚举转储 | `G:\EbonCore-Dumper\out\sdk\cpp_injected_20261122_165347_20368\Enums.hpp` | `EParameterType`、`EFriendState`、`EFriendResultCode` |
| ChatSDK 包装库 | `HT\Binaries\Win64\WPChatSDK_64.dll` | 175,200 B，PWSDK C 接口包装 |
| ChatSDK 核心库 | `NTELauncher\mxcore_64.dll` | 12,937,312 B，完美世界 IM（`pwim_proto`）核心实现 |

---

## 2. `FParameterWrapper` / `FParameterWrapperArray` / `FHottaRpcMessage` 线路序列化

### 2.1 `EParameterType`（`uint8`，0..38）

| 值 | 名称 | 值 | 名称 | 值 | 名称 |
| --- | --- | --- | --- | --- | --- |
| 0 | `None` | 13 | `Double` | 26 | `Timespan` |
| 1 | `Bool` | 14 | `String` | 27 | `IntPoint` |
| 2 | `AnsiChar` | 15 | `Name` | 28 | `IntRect` |
| 3 | `WideChar` | 16 | `Text` | 29 | `Guid` |
| 4 | `Int8` | 17 | `Vector` | 30 | `NetworkGUID` |
| 5 | `Int16` | 18 | `Vector2D` | 31 | `Enum` |
| 6 | `Int32` | 19 | `Vector4` | 32 | `Nullptr` |
| 7 | `Int64` | 20 | `IntVector` | 33 | `AnsiString` |
| 8 | `UInt8` | 21 | `TwoVectors` | 34 | `WideString` |
| 9 | `UInt16` | 22 | `Rotator` | 35 (`0x23`) | `Object` |
| 10 | `UInt32` | 23 | `Transform` | 36 (`0x24`) | `Array` |
| 11 | `UInt64` | 24 | `Matrix` | 37 (`0x25`) | `ObjectArray` |
| 12 | `Float` | 25 | `DateTime` | 38 (`0x26`) | `Custom` |

### 2.2 `FParameterWrapper::NetSerialize` 实测线路格式

依据 `HTGame_unpacked.exe` RVA `0x6bdc130`（及 `0x6bca780`）：

1. **`uint8 ParamType`**（偏移 `+0x00`）：1 字节 `EParameterType`。
2. **条件 `FName CustomTypeName`**（偏移 `+0x04`）：当 `ParamType ∈ {36 (Array), 37 (ObjectArray), 38 (Custom)}` 时，调用 `Ar->vtable[0x170]` 序列化 `FName`。
3. **载荷分支**：
   - 若 `ParamType == 35 (Object)`：通过 `UPackageMap`（`r15`）序列化对象引用。
   - 否则：调用 `0x155c340` 序列化 `TArray<uint8> BinaryData`（偏移 `+0x10`）。

### 2.3 `FHottaRpcMessage` 结构

- 继承 `FParameterWrapperArray`（偏移 `0x00`：`TArray<FParameterWrapper> ParameterWrappers`；偏移 `0x10`：`int32 ReadParameterIndex`）；
- 偏移 `0x18`：`int32 Type`（子消息编号）。

---

## 3. 好友 RPC（`Server_Friend_RPC` / `Client_Friend_RPC`）

- **反射入口（1.5.14）**：
  - `Server_Friend_RPC`：PlayerState RPC `494`；解包镜像包装函数 RVA `0x99d0fe0`（24 处调用点，已观测子消息 `Type` 含 `0x33 (51)`、`0x34 (52)`、`0x3b (59)` 等）。
  - `Client_Friend_RPC`：PlayerState RPC `162`；解包镜像包装函数 RVA `0x9992400`。
  - `FHTFriendInfo`：反射名位于 RVA `0xd2fd6e0`，总大小 `0x270`。
- **反射枚举**：
  - `EFriendState`：`Stranger=0, Apply=1, BeApply=2, Reject=3, Friend=4, Delete=5, Blacklist=6, InBlacklist=7, RecentContacts=8, PlayStation=9, PlayStation_Blacklist=10, Recommend=11`
  - `EFriendResultCode`：`Success=0, InSpecialScene=1, TeamNumMax=2, RoomNotExist=3`
- **动态捕获**：`G:\EbonCore-Dumper\native\dumper\ebon_rpc_sample_capture.hpp` 已内置 `friend-capture-v2`（`game_rpc_sample_friend_only=1`），可直接捕获 `Server_Friend_RPC` 与 `Client_Friend_RPC` 的 `Type`、`EParameterType`、`CustomTypeName` 及 `BinaryData` 原始字节。

---

## 4. ChatSDK（`WPChatSDK_64.dll` → `mxcore_64.dll` / `pwim_proto`）

### 4.1 HTTP REST 端点（路由、鉴权、会话、历史与黑名单）

- **路由与用户**：`/user/rest/route`、`/user/rest/logout`、`/user/rest/userinfo`、`/user/rest/userinfos`、`/user/rest/isonline`、`/user/rest/isonlineBatch`、`/user/rest/addblack`、`/user/rest/cancelblack`、`/user/rest/blacklistV2`、`/user/rest/userPushConfig`、`/user/rest/updateNeedPush`、`/user/rest/syncUserSilenceList`
- **会话与历史消息**：`/session/rest/getsessionsV2`、`/session/rest/sessioninfo`、`/session/rest/createsession`、`/session/rest/updatesession`、`/session/rest/clearsession`、`/msg/rest/historymsgs`、`/msg/rest/sessionhistorymsgs`、`/msg/rest/synchistorymsgs`、`/msg/rest/getunreadmsgs`、`/msg/rest/recall`、`/msg/rest/groupAdminRecall`、`/msg/rest/uptoken`、`/msg/rest/cdntoken`
- **频道、群组与通知**：`/channel/rest/channelHistoryMsg`、`/channel/rest/memberList`、`/channel/rest/memberCount`、`/channel/rest/recall`、`/group/rest/grouplist`、`/group/rest/memberlist`、`/group/rest/memberlistV2`、`/group/rest/onlinelist`、`/notice/rest/session`、`/push/device/save`、`/signal/rest/custom`

### 4.2 长连接帧与 Protobuf 协议（`wanmei-im.proto` / `wanmei-notice.proto`）

- **TCP 帧头观测（`mxcore_64.dll` 日志串）**：
  `recv packet. crc (modbus)=%x cmd=%d, type=%d, subtype=%d, uidseq=%d, headerlen=%d, bodylen=%d`（含固定头加解密校验 `bad fixed header decrypt`）。
- **核心指令 `CmdEnum`**：
  `MSG=0`, `LOGIN=1`, `LOGOUT=2`, `ACK=3`, `SYNC=4`, `SIGNAL=5`, `CHANNEL_JOIN_CMD=6`, `CHANNEL_QUIT_CMD=7`, `CHANNEL_MSG_CMD=8`, `CHANNEL_JOIN_ACK=9`, `CHANNEL_QUIT_ACK=10`, `CHANNEL_MSG_ACK=11`, `CHANNEL_MSG_REQUEST=12`, `CHANNEL_MSG_LIST_CMD=13`, `NOTICE_MSG_CMD=14`, `NOTICE_MSG_ACK=15`, `LOG_UPLOAD_ACK=16`, `CHANNEL_PUSH_MSG_LIST_CMD=17`, `KEEPALIVE=-99`。
- **消息类型**：
  - `TypeEnum`：`NOTICE=0`, `CHAT=1`（私聊）, `GROUPCHAT=2`, `ROOM=3`
  - `SubTypeEnum`：`DEFAULT=0`, `TEXT=1`, `FACE=2`, `IMAGE=3`, `LOCATION=4`, `VOICE=5`, `VIDEO=6`, `FILES=7`, `EVENT=8`, `THROUGH=9`, `ANNOUNCEMENT=10`, `DIY=100`
- **认证与回执**：
  - 上行 `User`：`uid=1, token=2, appId=3, loginType=4, deviceType=5, deviceId=6, sequence=7, requestId=8, appVersion=9, country=10, deviceInfo=11, subAppId=12, pbVersion=13`
  - 下行 `Ack`（`type=4, stateCode=5, userAck=6, messageAck=7, roomMsgAck=8, signalAck=9`）内含 `UserAck`（`uid=1, deviceId=2, sessionKey=3, serverTime=4, requestId=5, unReadMsgSize=7, rsaPrivateKey=8, appConfig=9, appCommonConfig=10, uidSeq=11`）
- **私聊与推送**：
  - `IMMessage`：`appId=1, from=2, to=3, deviceId=4, type=5, subType=6, title=7, msgId=8, content=9, data=10, serverTime=11, serverSeq=12, clientTime=13, clientMsgId=14, clientSeq=15, atAll=16, atUserList=17, isCancel=18, pushType=19, offlinePushInfo=20, deviceType=21, msgUnReadNum=22, extend1..10=23..32, requestId=33, uid=34, subAppId=35, isAuditFailed=36, quoteMsgId=37, logInfo=38`
  - `MessageList`：`to=1, deviceId=2, repeated IMMessage msg=3, appId=4, subAppId=5`
  - `MessageAck`：`msgId=1, type=2, requestId=3, serverTime=4, sequence=5, code=6, codeMessage=7`

---

## 5. 仍需动态实机抓包确认的剩余项

1. 全部 24 处 `Server_Friend_RPC` 调用点与 `Client_Friend_RPC` 回包中 `FHTFriendInfo` 内部 `0x270` 字节的逐字段实机样本（可用 `EbonCore-Dumper` 的 `friend-capture-v2` 实机采集）。
2. ChatSDK 运行时实际连接的 `/user/rest/route` 主机、HTTP 请求头/JSON 体以及 TCP 帧头加密密钥与实机推送样本（可用 `EbonCore-Dumper` 新增的 ChatSDK 捕获模块实机采集）。
