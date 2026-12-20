# 2026-12-19 最新 gameplay dump 交叉核对

本次只读取已有采集文件，没有启动客户端、注入、抓包或改动外部安装目录。最新目录为 `G:\EbonCore-Dumper\out\reflection\injected_20261219_223735_33764`，其 `game_rpc_samples.jsonl` 与 `game_rpc_sample_state.json` 最后更新时间分别为 22:43 与 22:50。

## 可确认内容

- `dump_state.json` 指向与仓库 1.6.5 profile 相同的 `HTGame.exe` SHA-256：`6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3`；采集状态为 `success=true`，进度 `110217/110217`，但 `sdk_validated_subset=false`。
- 最新反射元数据含 1,546 个 RPC。与已验证的 `out\sdk\CppSDK\network_metadata.json`（1,566 个 RPC）相比，有 1,545 个同路径记录；重叠记录的方向、flags、reliability 一致。最新元数据另有 1 条、旧 SDK 有 21 条独有记录，说明这份反射输出不是完整 SDK 的替代品。
- 请求的 71 个 RPC 中，最新 `types.jsonl` 与 `network_metadata.json` 同时包含 58 个；这 58 个 RPC 的反射参数字段数量、名称、offset、size 均与仓库已固定证据一致，方向、flags、reliability 也一致。其余 13 个 Blueprint RPC 没有出现在最新采集记录中。
- 24 个复制类中，最新 `types.jsonl` 含 21 个；这 21 个类的成员名、类型、目标类型、offset、size、array dimension 与仓库证据逐项一致。缺失类为 `BP_CityEvent_Gardua_VP_001`、`BP_MB_Graffiti_New_Base`、`BP_ParkingGate_Base`。

## 不会据此新增 wire 绑定

最新 `network_metadata.json` 的 `runtime_mapping_status` 为 `not_observed`；没有 class tables、runtime cache records 或 RepLayouts，RPC 的 `field_net_index` 均未观测到。文件自身也注明：反射 RPC 服务元数据、class-table 位置和 RepIndex 不能替代活动网络上下文中的 `FClassNetCache` / `FRepLayout` 映射。因此它没有补出原证据中 30 个未绑定 RPC 的网络索引；仍只保留有同 owner 运行时缓存记录的 41 个绑定，不从类表位置推算其余索引。

同目录样本状态标记 `capture_scope=friends`、`wire_packet_bytes_captured=false`，共保存 37 条样本。窗口函数计数中观察到 `ServerSetGaitRPC`、`ServerPlayerGameplayRPC`、`ClientPlayerGameplayRPC` 以及 chase wave RPC 被调用，但这些记录没有对应的请求参数或 wire bytes，不能据此实现玩法状态机或确认编码。

## 指纹

| 文件 | SHA-256 |
| --- | --- |
| `dump_state.json` | `5dc0afc70c97176ce547dc58289fed4989050c11796ed3eab328ee944f8eaedd` |
| `types.jsonl` | `5bf7a1d21cbb1a2aac3690d3f4034fedb3a26fadecd176e5b4634f5fd2f72d5f` |
| `network_metadata.json` | `3bc28d7019d8bcd9b2c016ce2b074ffc8ffece373dde2800394d583548915014` |
| `game_rpc_samples.jsonl` | `ca1d1adcf425c91266cc876af4d4839d027970df327441ed9306f506bb1263b2` |
| `game_rpc_sample_state.json` | `cf3ccd9e58548957b731892663469fa85e2a54189b4f1793cc2fd1459668ad82` |

结论：最新 dump 对已绑定声明提供了同构建交叉核对，但没有改变 RPC 索引、参数 wire 编码或 gameplay 行为的证据边界。缺少的 13 个 Blueprint 声明继续以之前同构建、已验证 SDK 中的记录为依据；玩法实现仍按 [新玩法 RPC 记录](../../NEW_GAMEPLAY_RPC_165.md) 所列范围 fail-closed。
