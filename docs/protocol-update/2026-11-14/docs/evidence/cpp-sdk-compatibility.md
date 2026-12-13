# C++ SDK 与当前服务端协议对照

## 最新运行时网络映射（E17）

Confirmed by static verification of supplied runtime export：Network.hpp 已更新，SHA-256 为 `824170867cc2b4280c5206918a4f60b1ee2608d32a07055155136f146e4954e8`。新增运行时数组中含 1649 个字段索引和 301 个复制句柄，标记 HasObservedWireMapping=true、HasObservedRuntimeMapping=true、PacketMappingVerified=false。manifest 现在记录网络来源反射采集 success=false、22 个错误，runtime_mapping_status=observed_partial；不再沿用 E16 的 75 个错误和全缺失索引结论。

| 当前内容 | 数量 / 覆盖 |
| --- | --- |
| RPC / 复制属性声明 | 1506 / 1067，其中 1203 个 RPC 有 FieldNetIndex |
| 类缓存 | 43 类、1649 个字段（RPC 与属性合计）；446 个属性 RepIndex 标记 validated |
| 运行时复制布局 | 8 类、171 个 parent、310 条命令（301 条含句柄，其余为终止命令） |
| 属性声明的直接句柄 | 27 个；与 RuntimeRepHandles 的 301 条不同口径 |
| 已绑定到 C# 字段的迁移候选 | 控制器 5 个、GameplayAttributeSet 24 个、GameExperienceComponent 1 个；库存为零已实现字段 |

导入器另外读取 manifest 引用目录内已有 `runtime_mapping.json`，确认构建指纹相同、类索引范围连续、缓存头计数匹配，逐条核对运行时字段的 index / checksum 原始字节与复制命令的 offset / handle / parent / type 原始字节，并与 Network.hpp 全量交叉核对。离线验证不执行 SDK、不访问进程，也不证明网络包验收。

| RPC | 1.3.10 | E17 运行时索引 |
| --- | --- | --- |
| ServerRequestActorItems | 197 | 208 |
| ServerSetLockDirectionType | 203 | 214 |
| ClientDataLayerRPC | 262 | 265 |
| ClientReliableQuestInfo | 368 | 382 |
| ClientReliableSubmittedQuest | 369 | 383 |
| Client_HeartbeatResponse | 167 | 166 |
| Client_InitialRPCsFinished | 168 | 167 |
| SendReplicatedObjectPropertyArrayToClient | 470 | 486 |
| Server_Heartbeat | 479 | 497 |
| ServerPlayerRename | 676 | 711 |

另外 6 个关注 RPC 索引保持相同。30 个绑定句柄中有 22 个变化，例如 AtkBase.BaseValue 为 17→21、CritBase.BaseValue 为 19→25、SatietyMax.BaseValue 为 194→199，而 SatietyMax.CurrentValue 为 193→200。`out/runtime-profile-migration.json` 保存完整路径、父路径、scope、旧值、新值、来源指纹与缺失清单；由布局生成器的新模式派生，不直接改写运行中的 C# 布局。

以下关键布局未包含在这 8 份中：玩家状态（HTPlayerState / BP_PlayerStateBase_C）、玩家角色（HTPlayerCharacter / 实际角色蓝图）、HTAbilitySystemComponent（含 ActivatableAbilities 自定义字段及 GameplayAbilitySpec 嵌套布局）、HTCharacterStateManagerComponent、HTGameState / BP_GameStateBase_C、WorldDataLayers。两份已捕获的武器蓝图也不能自动代表配置的其他角色武器。原生类缓存的末索引仅记录为 observed_last_field_index，不冒称为未观测派生蓝图的完整 RPC 上界。有效 NetworkVersion、GameSDK 布局和未知自定义编码仍需证据，因此尚不能激活当前客户端的完整运行 profile。

## 先前 Network.hpp（E16，历史版本；已由 E17 取代）

Confirmed by static analysis of the supplied export：新增文件 SHA-256 为 `59ac151540de91063bbfe3fed3dc78c2d5711a9343c7b0472d3f46664a687456`。导入器已逐行校验四类数组、RPC 标志与 manifest 计数；缺失值归一为 null。当前结果如下。

| 内容 | 当前导出 | 对运行协议的含义 |
| --- | --- | --- |
| RPC | 1495 条，含方向与可靠性 | FieldNetIndex 全为 -1；RpcId / RpcResponseId 全为 0 |
| 复制属性 | 1060 条，453 个 RepIndex 标记 validated | RepLayoutHandle 全为 -1；RepIndex 不是线路句柄 |
| ClassNetFields | 28 个类、1209 条 | Position 为类表位置，不能视为 RPC 网络索引 |
| ClassRepRecords | 46 个类、905 条 | 类复制记录与部分 RepIndex 可交叉校验，未提供展开后的 RepLayout 句柄 |
| 线路映射 | HasObservedWireMapping=false | manifest 同样记录 0 个 FieldNetIndex、0 个 RepLayoutHandle |
| 采集状态 | reflection_capture_success=false、reflection_errors=75 | 导出含可用声明，但完整映射与采集成功未得到证明 |
| 网络版本 | Network.hpp 未提供 | 当前有效 NetworkVersion 仍未知 |

报告 `network_metadata` 记录整体统计、manifest 采集状态、16 个关注 RPC 和其声明所属类的 145 个属性。每个属性分别保存 RepIndex、RepIndexValidated 和 RepLayoutHandle；不把前两者推算成第三者。`--check` 同时覆盖 Network.hpp 的内容漂移。运行线路协议与当前配置不变，尚未执行真实客户端验收。

用户提供的 `G:\EbonCore-Dumper\out\sdk\CppSDK` 为只读输入。manifest 格式为 2，声明模块 `HTGame.exe`，SHA-256 为 `64ed3cae0b5fc61f3b56cdd933b4807cb23f0ec7913590db60d1a8642de2dfec`，与已有 native 注册证据匹配。该声明绑定本次分析目标；不表示 SDK 或 C# 服务端已经完成客户端验收。

`tools/inspect_nte_sdk.py` 按完整反射路径读取类型和函数声明，校验 sizeof/offsetof 与声明的一致性，核对 native 参数名称和顺序，递归保留相关结构及父结构。机器报告为 `out/cpp-sdk-evidence.json`，保存八个输入文件的 SHA-256、16 个 RPC 和 15 个相关结构。首次报告的 RPC 网络索引与线路编码保持 null；E17 后索引有运行时记录依据，线路编码仍待证。该工具不会编译、加载或调用 `Runtime.cpp`，不会操作客户端。

以下大小均为 SDK 生成的内存参数结构大小，不能用作网络包长度；档位为对用户所供 SDK 文件的静态分析。

| 所属类 | RPC | SDK 内存大小 | 参数 |
| --- | --- | --- | --- |
| Character | ServerMovePacked | 0x118 | FCharacterServerMovePackedBits |
| PlayerController | ClientRestart / ClientRetryClientRestart | 0x8 | APawn* |
| PlayerController | ClientSetHUD | 0x8 | TSubclassOf<AHUD> |
| PlayerController | ServerAcknowledgePossession | 0x8 | APawn* |
| HTInventoryComponent | Client_SetCharacterItems | 0x10 | TArray<FFormationItemInfo> |
| HTPlayerController | ServerRequestActorItems | 0 | 无 |
| HTPlayerController | ServerSetLockDirectionType | 0x1 | ELockDirectionCondition |
| HTPlayerState | ClientDataLayerRPC | 0x20 | FHottaRpcMessage |
| HTPlayerState | ClientReliableQuestInfo | 0x31 | 任务数组、四个 FName、bFromGM |
| HTPlayerState | ClientReliableSubmittedQuest | 0x10 | TArray<FName> |
| HTPlayerState | Client_HeartbeatResponse / Client_InitialRPCsFinished / Server_Heartbeat | 0 | 无 |
| HTPlayerState | SendReplicatedObjectPropertyArrayToClient | 0x10 | TArray<FHTReplicatedObjectPropertyContainer> |
| HTPlayerState | ServerPlayerRename | 0x10 | FString |

16 个 RPC 的参数名称和顺序与已有 native 注册信息相同。`ClientReliableQuestInfo` 有一项元数据大小差异：native 注册大小为 56，SDK 生成的参数结构大小为 49；报告分别保留两者，不认定为线路长度变化。SDK 明确 bFromGM 为 bool，内存偏移 0x30、大小 1；前四个 FName 分别在 0x10、0x18、0x20、0x28。当前服务端的参考任务初始化没有显式编码该参数，但 SDK 参数区没有证明 presence bit、bool 的线路编码或当前 RPC 索引，因此不能直接向现有包追加一位或一字节。

SDK 还确认 `FFormationItemInfo` 包含 FName ItemID 和 FHTItemNetID UniqueID，后者含 uint32 字段 solt 和 serial（按 SDK 原始拼写）；`FHottaRpcMessage` 继承 FParameterWrapperArray；`FHTReplicatedObjectPropertyContainer` 继承 FHottaReplicatedObjectPropertyContainer。这些内存结构与旧服务端的相应概念可对照，但不能单独证明网络字段顺序、数组长度编码、对象 GUID 或自定义 NetSerialize 行为。FQuestProgress / FObjectiveProgress 的 padding 按 SDK 原文保留；不把 padding 补成猜测字段。manifest 还明确全部生成布局的 alignment 尚未确认。

首次 SDK 导入时不包含运行时网络映射；后续 E17 已提供部分 FClassNetCache 索引及 FRepLayout 句柄，仍未提供有效握手网络版本或 GameSDK FlatBuffers 字段编号。ProcessEvent vtable index 76 是进程内调用槽位，与 UDP RPC 编号无关；本次没有调用它。当前服务端运行协议继续使用原 1.3.10 来源，未将此前本机候选索引写入运行代码。补齐上述线路证据后，才可通过布局生成器、消息投影和对应回归更新运行 profile。
