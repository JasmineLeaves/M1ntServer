# SQLite 账号与玩家持久化

2026-11-15 接入。保留 .NET 10 单进程与原工程划分，使用 `Microsoft.Data.Sqlite 10.0.15`，不需要安装数据库服务。设计参考 `G:\molly-ps\Mollyps-new` 的玩家快照、恢复与提交后发布方式；没有复制它的游戏协议、ORM 或玩家结构。

## 配置与启用

```json
{
    "DatabaseEnabled": true,
    "DatabasePath": "PlayerData/MintServer.sqlite3",
    "NativeSessionMinutes": 0
}
```

SQLite 默认启用；`DatabasePath` 相对**启动工作目录**解析，使用不同启动目录时应指定绝对路径。服务首次启动创建目录、数据库和版本 1 表结构。已有配置不会自动改写，缺少新增配置项时使用默认值。构建不会创建数据库或覆盖运行配置。

新账号默认玩家名为 `Molly`；在当前客户端 profile 中默认头像为薄荷头像 ID `1019`，1.3.10 参考 profile 保留 `1039`；已有存档中的自定义名字和头像保持不变。玩家存档绑定本地认证账号，或绑定到由沙盒 GameSDK 登录身份稳定派生的内部账号。`DatabaseEnabled=false` 才保留纯临时世界；此路径没有玩家持久化，内存 token 不跨进程。

## 凭证与旧数据导入

本地登录 token 和已批准的 SDK 绑定凭证**没有时间到期限制**。启用 SQLite 时只保存 token SHA-256，重启后仍可验证。重新密码登录会轮换该账号的当前 token；显式重新绑定会轮换对应 SDK 凭证。`NativeSessionMinutes` 保留用于旧配置反序列化，接受 0～1440，数值不再控制本地凭证到期。旧 SDK JSON 中已经到期的 `ExpiresUtc` 也不再作为本地验证期限。

授权码仍为五分钟、一次性使用；`bind-sdk` 的人工批准窗口仍为十分钟。这些是准入步骤，不是长期凭证期限。RSA 私钥只在内存中使用，数据库不存明文密码、明文 token 或客户端密钥。

首次加载旧账号路径时，把经过原有格式校验的 `NativeAccounts.json`、`NativePhoneAccounts.json` 和当前构建的 SDK 绑定 JSON 导入 SQLite，保留 UID、盐和 PBKDF2 哈希。每个来源路径只导入一次，原文件不改写、不删除。重复启动不会用旧文件替换已经迁移的数据库记录。冲突、重复身份和损坏文件使启动失败，不覆盖既有记录；每个来源的导入是一个事务。

迁移后新增 SSO 账号应直接写数据库，不继续编辑已导入的 JSON 文件：

```powershell
python tools/manage_native_accounts.py --database PlayerData/MintServer.sqlite3 --username local-user
```

工具通过终端隐藏输入密码，数据库必须先由服务初始化。账号 ID 自动分配，也可用 `--user-id` 指定未占用的正整数。已运行服务在下一次密码登录时查询数据库，无需为了读取新账号重启。手机号首次有效密码提交直接注册到数据库，不创建新的手机号 JSON 文件。

## 数据与扩展

| 表 | 保存内容 |
| --- | --- |
| `accounts` | 64 位账号 UID、账号类型、规范身份、密码盐/哈希、注册/登录时间 |
| `sessions` | 每个账号当前长期 token 的哈希 |
| `sdk_credentials` | 账号、客户端构建、SDK 身份哈希和 token 哈希 |
| `players` | 玩家名、等级/经验、签名、头像、位置、当前角色、实例 ID 序列及存档修订号 |
| `characters` | 已拥有角色、库存 slot/serial、等级/经验、装备武器、时装和染色 |
| `weapons` | 武器实例与模板、等级/经验、锁定状态 |
| `inventory` | 容器、物品实例/模板、数量、锁定状态 |
| `player_features` | 按功能名称保存的 JSON 状态，如任务、货币和进度 |
| `legacy_imports` | 已完成的一次性来源导入标记 |

角色、武器和背包都有独立表及账号外键；背包另有账号/容器/模板索引。玩家、角色、武器与物品 JSON 支持未知扩展字段往返，功能状态使用具名 JSON。后续功能应添加有业务含义的结构，并在 Game 的变更入口保存；需要新的 SQL 列或索引时增加 `SchemaVersion` 和对应事务迁移。存档另有 `payload_version`，不把数据库结构版本当客户端协议版本。遇到高于当前实现的结构/存档版本会拒绝读取，避免降级覆盖。

每个账号实例 ID 独立递增，重新连接不会复用已保存物品 ID。验证拒绝重复 ID、缺失/重复装备、非正物品数量和未拥有的当前角色。删除的背包条目不会因下次登录再次出现。角色/武器仍必须存在于资源目录，活动角色及武器还必须有当前 profile 已确认的布局。

## 写入、恢复与并发

`Common/Database/MintServerDatabase` 负责 SQLite；`GameServer/Game/MintServer/State/PlayerPersistence` 负责玩家业务快照。收包线程先复制状态，校验并在一个事务中提交玩家与所有关联行，成功后发布新的会话状态。失败时数据库回滚，内存保持原状态；Send 投影不执行保存或修改玩家数据。

现有改名 RPC 已接入即时保存；登录时在生成角色前恢复姓名、等级、签名、头像、当前角色/武器、库存身份、时装及位置。新增角色、武器、装备变更、背包数量和具名功能状态的 Game 存储入口分别为 `AddCharacter`、`AddWeapon`、`EquipWeapon`、`SetInventoryQuantity`、`SetFeature`；其他业务使用 `Update` 提交。所有入口限制在创建玩家状态的世界线程上使用。返回给调用方的是独立快照，保留回调参数也无法绕过保存修改会话状态。

改名等受支持业务变更立即提交。普通移动由 UDP 接收线程每 5 秒合并保存最后接受的位置与地图，停止移动后也会检查；会话空闲回收和正常关服在释放账号前补存。未接受的移动和未确认的传送目标不进入存档；坐标未改变时不重复写入。提交失败保留待保存样本并在下一周期重试，强制结束进程可能丢失最后一个保存周期的位置。SQLite 使用 WAL、外键、五秒 busy timeout 与 `synchronous=FULL`；一个服务实例串行使用共享连接，外部工具也遵守 SQLite 事务锁。修订号检查拒绝旧快照覆盖新存档。没有测量或宣称吞吐/延迟提升。

认证成功的 SDK Travel 使用原 schema 的 `player_uid`/`player_role_id` 槽，发放五分钟、一次性的 `9_<随机数字>` 准入标识，玩家角色 ID 为稳定账号 UID。UDP Login 只消费来自同一 IP 的有效标识，随后载入对应存档。一个进程中同一账号只允许一个活动世界，避免并行世界相互覆盖；接收线程在会话闲置回收和停止 finally 中释放占用。由于尚未实现完整客户端退出协议，突然关闭客户端后可能需要等待 `SessionIdleSeconds`（默认 120 秒）再进入；SDK TCP 断开本身不释放正在运行的 UDP 世界。

HTTP、SDK 和工具只修改账号/凭证或读取独立数据库快照，不直接修改在线世界。直接编辑数据库里的玩家存档不会自动推送到在线玩家，也不属于支持的在线改档方式。

## 备份与检查

```powershell
python tools/manage_database.py --database PlayerData/MintServer.sqlite3 check
python tools/manage_database.py --database PlayerData/MintServer.sqlite3 summary
python tools/manage_database.py --database PlayerData/MintServer.sqlite3 backup .local/backups/MintServer-20261115.sqlite3
python tools/manage_database.py --database PlayerData/MintServer.sqlite3 revoke-session 10001
```

备份使用 SQLite 在线备份接口，将已经提交的 WAL 数据纳入一致快照，不覆盖已有备份。不要在服务运行时只复制主数据库而漏掉 WAL。恢复时正常关闭持有该数据库的服务，在另一个路径检查备份，再通过独立配置指向备份；保留原数据库便于回退。撤销 token 阻止后续 SDK 验证；它不会从工具线程直接移除已经进入的世界，也不撤销单独批准的 SDK 绑定。

数据库、WAL/SHM、配置及备份不提交到 Git。所有本轮验证使用临时路径、临时账号及独立端口，没有迁移、删除或改写用户正在运行的数据。

## 验证与范围

```powershell
dotnet build MintServer.sln -c Debug
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --database
python tools/verify_native_login.py
python tools/verify_phone_login.py
```

27 项数据库检查通过，覆盖跨连接即时可见、重启恢复、账号隔离、扩展字段、物品删除、旧修订拒绝、注入写入故障后的事务回滚、快照隔离、线程归属、长期 token/SDK 凭证、并发注册、已到期旧 SDK 凭证只读导入、准入绑定及备份。13 项原生登录回环覆盖 HTTP → SDK → UDP → 改名落盘 → 重启后同账号恢复，以及两个认证账号隔离、运行中账号新增、在线备份及撤销；10 项手机号回环覆盖直接注册到 SQLite 和长期 token 恢复。完整 C#、52 项 Python 单元与原有网络/profile/参考差分也通过。

2026-11-21 新增普通移动位置存档与重连回归，命令见 [地图与位置](MAP_TELEPORT.md)。数据库模式下的沙盒 GameSDK 登录现在按登录身份复用内部账号，退出重进会恢复上次保存的位置。

这是账号及玩家数据的持久化实现，不是完整战斗、任务、经济或共享多人世界实现。当前客户端的普通绝对位置移动已接入持久化；旧参考协议仍仅观察移动，不套用当前客户端的解码。背包通用物品、武器成长、任务与货币状态可存储，但尚未有已确认的完整客户端请求/同步协议；只有现有角色库存投影按已保存 slot/serial 构造。命令行与差分测试不能证明真实客户端可接受新的账号 Travel 身份，实机登录和恢复尚未验证。
