# 社交与 GM 指令验证

日期：2026-11-21。目标副本：`G:/MintServer`。全部使用合成账号、临时 SQLite、独立回环端口；没有创建实际用户账号、修改运行配置、启动/注入/操作游戏客户端，没有提交或推送。

## 通过的检查

- `dotnet restore MintServer.sln`。
- `dotnet build tests/MintServer.Tests/MintServer.Tests.csproj -c Debug --no-restore`：0 警告、0 错误。
- `dotnet tests/MintServer.Tests/bin/Debug/net10.0/MintServer.Tests.dll --social`：社交单元回归通过。
- 新增 `SocialTests`：账号唯一性及密码登录、运行中新增账号可见、默认 GM、申请与双向好友、拉黑、Unicode 私聊、分页及账号隔离、GM 不执行管理命令、关系及消息事务回滚、重启恢复、schema 1→2 迁移。
- `python tools/verify_social.py`：14 项端到端管理命令/HTTP/数据库回归，包括 UTF-8 控制台密码、服务运行中登录、密码不进入日志、旧账号工具兼容、GM 回复、重启持久化。
- `python tools/verify_mintserver.py`：16 项 HTTP/TCP/UDP、会话隔离和正常关服回归。
- `python tools/verify_current_client.py`：10 项当前协议回环。
- `python tools/verify_map_teleport.py`：8 项传送/控制台 UDP 回归。
- `python tools/generate_mintserver_layouts.py --check`、`python tools/verify_mintserver_protocols.py`、`python tools/generate_nte_profile.py --check`。
- `python -m unittest discover -s tests -p "test_*.py" -v`：52 项通过。
- `Command/CreateAccount.ps1` PowerShell 语法解析；修改的 Python 工具编译检查。

## 完整检查中已有的失败

标准 `dotnet build MintServer.sln -c Debug --no-restore` 失败：本轮开始时 `licenses/fadia-rs.LICENSE` 已在工作区删除，但 `Program.csproj` 仍要求复制该文件。本轮没有恢复或进一步删除该历史文件。

为验证新代码，在 `.local/social-20261121/verification.targets` 中仅为本轮构建移除这个缺失的复制项，输出到 `.local/social-20261121/build/`。该构建 0 警告、0 错误；以上进程回归使用此目录的 `MintServer.exe`。这是明确的本地构建绕行，不代表标准构建或完整发布包已通过。

完整 C# 测试在 `MintServerVectorTests` 的 PlayerState 固定字节检查停止：已有工作区将默认签名从 `discord.gg/reversedrooms` 改为 `github.com/xibei1204/M1ntServer`，与 Rust 固定夹具不同。该玩家服务文件本轮未修改，未重写参考夹具。

排除上述向量后，现有代理、地图、基础协议、当前客户端、版本、Symphonic、账号认证、手机号认证及 SDK 凭证测试均执行通过；随后 `DatabaseTests` 在默认名字仍期待 `Molly` 时停止，而本轮开始前 `PlayerData.Name` 已改为 `MintServer`。`verify_native_login.py` 同样在第 8 项通过后，因第二账号默认名字仍期待 `Molly` 而停止。上述名字预期未在本轮修改，后续条目不能记为通过。

首次尝试从隔离目录运行旧地图单元测试因测试硬编码相对资源位置失败；随后从标准测试输出重新执行，地图 9 项通过。这是测试路径限制，不是游戏客户端结果。

## 可达性与未验证事项

新社交功能属于 `server-boundary`：只有受信管理员控制台调用。没有已实现的原版好友或 ChatSDK 入口，故不能把合成测试写成客户端验收。原版好友列表中的 GM、实际聊天推送、原版发送及离线历史均未实现/未验证。

本轮原有文件备份位于 `.local/social-20261121/before/`。回退需逐文件恢复本轮改动并保留其他未提交内容，不能整体重置工作区。schema 2 只在测试临时数据库实际执行；如果以后部署升级真实库，应使用已有一致性备份工具备份，旧服务器会拒绝打开更高 schema 版本。
