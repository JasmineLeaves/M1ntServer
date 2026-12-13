# 加载等待：补齐角色库存物品初始化

2026-11-20 后续已补齐 CharacterNetInfo，详情见 [角色页面修复](CHARACTER_PAGE_FIX.md)。本文记录的是此前只初始化物品身份的修复及当时的验证范围。

2026-11-15，在 PlayerState 通道开启缺位修复之后继续检查已有日志和保存的客户端代码。目标模块 SHA-256 为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。

## 故障与依据

已有客户端日志显示 `CurrCharacterNetID=1-1`、`FormationCount=1`，但 `PawnItemNetID=0-0`。客户端在约 60 秒后放宽检查并隐藏加载界面。这证明严格就绪检查未满足，不能把超时后的前进当作库存初始化成功。

离线原生分析确认：角色物品 getter 根据角色 DefaultCharacterID 找阵容条目，再查询 InventoryComponent 的物品注册表，读取 HTItem.UniqueID。`Client_SetCharacterItems` 只设置阵容条目；复制角色自己的 UniqueID 也不能代替库存物品注册。

控制器 `ClientInventoryNotifyMessage` 当前字段编号为 133。通知类型 `NOTIFY_INIT_ITEMS=3` 与添加物品分支共用工厂和注册表写入路径。枚举上界 75，原生 FEnumProperty 编码为 7 位。HTItemNetInfo 无自定义 NetSerialize，使用反射确认的 17 个字段顺序。HTCharacterItem 在检查 CharacterNetInfo 数量前先调用基类加载 ItemID 与 UniqueID，因此空的角色详情数组仍可初始化物品身份。

证据、字段顺序和 14 段原生字节指纹见 [库存通知证据](protocol-update/2026-11-15/out/inventory-notify-evidence.json)。这里只使用已保存文件；没有访问、修改或注入当前客户端。

## 服务端改动

当前 profile 的 `InitialActorItems` 除阵容列表外，再投影类型 3 的库存初始化通知。ItemID、slot、serial 来自同一份会话角色数据，包含持久化的所有已拥有角色。通知只初始化物品身份：数量为 1，详情数组和扩展 JSON 为空，其他原生字段使用显式默认值。没有猜测非空角色详情、武器或通用物品协议。

Game 读取玩家状态，Send 只构造消息；旧 `1.3.10` 不发送该通知。RPC 编号由 `tools/generate_nte_profile.py` 从已有 SDK 缓存记录及新增证据生成，未手改生成文件。PlayerState 既有初始化 RPC 顺序、ACK、分片、包序号均保持原路径。

新配置默认角色为薄荷 `Player_019_Mint`。已有存档仍恢复原活动角色，命令行默认变化不覆盖用户存档。

```powershell
dotnet build Program/Program.csproj -c Load100InventoryFixed
.\Program\bin\Load100InventoryFixed\net10.0\MintServer.exe --protocol-profile 1.5.6 --player-character Player_019_Mint
```

先在旧服务窗口输入 `stop`，再从相同工作目录、使用相同配置和认证参数启动新版。该目录是本机本次交付构建；公开源码通常使用 README 的 Debug 构建命令。构建不覆盖配置、不迁移活动角色，也不停止用户进程。

## 验证与边界

当前协议独立 TCP/UDP 回环新增检查通知的库存 GUID、7 位枚举、17 个字段、阵容/角色的相同 ID 和完整消费。C# 检查覆盖两个不同物品 ID，原有持久化与参考快照继续验证。14 段原生字节重验通过。

命令行验证证明服务端发送了依据明确的初始化物品身份；真实客户端是否接受该通知、严格 MainPlayerReady 是否立即满足，仍需复测。没有据此宣称完整角色成长、通用背包或玩法已完成。

本次预改文件在 `.local/load100-fix/continuation-baseline/`。回退时仅恢复本次对应差异，保留其他会话和后续用户改动；运行配置、数据库和日志不在回退范围。
