# 本地手机号密码登录与自动注册

启用 `--phone-login` 后，本地手机号流程按以下规则处理：下一步查询返回密码页提示；第一次有效手机号/密码登录创建本地账号并直接签发 SDK token；已有手机号必须输入原密码。没有短信、验证码或官方账号注册操作。

该模式已经完成独立 HTTP → SDK → UDP 解码回环，**当前实际游戏窗口的代理采用和密码页切换仍需客户端验证**。此前捕获只看到了服务器列表，没有这三个 Global 认证接口，不能把回环通过当作实机已经登录。

## 使用

本轮已准备 `.local/phone-login-implementation/runtime/MintServer.phone.json`，使用独立手机号账号文件。原生服务器列表模板复用已准备的公共路由记录，其他用户配置、SSO 账号和 SDK 绑定未改写。

1. 在旧服务窗口输入 `stop` 正常关闭占用相同端口的实例。
2. 在 PowerShell 运行新构建，不需要提前创建手机号账号：

```powershell
cd G:\MintServer
.\Program\bin\PhoneLogin\net10.0\MintServer.exe --phone-login --mintserver-config .local/phone-login-implementation/runtime/MintServer.phone.json
```

3. 重新把 [`CustomRules.js`](../tools/fiddler/CustomRules.js) 导入 Fiddler Classic。开启流量捕获和 HTTPS 解密，勾选 **Rules → MintServer → Redirect HTTP to MintServer** 与 **Redirect phone password auto-registration**。
4. 正常退出旧启动器，再从新的进程带代理启动原版启动器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File G:\MintServer\tools\start_native_client_proxy.ps1 -Proxy http://127.0.0.1:8888
```

5. 输入符合客户端格式检查的手机号，点下一步。该查询如果到达本地接口，会返回整数 `exist:1`；在已确认的 Global 页面逻辑中，这会显示密码框。首次输入的有效密码成为该手机号的本地密码，后续不能用其他密码覆盖它。

Fiddler 匹配三个 Global 接口时显示 **MintServer phone password**。服务端应依次显示 `Local phone SDK configuration served`、`Local password page requested`、`Local phone password login succeeded`。这些日志不打印手机号、密码或 token；它们证明对应请求到达本地，但完整进服仍要观察 SDK/UDP 和实际游戏状态。

如果看不到 `config/getV2`，客户端可能仍使用旧配置/公钥；先保留实际会话用于定位，不能通过跳过密码或放行任意 SDK token 处理。若 Fiddler 无法识别发起进程，仅在观察到实际 SDK 域名后将其精确加入 `MintServerPhoneHosts`，不添加全局通配。

## 配置和存储

| 字段 | 含义 |
| --- | --- |
| `NativePhoneLoginEnabled` | 默认 false；开启 Global 手机号接口 |
| `NativePhoneAutoRegister` | 默认 true；未知手机号在有效密码请求时创建账号 |
| `NativePhoneAccountsPath` | 默认 `Config/NativePhoneAccounts.json`，与 SSO 文件分开 |
| `NativeSessionMinutes` | 兼容旧配置；本地 SDK token 不再按时间过期 |
| `DatabaseEnabled` / `DatabasePath` | 默认启用 SQLite，数据库 `PlayerData/MintServer.sqlite3`，相对工作目录 |

`--phone-login` 在本次运行中同时启用原生认证、手机号接口和自动注册，保留监听地址与独立配置文件。手机号账号按规范化区号和手机号区分；区号 `086` 与 `86` 视为同一值。手机号只是本地登录标识，不证明号码所有权，不发送任何短信。

默认 SQLite 模式将 UID、随机盐和 PBKDF2-SHA256 密码哈希直接保存到账号表，成功提交后再发 token；每用户保存当前 token 的哈希，长期有效且重启可恢复，重新密码登录会轮换 token。原手机号 JSON 文件作为一次性只读导入来源，不被删除或改写。关闭数据库时保留原文件独占租约/原子替换与内存 token 兼容方式，此兼容方式 token 不跨进程。I/O 或事务失败不发成功凭据。

原有 SSO 账号文件不会在手机号注册时写入；SQLite 模式已接入按账号隔离的玩家、角色、武器、背包和扩展状态持久化，见 [数据库说明](DATABASE.md)。未知玩法协议与真实客户端恢复尚未验收。

## 已确认的接口编码

| POST 路径 | 处理 |
| --- | --- |
| `/c/api/config/getV2` | 返回 `result.loginTypes:[7]` 与本地 RSA `clientPublicKey`（裸 SPKI DER Base64） |
| `/c/api/phone/password/exist` | 两个身份字段仍是 AES/Base64，不需要读取 AppKey；检查字段形状后返回整数 `result.exist:1`。查询不注册、不签 token |
| `/c/api/phone/login/password` | 区号/手机号为普通 UTF-8，密码为本地公钥对应的 RSA PKCS1/Base64；注册或校验后返回 Global `uid/token/loginType/username/isNewCreate` |

Global 结果中的 `uid` 不等于 SSO JSON 的 `userId` 字段。手机号 provider 类型 7 与 GameSDK auth_type 2 是不同的值；最终 UID/token 仍绑定到 SDK 槽 1/2。未确认的错误包、额外 bootstrap 字段、注册/短信/票据接口不猜成功响应。

完整来源与机器规格在 `.local/phone-login-implementation/protocol/`、`crypto/`。存在性字段 AES 只是这里保留的不透明查询；真正密码登录使用本地 RSA 私钥解密并验证/创建账户，未读取真实客户端密钥。

## 验证

```powershell
dotnet build Program/Program.csproj -c PhoneLogin --no-restore
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --phone-login
$env:MINTSERVER_TEST_BINARY = 'G:\MintServer\Program\bin\PhoneLogin\net10.0\MintServer.exe'
python tools/verify_phone_login.py
```

10 项手机号单元检查及 10 项独立网络回归通过，包括首次注册、已有密码拒绝、持久化/重启、TCP 分片登录、UDP 角色接管、未知短信接口拒绝及正常关服。测试仅操作自己的临时目录、合成身份/密钥与独立端口，没有运行 Fiddler、游戏、SDK或发送短信。其他已执行检查及现有来源检查失败见 [重构记录](REFACTORING.md)。

修改前源码基线位于 `.local/phone-login-implementation/baseline-20261115-144537/`；回滚时只撤销本轮代码，不删除手机号账户文件或覆盖用户存档。关闭手机号模式不删除已有账号。
