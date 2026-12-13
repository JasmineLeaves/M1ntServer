# 协议更新进度

> 2026-11-15 后续补采已接入，当前 profile 已可启动；此前“缺关键布局/不可启动”状态是历史记录，最新状态见 docs/CURRENT_CLIENT_ADAPTATION.md。

> 2026-11-15 更新：RPC/句柄已接入按构建选择的代码；网络版本委托值 0、GameSDK 扩展字段及 RPC 编码上界已有离线代码依据。完整世界仍缺关键复制布局；当前状态见 [适配报告](../../CURRENT_CLIENT_ADAPTATION.md)。下文保留前一轮证据记录。

| 项目 | 实现 / 分析 | 自动测试 | 客户端验收 |
| --- | --- | --- | --- |
| 目标文件指纹与基线登记 | [x] | — | — |
| 游戏版本身份 | [?] | — | — |
| 当前 native RPC 注册 / 参数 | [x] 5 类、16 个关注声明 | 实际文件提取通过 | — |
| CppSDK 来源与参数 / 嵌套结构 | [x] manifest 与目标 SHA-256 匹配；导入 16 个 RPC、15 个相关结构 | 声明与断言核对；来源漂移检查 | 未执行 |
| Network.hpp 元数据 E17 | [x] 1506 RPC、1067 属性、六类数组；446 个 RepIndex 标记已校验 | 头文件、manifest、原始运行时记录交叉核对 | 未执行 |
| Network.hpp 运行时映射 E17 | [~] 43 份类缓存 / 1649 字段索引，8 份布局 / 301 句柄；完整启动链覆盖不足 | 原始记录字节与计数核对；PacketMappingVerified=false | 未执行 |
| 迁移清单生成器 | [x] 16 个 RPC（10 项变化）、30 个绑定句柄（22 项变化）及缺失清单 | 生成与 --check；隔离迁移回归 | 未执行 |
| 当前线路索引 / 复制句柄 / SDK 布局 | [~] 离线代码可分析；已有部分运行时映射；仍缺关键对象复制布局、有效版本和 GameSDK 字段 | [ ] | [ ] |
| 只读代码页采集 | [x] 获授权后对 PID 15572 只读采集主模块可执行区，离线分析副本已生成 | 采集器自测通过；源文件/副本 SHA-256 已记录 | 未执行客户端验收 |
| 运行时反射 / RPC 索引 / 复制句柄 / SDK 布局 | [~] 离线代码分析已推进；已导入部分 FClassNetCache / FRepLayout；完整启动链与 SDK 字段仍缺 | [ ] | [ ] |
| 服务端新 profile | [ ] | [ ] | [ ] |

客户端目标：`C:\Program Files\Neverness To Everness\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe`，SHA-256 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。

采集副本：`.local/client-protocol-analysis/64ed3cae0b5f/HTGame.code-snapshot.exe`，SHA-256 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`。仅覆盖主模块可执行区，供离线分析，不是可运行客户端。该副本支持对部分初始化代码做静态反编译；它没有采集 UObject 堆、运行时反射表、网络流量或 SDK 结构。

以 `out/protocol.spec.yaml` 的已确认字段为更新依据，未知值不进入运行协议。`.local/native-net-cache-candidate.json` 中的索引仍是候选值，不能视为线路索引。

用户提供的 CppSDK 已作为证据导入；工具和对照见 [SDK 兼容分析](docs/evidence/cpp-sdk-compatibility.md)。后续 E17 已补充部分运行时网络编号和句柄，但完整布局与线路编码证据仍不足，服务端新 profile 尚未启用。

最新版 Network.hpp 已纳入运行时导入与迁移生成。RepIndex 和 ClassNetFields Position 仍不作为线路编号；RPC 与句柄直接来自 RuntimeFieldIndices / RuntimeRepHandles。关键对象布局、自定义序列化、派生类完整上界和有效 NetworkVersion 仍缺，具体见 SDK 对照 E17。
