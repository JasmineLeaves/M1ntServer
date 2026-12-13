# M 键地图初始化证据

2026-11-21。采用现有离线 PE 分析副本、当前 SDK 和已保存的网络缓存；没有运行、修改、注入或重新采集游戏客户端。以下为普通本地 IDA / Capstone / SDK 检查，不是 REA Evidence 记录。

## 原生路径

| 位置 | 观察 |
| --- | --- |
| `HTPlayerController.Input_Map` 反射入口 `0x14993c500`，实际实现 `0x1480b9670` | 转入 HUD 地图打开路径；不是向服务端发一个“打开地图”请求 |
| HUD 通用 UI 门控 `0x148b49bf0`，汇编 `0x148b4a375` | `BigMap` 分支调用 `IsFuncUnlocked(ditu)` |
| `IsFuncUnlocked` `0x1481ef2a0` | 在 `PlayerState+0x75e0` 的原生解锁数组内查找 ID |
| `ClientFunctionUnlock` 反射入口 `0x1499e8430` | 将一个 `FName` 参数转发到虚函数表 `+0x1338` |
| 当前 PlayerState 虚表 `0x14eacfb20`，实现 `0x1481e1b30` | 向同一解锁数组插入 ID，再调用两个解锁委托 |
| `CppSDK/Parameters.hpp:39073` | 参数 `FunctionID` 为 `FName`，内存大小 8；不等于网络载荷大小 |
| 仓库 `cpp-sdk-evidence.json` 的 `runtime_field_indices` | `/Script/HTGame.HTPlayerState.ClientFunctionUnlock` 属于 PlayerState，已观察 FieldNetIndex 300，checksum 1903095087 |

SDK 来源为 `G:/EbonCore-Dumper/out/sdk/CppSDK`，函数反射来源为 `out/reflection/network_layouts_20261115_004927/network_snapshot_1/types.jsonl`。分析快照 SHA256、源报告 SHA256、函数区域哈希和资源行来源保存在 [protocol.spec.json](protocol.spec.json)。反编译和汇编记录位于项目忽略目录 `.local/map-key-20261121/`。

当前资源中的 `ditu` 行打开 `BigMap`，原始解锁条件包含任务 `q110027`。服务端默认 `ShowAllGameUi` 采用资源全 ID 同步；本次补齐原生地图通知，不通过伪造任务完成状态来满足门控。

## 修复与限制

此前 `PlayerInitializationSender` 只排入通用解锁属性，没有显式发送地图的原生激活事件。现在按配置与资源 ID，在已有初始化消息后、完成标记前追加通知；保持原有消息的相对次序。当前 profile 通过生成器从同构建的缓存证据绑定 RPC，参考 profile 保持原字节。

工作期间，同一工作区另有 `FunctionUnlockArray` 从旧 `FString` 数组调整为当前完整 `FName` 数组的修改。本次保留它，并验证最终组合；不能把组合通过归因于原生通知单独生效。真实客户端报告的问题尚未在本次会话复现，按键打开效果待复测。HUD 还保留地图资源、模态界面、地图干扰及角色状态等检查。

## 验证

- 隔离目录 Debug restore / build 成功，零警告、零错误。
- 完整 C# 回归通过，含地图/传送 12 组、当前协议 18 组、Rust/C# 22 份固定对象快照逐字节比对。
- `python -m unittest discover -s tests -p "test_*.py" -v`：66 项通过。资源导入测试存在原有文件流 `ResourceWarning`，未计作构建警告。
- `generate_mintserver_layouts.py --check`、`verify_mintserver_protocols.py`、`generate_nte_profile.py --check` 通过。
- `generate_mintserver_vectors.py --reference .local/fadia-rs-reference --check`：固定 Rust 夹具来源指纹通过；本次没有重新生成夹具或编译 Rust。
- `verify_current_client.py`：11 项通过；独立 Python 解码器确认 PlayerState 通道 5、RPC 300、106 bit 参数、`ditu` 全名及完成标记之前的顺序。
- `verify_mintserver.py`：17 项基础 TCP/UDP 回环通过；`verify_map_teleport.py`：11 项传送回环通过。

新增通知的固定载荷为 `1500000090a5d1d5010000000000`，有效长度 106 bit，包含参数存在位、完整自定义 FName 和数字后缀。测试只使用临时配置、临时数据与独立回环端口，正常停止自己创建的服务。

实机验收点：更新服务端、重新进服，角色接管后按 `M`，观察地图打开与关闭；同时验证关闭 `ShowAllGameUi` 时不由服务端主动开放地图。当前状态：服务端实现与自动验证完成，实机未验收。
