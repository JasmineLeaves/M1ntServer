# 决策：以注册元数据推进，等待准确线路证据

原始文件保留 native 参数注册；一次获授权的只读采集还保存了主模块可执行区，部分网络版本与 ClassNetCache 初始化代码现可在离线副本中分析。现有函数名、注册顺序、候选索引、内存偏移、参数区大小均不等于已验证的线路 RPC 索引或复制句柄。

后续用户提供的 Network.hpp 与 runtime_mapping.json 已补充 43 份类缓存和 8 份复制布局（E17）。导入器核对原始记录，生成器输出 16 个 RPC 与 30 个属性句柄的迁移清单。仍缺玩家状态、角色、技能系统、GameState、数据层的关键布局，以及有效网络版本和 GameSDK 字段。保留 1.3.10 运行编码，避免把部分新编号与旧布局混合；迁移 JSON 不自动启用运行 profile。

采集结果：用户单独授权的一次管理员尝试已成功。PID 15572 的路径与主程序 SHA-256 匹配；只请求 `QUERY_LIMITED_INFORMATION | VM_READ`，读取主模块可执行区并写入 `.local/client-protocol-analysis/64ed3cae0b5f/HTGame.code-snapshot.exe`。未启动客户端、写进程、注入、启用调试特权、读取玩家堆或修改保护。采集范围和两份文件指纹记录在同目录 `HTGame.code-snapshot.analysis.json`。后续分析仅针对该副本。
