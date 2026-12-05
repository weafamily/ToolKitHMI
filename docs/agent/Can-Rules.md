# CAN 开发规则

适用于改变 CAN 行为的驱动、Manager、UDS 适配器、UI、退出流程及对应测试。以下是验收要求，不代表当前实现在所有路径均已满足。文中的类名与方法名是当前实现的锚点，实现变更时须同步更新本文件（Quality §11.1）。

- **同一句柄互斥与资源保活是两件事。** 租约防止提前释放；同句柄并发入口还要满足厂商互斥契约。阻塞 Ch0 的读取时，先验证同句柄的第二个原生调用尚未进入，再验证允许独立运行的 Ch1。
- **超时只结束观察。** 未确认关闭时不得发布 `Closed`、释放仍在使用的回调、卸库或对同一句柄并行关闭。阻塞测试先在未放行时断言关闭次数和快照，再放行并验证善后。
- **发送绑定连接代次。** 已入队的旧请求不得写入新会话；进程级重配置要覆盖全部受影响通道，而不只是新打开的通道。
- **成功必须说明是哪种成功。** `Queued` 不等于 `BusAck`，后者也不等于目标 ECU 已处理。无法归属到当前请求的回显不能作为该笔发送的确认。
- **故障域按驱动区分。** 分别验证 Kvaser 的通道级操作和 TOSUN 的全局会话操作。软件测试只证明应用边界；线上流量、驱动挂死后的恢复、实际时序需台架记录。

## 七、CAN 协议规则

### 7.1 分层与接口边界 🔴

- **窄接口 + 组合接口**：驱动能力按职责拆在 `Services/Can/Abstractions/`（`ICanChannelLifecycle`、`ICanTransmitChannel`、`ICanReceiveChannel`、`ICanDiagnostics`、`ICanCapabilityProvider`、`ICanMetricsProvider` 等）；`ICanService` 只做组合，供 Manager/工厂使用，批量发送与无 WPF 依赖的类库应依赖窄接口。
- **门面唯一入口**：ViewModel、UDS 适配器、UI 只能依赖 `ICanServiceManager`（由 `CanServiceManager` 实现），禁止直接依赖驱动实现或厂商 DLL。
- **能力位只声明已实现项**：`CanCapabilities` 按"当前适配层已落地"置位；硬件支持但适配层未开放的功能不得提前声明（如 `HardwarePeriodicTx` 当前全部为未实现）。调用诊断/过滤/周期发送前先看能力位。
- **新增文件归位**：接口进 `Services/Can/Abstractions/`，实现按职责进 `Services/Can/{Manager|Hardware|Observer|Factory|Common|...}/`（[Directory-Structure §4](../Directory-Structure.md)）。

### 7.2 驱动生命周期与原生调用 🔴

- **原生入口统一收口**：所有 P/Invoke 必须经 `HardwareServiceBase.RunNative` / `EnterNative` 守卫；释放流程先关闭生命周期事务与原生入口，再等待在途调用归零，最后 `DisposeCore` 卸库。禁止绕过守卫直接调用厂商函数或提前 `Unload`。
- **原生调用串行化**：厂商 API 默认按非线程安全处理，经 `_nativeCallLock` 串行进入；只有驱动明确覆盖 `SupportsConcurrentChannelNativeCalls` 时才允许跨通道并行（Kvaser 为 `true`，TOSUN 保持默认串行）。原生回调路径不持该锁，回调内也不得反向调用原生 API，避免与驱动内部锁互等。
- **连接/断开门闩**：`SupportsIndependentChannelClose` 为 `true` 的驱动按通道使用独立门闩；为 `false` 的驱动共用 `_connectLock`。先取通道锁、再取重扫锁，禁止反序。
- **回调生命周期**：注册前持有委托强引用；关闭时先注销回调、再停止等待线程、最后关闭句柄。注销返回不代表驱动已静默，须等待在途回调归零（Kvaser 上限 200ms）；未确认时保留委托与信号量，禁止释放仍可能被原生线程回调的对象。
- **回调内异常必须吞掉并限频记录**，不得让异常逃逸到驱动线程导致后续回调被停止。

### 7.3 连接代次与故障清理 🔴

- 每个连接持有独立代次（`Connection` + `Faulted` 标记）。故障清理、超时清理必须校验代次身份（`ReferenceEquals`），旧代次的收尾不得移除或关闭重连后的新句柄。
- 通道故障清理计入 `_activeCloses`；关闭进行中，热插拔重扫只允许枚举通道，不得重建运行库或复用句柄。
- 断开后立即唤醒仍在等待总线确认的发送方（`FailPendingAcks`），不得让调用方等到 ACK 超时才发现连接已断。

### 7.4 发送路径 🔴

- 所有发送必须经 `CanServiceManager.AsyncSend` / `AsyncSendFrame`（队列 + 流控）；禁止 UI、UDS 或测试直接调用驱动层的 `TransmitAsync`。
- 队列为有界双通道：主通道容量 1000，高优先级保留通道容量 100。主通道默认 `DropOldest`（可配置 `RejectNew`），淘汰时必须完成该条目的 `TaskCompletionSource` 并限频告警；高优先级通道满时返回 `QueueFull`，不静默丢弃。
- **完成信号契约**：任何被队列接收的条目，其完成信号必定被触发——正常发送、显式淘汰、排空取消三者之一；禁止出现数据结构静默丢弃导致调用方永久挂起。
- **投递语义必须可区分**：默认返回"已入队/已提交驱动"；启用 `WaitForAck` 时，支持确认的驱动返回 `BusAck`，不支持者降级为 `Queued`，调用方不得把 `Queued` 当作目标 ECU 已处理。ACK 超时限制在 1–60000ms。
- **取消语义**：入队后、提交驱动前可取消；已提交驱动后只等待驱动结果，不承诺撤回。
- 同一通道严格 FIFO；跨通道由全局限流（最多 10 个并发发送）。高优先级在途数量通过 `ICanTxFlowSignal` 通知驱动，周期发送据此让路，普通/批量发送不得占用该信号。

### 7.5 接收与观察者派发 🔴

- **单一订阅入口**：驱动层 `MessageSubject` 只允许 Manager 的内部转发器（`ManagerForwarder`）注册；上层消费者只能通过 `CanServiceManager.AttachObserver` / `DetachObserver` 接入。禁止直接注册到硬件层主题，否则会双重通知。
- 硬件切换/重连后必须重新注册内部转发器，并同步重置高优先级让路计数。
- 派发按观察者隔离：每个观察者独立有界队列（4096 帧）、独立消费任务、FIFO；单个观察者阻塞或异常不影响其他观察者。
- 队列满只丢弃该观察者的新帧（状态通知不因配额丢弃），丢弃必须计入全局与按观察者的计数器，日志限频（首次及每 1000 条一次）。
- 观察者回调异常逐条隔离并记录 `ObserverId`；禁止把未知观察者或重复 `ObserverId` 静默放过。

### 7.6 错误、诊断与总线状态 🔴

- 诊断查询必须先过能力位：未声明 `BusState` / `ErrorCounters` / `BusUsage` / `ErrorFrameCount` 时不得发起查询；不支持的驱动统一返回 `Unknown` / `null` / `-1`，调用方不得把哨兵值当真实数据。
- 错误码归因统一走 `CanDriverErrorMapper`，按 `Domain + ErrorCode` 映射；禁止依赖异常文本匹配。未识别的码保守归为 `DriverError`，不得猜测为成功。
- 错误帧计数必须携带来源（`Statistics` / `FallbackEvents` / `Pending` / `Unknown`）；两种口径不可直接比较，UI 与统计不得混用。
- `BusError` 订阅者异常必须隔离并限频记录；错误事件要带时间戳，便于与总线日志对齐。
- **Bus-off 不静默恢复**：检测到 Bus-off / Error-Passive 时先发布状态与错误计数，再由明确的重启动作恢复；禁止在未知状态下载继续把发送当作成功。
- **时间戳以驱动时间为准**：保留硬件/驱动时间戳，不用接收时刻覆盖；全部通道关闭后重置会话时间锚点，避免重连后跨会话比较。

### 7.7 硬件切换与热插拔 🔴

- 切换必须经 `CanServiceManager.AsyncSwitchHardware`，由 `_switchLock` 串行化；切换前断开全部通道，仍有通道未断开时中止切换并报错，不得强行覆盖。
- 切换完成后重新绑定当前服务、重新注册转发器与 BusError 源，并清理旧服务的高优先级占用计数。
- 热插拔只做精准裁剪：按驱动提供的物理在位信息（如 TOSUN 的 USB 序列号/VID）移除已拔出通道；关闭进行中不得重建运行库。
- TOSUN 通道映射刷新必须返回结构化结果（`CanMappingRefreshResult`），失败时不得让 UI 继续使用过期映射。

### 7.8 关闭语义（引用）

关闭时序、锁红线、资源释放对称性以 [AGT-10](../../AGENTS.md) 与 [Engineering §2–3](Engineering-Rules.md) 为准，本节只补充 CAN 特有约束：

- 关闭阶段用 `CanCloseStage` 表达：`DrainingWrites → DisconnectingDriver → DrainingNativeCalls → WaitingForReceiveExit → ClosingHandle → Closed/Failed`；只有 `Closed` 表示已确认。
- 需要有界观察时用 `ICanCloseMonitor.AsyncCloseChannel`；等待预算耗尽只返回 `CanCloseSnapshot`，不取消底层关闭。
- UI 线程关闭或切换驱动优先 `DisposeAsync`；同步 `Dispose` 只用于非 UI 路径。
- 超时后允许再次调用断开重试（最多 1 次，使用明确的 close timeout）；不得因超时发布 `Closed`、释放回调或卸库。

### 7.9 驱动故障域与证据 🟡

- **Kvaser**：通道级独立关闭（`SupportsIndependentChannelClose = true`）、允许跨通道原生并发；重点是 RX 回调注销与在途回调静默、时间域进出、句柄失效识别。
- **TOSUN**：全局会话驱动（默认不允许独立通道关闭），`initialize_lib_tsmaster` / `finalize_lib_tsmaster` 与 `_globalSessionLock` 保护全局状态；回调委托需长期保活，通道映射来自 TSMaster server。
- 软件测试只证明应用边界（队列、代次、观察者隔离、错误映射）；真实总线流量、驱动挂死恢复、Bus-off 时序、回调竞争必须有台架记录（[AGT-07](../../AGENTS.md)）。

### 7.10 开源参考与最佳实践

以下实践来自成熟开源 CAN 栈，用于校准本项目的驱动层设计，不替代本项目的验收要求。

| 最佳实践 | 在本项目的落地 | 参考来源 |
|---|---|---|
| 接收/发送分离加锁，避免相互阻塞 | Manager 发送循环与接收派发互不持锁；驱动原生调用单独串行 | python-can `ThreadSafeBus`（send/receive 分别加锁） |
| 有界队列 + 显式丢弃计数 | `CanSendQueue` 双通道有界；`CanMessageSubject` 每观察者配额与丢弃统计 | Linux SocketCAN 队列模型；`can-utils` 溢出告警 |
| 硬件过滤器优先，软件过滤兜底 | `SetReceiveFilters` 返回驱动是否支持；不支持时回退软件过滤 | SocketCAN `CAN_RAW_FILTER` |
| 错误帧与 Bus-off 是一等事件 | `BusError` 事件、BusState、TEC/REC、错误帧来源区分 | SocketCAN error message frames / `restart-ms` |
| 时间戳由驱动产生并原样保留 | 驱动时间戳映射与跨通道会话锚点 | SocketCAN `SIOCGSTAMP`；CTU CAN FD 时间戳文档 |
| 周期发送分硬件/软件两档 | `PeriodicTx`（软件 1ms 调度）与 `HardwarePeriodicTx`（未实现）语义分离 | SocketCAN BCM transmission timers |
| 回调注销必须等待静默 | 注销后等待在途回调归零，未确认则保活委托 | Linux `can_rx_unregister` 生命周期；内核 CAN close 竞态修复 |

### 7.11 敏感数据与自动化发送 🔴

- 回放、周期发送、脚本化连续发送必须由用户显式启动；连接建立、页面加载或启动流程中禁止自动开始；页面隐藏/关闭/断开时必须停止。
| 关闭/重启与总线恢复互斥 | 关闭中禁止重扫；Bus-off 恢复需显式触发 | 内核 CAN bus-off restart / device close race 修复 |
| 能力探测而非假设 | `CanCapabilities` 只声明已实现能力，查询前判断 | python-can 接口能力探测 |
| 资源生命周期显式化 | `IDisposable`/`IAsyncDisposable`、关闭阶段快照、空对象降级 | CircuitPython `canio` deinit；Null Object 模式 |

**采纳原则**：参考实现只提供模式；本项目以厂商 API 契约、台架记录和现有测试为准。新增驱动或重构驱动层时，先对照上表确认哪些实践已覆盖，再决定是否补齐。

## 参考来源

- [Linux Kernel: SocketCAN can.txt](https://www.kernel.org/doc/Documentation/networking/can.txt)
- [python-can: SocketCAN interface](https://python-can.readthedocs.io/en/stable/interfaces/socketcan.html)
- [python-can: Bus / ThreadSafeBus](https://python-can.readthedocs.io/en/stable/bus.html)
- [linux-can/can-utils](https://github.com/linux-can/can-utils)
- [hardbyte/python-can](https://github.com/hardbyte/python-can)
- [candle-usb/candleLight_fw](https://github.com/candle-usb/candleLight_fw)
- [OpenCyphal/libcanard](https://github.com/OpenCyphal/libcanard)
- [Linux Kernel: CTU CAN FD driver（时间戳）](https://www.kernel.org/doc/html/v7.1/networking/device_drivers/can/ctu/ctucanfd-driver.html)
