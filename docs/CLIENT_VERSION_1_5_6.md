# 当前客户端版本统一：1.5.6

后续默认角色已按用户要求切换为薄荷 `Player_019_Mint`，保留当前 `native-current` / `1.5.6` 协议入口。已有存档仍恢复保存的活动角色，不强制覆盖。下文 Adler 为初次版本切换时的历史选择；最新使用方式见根目录 README 与 [库存初始化](LOADING_INVENTORY_IDENTITY.md)。

## 范围与决策

用户要求将项目旧客户端版本切换为当前安装版本 `1.5.6`，并确认“当前版作为新配置默认”。更新当前运行入口、默认角色与日志；旧协议只留作离线来源证据，不注册为运行入口。

- 当前发布版本唯一声明：`MintServerProtocol.ClientVersion`（原文件已是 `1.5.6`）。
- 新配置默认：已验证当前构建的 `native-current`；`1.5.6` 是唯一运行版本。
- 原版对应网络版本仍为 `1039291632`，Symphonic 的独立协议选择不混改。
- 新默认角色必须有匹配的当前布局，选择既有 Adler，不再默认旧 Fadia。
- 已有配置、运行进程、账号数据、第三方 Rust 参考与原始证据不修改。旧 `1.3.10` 配置现在会在监听前拒绝。

## 发现与证据

| ID | 来源 | 结论 |
| --- | --- | --- |
| E-CV-001 | `NteProtocol/MintServerProtocol.cs` | [V] ClientVersion 原本已为 1.5.6，但没有被启动版本显示使用。 |
| E-CV-002 | `Common/Configuration/MintServerConfiguration.cs`、`Program/Hosting/MintServerHost.cs` | [V] 新配置仍选 1.3.10，角色默认 Fadia；启动日志把协议 Id 当客户端版本显示。 |
| E-CV-003 | `NteProtocol/MintServerProtocolProfile.cs`、当前生成 profile | [V] 同哈希 `NativeClient` 已复用确认的当前布局并选真实 LocalNetworkVersion。无需改动生成映射。 |
| E-CV-004 | `fadia-rs/servers/game-server/src/net/stateless_connect_handler.rs` | [V] 参考基线网络校验值为 2566650454；不能因当前全局常量更新而污染参考路径。 |
| E-CV-005 | `.local/client-version-156-20261115-143124/baseline-loopback.log` | [V] 修改前旧入口在独立 UDP 挑战校验处失败；属于当前/参考网络常量耦合，不是版本标签本身的证明。 |

## BF-CV-001

- 问题：当前 ClientVersion 常量更新了，但新默认仍为旧协议、角色及日志标签；参考与当前版本常量存在耦合。
- 修复：当前发布版本与协议 Id 分离；添加发布版本入口；新默认选当前已确认 profile/角色；保留显式旧基线并明确参考校验值。
- 预改备份：`.local/client-version-156-20261115-143124/`。
- 验证：下方追加；初次以自定义配置构建解决方案因未声明该配置失败（MSB4126），随后改为直接构建项目到独立输出目录，不覆盖正在运行的 NativeIdentityBinding 构建。
- Git 提交未执行；当前会话自审，非多人签名。回退只恢复本轮文件的预改副本，不重置工作区或删除用户数据。

## 验收边界

运行回归使用临时配置、独立回环端口和自建测试身份，不触碰真实用户登录。新默认不自动迁移已存在配置，也不证明游戏进服、完整玩法或官方服务器兼容性。

## 使用当前版本

```powershell
dotnet build Program/Program.csproj -c ClientVersion156
# 只看 profile，不创建用户配置、不监听端口
.\Program\bin\ClientVersion156\net10.0\MintServer.exe --check-profile --protocol-profile 1.5.6
```

新配置默认项为 `ProtocolProfile="native-current"`、`PlayerCharacter="player_019_mint"`。`current`、`native-current` 和 `1.5.6` 只表示同一当前版本的运行模式或别名；旧 `1.3.10` 配置会在监听前拒绝，且不会被自动改写。

当前日志显示 `Game profile: Neverness to Everness 1.5.6; protocol profile: native-64ed3cae0b5f`。协议来源仍按 SHA-256 核对。GameSDK 的 `20200704` 通知标识、第三方库版本和历史证据不是客户端发布版本，不替换。

## 检查状态

- [V] Program 和测试项目的 `ClientVersion156` 独立构建通过，0 警告/错误。
- [V] 新增 5 项客户端版本 C# 检查通过；完整 C# 检查及 primitive + 22 份已有 Rust/C# 字节差分通过。
- [V] Python 全量 52 项通过。
- [V] 新默认 / 1.5.6 入口 5 项独立回环通过；显式 1.3.10 的 16 项回环通过。
- [V] 布局 / 参考指纹 / profile 生成 / 协议契约检查通过；生成文件和 Rust 参考未改写。
- 日志：预改目录中的 `csharp-tests.log`、`python-tests.log`、`current-default-loopback.log`、`reference-loopback.log`。
- [V] 原有 `current` 的 8 项回环和 native 登录的 10 项回环通过；对应 `current-loopback.log`、`native-loopback.log`。
- [T] Symphonic 专用回环在已有 `symphonic/symphonic/src/patches/login_ui.rs` 指纹漂移处阻断，网络部分未执行；没有为通过检查修改补丁或契约。Symphonic C# 预设检查通过。
- 实际客户端验收、远端 CI 未执行；没有使用游戏客户端或修改系统代理。运行进程生命周期由用户控制，本轮未停止用户服务。

## 改动清单

- `NteProtocol/MintServerProtocol.cs`、`MintServerProtocolProfile.cs`：发布版本属性、1.5.6 入口、参考校验值隔离。
- `Common/Configuration/MintServerConfiguration.cs`、`Program/Hosting/MintServerHost.cs`：新默认 profile/Adler、正确版本日志与只检查入口。
- `tests/MintServer.Tests/ClientVersionTests.cs` 与测试入口：默认、版本别名、兼容入口和配置不覆盖回归。旧参考单元/向量显式选择 1.3.10。
- `tools/verify_client_version.py`：新默认 TCP/UDP/生命周期回环；旧回环和协议校验明确使用参考版本命名。
- README、协议 README 与重构记录更新；生成布局、原始证据、Rust 参考与实际用户配置没有修改。

自审状态：当前会话自审与实际命令验证，非多人签名。新配置默认与现有配置兼容是两个独立状态；不强迫覆盖已存在的 1.3.10 配置。无提交、无推送、无自动清理。
