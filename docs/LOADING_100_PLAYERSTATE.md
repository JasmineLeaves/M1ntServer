# 100% 加载退回入口：PlayerState 通道包头修复

后续已有日志确认缺位修复后进入更下游，但角色库存查询仍为 `0-0`，导致约 60 秒加载等待。2026-11-15 继续补齐库存物品身份通知，见 [库存初始化修复](LOADING_INVENTORY_IDENTITY.md)；本页保留包头缺位的独立依据。

2026-11-15，当前客户端模块 SHA-256 为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`。

用户的两次服务端日志均完成 Hello、Login 和 Join，随后收到控制消息 23：`ContentBlockHeaderNoSubObjectClass,ContentBlockHeaderFail,ContentBlockFail`。用户授权只读查看已有客户端日志后，离线解码确认 `15:12:40.378` 和 `15:19:04.551` 均是 `BP_PlayerStateBase_C` 的通道 5 失败。原日志、解码分析及密钥不纳入源码。

## 已确认的字节缺陷

保存的网络快照中，PlayerState 实例的 vtable 为 `0x14EACFB20`，`OnActorChannelOpen` 槽 `0x490` 指向 `0x1481F07B0`。该函数在角色生成数据之后、首个 content block 之前明确读取 **1 位**，随后传入 GameplayManager 初始化。服务端之前只投影了控制器的 `UInt8 + UInt32` 尾部，遗漏了 PlayerState 的这一位。

缺位时，客户端把首个库存子对象的 `HasRepLayout=true` 当作初始化标志，之后的对象 GUID 和 `bStablyNamed` 全部错位，最终进入“无法读取子对象类”的断开分支。修复为当前 profile 的 PlayerState 显式写入这一位；独立解码器也按已确认的原生顺序读取它。按此格式检查修改前的服务端，稳定在通道 5 的子对象包头断言处失败；修改后完整当前回环通过。

该位显式取 true，保留原错误流已经触发的初始化分支。这里只称为“PlayerState 通道开启初始化标志”；没有确认原变量名或完整权限语义。该字节只用于离线来源差分，不代表服务端仍提供旧版本运行入口。

原生代码、运行时 vtable、原始内存位置及来源 SHA-256 见 [通道开启证据](protocol-update/2026-11-15/out/actor-channel-open-evidence.json)。通道位序、GUID 导出、生成向量和控制器尾部均已独立核对；保存快照的 MaxPacket=1024，长度上界 8192，对应 13 位。没有修改序号、ACK、分片或 RPC/属性句柄。

## 运行修复版

修复版构建到 `Program/bin/Load100Fixed/net10.0/MintServer.exe`。当前 `Load100CloseReason` 进程仍运行旧代码，需要先在其窗口输入 `stop`，再启动修复版。已有配置、账号文件和运行数据不由构建覆盖。

本机启动脚本 `.local/load100-fix/Start-FixedServer.ps1` 复用原配置，并重新为已有账号打开一次性 SDK 绑定窗口。脚本不停止其他进程；端口仍被占用时提示先正常关闭旧服务。

用户随后反馈 Windows PowerShell 5.1 将无 BOM 的 UTF-8 中文提示误读为乱码并报字符串缺少终止符。启动脚本已改为纯 ASCII 提示，Windows PowerShell 5.1.26100.9711 的实际语法解析通过；此修正不需要重新构建服务端。

## 验证边界

Debug 解决方案和 Load100Fixed Program 构建均通过，0 警告、0 错误。52 项 Python 回归通过；C# 的参考 9 项、当前 14 项、版本 5 项、本地认证 11 项、手机号 10 项和绑定 11 项通过，基础位流及 22 份既有对象快照差分通过。旧版 16 项、current 8 项、native 10 项、phone 10 项、版本默认 5 项 HTTP/TCP/UDP 回环通过；Load100Fixed 二进制另通过当前 8 项、原生登录 10 项回环及 profile 检查。启动脚本在旧服务端仍占用端口时明确退出，没有停止该进程。

重新在临时 Rust 源码副本运行差分生成测试通过。新 fixture 的两个 HashMap 枚举名字数组顺序与已有 fixture 不同；按包含重复项的元素计数独立核对一致，其余内容逐字节一致，没有替换 fixture。布局、参考指纹、协议和当前 profile 检查通过，4 段新增原生字节证据重验通过。

协议检查器此前将已存在的诊断控制消息 `CloseReason=23` 也要求等于 Rust 的六项集合，因而失败；此次改为单独严格校验观测到的 23，再核对六项参考编号，保留对其他意外编号的拒绝。

命令行回环已经覆盖修复后的 PlayerState 包头、角色接管、库存/任务/属性初始化、心跳和正常关服。真实客户端需要用户切换到修复版后重新进入游戏，修复后进场景结果尚未记录。

预改副本及哈希在 `.local/load100-fix/baseline/`。只恢复对应文件中本次改动，并保留后续用户修改；没有提交或推送。
