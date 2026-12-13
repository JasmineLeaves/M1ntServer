# 证据解释

当前证据包括磁盘文件的编译期注册结构，以及获授权读取的主模块可执行区离线副本。ClientReliableQuestInfo 中 bFromGM 的存在及参数区大小可由原始注册数据复核；捕获代码页尚未证明该参数在 RPC 中的实际位编码。所有运行时 RPC 索引和复制句柄仍未确认。

Unreal 的网络协调缓存区分字段对象与网络索引，参见 Epic 的 [FClassNetCache API](https://dev.epicgames.com/documentation/unreal-engine/API/Runtime/CoreUObject/FClassNetCache)。本项目不从函数地址、字母排序或参数区大小猜出这些索引。

未采集网络帧序或 UObject 堆中的运行时反射快照；没有当前客户端登录、接管或进入场景的验收证据。代码副本中可分析初始化路径，但不能据此断定当前有效网络版本值或客户端兼容性。
