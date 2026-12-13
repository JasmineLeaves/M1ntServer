# fadia-rs 来源

异环 C# 移植的算法、协议常量、复制布局、初始化数据与 SDK 响应以用户提供的 `fadia-rs` 1.3.10 快照为参考。Rust 工程不再随项目分发；原快照中的服务端资源按原字节保留在 `Resources/`，回归用协议基线和差分夹具保留在 `tests/MintServer.Tests/Fixtures/`。

- 原上游（参考 README 标注）：[fadia-rs/fadia-rs](https://git.xeondev.com/fadia-rs/fadia-rs)。
- 本地 fork 来源（参考 README 标注）：[Mar7thDev/fadia-rs](https://github.com/Mar7thDev/fadia-rs)。
- C# 移植修改：2026-11-13，在 MintServer 原有工程结构中重写语言、单进程装配与生命周期；具体对应和验证见 [移植记录](MINTSERVER_PORT.md)。

以上链接记录本地文件注明的来源，没有把远端当前内容当作本次已核验的源码版本。
