# 工程规则


## 一、架构分层规则

### 1.1 分层依赖方向 🔴

```
View (XAML)  →  ViewModel  →  Service 接口  →  Service 实现
                                        ↑
                                   DI 容器注入
```

**严格禁止**：
- ❌ View 直接引用 Service
- ❌ ViewModel 直接引用硬件 DLL (Kvaser/TSMaster)
- ❌ 低层 Service 反向依赖高层 ViewModel
- ❌ 跨层直接实例化**服务/驱动/有状态组件**（必须通过 DI 容器获取）
- ✅ 例外：POCO/值对象/消息模型（如 `CanMessage`、`UdsRequest`）、DTO/结果对象、纯计算工具，以及工厂内部创建驱动实现（如 `CanServiceFactory` 注册 `KvaserCanService`），允许直接 `new`

### 1.2 接口抽象规则 🔴

- 所有 Service 必须定义对应接口，接口放在 `Abstractions/` 目录
- 接口命名以 `I` 前缀开头
- 业务接口方法不超过 8 个，超过则拆分为多个职责单一的接口；门面/组合接口（如 `ICanServiceManager`、`ICanService`）不受此限，但必须由窄接口组合或委托，且不得让 ViewModel 直接依赖实现
- 接口方法必须 XML 文档注释

### 1.3 DI 注册规则 🔴

在 `App.xaml.cs.RegisterTypes` 中统一注册，遵循以下模式：

```csharp
// ✅ 正确：接口 + 实现配对注册
containerRegistry.RegisterSingleton<ILogService, LogService>();

// ✅ 正确：工厂委托注册
containerRegistry.RegisterSingleton<ICanServiceFactory>(sp => {
    var factory = new CanServiceFactory(sp);
    factory.Register<TosunCanService>(CanHardwareType.TOSUN);
    return factory;
});

// ❌ 禁止：View 直接注册为 Singleton
// ❌ 禁止：在 Service 内部手动 new 另一个 Service
```

- 🔴 **生命周期**：有状态服务、硬件管理器、日志统一 `RegisterSingleton`；无状态短生命周期对象用 `Register`（Transient）。**禁止** Singleton 依赖 Transient/Scoped（捕获依赖），否则短生命周期对象会被永久持有
- 🔴 **释放**：注册到容器的 `IDisposable` / `IAsyncDisposable` 由容器负责释放；`RegisterInstance` 的实例容器不释放，需自行管理
- 🔴 **禁止服务定位器**：不得在业务方法内通过 `IContainerProvider.Resolve` 临时取服务；依赖必须在构造函数注入。工厂委托中的 `sp` 仅用于构造依赖图，不得向下传递为全局定位器
- 🟡 **容器选型**：本项目沿用 Prism + Unity；Unity 维护活跃度低于 DryIoc / Microsoft.Extensions.DependencyInjection，新增基础设施优先使用构造函数注入与 BCL 抽象，避免加深对容器 API 的耦合

### 1.4 ViewModel 规范 🔴

- 🔴 **四件套是导航页面 VM 的统一契约，缺一视为未完成**——统一不是为了仪式感，而是让 Prism 导航与应用退出（`App.OnExit` 遍历 Region 逐个调 `Destroy`，见 §3.2）能**无差别地**驱动每个页面：
  - 继承 `BindableBase`：属性变更通知基类（`SetProperty`）
  - 实现 `INavigationAware`：`OnNavigatedTo` 读入参刷新状态；`OnNavigatedFrom` 取消订阅、停定时器、清数据
  - 实现 `IDestructible`：`Destroy()` 兜底释放 CTS/Timer/Task（§3.2 三重清理）
  - 实现 `IRegionMemberLifetime`：`KeepAlive` 按 §1.5 判定
- 🟡 契约统一 ≠ 每个方法都要"写出内容"：本页确无对应职责时允许空实现，但方法必须保留在类型上（生命周期钩子才能被统一调用），并用注释写明为何为空（如 `OnNavigatedTo` 无导航入参可刷）；**禁止**为凑接口引入无意义字段、假状态或空转逻辑
- ViewModel 构造函数参数必须非空检查（新代码用 .NET 6+ 内置守卫，对应 CA1510）：
  ```csharp
  public CanToolViewModel(ILogService log, ICanServiceManager canManager)
  {
      ArgumentNullException.ThrowIfNull(log);
      ArgumentNullException.ThrowIfNull(canManager);
      _log = log;
      _canManager = canManager;
  }
  ```
- **禁止** 构造函数中有复杂业务逻辑（只做字段赋值、命令初始化、观察者注册）
- **禁止** 构造函数中调用硬件操作方法（如连接 CAN、发送报文）

### 1.5 持久化判定规则 🔴

| 页面类型 | KeepAlive | 生命周期 | 资源清理 |
|----------|-----------|----------|----------|
| 运行时持续任务（CAN、UDS） | `true` | 应用生命周期 | `Destroy` + `OnExit` |
| 数据采集/工具页 | `false` | 导航期间 | `OnNavigatedFrom` + `Destroy` |
## 二、线程安全规则

### 2.1 同步原语使用规范 🔴

| 场景 | 推荐方案 | 禁止方案 |
|------|----------|----------|
| 单资源互斥（临界区含 `await`） | `SemaphoreSlim(1,1)` | `lock`（跨 `await`） |
| 多资源并发限流 | `SemaphoreSlim(n,n)` | `Task.WhenAll` 无限制并发 |
| 读写分离 | `ReaderWriterLockSlim` | `lock` 单一锁 |
| 有界消息队列（异步/UI 消费） | `Channel<T>` | `BlockingCollection<T>`（跨 `async`/UI） |
| 原子状态切换 | `Interlocked.Exchange` | `lock` 包裹单一变量 |
| 取消操作传播 | `CancellationTokenSource` 级联 | 手动 bool 标志 |
| 长任务异常观察 | `ContinueWith(OnlyOnFaulted)` | fire-and-forget 无观察 |

> `lock` 与 `BlockingCollection<T>` 并非一律禁止：纯同步、短临界区、不跨 `await` 时优先 `lock`（开销更低）；只有临界区内需要 `await` 才改用 `SemaphoreSlim(1,1).WaitAsync`。`BlockingCollection<T>` 在纯同步生产者/消费者线程中仍可用，涉及异步或 UI 线程时优先 `Channel<T>`。

### 2.2 锁使用红线 🔴

- ❌ **禁止嵌套锁**（可能导致 A→B 等待，B→A 等待的死锁）
- ❌ **禁止在持有锁时调用可能重入、阻塞或行为未知的外部代码**（事件回调、驱动 P/Invoke、可能再次取锁的公共方法等）；锁内只更新受保护的内存状态，临界区保持最小；已知无回调、无阻塞的简单 BCL 操作不在此限
- ❌ **禁止在持有锁时 await**；异步互斥使用 `SemaphoreSlim.WaitAsync` 获取，释放后再继续
- ❌ **禁止同一资源使用两种不同的锁**（同一时刻只能有一个锁保护点）
- ✅ 必须在锁注释中说明锁的保护范围和获取顺序

### 2.3 UI 线程规则 🔴

- 🔴 集合变更（`INotifyCollectionChanged`，如 `ObservableCollection`）**必须**在 UI 线程执行：绑定引擎不会为集合变更封送线程，跨线程会直接抛 `NotSupportedException`
- 标量属性变更（`PropertyChanged`）建议统一走 UI 线程——WPF 会为标量属性变更封送，但项目为一致性与可测试性统一；集合变更则**必须**走 UI 线程
- 后台线程更新 UI：`Application.Current.Dispatcher.InvokeAsync(...)`
- 🟡 跨线程 UI 更新统一走 `UiDispatcher.TryBeginInvoke` / `TryInvoke`，禁止直接 `Application.Current?.Dispatcher.BeginInvoke`（后者对 `Application.Current == null` 不稳健）
- **禁止** 在 ViewModel 构造函数中启动长耗时后台任务
- **禁止** 在按钮/命令回调中直接执行同步 IO 操作
- 批量更新使用 `DispatcherTimer` + `BatchObservableCollection` 减少 UI 渲染压力

### 2.4 异步编码规范 🔴

- 对外暴露的硬件/网络/IO **入口**使用 `async Task`（高频热路径如 CAN RX 回调、UI setter 可用 `ValueTask`，但同一实例不得重复消费）；同步 P/Invoke 包装、事件处理器、UI 属性 setter、`Dispose` 等无法异步的同步边界允许同步签名，但内部不得无界阻塞
- 可取消的长耗时/IO 操作必须接受 `CancellationToken`（默认 `CancellationToken cancellationToken = default`）；纯内存、毫秒级操作不强制增加令牌参数
- 使用 `Task.Run` 时必须传入取消令牌，并确保**委托内部也观察该令牌**——`Task.Run(..., token)` 只阻止已取消时的启动，不会中断已开始的工作：
  ```csharp
  await Task.Run(() => DoWork(cancellationToken), cancellationToken);
  ```
- `OperationCanceledException` 应向上传播；仅在导航/关闭等**取消属预期**的边界统一捕获并按取消处理，不得当作错误上报
- 异步方法命名使用 `Async` 前缀（如 `AsyncSend`、`AsyncConnect`），调用方使用 `await`；命名细则以 Coding-Rules §1.1 为准
- 🔴 Dispose/同步方法中**禁止无界（unbounded）阻塞**：`.GetAwaiter().GetResult()` / `.Result` / 无超时的 `.Wait()` 在 UI 线程会导致死锁，一律禁止
- 🟡 需等待异步退出时，优先级为 **①不等待 > ②`DisposeAsync()` 异步等待 > ③同步有界等待**（选择依据与死锁条件见 §3.1）；`Task.Run(() => AsyncStop()).Wait(timeout)` **不是通用解**——它只把同步阻塞搬到线程池，既不保证异步收尾真正完成，也不消除死锁面（收尾路径若经 UI `Dispatcher` 仍会与阻塞方互等），仅在"必须同步等待、且异步收尾不依赖 UI 线程"时才可用

### 2.5 具体场景防护清单 🔴

**CAN 服务**：
- [ ] 硬件切换 + 通道连接使用 `_switchLock` 串行化
- [ ] 发送队列容量上限检查
- [ ] 发送速率限流
- [ ] 观察者注册/注销异常隔离
- [ ] 释放顺序：CTS 取消 → Channel 关闭 → 等待消费线程 → 逐个 Dispose

**UDS 协议栈**：
- [ ] `_executionLock` 保证单请求串行化
- [ ] 会话切换递归调用时先释放锁再重取
- [ ] NRC 0x78 重试次数上限
- [ ] TesterPresent 独立 CTS + 级联取消
- [ ] 资源释放时先停止 TesterPresent 再关闭传输层
## 三、资源管理规则

### 3.1 IDisposable / IAsyncDisposable 实现规范 🔴

```csharp
public sealed class MyService : IDisposable
{
    private int _disposed; // 0=未释放, 1=已释放

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // 释放顺序：先取消/停止后台任务，再关闭通道，最后释放 IDisposable 字段
        try { _backgroundCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已被并发释放（§4.2.1 容忍语境）
        _channelWriter?.TryComplete();

        // 等待策略①：后台任务只持托管对象、取消后必自行退出 → 不阻塞等待，仅兜底观察任务异常
        if (_backgroundTask != null)
            _ = _backgroundTask.ContinueWith(_ => { }, TaskScheduler.Default);

        _cts?.Dispose();
        _semaphore?.Dispose();
    }

    private void ThrowIfDisposed()
    {
        // .NET 7+ 内置守卫：异常消息由运行时按实例类型统一生成
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }
}
```

**规则要点**：
- 🔴 `_disposed` 使用 `Interlocked.Exchange` 保证原子性与幂等
- 🔴 释放操作顺序：先取消 CTS → 关闭通道/写入器 → 处理后台任务退出 → 逐个 Dispose 子资源
- 🔴 所有访问已释放资源或实例状态的公共方法入口必须调用 `ThrowIfDisposed()`；纯静态或不访问实例状态的方法除外。新增代码用内置 `ObjectDisposedException.ThrowIf(condition, this)`；存量手写 `if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(...)` 语义等价，可渐进收敛，不强制一次性重构
- 🔴 Dispose 方法必须幂等（多次调用安全）
- 🔴 Dispose 中的异常不能向外传播
- 🔴 **等待策略（按优先级三选一，选择依据＝后台任务是否持有"必须先于释放的非托管资源"）**：
  1. **不等待（首选）**：后台任务只持有托管对象、取消后必于有限时间内自行退出 → 取消后立即返回，禁止阻塞；其故障必须由独立观察点兜底（启动侧 `ContinueWith(OnlyOnFaulted)` 上报，或 `_ = task.ContinueWith(_ => { }, TaskScheduler.Default)` 观察），不得留下未观察任务异常
  2. **`DisposeAsync()` 异步等待**：释放返回前**必须**确保后台任务已结束（如任务持有原生句柄/非托管内存，须待其退出后才能释放）→ 实现 `IAsyncDisposable`，在 `DisposeAsync()` 中 `await`（可配 `Task.WhenAny(task, Task.Delay(timeout))` 超时兜底），并保留 `Dispose()` 委托给策略 3；
  3. **同步有界等待（兜底）**：调用方只能同步释放（WPF / DI 容器只调 `Dispose`）→ 有界 `Wait(TimeSpan)` 或 `Task.WhenAny(task, Task.Delay(timeout))`；超时未退出的结果不得静默丢弃（🟡 记录 Warn 或以其它可观测方式暴露）。本仓范例：`UdsProtocolStack.Dispose`——TesterPresent 循环必须先于传输层关闭，且 `Dispose` 可能来自 UI 线程，故经 `Task.Run` 封入池线程后 3s 有界等待
- 🔴 同步 `Dispose()` 中**禁止无界（unbounded）阻塞**（与 §2.4 一致）：禁止 `.GetAwaiter().GetResult()` / `.Result` / 无超时 `.Wait()`
- 🔴 **同步阻塞的死锁警戒**：从 UI 线程同步等待后台任务，会与"任务内经 `Dispatcher` 回到 UI 线程"的回调互等而死锁（本仓 `PeriodicLoopRunner` 旧实现即因此在 `SendPeriod` setter 中冻结界面）。选策略 3 前必须满足其一：①调用线程不是 UI 线程；②收尾路径不经 Dispatcher；③把异步收尾封入线程池（`Task.Run(...).Wait(timeout)`）使其脱离调用线程的同步上下文
- 🔴 持有 `SemaphoreSlim`/`AsyncExecutionGate` 的类，`Destroy`/`Dispose` 必须按“**取消等待者 → 等待已进入的持有者退出 → 再 Dispose 信号量**”顺序执行。`SemaphoreSlim` 不暴露“在途持有者计数”，不得用 `CurrentCount` 推断；应使用**租约/引用计数**模式（如 `NativeCallGuard`）登记在途调用，或用独立的 `CountdownEvent`/`TaskCompletionSource` 跟踪退出。存在等待者或持有者时直接 Dispose 会令其抛 `ObjectDisposedException`
- 🔴 `Release()`（指信号量的 `SemaphoreSlim.Release()`）仅在 `Dispose`/`finally` 的幂等清理路径容忍 `ObjectDisposedException` / `SemaphoreFullException`，并记录 Debug；其他位置禁止吞掉，避免掩盖双释放或释放已失效句柄的缺陷。

### 3.2 ViewModel 资源清理规则 🔴

**三重清理保障**：

| 阶段 | 方法 | 清理内容 |
|------|------|----------|
| 导航离开 | `OnNavigatedFrom()` | 取消观察者订阅、停止定时器、清空数据 |
| 对象销毁 | `Destroy()` (IDestructible) | 兜底释放 CTS、Timer、Task |
| 应用退出 | `App.OnExit()` | 遍历所有 Region 中 ViewModel 调用 Destroy |

**禁止事项**：
- ❌ 禁止只在构造函数注册观察者而不提供对应的注销
- ❌ 禁止创建 `Timer`/`PeriodicTimer` 而不在 Dispose 中释放
- ❌ 禁止启动 `Task.Run` 而不保存引用以便取消

### 3.3 硬件资源管理 🔴

- CAN 硬件通道必须成对 `AsyncConnect` / `AsyncDisconnect`
- 切换硬件前必须断开所有已连接通道
- 驱动 DLL 加载失败时必须降级处理（`NullCanService` 空对象 + Error 日志 + `IsAvailable=false`，服务引用不置 null）
- **禁止** 手动 `new` Kvaser/TSMaster Service（必须通过工厂获取）
## 四、异常处理规则

### 4.1 分层异常处理策略 🔴

```
┌─────────────────────────────────────────────────┐
│ 第 0 层：ViewModel 命令层                        │
│   → 用户操作异常：提示 + 日志                    │
├─────────────────────────────────────────────────┤
│ 第 1 层：Service 业务层                          │
│   → 业务异常：转换为结果对象 (UdsServiceResult)  │
├─────────────────────────────────────────────────┤
│ 第 2 层：硬件/IO 层                              │
│   → 硬件异常：记录 + 向上传播                    │
├─────────────────────────────────────────────────┤
│ 第 3 层：全局防线                                │
│   → 致命异常：让进程崩溃                         │
│   → 普通异常：弹窗 + 日志                        │
└─────────────────────────────────────────────────┘
```

### 4.2 异常处理红线 🔴

- ❌ **禁止无类型裸 catch** (`catch { }`) — 任何场景都必须指定异常类型（含 §4.2.1 容忍语境）
- ❌ **禁止空体 catch 泛滥** — 空 catch 块仅允许出现在 §4.2.1 列举的容忍语境，且必须带行内注释说明容忍原因；其余 catch 至少记录 Debug 日志
- ❌ **禁止吞没致命异常** — StackOverflowException / OutOfMemoryException 等必须向上传播
- ❌ **禁止 catch 后不做任何处理** — 至少记录 Debug 日志
- ❌ **禁止在 finally 中抛出异常**
- ✅ UDS 异常在边界层转换为 `UdsServiceResult`（Success=false + 错误信息）；致命异常按 §4.3 重新抛出
- ✅ CAN 异常在 Manager/ViewModel 边界按调用语义转换为 `false` 或 `CanOperationResult`（非致命，日志；硬件层原始失败由 `CanServiceException` 表达）；致命异常按 §4.3 重新抛出
- ✅ 硬件初始化异常被捕获后，服务降级为 `NullCanService` 空对象并记录 Error 日志（`IsAvailable=false`）
- 🔴 Service 层 `catch (Exception)` 处必须调用 `FatalExceptionClassifier.IsFatal` 分级，判为致命（OOM/SEH 等，见 §4.3）时重新抛出；`StackOverflowException`/`AccessViolationException` 在 .NET 8 下通常不可捕获（真实发生时进程直接终止），此分支为防御性兜底

### 4.2.1 容忍性 catch 合法语境 🔴

> 判定要件（三者缺一不可）：**指定具体异常类型** + **空体或最小记录** + **语境属于下列清单之一**。
> 语境外的 `catch (Exception)` 必须记录日志并按红线走 `FatalExceptionClassifier.IsFatal` 分级。

| # | 语境 | 典型异常类型 | 说明 |
|---|------|-------------|------|
| 1 | Dispose / Close / 释放路径 | `ObjectDisposedException`、`AggregateException` | 释放竞态下对象已被并发释放/后台任务异常已由任务侧观察（§3.1 释放路径即此写法：`Cancel`/`Dispose` 容忍 `ObjectDisposedException`，策略 3 的有界等待容忍 `AggregateException`） |
| 2 | CTS 触发点（`Cancel()`） | `ObjectDisposedException` | CTS 已被并发释放 |
| 3 | 信号量 `Release()` | `ObjectDisposedException`、`SemaphoreFullException` | §3.1 已有条款，避免 finally 抛异常 |
| 4 | 日志兜底（日志基础设施自身故障） | `Exception`（类型不可预知） | **仅限日志实现内部**（`LogService` 初始化/通道写入）；故障源即日志通道自身，无日志可写（§4.4 示例即此写法）；**唯一**允许 `catch (Exception)` 空体的语境；调用点不得据此在业务代码中包 catch |

**边界说明**：事件订阅者异常隔离（`catch (Exception)` + 必须记日志后继续）不属于“空体容忍”语境，但其记录后继续的处理方式仍受本节红线约束（Can §7.3 / Ui §14.2）。

**违规示例**：
```csharp
catch { }                                  // ❌ 无类型裸 catch（任何场景禁止）
catch (Exception) { }                       // ❌ 宽类型空体且非日志兜底语境
catch (ObjectDisposedException) { }        // ❌ 类型正确但无注释、且无语境依据（出现在普通业务方法中）
```

**合规示例**：
```csharp
try { _cts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（§4.2.1-2）
try { _log.Error(ex, "失败"); } catch (Exception) { }     // 日志兜底（§4.2.1-4）
```

### 4.3 全局异常分级处理 🔴

**致命异常**（不吞掉，让进程崩溃）：

> **.NET 8 语义说明**：`StackOverflowException` 与 `AccessViolationException` 在 .NET 8 下通常**无法被托管代码捕获**——真实栈溢出/损坏状态异常会令进程直接终止；分级器（`FatalExceptionClassifier`）将其列入致命集合是**防御性判定**（若在兜底处被显式构造或观察到，一律判为致命），不等同于"可被 catch 后重新抛出"。

- `OutOfMemoryException`（可捕获，但基本无法安全恢复，应终止进程）
- `SEHException`（本机代码严重错误）
- `StackOverflowException`（栈溢出，进程直接终止）
- `AccessViolationException`（内存访问违规，损坏状态异常）

**普通异常**（记录 + 通知；仅在 **UI 命令边界**可标记为已处理后继续）：
- 业务逻辑异常
- 硬件通信超时
- 用户操作非法输入

> 全局未捕获异常（非 UI 命令边界）不得简单“吞掉继续”：必须记录完整日志并提示用户；若异常来自未知状态或后台线程，默认让进程退出，避免在损坏状态下继续运行。仅当确认异常局限在单次用户操作、不破坏共享状态时，才允许 `e.Handled = true`。

### 4.4 日志异常处理 🔴

- 🔴 **`ILogService` 的所有实现必须保证不抛出**：内部捕获通道异常并降级（NLog fallback 或空操作），日志失败不得影响主流程。
- 🔴 **调用点不要求逐处 `try/catch`**：依赖“日志永不抛出”契约与 `NullLogService` 空对象；`_log` 可能为空时使用 `?.`，而不是在每个调用点包一层 catch。
- 🟡 **唯一需要兜底的位置是日志基础设施自身**（`LogService` 的初始化与通道写入）：此处允许按 §4.2.1-4 使用最小记录或空体 catch。
- ❌ 禁止日志实现把异常抛给业务调用方；❌ 禁止在业务代码里为日志调用编写重复的 `try/catch`。

```csharp
// ✅ 实现侧兜底（LogService 内部）
public void Error(Exception ex, string message)
{
    try { _logger.Error(ex, message); }
    catch (Exception) { } // §4.2.1-4：日志通道自身故障，无日志可写
}

// ✅ 调用侧：依赖非抛出契约，无需 try/catch
_log.Error(ex, "操作失败");
```

> **全局异常处理器实现约定（🔴）**：应用级未捕获异常统一在 `App.xaml.cs` 的 `RegisterGlobalExceptionHandlers` 中按 §4.3 分级处理——致命异常（`StackOverflowException`/`OutOfMemoryException`/`AccessViolationException`/`SEHException` 等）不吞没，通过 `Environment.FailFast` 或 `e.Handled = false` 让进程崩溃；普通异常记录日志并弹出友好对话框。所有页面/服务**不得**在各自作用域私自吞掉跨线程未捕获异常，统一交由该处理器兜底（详见 `App.xaml.cs`）。
## 五、日志规范

### 5.1 日志级别使用 🔴

下表仅定义**级别语义**（何时该用哪个级别），**不代表 Release 构建的输出承诺**——实际是否落盘由构建配置决定（见 §5.2）：

| 级别 | 用途 | 示例 |
|------|------|------|
| **Fatal** | 程序无法继续运行 | "发送循环异常退出"、"CAN 驱动加载失败导致不可用" |
| **Error** | 当前操作失败，但程序可继续 | "通道连接失败"、"UDS 服务执行异常" |
| **Warn** | 非预期但可恢复的情况 | "发送队列已满，丢弃最旧报文"、"切换硬件时旧服务为空" |
| **Info** | 关键业务流程节点 | "硬件切换到 KVASER"、"UDS 会话切换到 Extended" |
| **Debug** | 调试细节（高频，日常开发主力） | "报文 ID=0x400 DLC=8 已入队" |

> 🔴 **级别语义 ≠ 输出承诺**，两者必须分开理解：
> - **Debug 构建**：组合根注册 `LogService`，NLog 默认 `minlevel="Info"`；需要排障时改为 `Debug` 或 `Trace`（`NLog.config` 支持 autoReload），各级别按配置输出至 `Logs/` 目录
> - **Release 构建**：默认注册 `NullLogService`（空对象模式），Fatal / Error / Warn / Info / Debug **默认静默**（属显式风险接受，**不是行业最佳实践**；生产排障应启用 opt-in 诊断开关，见 §5.2）；不存在“Release 默认输出 Error/Fatal”的例外（§5.4 仅约束默认行为）
>
> 故上表在 Release **默认配置**下仅具**语义约定**意义：它规定代码**如何选择级别**，默认不承诺产生任何输出；启用 opt-in 诊断开关后按 §5.2 落盘。

### 5.2 日志环境隔离（组合根决策）🔴

日志实现的唯一决策点在组合根 `App.xaml.cs.RegisterTypes`，按构建配置为同一 `ILogService` 契约注册不同实现：

```csharp
// App.xaml.cs.RegisterTypes（单一决策点）
#if DEBUG
containerRegistry.RegisterSingleton<ILogService, LogService>();       // NLog 文件日志
#else
containerRegistry.RegisterSingleton<ILogService, NullLogService>();   // 空对象：物理零输出
#endif
```

- 🔴 Debug 构建：注册 `LogService`（NLog 文件通道 + fallback 兜底），日志写入 `Logs/` 目录
- 🔴 Release 构建：**默认**注册 `NullLogService`（空对象模式），所有日志方法为空操作，**不初始化 NLog、不创建 `Logs/` 目录、不触碰文件系统**
- 🔴 **Release 零输出的风险接受**：该策略以“现场可诊断性”换取“零磁盘副作用”，属**显式风险接受**；现场排障依赖 Debug 构建复现，发布说明必须注明此限制。若后续引入现场诊断需求，应增加 **opt-in 诊断开关**（启动参数 `--diagnostics` 或环境变量 `ALLINONE_LOG=1`），开启后注册 `LogService` 并将 **Warn/Error/Fatal** 落盘到有界滚动文件；在开关落地前，不得声称“生产环境可定位硬件/协议故障”
- 🔴 调用方一律依赖 `ILogService` 抽象，**禁止**在业务代码内用 `#if DEBUG` 判断构建配置；`[Conditional]` 日志包装不是推荐方案（本项目已用 `NullLogService` 替代），但**不绝对禁止**——仅在极高频、需要零调用开销的 Debug 追踪点使用，且不得承载业务语义
- 🟢 无 DI 通道的基础设施类经 `LogService.DefaultInstance` 静态兜底；Release 下该静态实例为 `null`，调用点 `?.` 天然 no-op

### 5.3 日志内容规范 🟡

- 日志消息必须包含上下文信息：
  - 操作对象 (硬件类型、通道号、CAN ID)
  - 操作结果 (成功/失败、耗时)
  - 错误信息 (异常消息、错误码)
- Fatal/Error 级别日志必须包含完整堆栈信息
- 使用 `CallerMemberName` / `CallerFilePath` / `CallerLineNumber` 自动记录调用位置
- **禁止** 日志中包含敏感数据（密码、密钥、完整配置内容）

### 5.4 日志输出通道约束 🔴

- 🔴 业务/服务代码**禁止**直接使用 `Console.WriteLine` / `Debug.WriteLine` / `Trace.WriteLine` 输出日志，统一经 `ILogService`（NLog 异步文件通道）：
  - `Debug.WriteLine` 带 `[Conditional("DEBUG")]`，Release 编译时被剔除，导致开发与生产行为不一致
  - `Trace.WriteLine` 在 Release 仍生效，绕过 NLog 级别控制与异步文件通道，发布产物仍会输出
- 🔴 唯一例外：日志基础设施自身（`LogService`）在 NLog 初始化失败时的兜底输出（仅 Debug 构建存在）
- 🔴 发布产物（Release 单文件 exe）**默认不产生任何日志输出**：组合根在 Release 构建注册 `NullLogService`（空对象），物理上无任何写入，不生成 `Logs/` 目录；仅当显式启用 §5.2 的 opt-in 诊断开关时才允许落盘。禁止向 `NLog.config` 添加 Console / Debugger / OutputDebugString 等输出 target
- 🔴 DI 尚未就绪（App 构造早期）或已销毁（OnExit 后）阶段的日志，走 `LogService.DefaultInstance` 静态兜底（Release 下为 null，天然静默），不得在调用点散落直接打印
## 六、性能与资源规则

### 6.1 内存管理 🔴

- CAN 报文消息队列上限 10000 条（ViewModel 层）
- 发送队列上限 1000 条（Manager 层）
- Excel 解析文件上限 10 MB
- 大对象（≥ 85,000 字节即 .NET LOH 阈值）使用后必须释放引用；需长期反复持有同类大缓冲时应改用 `ArrayPool<T>` 等池化方案，避免 LOH 碎片与 Gen2 压力
- 🟡 **热路径避免逐帧分配**：高频回调（如每帧 CAN 接收/发送、UI 批量刷新）不得产生可避免的临时对象；以分配剖析（dotnet-counters / Visual Studio 分配工具）为依据优化，不要为消除 Gen0 小对象而过度池化。确需优化时优先复用缓冲、对象池或 `ArrayPool<T>`，但不得池化跨线程共享的可变状态

### 6.2 CPU 使用 🔴

- UI/批量刷新定时器周期项目默认 ≥100ms，按实测与帧预算调整；CAN 周期发送由 `CyclicTxScheduler` 控制：`HardwarePeriodicTx` 可按硬件能力配置到 1ms；软件 `PeriodicTx` 虽支持 1ms 调度周期，但受线程池/GC/UI 调度影响，**不承诺硬实时精度**，对节拍敏感的报文应使用硬件周期发送或放宽周期
- 批量刷新使用 `DispatcherTimer` 合并更新
- 日志格式化在日志级别启用时才执行（避免无效字符串拼接）
- 使用 `Stopwatch` 而非 `DateTime.Now` 测量耗时

### 6.3 WPF 性能 🔴

- 使用 `VirtualizingWrapPanel` 处理大量数据
- `ObservableCollection` 批量更新使用 `BatchObservableCollection`
- 避免在 `ItemTemplate` 中使用复杂转换器
