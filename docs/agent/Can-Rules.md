# CAN 开发规则

适用于改变 CAN 行为的驱动、Manager、UDS 适配器、UI、退出流程及对应测试。以下是验收要求，不代表当前实现在所有路径均已满足；类名与方法名是当前实现的锚点，实现变更时须同步更新本文件（Quality §11.1）。

- **同一句柄互斥与资源保活是两件事。** 租约防止提前释放；同句柄并发入口还要满足厂商互斥契约。
- **超时只结束观察。** 未确认关闭时不得发布 `Closed`、释放仍在使用的回调、卸库或对同一句柄并行关闭。
- **发送绑定连接代次。** 已入队的旧请求不得写入新会话；进程级重配置要覆盖全部受影响通道。
- **成功必须说明是哪种成功。** `Queued` 不等于 `BusAck`，后者也不等于目标 ECU 已处理。
- **故障域按驱动区分。** 软件测试只证明应用边界；线上流量、驱动挂死恢复、实际时序需台架记录。

## 七、CAN 协议规则

### 7.1 分层与接口边界（P1）

- **窄接口 + 组合接口**：驱动能力按职责拆在 `Services/Can/Abstractions/`；`ICanService` 只做组合，批量发送与无 WPF 依赖的类库应依赖窄接口。
- **门面唯一入口**：ViewModel、UDS 适配器、UI 只能依赖 `ICanServiceManager`，禁止直接依赖驱动实现或厂商 DLL。
- **能力位只声明已实现项**：`CanCapabilities` 按当前适配层已落地能力置位；调用诊断/过滤/周期发送前先看能力位。
- **新增文件归位**：接口进 `Abstractions/`，实现按职责进 `Services/Can/{Manager|Hardware|Observer|Factory|Common|...}/`（Directory-Structure §4）。

### 7.2 驱动生命周期与原生调用（P1）

- **原生入口统一收口**：所有 P/Invoke 必须经 `HardwareServiceBase.RunNative` / `EnterNative` 守卫；释放流程先关闭生命周期事务与原生入口，再等待在途调用归零，最后 `DisposeCore` 卸库。禁止绕过守卫直接调用厂商函数或提前 `Unload`。
- **原生调用串行化**：厂商 API 默认按非线程安全处理，经 `_nativeCallLock` 串行进入；只有驱动明确覆盖 `SupportsConcurrentChannelNativeCalls` 时才允许跨通道并行。原生回调路径不持该锁，回调内也不得反向调用原生 API。
- **连接/断开门闩**：`SupportsIndependentChannelClose` 为 `true` 的驱动按通道使用独立门闩；为 `false` 的驱动共用 `_connectLock`。先取通道锁、再取重扫锁，禁止反序。
- **回调生命周期**：注册前持有委托强引用；关闭时先注销回调、再停止等待线程、最后关闭句柄。注销返回不代表驱动已静默，须等待在途回调归零；未确认时保留委托与信号量。
- **回调内异常必须吞掉并限频记录**，不得让异常逃逸到驱动线程。

### 7.3 连接代次与故障清理（P1）

- 每个连接持有独立代次（`Connection` + `Faulted` 标记）；故障清理、超时清理必须校验代次身份（`ReferenceEquals`），旧代次收尾不得移除或关闭重连后的新句柄。
- 通道故障清理计入 `_activeCloses`；关闭进行中，热插拔重扫只允许枚举通道，不得重建运行库或复用句柄。
- 断开后立即唤醒仍在等待总线确认的发送方（`FailPendingAcks`）。

### 7.4 发送路径（P1）

- 所有发送必须经 `CanServiceManager.AsyncSend` / `AsyncSendFrame`（队列 + 流控）；禁止 UI、UDS 或测试直接调用驱动层 `TransmitAsync`。
- 队列为有界双通道：主通道容量 1000，高优先级保留通道容量 100。主通道默认 `DropOldest`（可配置 `RejectNew`），淘汰时必须完成该条目的 `TaskCompletionSource` 并限频告警；高优先级通道满时返回 `QueueFull`。
- **完成信号契约**：任何被队列接收的条目，其完成信号必定被触发——正常发送、显式淘汰、排空取消三者之一；禁止静默丢弃导致调用方永久挂起。
- **投递语义必须可区分**：默认返回“已入队/已提交驱动”；启用 `WaitForAck` 时，支持确认的驱动返回 `BusAck`，不支持者降级为 `Queued`。ACK 超时限制在 1–60000ms。
- **取消语义**：入队后、提交驱动前可取消；已提交驱动后只等待驱动结果，不承诺撤回。
- 同一通道严格 FIFO；跨通道由全局限流（最多 10 个并发发送）。高优先级在途数量通过 `ICanTxFlowSignal` 通知驱动。

### 7.5 接收与观察者派发（P1）

- **单一订阅入口**：驱动层 `MessageSubject` 只允许 Manager 的内部转发器注册；上层消费者只能通过 `CanServiceManager.AttachObserver` / `DetachObserver` 接入。
- 硬件切换/重连后必须重新注册内部转发器，并同步重置高优先级让路计数。
- 派发按观察者隔离：每个观察者独立有界队列（4096 帧）、独立消费任务、FIFO；单个观察者阻塞或异常不影响其他观察者。
- 队列满只丢弃该观察者的新帧（状态通知不因配额丢弃），丢弃计入全局与按观察者计数器，日志限频。
- 观察者回调异常逐条隔离并记录 `ObserverId`。

### 7.6 错误、诊断与总线状态（P1）

- 诊断查询必须先过能力位；不支持的驱动统一返回 `Unknown` / `null` / `-1`，调用方不得把哨兵值当真实数据。
- 错误码归因统一走 `CanDriverErrorMapper`，按 `Domain + ErrorCode` 映射；未识别的码保守归为 `DriverError`。
- 错误帧计数以硬件总线统计为唯一权威口径（`Statistics`）；统计不可用时才使用回调估算（`Estimated`，UI 标注“估算”），两者不可直接比较；基线未建立或未连接时返回 `Unknown`。
- `BusError` 订阅者异常必须隔离并限频记录；错误事件要带时间戳。
- **Bus-off 不静默恢复**：检测到 Bus-off / Error-Passive 时先发布状态与错误计数，再由明确的重启动作恢复。
- **时间戳以驱动时间为准**：保留硬件/驱动时间戳；全部通道关闭后重置会话时间锚点。

### 7.7 硬件切换与热插拔（P1）

- 切换必须经 `CanServiceManager.AsyncSwitchHardware`，由 `_switchLock` 串行化；切换前断开全部通道，仍有通道未断开时中止切换并报错。
- 切换完成后重新绑定当前服务、重新注册转发器与 BusError 源，并清理旧服务的高优先级占用计数。
- 热插拔只做精准裁剪：按驱动提供的物理在位信息移除已拔出通道；关闭进行中不得重建运行库。
- TOSUN 通道映射刷新必须返回结构化结果（`CanMappingRefreshResult`），失败时不得让 UI 继续使用过期映射。

### 7.8 关闭语义（P1）

关闭时序、锁红线、资源释放对称性以 AGT-10 与 Engineering §2–§3 为准，本节只补充 CAN 特有约束：

- 关闭阶段用 `CanCloseStage` 表达：`DrainingWrites → DisconnectingDriver → DrainingNativeCalls → WaitingForReceiveExit → ClosingHandle → Closed/Failed`；只有 `Closed` 表示已确认。
- 需要有界观察时用 `ICanCloseMonitor.AsyncCloseChannel`；等待预算耗尽只返回 `CanCloseSnapshot`，不取消底层关闭。
- UI 线程关闭或切换驱动优先 `DisposeAsync`；同步 `Dispose` 只用于非 UI 路径。
- 超时后允许再次调用断开重试（最多 1 次）；不得因超时发布 `Closed`、释放回调或卸库。

### 7.9 驱动故障域与证据（P3）

- **Kvaser**：通道级独立关闭、允许跨通道原生并发；重点是 RX 回调注销与在途回调静默、时间域进出、句柄失效识别。
- **TOSUN**：全局会话驱动（默认不允许独立通道关闭），`initialize_lib_tsmaster` / `finalize_lib_tsmaster` 与 `_globalSessionLock` 保护全局状态；回调委托需长期保活。
- 软件测试只证明应用边界；真实总线流量、驱动挂死恢复、Bus-off 时序、回调竞争必须有台架记录（AGT-07）。

### 7.10 敏感数据与自动化发送（P0）

- 回放、周期发送、脚本化连续发送必须由用户显式启动；连接建立、页面加载或启动流程中禁止自动开始；页面隐藏/关闭/断开时必须停止。
- 对车辆/在用车禁止自动发送任何报文；隔离台架 HIL 按 AGT-09 显式启用。
