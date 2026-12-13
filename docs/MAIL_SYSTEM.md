# 邮件系统

当前实现接入原生 MailRecord 收件箱和 PlayerState 邮件操作，包含阅读、收藏、取消收藏、单封附件领取、一键领取、单封删除及删除已读。客户端界面与奖励弹窗的真实验收尚未执行。

## 配置与使用

邮件复用 `Resources/Activities.json` 的 `MailTemplates` 和 `Enabled` 开关，需要已登录的持久化账号。投递入口为管理员控制台：

```text
/activity mail-send local-welcome delivery-20261122 @账号UID
/activity status @账号UID
```

投递 ID 是防重键，同一投递的重试必须沿用原 ID。相同 ID 配不同模板会拒绝；领取后删除也保留投递墓碑。没有自动为每次登录重发欢迎邮件。

模板保留 `Id`、`Title`、`Body`、`LifetimeSeconds`、`Rewards`，新增可选 `Sender`（默认 MintServer）和 `Subtitle`（默认空）。邮件保存模板内容与附件快照，后续改模板不改已投递邮件。原生附件格式为 `物品ID,数量;物品ID,数量`，由已保存奖励生成，客户端请求不能提供奖励数值。

附件支持库存目录中的普通背包堆叠物品，每项数量为正 int32。`Container` 可省略，也可填写 `backpack` 或物品所属的原生容器。模板加载时校验 ID、容器和单项上限，领取时校验现有堆叠和容器剩余格数。超限时附件和领取状态一同回滚。内置欢迎邮件发放雏鸟的希冀（`SkillUpMaterial_01_lv1`）。升级前已投递、尚未领取的内置欢迎邮件可按原数量领取该材料，历史领取记录与已入库余额按保存值读取。

一封邮件可包含最多 100 项不同物品，完整 `物品ID,数量;…` 文本最多 8192 字符。这是服务端 GameSDK 发送预算，模板和保存记录共用同一校验与格式化方法，超限模板在投递前拒绝。此前模板只检查附件项数和单项数量，允许生成发送端无法归档的邮件，导致邮件与地图合并快照发送失败。多项附件的新增与已有堆叠更新均在同一领取事务之后同步，重连重新发送保存的物品身份和绝对数量。

可用控制台操作：

| 操作 | 指令 |
| --- | --- |
| 阅读 | `/activity mail-read <ID> @UID` |
| 领取附件 | `/activity mail-claim <ID> @UID` |
| 领取全部 | `/activity mail-all @UID` |
| 删除一封 | `/activity mail-delete <ID> @UID` |
| 收藏/取消收藏 | `/activity mail-star <ID> <true\|false> @UID` |
| 删除已读 | `/activity mail-delete-read @UID` |

收藏邮件不失效且不可删除；取消收藏按投递时模板寿命续期。客户端 ResetMailExpiryTime 资产没有采集，本地续期规则由服务端模板明确提供。到期维护写入过期标记，时钟回退也不会恢复领取资格。删除已读保留未读邮件、收藏邮件和未领取的有效附件；过期邮件允许删除。一键领取跳过无附件、过期、已删除和已领取邮件，所有附件与领取凭据共用一次保存事务。

收件箱等到期标记提交后才移除对应邮件。SQLite 写入失败时继续使用已提交的快照，世界线程在后续维护时重试。邮件到期检查仍会拒绝过期附件的领取。

现有资源 dump 的 `/Script/HTGame.Default__HTMailDataAsset` 类默认对象包含 `MailCapacity=500`、`ResetMailExpiryTime=60`，来源为 `G:\EbonCore-Dumper\out\resources\original_names_network_layouts_20261115_004927_v2\data\Script\HTGame.Default__HTMailDataAsset.jsonl`。实际运行配置资产及续期单位仍待确认；当前服务端继续使用下述收件箱预算和模板秒数规则。

有效收件箱最多 100 封，预计归档不超过 700000 字节；达到上限拒绝新投递，不静默挤掉旧邮件。投递/领取日志沿用 10000 条上限，长期归档迁移需另行设计。

## 协议和线程

反射与离线原生证据位于 [协议规格](protocol-update/2026-11-22/mail/protocol.spec.json)。客户端版本指纹为 `64ed3cae0b5f…`，分析副本指纹为 `7d89c3f9e028…`。绑定通过生成器取得，禁止手改生成文件。

| 链路 | 已确认行为 |
| --- | --- |
| PlayerState ServerMailRPC 679 | FHottaRpcMessage，操作 2 删除、3 收藏、4 取消收藏、5 阅读、6 领取、7 全部领取、8 删除已读 |
| String 参数 | 6 位 EParameterType=14、None CustomTypeName、uint16 字节数组；内部为带字符数和 NUL 的 FString archive |
| 消息尾 | ReadParameterIndex int32=0，Type int32；单封操作一个 wrapper，批量操作零个 |
| GameSDK 1649 | 同现有地图记录：FlatBuffer role_id/data，经 LZ4 block 和尾部解压长度发送完整记录快照 |
| MailRecord | 19 列，UTF16LE 字符串、int32 状态、int64 时间；映射依据 native FHTMailInfo 填充函数 |
| 普通库存 | ClientInventoryNotifyMessage 133，ADD=1 携带 int32 flags，SETAMOUNT=8 携带 int64 绝对数量 |

邮件世界状态由 UDP 接收线程持有。SDK 写线程只读取按账号 admission unique ID 和远端地址绑定的不可变快照；邮件与地图合并，避免有界队列覆盖另一类记录。维护循环负责空闲时的到期刷新和投递更新，保存成功后才发布；保存失败保留原状态，重试不会重复发奖。

ClientMailRPC 324 的签名和绑定已保留，但其事件载荷和奖励弹窗不猜测。此实现依据已确认的记录更新刷新状态。实际客户端能否完整渲染、选择并领取，仍需要用户进行客户端验收。

## 验证

```powershell
dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build -- --mail
python tools/verify_mail.py
python tools/verify_mail_evidence.py --image .local/mail-20261122/HTGame.analysis.exe
```

专用 C# 回归覆盖 7 份独立操作字节向量、错误所有者/畸形请求、单封/全部领取、重连防重、收藏/到期、SQLite 故障回滚、19 列记录及队列副本、库存绝对数量和容量/附件边界；新增双附件合并、重连身份恢复和 8192/8193 字符边界。网络回环使用临时账号、配置、资源、SQLite 和独立端口，包含空地图初始化、投递、阅读/收藏、领取、失败重试、身份隔离、冷启动及无 UDP 输入时的到期刷新，以及双附件新增/更新和显式关闭旧 UDP 会话后的重连；只正常停止自己创建的服务。

离线证据检查核对邮件、普通背包、配方及共用 SDK 归档区域。可选 Rust 差分验证原有基线编码和对象快照。邮件编码由当前原生证据与独立合成字节回归验证。

2026-11-22 验证结果：Debug 构建零警告零错误；全量 C# 回归通过，邮件专项 9 组、活动专项 14 组通过；邮件 TCP/UDP 10 项、活动 8 项、基础网络 18 项、当前 profile 13 项及地图 6 项通过；69 项 Python 单测、布局/协议/profile 生成检查和 25 个原生区域指纹检查通过。另在临时 Rust 源码副本重新导出夹具，与 C# 的原始位流及 22 份对象快照一致，两组无序解锁列表按元素比较。未执行真实客户端 UI 验收，未创建提交或推送。

2026-11-22 附件边界补修验证：Debug 构建零警告零错误，全量 C# 回归通过，其中邮件 11 组；邮件 TCP/UDP 12 项、基础网络 18 项、地图交互 6 项通过；76 项 Python 单测、布局/协议/profile 检查和 25 处离线原生区域指纹检查通过。在临时 Rust 源码副本重新导出夹具，C# 原始位流及 22 份对象快照差分通过，两组无序解锁列表按元素比较。真实客户端邮件 UI 与奖励弹窗未验收；未创建提交或推送。

2026-11-28 回归覆盖到期写库失败与重试、重连批量恢复，以及背包满格时的合成和分解。Debug 构建零警告零错误，全量 C# 和 79 项 Python 单测通过。邮件 C# 专项 13 组，邮件及配方 TCP/UDP 回环 14 项，基础网络 18 项，当前 profile 13 项，活动 8 项，地图 6 项。34 个离线原生区域指纹及重新生成的 Rust 差分通过。真实客户端 UI 待验收。
