# 验证记录 — 2026-11-21

- `dotnet restore MintServer.sln`：通过。
- `dotnet build MintServer.sln -c Debug --no-restore`：最终普通构建通过，0 警告、0 错误。
- `dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build`：全部套件通过；包含 17 组动作、现有控制台/社交/代理/地图/协议/当前客户端/账号/数据库回归。最终补充零时间戳处理后再次运行动作套件，通过。
- `python -m unittest discover -s tests -p "test_*.py" -v`：57 项通过。
- `python tools/verify_character_actions.py`：13 项真实 socket、合成报文检查通过。
- `python tools/verify_mintserver.py`：16 项 HTTP/TCP/UDP、启动失败回收和正常关服检查通过。
- `python tools/verify_map_teleport.py`：11 项通过。
- `python tools/generate_mintserver_layouts.py --check`、`verify_mintserver_protocols.py`、`generate_nte_profile.py --check`：通过。
- `python tools/generate_mintserver_vectors.py --reference .local/fadia-rs-reference --check`：参考指纹一致。C# 固定夹具回归的 22 份对象快照字节一致；未重新编译 Rust。
- `verify_character_items.py` 只执行到缺少 `--image` 参数的帮助错误，未完成该可选离线图像检查。

构建中间曾被已有许可证删除及资源重命名中的状态阻断；最终工作区的普通构建已通过。一次数据库回归遇到旧默认显示名断言，已改为检查账号身份、角色和库存隔离，不依赖品牌显示名。未修改真实用户数据。

完整命令输出保存在 `.local/character-actions-20261121/`。这些是命令行、静态依据与合成报文验证；未进行真实客户端按键、动画、伤害或重连验收。未创建提交或推送。

## 回滚边界

本轮逻辑分布于新增动作 codec/service/Recv/Send 及对应世界装配、资源动作定义和 profile 生成器。回滚应按本轮差分逐块移除，并重新生成当前 profile；不要整文件恢复或覆盖同一工作区中其他并行的目录、命名、社交和控制台改动。`.local` 分析与验证输出不是运行数据。
