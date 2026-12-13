# 地图与移动扩展证据

- E1 / Confirmed by static analysis：`../map-teleport.spec.json`、现有 RPC codec 与同构建 SDK 的 `Params_ClientSetLocation`。只复用已实现的位置校正，不新增原生切图 RPC。
- E2 / Confirmed by static analysis：`../../2026-11-20/character-movement.spec.yaml` 的 `move_va=0x1440e3b20`、现有 UObject/FName codec。移动基座与骨名各有独立 presence bit；位置是否相对取决于服务端登记的基座语义。外部引擎源码仅作解释，不充当当前构建的额外证据。
- E3 / Confirmed by static analysis：`MintServerWorld` 已有四组 WorldDataLayers 名称复制字段，支持按配置投影激活和加载层。场景切换复用这些字段与 E1，不变更持久关卡、通道、GUID 或初始化顺序。
- E4 / Captured resource observation：`Resources/resource_manifest.jsonl` 与 `dumper_import.json` 是本机忽略文件；已导入资源为 loaded objects 部分覆盖。只有一个 RuntimeWorld；978 个 LevelStreaming 记录不能等同于 978 张独立可进入地图。`HTTeleportPortalManager` 只包含控制器和角色引用，没有点位表。
- E5 / Server policy：可选轴对齐盒体与重力预测参数由部署者显式提供；它们是服务端约束，不代表原版 Chaos、胶囊、骨骼碰撞或完整地图几何。默认不启用。

没有获取新的客户端内存、操作客户端或复用一次性提权授权。旧工作区快照与本次验证日志保存在 `.local/map-movement-20261121/`。
