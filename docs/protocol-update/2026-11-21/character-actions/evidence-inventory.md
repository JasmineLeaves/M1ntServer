# 角色动作证据

- E1：`../../2026-11-14/out/cpp-sdk-evidence.json`，同构建 RPC FieldNetIndex；由生成器交叉检查。
- E2：`G:/EbonCore-Dumper/out/sdk/CppSDK_WireMappings` 与保存的 `types.jsonl`：请求字段、参数顺序、枚举。规格保留选中声明与反射字段。
- E3：已有 `.local/character-state-fix` 及本轮 `.local/character-actions-20261121` 中同构建离线反编译：预测键、状态进入/退出、VarList 编码。规格记录地址和摘要。
- E4：`Resources/Blueprints/Abilities/Player`：能力标签、默认动作与可用段名称。

E1 为已保存运行时布局；E2–E4 为静态证据。没有本轮客户端运行或抓包证据。
