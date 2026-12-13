# 原版登录窗口与 Fiddler 实测记录（2026-11-15）

用户当前游戏内窗口是 HOTTA STUDIO 的手机号/下一步页面，并不是此前静态确认的启动器 Pwrd 账号密码页。此前使用步骤把这两个入口混同，需以本记录纠正。现有三个 SSO/PwNative 接口的回环结果不证明当前窗口能使用本地账号。

## 已观察到的运行情况

用户提供 `1.saz`（SHA-256 `3ddce46b4b06edd3419aefef0ef0a00aab51b5b435c76eaa01ba54c45d2323c3`）。只为本问题分析游戏相关记录：6150 个会话中选出 95 个相关记录，7 个服务器列表 GET 被重写到 `127.0.0.1:10001` 并返回 200，其中 12:58:36～13:05:37 的记录属于 `htgame:36288`，带 `x-mintserver-rewritten=true` 与 `MintServer HTTP` 标记。

捕获中没有 `/sso/api/`、`/c/api/`、`/openApi/` 或 `initConfig` 认证请求。因此只能确认列表已转到本地；不能根据这份捕获确认账号认证已到 MintServer，或推断它用了哪个实际认证域名。服务端 SDK 的“Local native account session was not authenticated”表示游戏 TCP 已到 MintServer，但传入凭据没有通过本地 token 验证。

Fiddler 监听 8888，系统 HTTP/HTTPS 代理指向本机 8888，用户截图中 HTTPS CONNECT 捕获与 HTTPS 解密已开启。安装的 CustomRules 与项目规则只有缩进/末尾换行差别。原生账号开关的文件默认值为 false，运行时菜单是否勾选没有通过 UI 工具确认；不能将文件默认值当运行值。Windows 窗口工具因内核资源路径错误未能读取窗口，未执行任何 app 操作、登录或短信请求。

REA 对原始 45 MB SAZ 返回 32 MB 输入预算限制。随后选取两个本地列表会话建立逐成员字节相同的分析片段，保留原始成员编号和原捕获/片段指纹；REA Evidence `ev_a11a72384a65208c0ab0ff09e18aee53cc12c954c724ab6843a4c0dc1ca8cb1b`。没有回放或访问记录中的 URL。

## 服务器能够控制的已确认部分

- 打包 Global 手机号/邮箱 QML 的下一步会查询 `password/exist`。回调读取 `result.exist` 整数；仅 `exist == 1` 发出“有密码”信号，页面随后显示已有密码输入控件。不是 JSON bool。
- `/c/api/config/getV2` 的成功 `result.loginTypes` 列表会被配置解析并写回登录类型 INI，能够改变已有 provider 列表。Phone/Email 类型已有 Dump/控制器依据，但没有证据证明 `loginTypes:[93]` 能在当前 Global 页面启用旧 Pwrd 任意用户名框。
- 游戏模块另包含 PSOne 登录控件。其 Initial*、region 与切换能力字段有客户端常量/本地初始化及本地切换动作，不能将这些内存成员名直接当服务器 JSON 开关。这条 PS 路径尚未绑定当前截图。

当前窗口到底消费哪条 provider、HTTP 域名和请求仍缺运行证据。不能只因为模块里存在 PasswordField 就保证当前窗口能远程变成任意用户名密码框。可支持的路线是接管实际账户查询及手机号/邮箱密码登录，按本地账户状态显示已有密码页面，再签发本地 token；这条新接口链尚未接入现有 C# 服务。

## 与已实现 SSO 的区别

Global phone-password 成功模型读取 `uid`、`token`、`loginType`、`username`、`isNewCreate` 等；不能套用 SSO 的 `userId/authCode`。手机号密码桥使用 GETV2 的 `clientPublicKey` 做 RSA/Base64，而 password-exist 的参数还有 AppKey/OneKey 派生的桥接编码。桥接密文是否在最终 HTTP 前还原尚未确认，不按猜测实现正文解密或成功响应。

静态原始字节与报告位于 `.local/native-login-adaptation/ui-switch/config/`、`game/`、`crypto/`；运行选择概要为 `game-session-overview.json`，两会话 REA 片段指纹见 `selected-local-serverlist-provenance.json`。只读既有 Dump、二进制、资源、配置和用户提供的捕获；没有读取真实密钥、触碰用户账号文件或停止运行服务。

尚需由用户控制本地测试身份，在确认请求被本地代理接收的前提下观察该页面的实际 Next 查询及 `exist:1` 是否显示密码页。不得把“下一步查询”与发送短信混同，也不以当前真实号码代做短信操作。C# 身份验证保持开启，不通过放行所有 token 来掩盖未接入的认证链。
