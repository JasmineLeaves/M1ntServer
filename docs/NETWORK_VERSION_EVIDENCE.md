# Local NetworkVersion 确认记录（2026-11-15）

后续原版本地账号适配新增 `native-current`，从本记录的原始稳定缓存、getter/Hello 指令关系生成版本 `1039291632`，复用同构建的不可变 RPC/布局表。原 current 和 Symphonic 仍保持 0；没有把客户端缓存观测改写成官方服务端版本证据。Native 独立解码回环已覆盖该版本的挑战和控制登录，真实客户端仍未验收，见 [原版本地登录](NATIVE_LOGIN.md)。

**[V] 当前同哈希客户端的 Local NetworkVersion 为 `1039291632`（`0x3DF254F0`）。** 这是客户端已初始化缓存的观测值；服务端版本、实际包往返和客户端兼容性均未验证。

目标主程序 SHA-256：`64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。来源为用户提供的 `G:/EbonCore-Dumper/out/reflection/network_version_live_20261115_022646/network_version.json` 和 `G:/EbonCore-Dumper/out/sdk/CppSDK_NetworkVersion_20261115`。

## 本项目复核

只读取已有文件，调用随采集器提供的纯 Python 离线校验函数，重验目标哈希、ASLR base、getter/Hello 指令形状、RIP 目标、模块边界和双读缓存。SDK manifest、network_metadata.json 与 Network.hpp 的值和验证标志交叉一致；DLL、原始版本记录与 Network.hpp 的文件指纹与用户确认清单匹配。

| 项目 | 已确认值 |
| --- | --- |
| 模块基址 | `0x140000000`，地址按 RVA 绑定 |
| GetLocalNetworkVersion getter RVA | `0x16414A0` |
| Hello 调用 RVA | `0x60A75B0`，调用同一 getter |
| 缓存标志 / 值 RVA | `0x10291560` / `0x10291564` |
| 两次缓存原始字节 | 均为 `01000000f054f23d` |
| 有效标志 / UInt32 LE 值 | `1` / `1039291632` |
| 新 DLL | `G:/EbonCore-Dumper/build/candidate-network-version-final/EbonDumper.dll` |
| DLL SHA-256 | `41aabe4178b9884c6a820bdfc2745a647da52ae654110cffe1854499bc89e380` |

完整原始版本记录、来源指纹和边界保存在 [本地版本证据](protocol-update/2026-11-15/out/local-network-version-evidence.json)。没有访问游戏进程、调用游戏函数、重新采集或执行 DLL。

## 对此前版本 0 结论的修正

此前离线 native 证据证明 SDK 初始化路径可以安装返回 0 的版本委托。新的 getter 证据确认：**已初始化缓存的返回路径先于委托路径**。因此，返回 0 的委托不能证明本次客户端有效本地版本为 0；本次实际缓存为 1039291632。

当前 C# profile 的 `NetworkVersion` 仍为 0，StatelessHandshake 使用该字段发送挑战包。这是现有实现的配置值，不能视为已验证的服务端版本。此前使用版本 0 的命令行回环只证明该测试输入下的服务端行为，不证明匹配真实客户端。本次确认记录不直接替换服务端值，也不据此推定 StatelessHandshake 与 Hello 两个位置的实际收发版本。

新 SDK 中的运行时 RPC 索引、复制句柄和类缓存统计为 0；它补充 Local NetworkVersion 证据，不覆盖此前承载运行时布局映射的 SDK 来源。

## 验证状态

| 检查 | 状态 |
| --- | --- |
| 本轮离线版本重验、SDK 与已记录文件指纹交叉核对 | 通过 |
| Dumper 全量回归 | 既有日志确认 97 项通过（47.976 秒）；本轮未重跑 |
| Network.hpp 严格编译与运行 | 用户与既有报告确认通过；本轮核对编译脚本和静态断言，未重新编译或执行 |
| 服务端版本及包往返 | 未验证 |
| 真实客户端连接本服务端并进场景 | 未验证 |

本轮修改仅为证据和文档记录，服务端配置、生成元数据及发送行为保持现状。待后续握手字段与包往返证据明确后，再单独决定服务端版本调整。项目文档改动前副本位于 `.local/network-version-record/20261115-024348/`。
