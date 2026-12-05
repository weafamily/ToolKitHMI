# 工程规则

## 一、架构分层

### 1.1 分层依赖（P1）

```
View (XAML)  →  ViewModel  →  Service 接口  →  Service 实现
                                        ↑
                                   DI 容器注入
```

- 禁止 View 直接引用 Service；禁止 ViewModel 直接引用硬件 DLL（Kvaser/TSMaster）；禁止低层 Service 反向依赖 ViewModel。
- 服务、驱动与有状态组件必须经 DI 获取；POCO/值对象/消息模型、DTO、纯计算工具可在工厂内部直接 `new`。

### 1.2 接口（P2）

- Service 必须定义接口，放在所属域的 `Abstractions/`；接口以 `I` 开头，按职责拆分，避免超大接口。
- 接口成员注释要求见 Coding §1.4。

### 1.3 DI 注册（P1）

- 在 `App.xaml.cs.RegisterTypes` 统一注册；有状态服务、硬件管理器、日志用 Singleton，无状态短生命周期对象用 Transient。禁止 Singleton 捕获 Transient。
- 注册到容器的 `IDisposable` / `IAsyncDisposable` 由容器释放；`RegisterInstance` 的实例需自行管理。
- 禁止在业务方法内通过 `IContainerProvider.Resolve` 临时取服务；依赖必须在构造函数注入。

### 1.4 ViewModel 契约（P1）

- 导航页面 VM 统一实现 `BindableBase`、`INavigationAware`、`IDestructible`、`IRegionMemberLifetime`。
- `OnNavigatedTo` 刷新状态；`OnNavigatedFrom` 取消订阅、停止定时器；`Destroy` 兜底释放 CTS/Timer/Task。
- 无对应职责时允许空实现，但方法必须保留，并注释说明原因。
- 构造函数只做字段赋值、命令初始化、观察者注册；禁止业务逻辑、硬件操作与长耗时任务。

### 1.5 KeepAlive 判定（P1）

| 页面类型 | KeepAlive | 生命周期 | 资源清理 |
|----------|-----------|----------|----------|
| 运行时持续任务（CAN、UDS） | `true` | 应用生命周期 | `Destroy` + `OnExit` |
| 数据采集/工具页 | `false` | 导航期间 | `OnNavigatedFrom` + `Destroy` |

## 二、线程安全

### 2.1 同步原语（P2）

- 临界区含 `await` 用 `SemaphoreSlim(1,1)`；纯同步短临界区用 `lock`。
- 异步或 UI 消费的有界队列用 `Channel<T>`；纯同步生产者/消费者可用 `BlockingCollection<T>`。
- 原子状态切换用 `Interlocked`；取消用 `CancellationTokenSource` 级联。
- fire-and-forget 任务必须有异常观察点（如 `ContinueWith(OnlyOnFaulted)`）。

### 2.2 锁红线（P0）

- 禁止嵌套锁；禁止持锁调用外部代码（事件回调、驱动 P/Invoke、可能再次取锁的公共方法）；禁止持锁 `await`。已知无回调、无阻塞的简单 BCL 操作不在此限。
- 同一资源只用一个锁保护点；锁注释说明保护范围与获取顺序。

### 2.3 UI 线程（P1）

- `INotifyCollectionChanged` 集合变更必须在 UI 线程。
- 跨线程 UI 更新统一走 `UiDispatcher.TryBeginInvoke` / `TryInvoke`。
- 禁止在 ViewModel 构造函数或命令回调中执行同步 IO、长耗时任务。

### 2.4 异步（P1）

- 硬件/网络/IO 入口使用 `async Task`；可取消的长耗时操作必须接受 `CancellationToken`。
- 使用 `Task.Run` 且操作可取消时，必须传取消令牌，且委托内部也要观察令牌。
- `OperationCanceledException` 向上传播；仅在导航/关闭等取消属预期的边界按取消处理。
- 禁止 `.Result` / `.GetAwaiter().GetResult()` / 无超时的 `.Wait()`。
- 异步方法命名见 Coding §1.1。

## 三、资源管理

### 3.1 Dispose 规范（P0）

- 幂等：用 `Interlocked.Exchange` 标记 `_disposed`；Dispose 中的异常不得外传。
- 释放顺序：取消 CTS → 关闭通道/写入器 → 等待或观察后台任务 → 逐个 Dispose 子资源。
- 访问已释放实例资源的公共方法入口使用 `ThrowIfDisposed`（`ObjectDisposedException.ThrowIf` 或等价写法）。
- 禁止无界阻塞。需等待后台任务时优先 `DisposeAsync()`，其次有界同步等待（`Wait(TimeSpan)` 或 `Task.WhenAny` 超时；仍禁止 `.Result` 与无超时 `.Wait()`）；从 UI 线程同步等待必须确认收尾路径不经 `Dispatcher`，否则用线程池隔离。
- 持有 `SemaphoreSlim` 的类按“取消等待者 → 等待在途持有者退出 → Dispose 信号量”顺序执行；用租约/引用计数跟踪在途调用，不得用 `CurrentCount` 推断。
- `SemaphoreSlim.Release()` 的 `ObjectDisposedException` / `SemaphoreFullException` 只在幂等清理路径容忍并记 Debug，其他位置禁止吞掉。

### 3.2 ViewModel 资源清理（P1）

| 阶段 | 方法 | 清理内容 |
|------|------|----------|
| 导航离开 | `OnNavigatedFrom()` | 取消观察者订阅、停止定时器、清空数据 |
| 对象销毁 | `Destroy()` | 兜底释放 CTS、Timer、Task |
| 应用退出 | `App.OnExit()` | 遍历所有 Region 中 ViewModel 调用 `Destroy` |

- 注册观察者必须提供对应注销；创建 Timer/PeriodicTimer 必须释放；启动 `Task.Run` 必须保存引用以便取消。

### 3.3 硬件资源（P1）

- CAN 硬件通道必须成对 `AsyncConnect` / `AsyncDisconnect`；切换硬件前断开所有通道。
- 驱动加载失败必须降级（`NullCanService` + Error 日志 + `IsAvailable=false`），服务引用不置 null。
- 禁止手动 `new` Kvaser/TSMaster Service，必须经工厂获取。

## 四、异常处理

### 4.1 分层策略（P2）

- ViewModel 命令层：提示用户并记录日志。
- Service 业务层：转换为结果对象（如 `UdsServiceResult`）。
- 硬件/IO 层：记录后向上传播。
- 全局防线：致命异常让进程崩溃；普通异常记录并提示。

### 4.2 异常红线（P1）

- 禁止无类型裸 `catch`；禁止空 catch（仅 §4.3 容忍语境，且须注释说明原因）；禁止吞掉致命异常；`finally` 中不得抛出异常。
- Service 层 `catch (Exception)` 必须调用 `FatalExceptionClassifier.IsFatal` 分级，致命异常重新抛出。
- UDS 异常在边界转换为 `UdsServiceResult`；CAN 异常转换为 `false` 或 `CanOperationResult`；硬件初始化失败降级为空对象。

### 4.3 容忍性 catch 语境（P2）

仅在以下语境允许空体或最小记录的 catch，且必须指定具体异常类型：

| 语境 | 典型异常 |
|---|---|
| Dispose / Close / 释放路径 | `ObjectDisposedException`、`AggregateException` |
| CTS 触发点（`Cancel()`） | `ObjectDisposedException` |
| 信号量 `Release()` | `ObjectDisposedException`、`SemaphoreFullException` |
| 日志基础设施自身故障 | `Exception`（仅限 `LogService` 内部） |

事件订阅者异常隔离不属于空体容忍：捕获后必须记录日志并继续。

### 4.4 日志异常（P1）

- `ILogService` 的所有实现必须保证不抛出；日志失败不得影响主流程。
- 调用点不需要为日志调用包 `try/catch`；`_log` 可能为空时使用 `?.`。
- 唯一需要兜底的是日志基础设施自身（初始化与通道写入）。

## 五、日志

### 5.1 级别（P2）

| 级别 | 用途 |
|---|---|
| **Fatal** | 程序无法继续运行 |
| **Error** | 当前操作失败，程序可继续 |
| **Warn** | 非预期但可恢复 |
| **Info** | 关键业务流程节点 |
| **Debug** | 调试细节 |

### 5.2 环境隔离（P1）

- Debug 构建注册 `LogService`（NLog 文件通道）；Release 构建默认注册 `NullLogService`，不初始化 NLog、不创建 `Logs/` 目录。
- Release 零输出是显式风险接受；引入现场诊断需求时通过 opt-in 开关（`--diagnostics` 或 `ALLINONE_LOG=1`）启用 Warn/Error/Fatal 落盘；开关未落地前，发布说明必须注明现场不可诊断。
- 调用方一律依赖 `ILogService`，禁止在业务代码内用 `#if DEBUG` 判断构建配置。

### 5.3 内容（P3）

- 日志包含操作对象、结果与错误信息；Fatal/Error 带堆栈。
- 禁止记录密码、密钥、完整配置内容；Seed/Key 必须脱敏。

### 5.4 输出通道（P1）

- 业务/服务代码禁止直接使用 `Console.WriteLine` / `Debug.WriteLine` / `Trace.WriteLine`，统一经 `ILogService`。
- 唯一例外：日志基础设施自身在 NLog 初始化失败时的兜底输出。
- 禁止向 `NLog.config` 添加 Console / Debugger / OutputDebugString 等输出 target。

## 六、性能（P3）

- 优化以剖析数据为依据，不做无依据的池化或微优化。
- 批量 UI 刷新合并更新；长期反复持有的大缓冲考虑 `ArrayPool<T>`，但不得池化跨线程共享的可变状态。
- CAN 周期发送精度按硬件/软件能力区分，不承诺硬实时。
