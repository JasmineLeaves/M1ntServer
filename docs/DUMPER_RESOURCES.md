# Dumper 资源与初始角色

默认目录已改为 Resources，路径相对服务器可执行文件解析。旧配置中的 MintServerAssets 或 EbonCoreAssets 会解析到 Resources；自定义绝对路径保持不变，不改写配置或玩家数据库。

## 资源格式

Resources 中存在 resource_manifest.jsonl 或 data/ 时，GameAssets 直接读取 Dumper JSONL，不转换成旧式 JSON，不因缺字段回退旧数据。Maps/Worlds.json 与 patchersdk/ 是独立服务端配置和 HTTP 静态资源，继续保留。

~~~text
Resources/
  data/
  resource_manifest.jsonl
  resource_state.json
  dumper_import.json
  StarterRoster.json
  Maps/Worlds.json
  patchersdk/
~~~

旧 Blueprints/DataAssets/DataTable JSON 仅保留作历史回归兼容；存在 Dumper 索引时不会用于运行时加载。

导入可重复提供 --capture。不同对象合并，相同对象以最后一个来源为准；正文逐字节复制，保留 _unresolved、源对象路径和哈希。构建不符、坏行、行数不符与路径逃逸会被拒绝。输出目录必须尚未导入过。

~~~powershell
python tools/import_dumper_resources.py --capture G:/EbonCore-Dumper/out/reflection/gameplay_20261121_001153/resources/res_1 --capture G:/EbonCore-Dumper/out/reflection/retry_20261121_004626/resources/res_1 --capture G:/EbonCore-Dumper/out/reflection/retry_20261121_004626/resources/res_2 --out Resources
~~~

本地已完成这次合并，共 4,677 个正文对象。第一轮包含 DT_Character，后两轮没有这张表，因此保留第一轮。原始 Dumper 目录未修改。客户端正文是本机运行输入，不进入版本控制；新机器和发布前需导入自己的采集。

角色 ID/类路径来自 DT_Character 的 CharacterItemData.CharacterActorClass；技能和默认武器来自实际角色正文。InputID 使用采集数值；技能动作使用 AbilityTags、MontageToPlays 和默认选择器。缺少 AvatarDataTable 时头像解锁列表为空。

## 启动内存与加载范围

`GameAssets.DumpReader.cs` 按 UTF-8 逐行读取清单与正文，读取缓冲区在文件间复用，遇到超长行按需扩容。所有清单条目仍要核对路径与对象身份。每张 DataTable 仍检查行名、重复行、JSON 格式和 `values` 类型。`RuntimeTables` 列出的表和角色觉醒表保留完整行，其他表只保留可能包含经验材料的行。对象索引保留身份、类名、来源、种类和默认对象标记，`HasRuntimeFields` 负责识别需要读取的属性，包含 `_super` 继承链。新增业务表或对象字段时同步检查这两处选择条件，避免遗漏依赖。

投影完成后释放原始对象树和临时索引的引用，随后再加载本地化、世界实体和抽卡目录。完全相同的本地化命名空间和字符串表共享只读字典。服务器启动时，如果使用 Dumper 且上一次 GC 报告已提交的托管内存达到 256 MiB，宿主会在启动监听前做一次压缩回收。该回收不在登录、UDP 循环或定时任务中执行。

验证时对同一 `Resources` 运行 `--inspect-dumper`，并用独立端口启动新进程。分别记录从进程创建到 `Server started` 的时间、峰值工作集、同一空闲时长后的工作集和私有字节。进程启动高峰、空闲占用和长期在线占用需要分别测量。该实现仍逐个打开原始 JSONL 文件，没有引入需重建的缓存。

## 2026-12-19 1.6.5 增量导入

2026-12-19 将 1.6.5（`6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3`）采集 `injected_20261219_101523_3796\resources\res_1`（30,546 个对象）增量合并到既有 `Resources/` 清单中，得到 40,009 个并集对象（保留历史来源、`unresolved` 标记与 `data/_offline_pak`），并同步基于 1.6.5 明文表重建了以下运行时派生文件：

- `Resources/CharacterAppearances.json`（30 个默认时装、122 套时装、21 项其他外观）
- `Resources/CharacterCultivationResources.json`（5 张 1.6.5 养成/物品表）
- `Resources/InventoryCatalog.json`（2,318 个物品、28 个容器、45 条合成与 45 条分解配方）
- `Resources/WorldEntities.json`（193 个地图包、235 个已验证的已加载 Actor；`ObservedBuildSha256` 标记为 1.6.5，pak 来源仍保留原始指纹）

其余离线解包补充目录（`CurveTables.json`、`GachaCatalog.json`、`LocalizationCatalog.json`、`OfflineCombatSupplement.json`、`CharacterExperienceRules.json`）仍沿用经校验的 1.5.14 离线 pak 产物（保留其原始 `8cc26492...` 指纹，不篡改来源哈希）。

实际 `--inspect-dumper Resources` 加载结果为 **32 个角色**（其中 27 名公开可玩角色，新增非公开行 `1044` `Player_044_Eri`）、**26 个武器定义**、**114 条功能解锁记录**、**36 个 UI 开关**与 **127 条传送点**（大世界 `XL_map_bigworld_test` 61 条）。

### 2026-12-19 1.6.5 妮夏（1078）增量导入

同日使用 Dumper 角色定向加载模式采集 `1078`（`player_078_Nitsa.player_078_Nitsa_C`，`char_6cfdf65669124da78f671eec0f6c6951\resources\res_1`，449 个对象，同构建 `6417e7c8...`），通过 `tools/import_dumper_resources.py --base-resources` 合并至 40,009 基线，得到 **40,385 个并集对象**（新增 376 个、更新 53 个），并同步至根目录 `Resources/` 与 `Program/bin/Debug/net10.0/Resources/`（含 `CharacterAppearances.json`、`CharacterCultivationResources.json`、`InventoryCatalog.json`、`WorldEntities.json`）。

- `DT_Character.jsonl` 保持原始 `1078` `bIsPublic: false` 不变；通过 `StarterRoster.json` 追加 `"player_078_Nitsa"`（`["player_090_elyms", "player_078_Nitsa"]`），使新账号（含 `UnlockAllCharacters = true/false`）初始获得 28 名角色，并将妮夏放入 0 号编队 3 号位。
- 实际 `--inspect-dumper Resources` 加载结果为 **32 个角色**、**27 个武器定义**（新增 `Weapon_Player_Nitsa`）、**4,726 个效果**与 **571 个技能**；`player_078_Nitsa` 含 9 个已采集技能（5 主动 + 4 被动）、`Character page 1078` 解码出 4 主动技能 / 2 城市技能 / 1 时装记录。
- 已知边界：武器 CDO 本体（软引用）与 `HTPlayerCharacter@player_078_Nitsa` / `WeaponBase@Weapon_Player_Nitsa` 精确复制布局未采到（1.6.5 会回退复用模板布局）；老存档不受 `StarterRoster.json` 变更影响；客户端实机显示与切换待重启服务端后验收。

## 2026-12-12 增量导入

部分 11 月的原始目录已不在本机。导入器支持用 `--base-resources` 读取已有的合并清单，保留历史来源和每个对象的构建指纹。新采集必须与基线的最新构建匹配。仅在目标目录为空时生成候选。命令不会把候选自动安装到运行目录。

```powershell
python tools/import_dumper_resources.py --base-resources Resources --capture G:\EbonCore-Dumper\out\reflection\injected_20261212_164351_23304\resources\res_1 --out .local/1514/next-import
```

本机已安装的并集包含 32,657 个对象。新采集有 30,374 个对象，其中 21,068 个为新增，含 80 张新增曲线表。旧清单独有的 2,283 个对象按原始哈希保留，其中 1,401 个来自旧构建。清单保留 `unresolved`，已有 `data/_offline_pak`、独立目录、补充表和配置文件继续使用。历史 `dumper_import.json` 的 `build_sha256` 指首轮来源，`latest_build_sha256` 与 `resource_state.json` 标识当前导入版本。单个对象的来源以清单为准。遇到 Windows 导出文件名编码不一致时，导入器只在清单指定路径缺失时检查 UTF-8 误按 GBK 解码的候选，核对对象与种类后使用原清单名称写出。

`python tools/import_world_entities.py` 从当前成功导入的 Dumper 清单同步非默认地图 `PersistentLevel` Actor。Actor 名称含 `_UAID_`，或正文含稳定语义标识（如 `ID`、`ConfigID`、`RandomKeyID`）时才纳入；根组件必须来自同一构建和采集、属于该 Actor 且未挂接父对象。目录保留稳定标识、Actor/root 哈希，并在存在时保留 `SpawnWaveEntries`。`python tools/import_world_entities.py --check` 可只读复核。当前 1.6.5 快照生成 193 个地图包、235 个已验证且已加载 Actor，其中包括 `HTPlayerStart`、柜钥、道具箱和交互盒。旧 1.5.14 快照中的 3 个 `HTAISpawnManager` 不会混入 1.6.5 目录；当前 1.6.5 快照没有对应的放置实例。数据只覆盖实际采集到的地图和分区，完整静态地图未全量核对。`WorldEntityCatalog` 当前只加载目录数据，服务端尚未据此生成世界 Actor，也未接通这些 Actor 的交互和状态同步。

## 初始角色

DT_Character 的 1090 行指向 /Game/Blueprints/Character/Player/player_090_elyms.player_090_elyms_C。

`MintServerConfiguration.UnlockAllCharacters` 默认开启（`true`）。使用 Dumper 资源时，新账号建档与无数据库临时会话默认获得 `DT_Character` 中所有公开可玩角色（`bIsPublic = true`，当前 1.5.14 资源共 27 名，自动排除 `1056`、`1091`、`1999` 等非公开内部/NPC 条目）及其默认武器；薄荷（`Player_019_Mint`）仍作为初始上场角色，并与 `StarterRoster.json` 指定的角色（`player_090_elyms`）优先进入 0 号编队（自动跳过共享武器 Archetype 冲突的角色，最多 4 人）。将 `UnlockAllCharacters` 设为 `false` 时回退为仅授予 `PlayerCharacter` 与 `StarterRoster.json`。已有账号按存档恢复，不重复赠送，不改写等级、装备、编队和当前角色。

本机的 `OfflineCombatSupplement.json` 已补足曳尔沐的技能和武器关联。在 1.5.14 试测中可通过服务端回环切换她并切回薄荷。缺少对应布局的旧版本仅同步她的库存身份，读取时不会从存档中移除该成员。实机切换仍待验收。

## 验证

~~~powershell
dotnet build MintServer.sln -c Debug
dotnet run --project tests/MintServer.Tests --no-build -- --dumper-assets
dotnet run --project tests/MintServer.Tests --no-build -- --inspect-dumper Resources
python -m unittest discover -s tests -p "test_import_dumper_resources.py" -v
~~~

2026-12-12 本机合并后的实际加载得到 30 个角色、26 个武器定义、113 条功能解锁记录。薄荷的 8 个技能引用已采到。使用临时配置与独立端口验证了默认 Resources 的 HTTP/TCP/UDP 启动和正常退出，未操作用户存档。服务器和合成测试不等于真实客户端显示、切换或战斗验收。
