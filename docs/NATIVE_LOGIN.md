# 原版客户端的本地账号登录

用户后续要求的手机号密码自动注册已单独实现为 `--phone-login`，不再要求预先创建 SSO 用户名账号；使用新 Global 接口和独立手机号存储。操作及仍待实机验证的范围见 [手机号自动注册登录](PHONE_PASSWORD_LOGIN.md)。下面保留 SSO 模式说明。

**实机反馈修正：** 用户当前游戏内界面是手机号/下一步页，尚未接入此前的启动器 Pwrd 密码链。Fiddler 捕获只确认列表到本地，没有本地认证请求；SDK 因未持有本地 token 拒绝连接。不要在手机号框输入 `mintserver`，也不要把下面的命令行回环视为当前窗口可登录。页面切换、当前接口差异及剩余证据见 [窗口与代理诊断](NATIVE_LOGIN_UI_DIAGNOSIS.md)。

MintServer 已接入静态取证确认的国内完美账号密码认证链：本地 SSO 公钥初始化、RSA 密码验证、授权码兑换和 GameSDK 类型 2 登录。使用原版 `HTGameBase.dll`，不需要安装 Symphonic。真实客户端启动、代理采用和进服尚未验收。

本地认证与游戏服务由 MintServer 提供；启动器公共 SDK 初始化和 CDN 更新保持透传，**这不是完全离线启动器**。短信、二维码、SSO 在线注册、找回密码、实名认证、票据登录及 token 自动刷新未实现。2026-11-15 已接入 SQLite 账号与玩家存档，详情见 [数据库说明](DATABASE.md)；完整玩法与真实客户端验收仍未完成。

## 准备本地账号与配置

已准备本轮独立配置 `.local/native-login-adaptation/runtime/MintServer.native.json` 和从原版公共路由缓存选出的单条模板 `NativeServerList.formal.json`。原缓存没有改写；IP、Port、SessionName 由服务在响应中投影，其他字段保留。不会根据 `Id`、`DistrictId`、`ServiceGateWay` 的名称猜值。

```powershell
cd G:\MintServer
# 交互输入并确认自己的本地密码；命令行参数和输出不包含密码。
python tools/manage_native_accounts.py --file .local/native-login-adaptation/runtime/NativeAccounts.json --username mintserver

# NativeLogin 是项目构建配置；不要求解决方案添加该配置。
dotnet build Program/Program.csproj -c NativeLogin
.\Program\bin\NativeLogin\net10.0\MintServer.exe --native-login --mintserver-config .local/native-login-adaptation/runtime/MintServer.native.json
```

若旧实例正在占用端口，先在其控制台输入 `stop` 正常关闭，再运行新构建。本轮没有停止已有服务或替换其配置。原版登录框有自身输入限制，建议使用普通 ASCII 账号名及符合登录框规则的密码。账号工具保存 PBKDF2-SHA256 盐/哈希；2048 位 RSA 登录的密码上限为 245 个 UTF-8 字节。

上面的 JSON 创建命令用于首次导入或关闭数据库的兼容模式。启用 SQLite 后使用 `tools/manage_native_accounts.py --database <数据库路径> --username <账号>` 直接创建，下一次密码登录即可读取。已迁移的 JSON 路径只导入一次，不继续用它更新数据库账号。UserId 为唯一正整数，上限 `9007199254740991`，保证客户端 JSON Double → Int64 的转换精确。

| 配置 | 含义 |
| --- | --- |
| `NativeLoginEnabled` | 默认 false；`--native-login` 在内存中启用 |
| `NativeAccountsPath` | 旧账号首次导入来源，默认 `Config/NativeAccounts.json`，相对工作目录 |
| `NativeServerListPath` | 单条原生服务器列表模板，默认 `Config/NativeServerList.json`，相对工作目录。1.5.14 默认配置在缺少该文件时回退到随包单服服务器列表 |
| `NativeSessionMinutes` | 旧配置兼容项，默认 0，范围 0～1440；本地凭证不再按时间到期 |
| `DatabaseEnabled` | 默认 true，启用 SQLite 账号与玩家存档 |
| `DatabasePath` | 默认 `PlayerData/MintServer.sqlite3`，相对工作目录 |
| `ProtocolProfile` | `native-current` 选择同构建布局及已观测 Local NetworkVersion |
| `PatcherAddress` / `GameSdkAddress` / `UdpAddress` | 默认 HTTP 10001 / TCP 30031 / UDP 30150；预设保留配置地址 |

配置示例已写入本轮 `.local`，需要其他原生模板时可运行：

```powershell
python tools/prepare_native_serverlist.py --source "<原生服务器列表 JSON 路径>" --output "<新模板路径>" --index 0
```

工具只选取指定记录，不覆盖已有输出或修改原始元数据。`NativeLoginEnabled=true` 时必须有有效账号来源或已初始化的 SQLite 账号；手机号模式允许首次注册；当使用默认 `NativeServerListPath`（`Config/NativeServerList.json`）且文件缺失时回退到随包单服模板，若显式指定自定义路径则仍严格要求存在且不掩盖缺项。

## Fiddler 与进程代理

1. 按 [Fiddler 说明](FIDDLER.md) 导入 `tools/fiddler/CustomRules.js`，开启流量捕获和 HTTPS 解密。
2. 勾选 **Rules → MintServer → Redirect HTTP to MintServer** 和 **Redirect native local account login**。脚本 `MintServerBaseUrl` 要匹配新服务的 `PatcherAddress`。
3. 正常退出已打开的启动器，然后从带代理环境的新进程启动原版启动器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\start_native_client_proxy.ps1 -Proxy http://127.0.0.1:8888
```

此脚本先校验原版 HTGame.exe / HTGameBase.dll 指纹，再为子进程设置 `http_proxy`、`https_proxy`、`all_proxy` 和本机 `no_proxy`。不改系统代理、hosts、证书或客户端文件，不关闭现有启动器。它只在用户运行时启动交互窗口；本轮没有执行该脚本。

在原版启动器选择普通完美账号密码登录，输入账号工具创建的本地账号。静态代码中，密码由 `password.text` 原样进入 UTF-8 → RSA PKCS#1 v1.5 → Base64，没有前置哈希。HTTP 使用平铺 URL-encoded 表单。

已确认的 Passport 默认域名是 `passport.wanmei.com`；主 SDK 回退域名为 `user.laohu.com`、`user.wanmei.com`、`sapi.laohu.com`。客户端已配置的域名优先于回退表；若实际域名不同，需要核对后加入脚本。原版 Client 配置的列表路径为 `yhcdn1/2.wmupd.com/clientRes/CCB1-ServerList/serverlist_hhtest.json`；启动器缓存对应的 `OBServerList/YHob.json` 也已列入映射。

CDN 只重定向这些精确列表路径，资源更新仍走原地址。已确认认证范围内的未知接口落到本地 404，不构造成功响应；公共 `/m/newApi/initConfig` 保持上游请求。Fiddler 中匹配认证请求显示 `MintServer native account`。系统代理或环境变量是否被实际客户端采用仍需观察。

## 协议与认证边界

### 已登录账号的一次性本地凭证

用户明确授权时，可针对已显示的 UserId 绑定当前客户端提供的 SDK token。它是本机私服的用户授权绑定，**不是重新验证官方账号或读取账号密码**。绑定仅接受本机连接、类型 2 和指定的精确 UserId；10 分钟内首次匹配请求保存 SHA-256 和有效期，之后不会自动换绑其他 token。未指定此选项时，原有拒绝行为保持。

本轮目标账号为 `179774990`，已准备独立构建与配置。先在旧服务窗口输入 `stop`，再运行：

```powershell
cd G:\MintServer
.\Program\bin\NativeCredential\net10.0\MintServer.exe --native-login --enroll-native-account 179774990 --mintserver-config .local/native-login-adaptation/runtime/MintServer.bind-179774990.json
```

随后在当前账号面板再次点“登录”。启用 SQLite 时匹配凭证保存到数据库的 `sdk_credentials` 表；关闭数据库时保存到指定 SDK JSON 目录。日志只显示账号及长期有效状态。实际收到匹配 SDK 请求前不会创建真实凭证；验证仅使用合成 token，没有提取用户 token。

以后重新启动可以不带 `--enroll-native-account`，通过已保存哈希校验，凭证没有时间到期限制。token 改变时需明确再次使用绑定选项。`NativeSdkCredentialsPath` 默认是 `Config/NativeSdkCredentials`；SQLite 首次加载会从此专用目录导入哈希凭证，原文件不改写。

绑定失败诊断会显示登录类型、数字 UserId 和 token 长度，不输出 token。若实际 SDK UserId 与截图不同，以用户核对后的真实身份为准，不能放开到任意账号。

用户 2026-11-15 后续的当前请求已确认：截图账号 `179774990` 的 SDK 身份为 `9_179774990`，其 SHA-256 与拒绝日志完全一致，旧凭证已过期。这个精确前缀身份必须用于绑定；单独按数字账号绑定不会匹配它。本机修复版启动脚本已增加 `--enroll-sdk-identity 9_179774990`，无需更改账号密码或重新构建。

已运行服务也支持控制台命令 `bind-sdk <account-id> <identity-sha256>`：它只打开 10 分钟的精确身份绑定窗口，首次匹配的本机 SDK 请求才保存 token/身份哈希。当前账号可使用其已确认的身份 SHA-256；输入该命令不需要停止服务。不要把身份哈希当作 token，或将窗口扩大到任意身份。


| POST 路径 | 已实现的正常响应 |
| --- | --- |
| `/sso/api/getLoginData` | `code=0,message="",result.publicKey` 为裸 SPKI Base64 |
| `/sso/api/login` | RSA 解密并验证本地密码后，返回数字 `result.userId` 和字符串 `result.authCode` |
| `/openApi/third/pwNativeLogin` | 用字符串 `thirdId` / `code` 兑换，返回数字 `result.userId` 和字符串 `result.token` |

错误请求返回非成功状态/非零 code。授权码绑定用户、5 分钟过期且只能兑换一次；每用户保存一条当前 token 的哈希，启用 SQLite 时重启仍有效，重新登录会轮换 token。服务不保存 RSA 私钥、明文密码或明文 token 到磁盘，不打印这些字段。原请求 `sign` 保留为不透明兼容字段；本地身份认证依靠 RSA 解密后的本地密码验证，不复用或验证第三方密钥签名。

原版代码把 UserId/Token 写入 GameSDK FlatBuffers 槽 1/2，将登录类型 2 写入槽 3。启用本地模式时，SDK 未持有该用户有效 token 就关闭连接，不猜未确认的 SDK 错误包。SQLite 模式沿用 Travel 消息结构，通过 `player_uid` 槽中的一次性准入标识绑定账号与玩家存档；独立回环通过，真实客户端接受该身份的结果仍待验证。没有新增共享多人世界。

`native-current` 从 [Local NetworkVersion 证据](NETWORK_VERSION_EVIDENCE.md) 生成，选择 `1039291632`；原 `current` / Symphonic 的 0 和 1.3.10 基线保持各自行为。新的值是自建服务对已观测客户端版本的兼容选择，**不是已确认的官方服务端版本**。独立解码回环已覆盖该版本的挑战、控制登录和角色接管；真实客户端兼容性尚未验证。

## 证据与验证

语言无关规格见 [protocol.spec.yaml](native-login/protocol.spec.yaml)。机器证据保存在本轮 `.local/native-login-adaptation/`：`auth/HTTP_AUTH_FINDINGS.md`、`auth/sso-auth-code-evidence.json`、`crypto/crypto-contract.json`、`crypto/transport-contract.json`、`route/credential-wire-evidence.json` 与 `route/server-list-consumer-evidence.json`。这些是静态原字节、SDK/Qt 元数据及资源证据，没有新采集或执行游戏/SDK。

```powershell
python tools/generate_nte_profile.py --check
python -m unittest discover -s tests -p "test_*.py" -v
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build
$env:MINTSERVER_TEST_BINARY = 'G:\MintServer\Program\bin\NativeLogin\net10.0\MintServer.exe'
python tools/verify_native_login.py
python tools/verify_current_client.py
python tools/verify_mintserver.py
```

Native HTTP 回环需 Python `cryptography`（服务端 C# 不依赖它）。回归使用临时账号、合成密钥/签名、独立配置和回环端口；只正常停止测试创建的进程。执行结果记录在 [重构记录](REFACTORING.md)。Fiddler API 替身和命令行解码器通过不代表真实客户端启动、认证或游戏进入成功。

回滚时对照 `.local/native-login-adaptation/baseline/` 逐项撤销本轮改动并保留后续变化；关闭本地模式和 Fiddler 原生账号规则即可恢复原先选择。不批量恢复或删除用户运行数据。
