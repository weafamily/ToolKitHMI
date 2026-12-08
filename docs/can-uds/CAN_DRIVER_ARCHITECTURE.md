# CAN 驱动层架构设计

> 范围：`Allinone/Services/Can/**` 驱动层与 `ICanServiceManager` 门面。
> 维护约定：驱动、接口、发送语义、生命周期任一变更，必须在同一提交内同步更新本文与 [README](README.md)。
> 最后核对：2026-12-05（依据当前源码静态核对，未做台架验证）。

---

## 一、定位与分层

CAN 驱动层负责屏蔽 Kvaser、TOSUN 与进程内虚拟总线的差异，对上提供统一的连接、收发、周期发送、诊断与观察者能力。

```
ViewModel / 其他消费方
        │  只依赖 ICanServiceManager
        ▼
CanServiceManager（门面）
  ├─ CanSendQueue            有界、分级、显式淘汰的发送队列
  ├─ CanServiceFactory       硬件类型 → ICanService 实例
  ├─ CanMessageSubject       观察者注册与逐观察者派发
  └─ SnapshotCache           总线状态/错误计数器等诊断查询缓存
        │  ICanService（由窄接口组合）
        ▼
HardwareServiceBase（线程同步、观察者、连接代次、生命周期公共逻辑）
  ├─ KvaserCanService / TosunCanService / VirtualCanService
  ├─ NormalCanStrategy / CanFdStrategy（发送策略）
  └─ CyclicTxScheduler / RxLivenessWatchdog
        │
        ▼
厂商 SDK（canlib / TSCAN / 进程内虚拟总线）
```

| 层 | 职责 | 不负责 |
|----|------|--------|
| `CanServiceManager` | 驱动切换、连接门面、发送队列与流控、事件转发、指标快照 | 厂商 SDK 调用细节 |
| `HardwareServiceBase` 及实现 | 原生句柄、通道生命周期、接收回调、能力声明 | 跨驱动切换策略 |
| `Strategy` | 经典 CAN / CAN FD 的帧合法性校验与发送 | 队列与重试 |
| `Observer` | 观察者注册、逐观察者队列、异常隔离 | 业务处理 |
| `Trace` / `Dbc` / `J1939` | 录制回放、DBC 解码、J1939 重组 | 驱动生命周期管理 |

---

## 二、目录职责

| 目录 | 职责 |
|------|------|
| `Services/Can/Abstractions/` | 全部对外接口、空对象 `NullCanService`、关闭阶段与快照类型 |
| `Services/Can/Common/` | 报文、通道配置、能力位、错误码、发送选项等值对象 |
| `Services/Can/Manager/` | `CanServiceManager`、`CanSendQueue`、发送会话与淘汰策略 |
| `Services/Can/Factory/` | `CanServiceFactory`：硬件类型到实现的注册与实例缓存 |
| `Services/Can/Hardware/` | 驱动实现与公共基类、周期调度、RX 存活看门狗、热插拔监视 |
| `Services/Can/Strategy/` | `ITransmissionStrategy`、`NormalCanStrategy`、`CanFdStrategy` |
| `Services/Can/Observer/` | `CanMessageSubject` 与观察者扩展 |
| `Services/Can/Trace/` | Trace 录制、回放、ASC/BLF 读写与格式识别 |
| `Services/Can/Dbc/` | DBC 解析、数据库与信号解码 |
| `Services/Can/J1939/` | J1939 标识符解析、帧注解与传输重组 |

---

## 三、核心接口设计

### 3.1 `ICanServiceManager`（门面）

上层唯一入口，继承 `IDisposable`、`IAsyncDisposable`、`ICanCloseMonitor`。代表性成员：

```csharp
CanHardwareType CurrentHardwareType { get; }
CanCapabilities Capabilities { get; }
Task AsyncSwitchHardware(CanHardwareType newType, CancellationToken ct = default);
Task<CanOperationResult> AsyncConnectChannelDetailed(CanChannelConfig config, CancellationToken ct = default);
Task AsyncDisconnectChannel(int channel, CancellationToken ct = default);
Task<bool> AsyncSend(CanMessage message, CanSendOptions options, CancellationToken ct = default);
Task<CanSendResult> AsyncSendFrame(CanMessage message, CanSendOptions options, CancellationToken ct = default);
void AttachObserver(ICanMessageObserver observer);
void DetachObserver(ICanMessageObserver observer);
CanMetricsSnapshot GetMetricsSnapshot();
event EventHandler<CanBusError>? BusError;
```

约定：

- 关闭或切换驱动优先使用 `DisposeAsync`，避免在 UI 线程同步等待发送/派发循环退出。
- `AsyncSend` 返回 `true` 表示硬件发送成功；入队被拒绝、条目被淘汰或硬件失败均返回 `false`。
- 报文只属于入队时的连接；提交驱动前可取消，提交后不承诺撤回。
- 队列积压可通过 `PendingSendCount` 观测，供周期发送让路。

### 3.2 `ICanService` 与窄接口

`ICanService` 只做组合，不重复声明成员：

```csharp
public interface ICanService :
    ICanChannelLifecycle, ICanTransmitChannel, ICanReceiveChannel,
    ICanDeviceCatalog, ICanDiagnostics, ICanCapabilityProvider,
    ICanMetricsProvider, IDisposable
{
}
```

| 窄接口 | 对外能力 |
|--------|----------|
| `ICanChannelLifecycle` | 连接、断开、当前通道、只听模式 |
| `ICanTransmitChannel` | `AsyncTransmit` / `AsyncTransmitDetailed` |
| `ICanReceiveChannel` | 启动/停止接收、观察者注册 |
| `ICanCapabilityProvider` | 能力位声明，调用方据此降级 |
| `ICanDiagnostics` / `ICanChannelDiagnostics` | 总线状态、错误计数器、负载率 |
| `ICyclicTx` | 驱动/软件层周期发送入口 |
| `IDisposable` | 原生资源释放 |

批量发送、WPF-free 类库应只依赖所需窄接口，不依赖组合接口。

### 3.3 `ICanServiceFactory`

```csharp
ICanService GetOrCreate(CanHardwareType hardwareType);
void Register<TServiceImpl>(CanHardwareType hardwareType) where TServiceImpl : ICanService;
void Register(CanHardwareType hardwareType, Func<ICanService> factoryMethod);
CanHardwareType[] GetRegisteredTypes();
```

- 同一硬件类型只创建一次，后续返回缓存实例。
- 实例通过 Prism 容器解析，构造函数依赖自动注入，禁止在工厂内 `new` 绕过 DI。
- 未注册的硬件类型抛出 `ArgumentException`。

### 3.4 `ICanMessageObserver`

```csharp
string ObserverId { get; }
void OnMessageReceived(object sender, CanMessage message);
void OnChannelStatusChanged(object sender, ChannelStatusInfo status);
```

观察者通过 `ICanServiceManager.AttachObserver/DetachObserver` 接入，不直接访问 `CanMessageSubject`。

### 3.5 其他扩展接口

| 接口 | 用途 |
|------|------|
| `ICanCapabilityProvider` | 声明驱动已实现的能力，未实现的能力不得置位 |
| `ICanDiagnostics` / `ICanChannelDiagnostics` | 诊断查询与按通道精确能力 |
| `ICyclicTx` | 周期发送实现入口 |
| `ICanTraceRecorder` / `ICanTraceReplayService` | 异步落盘录制、回放 |
| `ICanFilterControl` | 硬件/软件接收过滤 |
| `ICanDeviceCatalog` / `ICanDeviceScanner` | 设备与通道枚举 |
| `IDbcService` | 加载 DBC 并解码信号（页面级瞬时实例） |
| `IJ1939TransportReassembler` | J1939 多帧重组（页面级瞬时实例） |

---

## 四、关键运行机制

### 4.1 驱动注册与切换

`App.xaml.cs` 中的注册顺序：

1. `TosunCanService`、`KvaserCanService` 注册为 Singleton；虚拟驱动仅在 `DevFeatureFlags.VirtualCanEnabled` 开启时注册。
2. `CanServiceFactory` 注册为 `ICanServiceFactory`，并把硬件类型映射到上述实现。
3. `CanServiceManager` 注册为 `ICanServiceManager` 单例。
4. 热插拔监视器 `IHardwareDeviceMonitor` 注册为 `WpfDeviceChangeMonitor`；Trace 录制器与 J1939 重组器为瞬时实例。

`AsyncSwitchHardware` 通过 `AsyncExecutionGate` 串行化，先断开旧服务全部连接，再激活新服务；与 `AsyncConnectChannelDetailed` 互斥，避免切换与连接竞态。

### 4.2 连接与关闭生命周期

- `CanServiceManager` 用 `ReaderWriterLockSlim` 保护当前服务引用，连接/断开设独立互斥门。
- 构造函数失败时以 `NullCanService.Instance` 降级，查询路径无需判空；连接路径由显式可用性检查返回精确错误。
- `HardwareServiceBase` 维护每通道连接代次 `Connection`，相同配置重开时旧故障任务不能清理新句柄。
- 支持独立句柄的驱动按通道串行关闭；否则使用全局 `_connectLock`。
- 未确认关闭不发布 `Closed`、不释放使用中的回调；关闭进度与阶段通过 `ICanCloseMonitor` / `ICanCloseProgress` 暴露。

### 4.3 发送路径与队列语义

```
AsyncSend / AsyncSendFrame
  → CanSendQueue.TryEnqueue（主通道 1000 / 高优先级通道 100）
  → 发送循环（每通道容量 1 的发送闸，同通道串行、跨通道并行）
  → 驱动 AsyncTransmit
  → TaskCompletionSource 完成调用方
```

- 主通道满时按 `SendQueueEvictionPolicy.DropOldest` 淘汰最旧条目；高优先级通道满时返回 `QueueFull`，不静默丢弃。
- `CanSendPriority.High`（手动/诊断/UDS）进入独立保留通道，不会被周期帧洪峰淘汰。
- 队列契约：任何被接收的条目，其完成信号必定被完成（成功、淘汰、排空），不存在调用方永久挂起。
- `CanTxDelivery.BusAck` 表示驱动确认已上总线；不支持确认的驱动降级为 `Queued`。
- 发送速率由 `SemaphoreSlim(10, 10)` 限流，指标计数器记录入队、出队、成功、失败、淘汰与等待时长。

### 4.4 周期发送与让路

- `CanSendQueue` 与 `CyclicTxScheduler` 配合：周期发送可依据 `PendingSendCount` / `ICanTxFlowSignal` 在高优先级发送积压时跳过本拍。
- `CyclicTxScheduler` 按绝对到期时刻推进，落后超过一个周期只补发一次并记录 `Overrun`。
- 软件调度建议周期不小于 10 ms；低于该值只能尽力而为，硬实时节拍应使用驱动周期发送能力。
- 连续失败达到 `MaxConsecutiveFailures`（10 次）自动停止该条周期任务。

### 4.5 接收与观察者分发

- `CanMessageSubject` 为每个观察者维护独立有界队列（4096 帧）与消费任务，慢消费者只阻塞自己。
- 报文与状态通知共用同一队列，保持 FIFO；单观察者异常逐条隔离，不影响其他观察者。
- 队列溢出只丢弃该观察者的帧，状态通知不因限额丢弃；丢弃数可观测。
- `RxLivenessWatchdog` 默认 10 秒（`ALLINONE_TOSUN_RX_WATCHDOG_MS` 可覆盖，0 表示关闭），仅在通道收到首帧后开始计时，用于发现厂商回调静默失联。

### 4.6 诊断、热插拔与周边能力

- 总线状态、错误计数器、负载率查询走 TTL 快照缓存，避免 UI 轮询重复打驱动。
- 热插拔由 `WpfDeviceChangeMonitor` 提供 OS 设备事件，驱动按需重扫描或裁剪通道。
- Trace 录制异步落盘，队列满丢弃可观测；回放支持 ASC/BLF。
- DBC 服务每个 CanTool 页面一个实例；J1939 重组器随页面生命周期。

---

## 五、并发与生命周期约束

1. 不嵌套锁、不持锁调用外部方法、不持锁 `await`（`SemaphoreSlim.WaitAsync` 除外）。
2. 发送条目必须完成其 `TaskCompletionSource`，禁止静默丢弃。
3. 关闭前先停止接收与周期任务，再释放原生句柄；关闭未确认不得宣称成功。
4. 旧连接代次的故障任务不得清理新连接的句柄或回调。
5. 观察者回调来自派发任务，不得在其内部执行长耗时同步阻塞；UI 更新由消费方切回 UI 线程。
6. 能力位只声明本层已实现的能力，未实现的能力不得置位。

---

## 六、扩展点

### 6.1 新增硬件驱动

1. 继承 `HardwareServiceBase`，实现厂商 SDK 相关抽象（连接、发送、接收、关闭、能力声明）。
2. 在 `CanHardwareType` 中增加硬件类型。
3. 在 `App.xaml.cs` 注册实现为 Singleton，并在 `CanServiceFactory` 中 `Register` 对应类型。
4. 仅对已实现的能力置位 `CanCapabilities`。
5. 补充驱动测试，并同步更新本文、[README](README.md) 与 `docs/agent/Can-Rules.md`（如涉及规则）。

### 6.2 新增发送策略

实现 `ITransmissionStrategy`，在硬件服务中按帧格式选择；策略只负责帧合法性与发送，不接管队列、重试或生命周期。

### 6.3 新增观察者

实现 `ICanMessageObserver`，通过 `AttachObserver` 注册；不得直接访问 `CanMessageSubject` 或假设回调在 UI 线程。

---

## 七、变更与维护约定

- **功能变更**：修改连接、发送、接收、周期、关闭语义时，同步更新本文对应章节与接口说明。
- **新增能力**：新增接口、驱动、策略、观察者或能力位时，同步更新本文“核心接口”“扩展点”和 [README](README.md)。
- **维护清理**：删除类型或目录时，同步删除本文相关描述；禁止保留“声明但未接入”的模式或能力。
- **接口变更**：`Abstractions/` 下的接口签名变更必须同步调用方、测试替身与本文示例。
- **命名**：架构文档使用 `XXX_ARCHITECTURE.md`；新增文档归位以 [Directory-Structure.md](../Directory-Structure.md) 第四章为准。

---

## 八、相关文档

- [CAN/UDS 文档索引](README.md)
- [UDS 协议栈架构设计](UDS_PROTOCOL_STACK_ARCHITECTURE.md)
- [Can 规则](../agent/Can-Rules.md)
- [目录结构规范](../Directory-Structure.md)
- [CanToolView 页面规格](../views/CanToolView-View.md)
