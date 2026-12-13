# Symphonic 服务端适配（2026-11-15）

本次对接曾使用 `symphonic/` 补丁源码。该目录现已从 MintServer 仓库移除；仓库只保留经过审查的 Symphonic 契约快照和 C# 服务端预设。补丁与当前 C# profile 绑定的客户端 SHA-256 为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。未安装或编译补丁，也未操作客户端。

## 启动

```powershell
# 本轮独立构建；Debug 输出被已有进程占用，未停止该进程
dotnet build Program/Program.csproj -c Symphonic --no-restore
.\Program\bin\Symphonic\net10.0\MintServer.exe --symphonic
```

`--symphonic` 将本次运行的协议选择为 `current`，角色选择为已有精确布局的 `player_033_adler`，GameSDK TCP 监听 `127.0.0.1:30031`，HTTP 监听 `127.0.0.1:10001`。这些地址取自补丁源码中的固定地址。UDP 监听、对外 UDP 地址、资源目录及其他业务配置继续读取当前配置；Travel 的 server_addr 使用 AdvertisedGameAddress。选项在内存中应用，不改写已有 `Config/MintServer.json`。

可以组合 `--mintserver-config <path>` 或 `--player-character <key>`。其他角色必须已有匹配的实际类布局；不能用未采集的默认 Fadia 类代替。旧 `1.3.10` 配置会在读取后、监听前拒绝。只检查协议使用 `--symphonic --check-profile`，不创建配置或监听端口。首次正常启动且配置不存在时，仍按既有行为创建默认配置；以后使用补丁时继续传 `--symphonic`。

## 对接契约

| 补丁行为 | 服务端行为 | 依据 |
| --- | --- | --- |
| GetServerListFile 指向 `/serverlist_hhtest.json`，HTTP/HTTPS 改写到本机 10001 | 继续提供已有静态资源；当前 profile 在响应内将服务器列表的 IP/Port 投影为实际 GameSdkAddress，SessionName 为 MintServer | `symphonic/src/patches/http.rs` |
| 本地 TryLogin 指向本机 TCP 30031，登录类型 3、口令 local，空账号使用 nte-local | 现有 GameSDK 按当前 18 槽 FlatBuffers 校验，发送 Version 1120，接受 Login 1106，返回 Travel 1117 | `symphonic/src/patches/login_ui.rs` 与当前 native SDK 证据 |
| Travel 后走原生 Unreal 连接 | 当前服务端仍发送版本 0；已观测客户端本地版本为 1039291632，两者包往返未验证；RPC / 复制句柄和初次技能同步使用当前 profile | [版本确认记录](NETWORK_VERSION_EVIDENCE.md)与[当前客户端适配](CURRENT_CLIENT_ADAPTATION.md) |

服务器列表只覆盖上述三个已知字段，其余模板字段保留，不根据版本标签猜测 MinorBuildId、地图名或区服字段。当前唯一运行 profile 按当前资源模板提供列表。响应支持 GET、HEAD 和查询参数，不修改资源文件。补丁会重定向其他 HTTP 请求；缺失资源返回 404，未确认接口不构造成功响应。

端口、登录参数和未解决项固定在 [symphonic-contract.json](protocol-update/2026-11-15/out/symphonic-contract.json)。`verify_symphonic.py` 不再读取或依赖已移除的补丁源码，只检查契约快照、当前 C# profile 以及 HTTP/SDK 回环行为。

## 验证

```powershell
dotnet build tests/MintServer.Tests/MintServer.Tests.csproj -c Symphonic --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj -c Symphonic --no-build
$env:MINTSERVER_TEST_BINARY = 'G:\MintServer\Program\bin\Symphonic\net10.0\MintServer.exe'
python tools/verify_symphonic.py
python tools/verify_current_client.py
python tools/verify_mintserver.py
```

`MINTSERVER_TEST_BINARY` 仅供回归工具指定构建输出，未设置时仍使用 Debug 输出。回归采用临时配置和独立回环端口，只停止自己创建的进程。契约中的固定端口由配置和 C# 回环核对，网络回归使用临时端口，避免连接已有实例。

| 检查 | 结果 |
| --- | --- |
| Program 与测试工程独立 Symphonic 构建 | 通过，均 0 警告、0 错误 |
| Python 协议来源回归 | 48 项通过 |
| C# 参考 / 当前协议 / 补丁预设 | 9 + 14 + 1 项通过 |
| Rust/C# 既有夹具 | 基础位流和 22 份对象快照一致 |
| Rust 临时源码副本重新生成后对拍 | 通过；头像与功能解锁数组按既有规则比较集合值，其他字节保持一致 |
| Symphonic 专项 | 5 项通过，覆盖来源、CLI、HTTP 和两种账号的 SDK Travel |
| 当前协议 TCP/UDP | 8 项通过 |
| 旧版 TCP/UDP 与生命周期 | 16 项通过 |
| 离线原始证据复核 | 43 段 native 代码与 34 条保存的网络记录匹配 |
| Debug 构建 | DLL 复制阶段被其他进程锁定，改用独立输出；没有关闭已有服务 |
| 真实客户端验收 | 未执行 |

这些结果证明服务端实现及命令行兼容性。其中版本 0 的回环输入不能代表新确认的实机 Local NetworkVersion `1039291632`。真实客户端是否接受登录、Travel、握手、场景和技能初始化仍待验收；完整战斗、持久化、多人世界等不在本次适配的完成声明内。

## 回滚

本轮改动前的文件副本及 SHA-256 清单位于 `.local/symphonic-adaptation/20261115-020010/`。恢复时逐项比较后续改动，仅撤销本轮预设和 HTTP 投影相关编辑；不要覆盖检查期间其他任务新增的协议实现。用户配置、运行数据、参考目录和补丁目录未由本轮改写。
