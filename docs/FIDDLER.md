# Fiddler 连接 MintServer

使用 [CustomRules.js](../tools/fiddler/CustomRules.js) 将经过 **Fiddler Classic** 的补丁目录 HTTP/HTTPS 请求转到 MintServer。脚本使用 JScript.NET，不适用于 Fiddler Everywhere。

原版本地账号方案已新增独立规则开关 **Redirect native local account login**，需配合 `--native-login` 和本地账号/原生模板配置，详见 [原版本地登录](NATIVE_LOGIN.md)。它按静态取证确认的 SSO 和 pwNativeLogin 接口工作，原版 Client 的 CCB1 列表路径也已映射；CDN 更新保留上游地址。

## 启动服务端

```powershell
cd G:\MintServer
.\Program\bin\Symphonic\net10.0\MintServer.exe --symphonic --player-character player_033_adler
```

上述命令使用已有 Symphonic 构建，也可使用自己构建的 Debug/Release 输出；参数选择当前协议和已有匹配布局的 Adler。若已安装并使用匹配的 Symphonic 补丁，按 [Symphonic 适配](SYMPHONIC_ADAPTATION.md) 传入 `--symphonic`。已有服务已使用正确配置时，无需重复启动。

| 连接 | 默认地址 | 地址来源 |
| --- | --- | --- |
| 补丁目录 HTTP | `127.0.0.1:10001` | `PatcherAddress`；脚本的 `MintServerBaseUrl` 必须匹配 |
| GameSDK TCP | `127.0.0.1:30031` | 当前 profile 的服务器列表从 `GameSdkAddress` 投影 IP/Port |
| 游戏 UDP | `127.0.0.1:30150` | `UdpAddress` 监听，SDK Travel 从 `AdvertisedGameAddress` 下发 |

运行配置为 `Config/MintServer.json`，也可用 `--mintserver-config <path>` 指定。脚本不读取或修改配置。跨机器连接时，列表和 Travel 必须下发客户端可达的地址；`127.0.0.1` 只适用于同机。

## 导入 Fiddler Classic

1. 打开 **Rules → Customize Rules**，备份编辑器中现有规则。
2. 如果没有需要保留的自定义规则，将编辑器全部内容替换为本项目的 `tools/fiddler/CustomRules.js`，保存。已有规则需要保留时，将两项开关、配置字段、`Contains` / `IsNativeAuthPath` 辅助方法及两段事件逻辑合并到现有 `Handlers`；不要创建第二个 `Handlers` 或重复声明事件方法。
3. 在 **Tools → Options → HTTPS** 启用 **Capture HTTPS CONNECTs** 和 **Decrypt HTTPS traffic**，按 Fiddler 提示完成其 HTTPS 证书信任设置。
4. 开启 **File → Capture Traffic**，确认 **Rules → MintServer → Redirect HTTP to MintServer** 已勾选。
5. 确认客户端的 HTTP 库实际使用 Fiddler 代理。Fiddler Classic 通常监听 `127.0.0.1:8888`，以 Options → Connections 的实际端口为准。仅开启系统代理不能保证原生 libcurl 使用代理；本项目没有验证当前客户端的代理使用行为。

脚本不会安装证书、设置系统代理或操作客户端。HTTPS 必须先由 Fiddler 正常解密，脚本才会看到内部请求；若客户端拒绝代理证书或没有采用代理，该规则不会生效。

## 匹配规则

默认精确匹配域名 `serverlist-yh.wmupd.com`，来源是 `Resources/patchersdk/notice_test5/en/Notice/default/Notice.json` 的图片地址。这是已有资源证据，**不是当前客户端实际服务器列表域名的验收记录**。若实际补丁目录请求使用其他域名，在 `MintServerHosts` 中加入观察到的完整域名；不使用全域名通配。

`MintServerHosts` 中的补丁目录域名匹配后，路径转到本地 HTTP 服务，并保留查询参数、请求方法和正文。`MintServerListHosts` 的 CDN 域名只转已列出的服务器列表路径；原生账号域名还需启用独立开关，并匹配认证路径/范围。未知本地资源仍返回 404，静态资源的非 GET/HEAD 请求返回 405。未匹配请求、CONNECT 隧道、非 HTTP 协议以及本地直连保持原样。

默认服务器列表路径是 `/serverlist_hhtest.json`，依据项目 HTTP 服务和 `symphonic/symphonic/src/patches/http.rs`。如果客户端请求另一份列表，在 `MintServerServerListPaths` 中加入其**实际完整路径**；数组内的路径会映射到本地 `/serverlist_hhtest.json`。未知名称不自动猜测为服务器列表。

例如：

```text
https://serverlist-yh.wmupd.com/serverlist_hhtest.json?check=1
  → http://127.0.0.1:10001/serverlist_hhtest.json?check=1

https://serverlist-yh.wmupd.com/notice_test5/pic/qidianceshi-shoucegonggao1080.jpg
  → http://127.0.0.1:10001/notice_test5/pic/qidianceshi-shoucegonggao1080.jpg
```

匹配的会话显示绿色和 `MintServer HTTP` 标记。脚本清除匹配请求的条件缓存头，并将其响应设为 `no-store`；这不能清除客户端已经存储且没有重新请求的列表。

## 检查与限制

先使用命令行检查本地 HTTP 服务，再通过 Fiddler 检查规则。这里是人工操作示例，本轮没有运行这些固定端口命令：

```powershell
curl.exe --noproxy "*" http://127.0.0.1:10001/serverlist_hhtest.json
curl.exe --noproxy "" --proxy http://127.0.0.1:8888 http://serverlist-yh.wmupd.com/serverlist_hhtest.json?check=1
```

第二条应在 Fiddler 中出现标记，并返回当前 profile 的 `SessionName: MintServer` 和配置的 SDK 地址。HTTPS 可另用浏览器在完成 Fiddler 证书信任后核对。列表返回只证明 HTTP 重定向，后续还需分别观察 SDK Login/Travel 和游戏 UDP 握手、角色接管及场景进入。

**脚本不能单独实现登录，也不能重定向原生 GameSDK TCP 或 Unreal UDP。** 新的本地模式由服务端实现已确认的 SSO 认证与 token 兑换，再通过列表和 Travel 下发 TCP/UDP 地址；其他账号接口未实现。Symphonic 的本地 HTTP 直连由补丁处理，不会被默认域名规则再次改写。

当前客户端 Local NetworkVersion 为 `1039291632`；原 current 分支选择 0，native-current 从该缓存证据生成并选择 1039291632。真实进服尚未验收，见 [版本证据](NETWORK_VERSION_EVIDENCE.md)。脚本自身没有改变协议或版本。

本轮验证记录见 [重构记录](REFACTORING.md)。关闭重定向可取消 Rules 菜单勾选；恢复原规则可使用导入前备份。脚本未改写本机 Fiddler 配置、客户端或运行数据。
