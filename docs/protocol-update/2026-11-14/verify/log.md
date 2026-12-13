# 本轮验证

## 2026-11-15 后续补采适配验收

新实机保存数据复核后，当前 profile 已接入 18 份布局投影和 172 个字段。48 Python、9 旧 C#、14 当前 C#、22 对象差分快照、16 旧回环及 8 当前 TCP/UDP 回归通过，构建零警告/错误。当前 --check-profile 退出 0。回环产物在本机临时目录 eboncore-eboncore-v4h1mo27（当前）和 eboncore-eboncore-ertg19yd（旧版）。真实客户端验收未执行，详细报告 docs/CURRENT_CLIENT_ADAPTATION.md。


## 2026-11-15 当前构建与 EbonCore 命名

源码、目录、工具与配置名统一为 EbonCore。Debug 构建 0 警告/0 错误；43 项 Python 回归、9 项既有 C#、7 项当前构建 C#、22 份 Rust/C# 对象快照与基础位流，以及 16 项 TCP/UDP/生命周期回归均通过。布局/来源/协议/当前 profile 生成检查通过。原始保存文件的 12 段代码、4 个缓存头和 30 条复制命令复核一致。

测试仅操作临时配置、独立端口和已有离线文件，没有操作真实客户端。当前 profile 因关键世界布局和复杂序列化缺项仍拒绝完整启动。CLI 输出保存于 `.local/current-client-adaptation/profile-cli-checks.json`；本轮详细状态见 `docs/CURRENT_CLIENT_ADAPTATION.md`。


## 最新运行时 Network.hpp 导入与迁移生成（E17）

Network.hpp 已由用户再次更新，SHA-256 为 `824170867cc2b4280c5206918a4f60b1ee2608d32a07055155136f146e4954e8`。manifest 引用的既有 `runtime_mapping.json` SHA-256 为 `f8236dcfaf2fcc129b3bc0ac65693e6f28809775959d88496aaace6c21dcadaf`。本轮只读取已有 SDK 和离线导出，没有再次采集进程或运行 SDK。

- 头文件的 1506 个 RPC、1067 个属性、1649 个字段索引、301 个句柄与 manifest 对应口径计数相符；其中 1203 个 RPC 有索引，27 个属性声明可直接关联句柄。
- 实际 `--runtime-mapping` 导入通过：43 份类缓存的构建指纹、连续索引、缓存头计数、字段 index / checksum 原始字节与头文件对应；8 份布局的 171 个 parent、310 条命令计数正确，301 条含句柄命令的原始字节与头文件交叉核对通过。
- `generate_eboncore_layouts.py --observed-evidence ... --output ...json` 生成 `out/runtime-profile-migration.json`：16 个关注 RPC（10 个索引变化）、30 个精确绑定的属性句柄（22 个变化），以及未覆盖的布局清单。生成后的 `--check` 通过；不改写 C# 运行元数据。
- `python -m unittest discover -s tests -p test_inspect_nte_sdk.py -q`：38 项通过，覆盖运行时表、原始记录漂移、目标不符、scope / parent 区分及缺失布局禁止回落旧编号。
- 原 layouts / vectors / protocols 来源检查通过；已有构建运行 9 项 C# 单测与 22 份 Rust/C# 字节差分通过。本轮未修改 C# 运行代码，未重新构建 C# 或运行 Rust 生成器；未执行远端 CI。
- 实际 SDK / 运行时报告的 `--check` 通过；16 项 TCP/UDP 与生命周期回归全部通过，使用独立临时目录与测试端口，正常停止测试创建的服务进程。
- 导出 PacketMappingVerified=false，网络来源仍报告 reflection_capture_success=false、22 个错误。自动导入和字节核对不代表原客户端已连接或进场景。

修改前文件备份与 SHA-256 清单位于 `.local/network-sdk-runtime-update-20261114/baseline.json`。仅按清单恢复本轮文件，保留其他改动；本轮新增 `tools/nte_profile_migration.py` 与迁移 JSON，不修改参考、运行配置或用户数据。运行 profile 保持 1.3.10，未提交或推送。

以下 E16 记录对应上一版 Network.hpp，仅作历史保留。

## 后续 Network.hpp 导入

- 实际只读导入与 `--check` 均通过；Network.hpp SHA-256 为 `59ac151540de91063bbfe3fed3dc78c2d5711a9343c7b0472d3f46664a687456`，九个 SDK 输入文件指纹已记录在 `out/cpp-sdk-evidence.json`。
- 1495 个 RPC、1060 个属性（453 个 RepIndex 标记已校验）、28 个 NetFields 类表 / 1209 条记录、46 个类复制表 / 905 条记录与 manifest 计数相符。RPC 方向及可靠性标志、已校验 RepIndex 与类记录核对通过。报告保留 16 个关注 RPC 与 145 个所属类属性。
- FieldNetIndex 和 RepLayoutHandle 全部为 -1，RpcId / RpcResponseId 全为 0，HasObservedWireMapping=false。manifest 的网络来源采集状态为 reflection_capture_success=false、reflection_errors=75；不把可用声明导入成功视为完整运行时映射成功。
- `python -m unittest discover -s tests -p test_inspect_nte_sdk.py -v`：25 项通过（原有 12 项及新增 13 项）；覆盖类位置 / RepIndex 与线路编号区分、来源漂移、缺失 / 不完整数组、标志和计数不一致、部分采集状态及未分配索引。
- layouts / vectors / protocols 三项来源检查通过；使用已有构建运行 9 项 C# 单测、22 份 Rust/C# 字节差分和 16 项 TCP/UDP 回归，全部通过。未改 C# 运行代码，本轮未重新构建或重新运行 Rust 生成器；未运行远端 CI。
- 更新证据导入工具与文档，保留 1.3.10 运行 profile。未编译 / 执行 SDK，未操作客户端，未修改安装文件、配置、用户存档或参考源码；未进行真实客户端验收，未提交或推送。

修改前文件与 SHA-256 清单保存在 `.local/network-sdk-update-20261114/baseline.json` 及相对路径备份中。回滚时只恢复该清单对应的本轮文件，保留其他工作；本轮新增 `tools/nte_sdk_network.py` 可在确认不再被导入器引用后移除。不批量清理用户 .local 数据。

## 用户提供的 CppSDK 导入（后续）

只读输入 `G:\EbonCore-Dumper\out\sdk\CppSDK` 的 manifest 与当前目标 SHA-256 匹配。`tools/inspect_nte_sdk.py` 导入 16 个关注 RPC 和 15 个相关结构；16 组参数名称及顺序与 native 注册证据相同，发现任务 RPC 内存参数大小 49 与 native 注册大小 56 的差异，分别保留。八个 SDK 文件指纹记录于 `out/cpp-sdk-evidence.json`。本次没有编译或调用 SDK，没有读取进程或修改客户端。

- SDK 实际输入导入与 `--check` 来源漂移检查通过。
- `python -m unittest discover -s tests -p test_inspect_nte_sdk.py -v`：12 项隔离导入回归通过，包含 Windows 换行兼容和反射路径依赖解析检查。
- 三项来源检查（layouts / vectors / protocols）通过；既有 9 项 C# 单测、22 份 Rust/C# 差分与 16 项 TCP/UDP 回归通过，均使用已有构建，本轮未重新构建 C#。
- 两份现有 CI 工作流已加入隔离导入回归；未运行远端 CI。
- 未切换 1.3.10 运行 profile。SDK 内存布局不证明线路编码；真实客户端验收未执行。

以下为先前取证过程的历史记录，采集最终状态见“后续管理员只读采集结果”。

- 原始 HTGame.exe 的 SHA-256 为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`，分析副本一致。
- 本机 IDA 9.5 库可打开分析副本，Hex-Rays 可用；未运行整个程序自动分析，没有执行客户端。
- `python tools/inspect_nte_client.py .local/client-protocol-analysis/64ed3cae0b5f/HTGame.exe --output docs/protocol-update/2026-11-14/out/native-registration-evidence.json`：实际输入通过，提取 5 类注册证据。
- `python -m py_compile tools/inspect_nte_client.py tools/capture_nte_code_snapshot.py`：通过。
- `capture_nte_code_snapshot.py --help`：通过。采集逻辑未对客户端执行，仍待明确授权。
- 当前 RPC 索引全部为 null，运行 profile 未激活，不把声明排序当成网络索引。
- 未改动客户端、现有运行配置、参考仓库或当前运行协议。没有以新客户端跑通登录或进场景。

回滚：运行协议与安装文件未变更；本轮仅新增分析工具、文档和本机 .local 分析副本，不需要恢复客户端。不得批量删除其他本机分析产物。

## 后续授权与工具自测

用户于后续消息“那你去拿”授权按已说明的只读范围获取协议证据。最新进程检查未发现 HTGame.exe，只看到 NTEGame.exe 启动器相关进程，未将它作为游戏主程序采集。

只读采集器已在本轮自行构建的无害 .NET 等待进程上运行成功：路径、映像大小、PE 标识、源文件哈希及产物清单校验通过；该进程通过标准输入正常退出。首次测试外围脚本的本机编码解码出现告警，改用显式 UTF-8 后完整重跑成功，验证日志为 `.local/collector-selftest-verified.log`。这些是工具自测，不是实际客户端采集成功。

## 实际客户端取证尝试

用户确认已打开后，检测到 HTGame.exe PID 15572。磁盘 SHA-256 再次与目标匹配，按预定 QUERY_LIMITED_INFORMATION | VM_READ 运行采集器。OpenProcess 返回 WinError 5（拒绝访问），在读取进程路径 / 模块 / 代码页之前停止。未改权限、提权、注入或尝试替代绕过方式；没有完整副本或 partial 文件，安装文件哈希未变。

原始日志：`.local/client-protocol-analysis/64ed3cae0b5f/runtime-capture.log`。结构化结果：同目录 `runtime-capture-attempt.json`。拒绝可能来自进程访问控制，当前没有足够证据归因于某个具体保护组件。

后续需当前构建匹配的已有 rep_layouts / net_cache、已解包主程序，或正常允许标准只读访问的测试环境。未取得资料前运行协议不切换。

权限诊断：当前分析进程未管理员运行；启动器 NTEGame.exe 的静态清单要求 requireAdministrator，游戏自身未发现 requestedExecutionLevel。该信息仅支持“可能权限不匹配”的判断，不足以确认是某种保护组件。

## 后续管理员只读采集结果

用户随后单独授权一次管理员启动采集器并确认 UAC。该次成功，仅请求 `QUERY_LIMITED_INFORMATION | VM_READ`，校验进程路径和映像大小后读取主模块可执行区；没有写进程、启用调试特权、注入、读取玩家堆或修改客户端。结果见 `runtime-capture-elevated-status.json`、`runtime-capture-elevated.log` 和 `HTGame.code-snapshot.analysis.json`。分析副本 SHA-256 为 `7d89c3f9e02896908e4cf55efa1c2c50a828c829d0673740dbabcbd33a3546cc`；原始安装文件仍为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。

`python tools/inspect_nte_client.py .local/client-protocol-analysis/64ed3cae0b5f/HTGame.code-snapshot.exe --output .local/client-protocol-analysis/64ed3cae0b5f/runtime-registration-evidence.json`：通过，注册元数据保持 RPC 索引空值；bFromGM setter 的捕获代码前缀不再全零。IDA 9.5 离线结果可读到网络版本初始化路径、`networkversionoverride` 配置入口与 `_ClassNetCache` 名称引用，但没有当前有效版本数值或运行时缓存内容。

候选 net-cache / 属性探针仍未验证为线路索引或复制句柄。没有新客户端登录、角色接管或进入场景验收；C# 运行 profile 保持 1.3.10。

## 本轮项目状态同步回归

- `python tools/generate_eboncore_layouts.py --check`、`python tools/generate_eboncore_vectors.py --check`、`python tools/verify_eboncore_protocols.py`：通过。
- `dotnet run --project tests/EbonCore.Tests/EbonCore.Tests.csproj --no-build`：9 项单测与 22 份 Rust/C# 差分通过。
- `python tools/verify_eboncore.py`：16 项 TCP/UDP 与生命周期回归通过。
- 以上均验证现有 1.3.10 服务端和项目来源，不代表当前客户端验收。
