# 当前证据

最新：E17 已取代 E16 的无运行时映射版本；E16 数字保留为历史记录。

| 编号 | 来源 | 已确认内容 | 档位 |
| --- | --- | --- | --- |
| E17 | 用户再次更新的 Network.hpp，SHA-256 `824170867cc2b4280c5206918a4f60b1ee2608d32a07055155136f146e4954e8`，及 manifest 引用的既有 `network_snapshot_1/runtime_mapping.json` | 1506 个 RPC、1067 个复制属性；43 份类缓存含 1649 个字段索引，其中 RPC 1203 个；8 份布局含 301 个有效句柄命令，含终止命令共 310 条。导入器将头文件与运行时导出原始字节、目标指纹和计数交叉核对。PacketMappingVerified=false；源反射采集 success=false、22 个错误，关键布局覆盖仍不完整 | Static verification of supplied runtime export; no new process access, packet verification or client acceptance |

| 编号 | 来源 | 已确认内容 | 档位 |
| --- | --- | --- | --- |
| E16 | 用户后续提供的 CppSDK/Network.hpp，SHA-256 `59ac151540de91063bbfe3fed3dc78c2d5711a9343c7b0472d3f46664a687456` | 1495 个 RPC 的 FieldNetIndex 全为 -1，1060 个属性的 RepLayoutHandle 全为 -1；453 个 RepIndex 标记 validated。1209 条 ClassNetFields 与 905 条 ClassRepRecords 是类表记录，不能将 Position 或 RepIndex 转成线路编号。HasObservedWireMapping=false；manifest 声明网络来源 reflection_capture_success=false、75 个错误 | Static analysis of supplied export; runtime mapping not observed |

| 编号 | 来源 | 已确认内容 | 档位 |
| --- | --- | --- | --- |
| E01 | 本机安装登记 | 启动器目录为 `C:\Program Files\Neverness To Everness` | Static |
| E02 | 安装目录 `HTGame.exe` | AMD64、282292320 字节，SHA-256 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec` | Static |
| E03 | 主程序版本资源 | ProductName 为异环，版本为 `UE5-CL-0`；不足以确定游戏版本 | Static |
| E04 | 主程序静态字符串 | 存在 Server_Heartbeat、Client_HeartbeatResponse、ServerRequestActorItems、ClientLoginReq 名称 | Static，仅名称存在 |
| E05 | 现有服务端与 fadia-rs | 当前 baseline 是 1.3.10；不能作为目标客户端的新协议证据 | Reference |
| E06 | 本机工具检查 | IDA 9.5 库可用；REA MCP 的 IDA 注册未配置，使用普通本机分析工具，不把结果冒称为 REA Evidence | Tool availability |

未执行客户端启动、注入、抓包或运行时 dump。静态字符串不证明字段编号、结构或协议兼容。

| E07 | `out/native-registration-evidence.json` | 从 5 个类的注册结构提取 16 个关注函数的方向、参数描述和地址；RPC 索引保持 null | Static，注册信息 |
| E08 | 静态主程序采样 | 心跳响应、心跳请求与若干布尔 setter 的文件代码前缀为零；入口处仍有加载代码。不能用这些零字节构造反编译结论 | Static，磁盘字节 |
| E09 | 当前进程清单 | 检测到 HTGame.exe PID 10872；未读取其内存，未操作客户端 | Process inventory only |
| E10 | ClientReliableQuestInfo 注册结构 | 参数描述包含 QuestsInProgress、四个 FName 名称及 bFromGM；参数区大小 56。当前参考初始化编码未显式处理 bFromGM | Static，参数签名；线路编码待证 |

| E11 | 首次标准权限采集尝试，PID 15572 | OpenProcess 返回 WinError 5，未读取进程内存；该次失败后停止，未尝试绕过 | Actual API result |

| E12 | 本机分析进程 / 启动器 manifest | 分析进程非管理员；NTEGame.exe 请求 requireAdministrator。可能存在权限级别差异，但尚未读取游戏 token，不能确认错误 5 的具体原因 | Local metadata；原因仅推测 |

| E13 | 经用户单独授权的一次管理员采集，PID 15572 | 目标路径与磁盘 SHA-256 匹配；只读 `QUERY_LIMITED_INFORMATION | VM_READ`，采集主模块可执行区至 `.local`。源 SHA-256 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`，副本 SHA-256 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`；未写进程、注入、读玩家堆或修改安装文件 | Runtime memory read, bounded to main-module executable sections |
| E14 | 代码页副本的离线 IDA 9.5 分析 | 可反编译部分网络版本初始化与 `_ClassNetCache` 名称引用；可见 `networkversionoverride` 配置入口及 Engine/GameNetworkVersion 初始化路径，但未提取当前有效数值、运行时类缓存、RPC 索引或 SDK 序列化字段 | Static analysis of captured code pages; values and runtime state unresolved |

`.local/native-net-cache-candidate.json` 与属性探针只用于后续分析导航；其 RPC 索引和句柄不是已确认的线上值，不进入运行 profile。

| E15 | 用户提供 `G:\EbonCore-Dumper\out\sdk\CppSDK`，导入报告 `out/cpp-sdk-evidence.json` | manifest 格式 2、主程序 SHA-256 与 E02 一致；16 个 RPC 参数名称及顺序匹配 E07，提取 15 个相关结构；任务 RPC 的 SDK 参数区为 0x31，bFromGM 在 0x30，区别于 native 注册大小 0x38。八个输入文件 SHA-256 已固定。未提供线路 RPC 编号、复制句柄、GameSDK 字段或有效网络版本 | Static analysis of supplied SDK; no SDK execution or client acceptance |
