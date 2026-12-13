# 登录链状态

> 2026-11-15 更新：RPC/句柄已接入按构建选择的代码；网络版本委托值 0、GameSDK 扩展字段及 RPC 编码上界已有离线代码依据。完整世界仍缺关键复制布局；当前状态见 [适配报告](../../CURRENT_CLIENT_ADAPTATION.md)。下文保留前一轮证据记录。

参考基线：HTTP serverlist → GameSDK TCP 1106/1117 → UDP cookie → Hello / Challenge / Login / Welcome / Join → 角色接管 → 库存 / PlayerState 初始化。

该链是现有 1.3.10 实现的流程，不是当前客户端的实测链。当前客户端的 native 注册证据与主模块代码页离线分析确认了部分初始化路径，但部分 ClassNetCache 索引和 8 份复制布局已由用户后续导出补充（E17）；完整启动链所需布局、有效网络版本和 GameSDK 字段仍待确认；没有新的客户端验收完成点。
