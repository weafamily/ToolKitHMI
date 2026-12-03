# 工程通则

## 〇、项目概览

### 0.1 项目定位

Allinone 是面向汽车 ECU 开发调试的 HMI 工具集桌面应用，提供 CAN 报文收发与总线监控、UDS（ISO 14229）诊断、HWA IO 配置代码/JSON 生成、Excel→NVM 信号映射等能力。

### 0.2 技术栈

| 类别 | 选型 |
|------|------|
| 运行时/框架 | .NET 8（`net8.0-windows`），WPF |
| MVVM / DI | Prism 9.0（Prism.Unity 容器、Region 导航、EventAggregator） |
| 日志 | NLog（`NLog.config` 内嵌资源，含 Fallback 文件日志） |
| CAN 硬件 | Kvaser（`Kvaser.CanLib` NuGet 托管封装）、TOSUN（`TSMaster.API` NuGet 托管封装），运行时动态切换 |
| Excel | ClosedXML |
| UI 增强 | VirtualizingWrapPanel、Microsoft.Xaml.Behaviors.Wpf |
| 单元测试 | xUnit + Moq + FluentAssertions + coverlet |
| 编码约定 | 全仓 UTF-8（`.editorconfig` 强制 + `System.Text.Encoding.Default=true` 运行时开关） |

### 0.3 解决方案结构

```
Allinone.sln
├── Allinone/                 主应用（WPF WinExe）
│   ├── Views/ ViewModels/      页面与 VM（Prism Region 导航）
│   ├── Services/
│   │   ├── Can/                CAN 服务（Manager / Observer / Hardware / Factory / Abstractions）
│   │   ├── Uds/                UDS 协议栈（Core / Adapter / Security / Abstractions）
│   │   ├── HwaIoGen/           HWA IO 代码/JSON 生成
│   │   └── Excel/              Excel 解析
│   └── Models/ Globals/        数据模型与全局设施（ActivationScope、UiDispatcher 等）
├── Allinone.Tests/           单元测试（xUnit）
└── docs/                       架构与页面文档（views/*.md）
```

> 🔴 **目录结构强制规范**：新增任何文件前，必须先查阅 [docs/Directory-Structure.md](../Directory-Structure.md)——按其第四章"归位映射表"确定唯一归属目录；存量错位文件按该规范第六章 backlog 渐进收敛，禁止顺手迁移混入功能提交。

### 0.4 常用命令

```powershell
# 构建主应用
dotnet build Allinone/Allinone.csproj

# 构建测试项目（build 与 test 分离：build 只编译，不执行测试）
dotnet build Allinone.Tests/Allinone.Tests.csproj

# 运行全量测试
dotnet test Allinone.Tests/Allinone.Tests.csproj

# 运行指定测试
dotnet test Allinone.Tests/Allinone.Tests.csproj --filter "FullyQualifiedName~CanMessageSubject"

# 发布（Release：win-x64 自包含单文件）
dotnet publish Allinone/Allinone.csproj -c Release
```
## 一、代码风格与命名规范

### 1.1 通用命名规则 🔴

| 元素 | 规则 | 示例 |
|------|------|------|
| 类名 | PascalCase，名词 | `CanServiceManager`, `UdsProtocolStack` |
| 接口 | I 前缀 + PascalCase | `ICanService`, `IUdsProtocolStack` |
| 私有字段 | _camelCase | `_currentService`, `_executionLock` |
| 常量 | PascalCase | `MaxPendingRetries`, `MaxQueueSize` |
| 静态只读 | PascalCase | `s_TicksToUs` |
| 方法 | PascalCase，动词开头 | `ConnectChannelAsync`, `ChangeSessionAsync` |
| 属性 | PascalCase | `IsAvailable`, `SessionInfo` |
| 事件 | PascalCase | `DiagnosticEvent`, `SessionChanged` |
| 枚举类型 | PascalCase | `CanHardwareType`, `SessionType` |
| 布尔属性 | is/has/can 前缀 | `IsConnected`, `HasError` |
| 异步方法 | Async 后缀 | `SendAsync`, `OpenAsync` |
| 扩展方法 | PascalCase | `CreateMessageObserver`, `Attach` |

### 1.2 代码格式 🔴

- 缩进：4 空格，不使用 Tab
- 换行：CRLF (Windows 默认)
- **文件编码：全仓统一 UTF-8 (无 BOM)** 🔴
  - 由 `.editorconfig` 中 `charset = utf-8` 强制约束（IDE 自动应用）
  - **所有文本文件**（`.cs`/`.xaml`/`.md`/`.json`/`.csproj`/`.editorconfig`/`.gitattributes` 等工程文件）一律以 UTF-8 保存，禁止使用 GBK/UTF-16 等其他编码；新建文件由 `.editorconfig` 自动落到 UTF-8
  - **代码生成器输出文件**（HwaIoGen 生成的 `.c`/`.h`/`.json` 等）默认同样写 UTF-8 (无 BOM)；仅当下游 ECU 工具链有明确编码要求时可例外，须在生成器处注释说明
  - 文件 IO（`File.ReadAllText`/`File.WriteAllText`/`StreamReader`/`StreamWriter`/`File.AppendAllText`）必须显式指定 `Encoding.UTF8` 或 `new UTF8Encoding(false)`，禁止依赖 `Encoding.Default`
  - 运行时通过 `RuntimeHostConfigurationOption` 配置 `System.Text.Encoding.Default = true`，使未显式指定编码的兜底场景也使用 UTF-8（避免中文 Windows 上 GBK 默认导致乱码）
  - **例外**：与硬件协议交互的字节流解码（如 TOSUN CAN 报文 ASCII 文本）可使用 `Encoding.ASCII`，需在调用处注释说明原因
- 大括号：Allman 风格（`{` 独占一行）
- 空行：逻辑块之间 1 空行，成员（方法/属性）之间 1 空行
- 行宽：建议不超过 120 字符
- 注释：XML 文档注释用于公共 API，`//` 用于行内说明

### 1.3 文件组织 🔴

- 🔴 **默认一类型一文件**：每个顶层类、接口、结构体、枚举、record（`record` 视同类）各占一个源文件；"一族相关小类"（如责任链的多个处理器、同一模式的一组实现）同样必须一类型一文件
- 🔴 文件名与类型名一致：`CanServiceManager.cs` → `CanServiceManager`、`ICanService.cs` → `ICanService`
- 🔴 **唯一例外——宿主私有实现细节**：与宿主强耦合、且**不构成对外 API** 的辅助类型可随宿主同文件，仅限以下两种语义等价的声明形式（可见性均收敛在宿主/文件内）：
  - **私有或内部可见的嵌套类型**（`private` / `internal` 的类、结构体、枚举、record）—— 首选写法，如 `CanMessageSubject.DispatchItem`（`private readonly record struct`）
  - **`file` 文件级类型**（C# 11+，宿主所在文件内可用）—— 仅当嵌套写法不便时使用
- 🔴 **提升判定线——对外可见即提升**：该类型一旦需要宿主之外的类型引用、或需要放宽为 `public`/跨程序集可见（即成为 API 面的一部分），必须立即提升为独立文件的顶层类型。依据 CA1034：嵌套类型只应用于封装宿主的**私有实现细节**，"若无意对外可见则降低可访问性，否则应移出父类型"；禁止用嵌套做逻辑归类或规避重名（后者用命名空间解决）
- 🟡 **保留嵌套的唯一放宽——宿主固有句柄类**：`public` 嵌套仅允许"由宿主产生、离开宿主即无意义"的句柄/枚举器/构建器类型（如 `AsyncExecutionGate.GateHandle`、`ActivationScope.ActivationHandle`）；BCL 先例为 `Dictionary<TKey,TValue>.Enumerator`（public 嵌套 struct），CA1034 亦显式豁免 builder pattern。DTO、结果类型、配置模型、分组用途的类型**不适用**本放宽，必须独立成文件
- 🔴 **不适用该例外的类型**：接口、`Manager`、对外暴露的值对象/结果/上下文类型永不与他类型同文件（如 `SecurityAlgorithmManager` 不得与工厂接口同文件、`IsoTpFrame` 不得与解析器/编码器 6 个类型同文件）
- 默认命名空间：`Allinone.{子目录名}`

### 1.4 注释规范 🔴

> **核心原则**：注释是代码契约的一部分——新增即注释、修改即同步。无注释的新增类型、与实现不符的过期注释均视为不合规提交。

- 🔴 **新增类型必须带注释**：新增类、接口、枚举、结构体、record 等类型时，必须携带正确的注释，缺一不合规：
  - **类型级**：XML 文档注释（`<summary>` 说明类型职责/设计意图；接口可补充所用设计模式与 DI 生命周期）
  - **成员级**：公共方法、属性、事件逐个 XML 注释，`<param>` / `<returns>` / `<exception>` 按需补全；**接口成员注释为强制**（联动 2.2）
- 🔴 **代码修改必须同步注释**：修改已有成员的行为、签名、参数语义时，受影响的 XML 注释与行内注释必须**同一提交内**同步更新；注释只能描述"当前实际行为"，禁止描述"期望/规划行为"（联动 11.1）
- 🔴 **注释语言**：中文，与仓库文档、提交信息保持一致
- 🔴 **禁止三种坏注释**：
  - 无意义注释（仅复述代码，如 `// 设置 name`）
  - 过期注释（与实现不符的必须删除或修正，禁止"注释待更新"状态跨提交，联动 11.1）
  - 被注释掉的死代码（死代码直接删除，治理规则见 11.2）
- 🟡 私有方法与复杂逻辑（锁保护范围、算法分支、协议时序、魔法数字来源）建议 `//` 行内注释说明**为什么**而非**做了什么**（锁注释要求见 3.2）
## 二、架构分层规则

### 2.1 分层依赖方向 🔴

```
View (XAML)  →  ViewModel  →  Service 接口  →  Service 实现
                                        ↑
                                   DI 容器注入
```

**严格禁止**：
- ❌ View 直接引用 Service
- ❌ ViewModel 直接引用硬件 DLL (Kvaser/TSMaster)
- ❌ 低层 Service 反向依赖高层 ViewModel
- ❌ 跨层直接实例化（必须通过 DI 容器获取）

### 2.2 接口抽象规则 🔴

- 所有 Service 必须定义对应接口，接口放在 `Abstractions/` 目录
- 接口命名以 `I` 前缀开头
- 接口方法不超过 8 个，超过则拆分为多个职责单一的接口
- 接口方法必须 XML 文档注释

### 2.3 DI 注册规则 🔴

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

### 2.4 ViewModel 规范 🔴

- 🔴 **四件套是导航页面 VM 的统一契约，缺一视为未完成**——统一不是为了仪式感，而是让 Prism 导航与应用退出（`App.OnExit` 遍历 Region 逐个调 `Destroy`，见 §4.2）能**无差别地**驱动每个页面：
  - 继承 `BindableBase`：属性变更通知基类（`SetProperty`）
  - 实现 `INavigationAware`：`OnNavigatedTo` 读入参刷新状态；`OnNavigatedFrom` 取消订阅、停定时器、清数据
  - 实现 `IDestructible`：`Destroy()` 兜底释放 CTS/Timer/Task（§4.2 三重清理）
  - 实现 `IRegionMemberLifetime`：`KeepAlive` 按 §2.5 判定
- 🟡 契约统一 ≠ 每个方法都要"写出内容"：本页确无对应职责时允许空实现，但方法必须保留在类型上（生命周期钩子才能被统一调用），并用注释写明为何为空（如 `OnNavigatedTo` 无导航入参可刷）；**禁止**为凑接口引入无意义字段、假状态或空转逻辑
- ViewModel 构造函数参数必须非空检查：
  ```csharp
  public CanToolViewModel(ILogService log, ICanServiceManager canManager)
  {
      _log = log ?? throw new ArgumentNullException(nameof(log));
      _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
  }
  ```
- **禁止** 构造函数中有复杂业务逻辑（只做字段赋值、命令初始化、观察者注册）
- **禁止** 构造函数中调用硬件操作方法（如连接 CAN、发送报文）

### 2.5 持久化判定规则 🔴

| 页面类型 | KeepAlive | 生命周期 | 资源清理 |
|----------|-----------|----------|----------|
| 运行时持续任务（CAN、UDS） | `true` | 应用生命周期 | `Destroy` + `OnExit` |
| 数据采集/工具页 | `false` | 导航期间 | `OnNavigatedFrom` + `Destroy` |
## 三、线程安全规则

### 3.1 同步原语使用规范 🔴

| 场景 | 推荐方案 | 禁止方案 |
|------|----------|----------|
| 单资源互斥 | `SemaphoreSlim(1,1)` | `lock`（异步场景） |
| 多资源并发限流 | `SemaphoreSlim(n,n)` | `Task.WhenAll` 无限制并发 |
| 读写分离 | `ReaderWriterLockSlim` | `lock` 单一锁 |
| 有界消息队列 | `Channel<T>` | `BlockingCollection<T>` |
| 原子状态切换 | `Interlocked.Exchange` | `lock` 包裹单一变量 |
| 取消操作传播 | `CancellationTokenSource` 级联 | 手动 bool 标志 |
| 长任务异常观察 | `ContinueWith(OnlyOnFaulted)` | fire-and-forget 无观察 |

### 3.2 锁使用红线 🔴

- ❌ **禁止嵌套锁**（可能导致 A→B 等待，B→A 等待的死锁）
- ❌ **禁止在持有锁时调用外部方法**（可能导致重入死锁）
- ❌ **禁止在持有锁时 await**（除非使用 `SemaphoreSlim` 的 `WaitAsync`）
- ❌ **禁止同一资源使用两种不同的锁**（同一时刻只能有一个锁保护点）
- ✅ 必须在锁注释中说明锁的保护范围和获取顺序

### 3.3 UI 线程规则 🔴

- 🔴 集合变更（`INotifyCollectionChanged`，如 `ObservableCollection`）**必须**在 UI 线程执行：绑定引擎不会为集合变更封送线程，跨线程会直接抛 `NotSupportedException`
- 标量属性变更（`PropertyChanged`）同样统一走 UI 线程——框架虽会内部封送到 Dispatcher，但不得依赖该隐式行为（调试期易掩盖时序问题）
- 后台线程更新 UI：`Application.Current.Dispatcher.InvokeAsync(...)`
- 🟡 跨线程 UI 更新统一走 `UiDispatcher.TryBeginInvoke` / `TryInvoke`，禁止直接 `Application.Current?.Dispatcher.BeginInvoke`（后者对 `Application.Current == null` 不稳健）
- **禁止** 在 ViewModel 构造函数中启动长耗时后台任务
- **禁止** 在按钮/命令回调中直接执行同步 IO 操作
- 批量更新使用 `DispatcherTimer` + `BatchObservableCollection` 减少 UI 渲染压力

### 3.4 异步编码规范 🔴

- 所有涉及硬件/网络/IO 的方法必须为 `async Task`
- 必须传递 `CancellationToken` 参数（默认 `CancellationToken default`）
- 使用 `Task.Run` 时必须提供取消令牌：
  ```csharp
  await Task.Run(() => DoWork(), cancellationToken);
  ```
- `OperationCanceledException` 必须向上传播，不能吞没
- 异步方法命名以 `Async` 结尾，调用方使用 `await`
- 🔴 Dispose/同步方法中**禁止无界（unbounded）阻塞**：`.GetAwaiter().GetResult()` / `.Result` / 无超时的 `.Wait()` 在 UI 线程会导致死锁，一律禁止
- 🟡 需等待异步退出时，优先级为 **①不等待 > ②`DisposeAsync()` 异步等待 > ③同步有界等待**（选择依据与死锁条件见 §4.1）；`Task.Run(() => AsyncStop()).Wait(timeout)` **不是通用解**——它只把同步阻塞搬到线程池，既不保证异步收尾真正完成，也不消除死锁面（收尾路径若经 UI `Dispatcher` 仍会与阻塞方互等），仅在"必须同步等待、且异步收尾不依赖 UI 线程"时才可用

### 3.5 具体场景防护清单 🔴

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
## 四、资源管理规则

### 4.1 IDisposable / IAsyncDisposable 实现规范 🔴

```csharp
public sealed class MyService : IDisposable
{
    private int _disposed; // 0=未释放, 1=已释放

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // 释放顺序：先取消/停止后台任务，再关闭通道，最后释放 IDisposable 字段
        try { _backgroundCts?.Cancel(); } catch (ObjectDisposedException) { } // CTS 已被并发释放（§5.2.1 容忍语境）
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
- 🔴 每个公共方法入口必须调用 `ThrowIfDisposed()`——新增代码用内置 `ObjectDisposedException.ThrowIf(condition, this)`；存量手写 `if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(...)` 语义等价，可渐进收敛，不强制一次性重构
- 🔴 Dispose 方法必须幂等（多次调用安全）
- 🔴 Dispose 中的异常不能向外传播
- 🔴 **等待策略（按优先级三选一，选择依据＝后台任务是否持有"必须先于释放的非托管资源"）**：
  1. **不等待（首选）**：后台任务只持有托管对象、取消后必于有限时间内自行退出 → 取消后立即返回，禁止阻塞；其故障必须由独立观察点兜底（启动侧 `ContinueWith(OnlyOnFaulted)` 上报，或 `_ = task.ContinueWith(_ => { }, TaskScheduler.Default)` 观察），不得留下未观察任务异常
  2. **`DisposeAsync()` 异步等待**：释放返回前**必须**确保后台任务已结束（如任务持有原生句柄/非托管内存，须待其退出后才能释放）→ 实现 `IAsyncDisposable`，在 `DisposeAsync()` 中 `await`（可配 `Task.WhenAny(task, Task.Delay(timeout))` 超时兜底），并保留 `Dispose()` 委托给策略 3；
  3. **同步有界等待（兜底）**：调用方只能同步释放（WPF / DI 容器只调 `Dispose`）→ 有界 `Wait(TimeSpan)` 或 `Task.WhenAny(task, Task.Delay(timeout))`；超时未退出的结果不得静默丢弃（🟡 记录 Warn 或以其它可观测方式暴露）。本仓范例：`UdsProtocolStack.Dispose`——TesterPresent 循环必须先于传输层关闭，且 `Dispose` 可能来自 UI 线程，故经 `Task.Run` 封入池线程后 3s 有界等待
- 🔴 同步 `Dispose()` 中**禁止无界（unbounded）阻塞**（与 §3.4 一致）：禁止 `.GetAwaiter().GetResult()` / `.Result` / 无超时 `.Wait()`
- 🔴 **同步阻塞的死锁警戒**：从 UI 线程同步等待后台任务，会与"任务内经 `Dispatcher` 回到 UI 线程"的回调互等而死锁（本仓 `PeriodicLoopRunner` 旧实现即因此在 `SendPeriod` setter 中冻结界面）。选策略 3 前必须满足其一：①调用线程不是 UI 线程；②收尾路径不经 Dispatcher；③把异步收尾封入线程池（`Task.Run(...).Wait(timeout)`）使其脱离调用线程的同步上下文
- 🔴 持有 `SemaphoreSlim`/`AsyncExecutionGate` 的类，`Destroy`/`Dispose` 必须先取消并等待在途持有者释放，再 Dispose 信号量
- 🔴 `Release()`（指信号量的 `SemaphoreSlim.Release()`）处需容忍 `ObjectDisposedException` / `SemaphoreFullException`，避免 finally 抛异常

### 4.2 ViewModel 资源清理规则 🔴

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

### 4.3 硬件资源管理 🔴

- CAN 硬件通道必须成对 `ConnectAsync` / `DisconnectAsync`
- 切换硬件前必须断开所有已连接通道
- 驱动 DLL 加载失败时必须降级处理（`NullCanService` 空对象 + Error 日志 + `IsAvailable=false`，服务引用不置 null）
- **禁止** 手动 `new` Kvaser/TSMaster Service（必须通过工厂获取）
## 五、异常处理规则

### 5.1 分层异常处理策略 🔴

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

### 5.2 异常处理红线 🔴

- ❌ **禁止无类型裸 catch** (`catch { }`) — 任何场景都必须指定异常类型（含 §5.2.1 容忍语境）
- ❌ **禁止空体 catch 泛滥** — 空 catch 块仅允许出现在 §5.2.1 列举的容忍语境，且必须带行内注释说明容忍原因；其余 catch 至少记录 Debug 日志
- ❌ **禁止吞没致命异常** — StackOverflowException / OutOfMemoryException 等必须向上传播
- ❌ **禁止 catch 后不做任何处理** — 至少记录 Debug 日志
- ❌ **禁止在 finally 中抛出异常**
- ✅ UDS 服务异常必须转换为 `UdsServiceResult`（Success=false + 错误信息）
- ✅ CAN 操作异常返回 `false` + 日志（不抛出）
- ✅ 硬件初始化异常被捕获后，服务降级为 `NullCanService` 空对象并记录 Error 日志（`IsAvailable=false`）
- 🔴 Service 层 `catch (Exception)` 处必须调用 `FatalExceptionClassifier.IsFatal` 分级，判为致命（OOM/SEH 等，见 §5.3）时重新抛出；`StackOverflowException`/`AccessViolationException` 在 .NET 8 下通常不可捕获（真实发生时进程直接终止），此分支为防御性兜底

### 5.2.1 容忍性 catch 合法语境 🔴

> 判定要件（三者缺一不可）：**指定具体异常类型** + **空体或注释** + **语境属于下列清单之一**。
> 语境外的 `catch (Exception)` 必须记录日志并按红线走 `FatalExceptionClassifier.IsFatal` 分级。

| # | 语境 | 典型异常类型 | 说明 |
|---|------|-------------|------|
| 1 | Dispose / Close / 释放路径 | `ObjectDisposedException`、`AggregateException` | 释放竞态下对象已被并发释放/后台任务异常已由任务侧观察（§4.1 释放路径即此写法：`Cancel`/`Dispose` 容忍 `ObjectDisposedException`，策略 3 的有界等待容忍 `AggregateException`） |
| 2 | CTS 触发点（`Cancel()`） | `ObjectDisposedException` | CTS 已被并发释放 |
| 3 | 信号量 `Release()` | `ObjectDisposedException`、`SemaphoreFullException` | §4.1 已有条款，避免 finally 抛异常 |
| 4 | 日志兜底（日志基础设施自身故障） | `Exception`（类型不可预知） | 故障源即日志通道自身，无日志可写（§5.4 示例即此写法）；**唯一**允许 `catch (Exception)` 空体的语境 |
| 5 | 事件订阅者异常隔离 | `catch (Exception)` + **必须记日志后继续** | 非空体：记录后不影响其他订阅者（§7.3 / §14.2） |

**违规示例**：
```csharp
catch { }                                  // ❌ 无类型裸 catch（任何场景禁止）
catch (Exception) { }                       // ❌ 宽类型空体且非日志兜底语境
catch (ObjectDisposedException) { }        // ❌ 类型正确但无注释、且无语境依据（出现在普通业务方法中）
```

**合规示例**：
```csharp
try { _cts.Cancel(); } catch (ObjectDisposedException) { } // CTS 已释放（§5.2.1-2）
try { _log.Error(ex, "失败"); } catch (Exception) { }     // 日志兜底（§5.2.1-4）
```

### 5.3 全局异常分级处理 🔴

**致命异常**（不吞掉，让进程崩溃）：

> **.NET 8 语义说明**：`StackOverflowException` 与 `AccessViolationException` 在 .NET 8 下通常**无法被托管代码捕获**——真实栈溢出/损坏状态异常会令进程直接终止；分级器（`FatalExceptionClassifier`）将其列入致命集合是**防御性判定**（若在兜底处被显式构造或观察到，一律判为致命），不等同于"可被 catch 后重新抛出"。

- `OutOfMemoryException`（可捕获，但基本无法安全恢复，应终止进程）
- `SEHException`（本机代码严重错误）
- `StackOverflowException`（栈溢出，进程直接终止）
- `AccessViolationException`（内存访问违规，损坏状态异常）

**普通异常**（吞掉 + 弹窗通知）：
- 业务逻辑异常
- 硬件通信超时
- 用户操作非法输入

### 5.4 日志异常处理 🔴

```csharp
// ✅ 正确：日志调用自带 try-catch，日志失败不影响主流程
// （§5.2.1-4 日志兜底语境：故障源即日志通道自身，无日志可写，允许 catch (Exception) 空体）
try { _log.Error(ex, "操作失败"); } catch (Exception) { }

// ❌ 禁止：日志失败导致主流程崩溃
_log.Error(ex, "操作失败"); // 如果 _log 为 null 会 NullReferenceException
```

> **全局异常处理器实现约定（🔴）**：应用级未捕获异常统一在 `App.xaml.cs` 的 `RegisterGlobalExceptionHandlers` 中按 §5.3 分级处理——致命异常（`StackOverflowException`/`OutOfMemoryException`/`AccessViolationException`/`SEHException` 等）不吞没，通过 `Environment.FailFast` 或 `e.Handled = false` 让进程崩溃；普通异常记录日志并弹出友好对话框。所有页面/服务**不得**在各自作用域私自吞掉跨线程未捕获异常，统一交由该处理器兜底（详见 `App.xaml.cs`）。
## 六、日志规范

### 6.1 日志级别使用 🔴

下表仅定义**级别语义**（何时该用哪个级别），**不代表 Release 构建的输出承诺**——实际是否落盘由构建配置决定（见 §6.2）：

| 级别 | 用途 | 示例 |
|------|------|------|
| **Fatal** | 程序无法继续运行 | "发送循环异常退出"、"CAN 驱动加载失败导致不可用" |
| **Error** | 当前操作失败，但程序可继续 | "通道连接失败"、"UDS 服务执行异常" |
| **Warn** | 非预期但可恢复的情况 | "发送队列已满，丢弃最旧报文"、"切换硬件时旧服务为空" |
| **Info** | 关键业务流程节点 | "硬件切换到 KVASER"、"UDS 会话切换到 Extended" |
| **Debug** | 调试细节（高频，日常开发主力） | "报文 ID=0x400 DLC=8 已入队" |

> 🔴 **级别语义 ≠ 输出承诺**，两者必须分开理解：
> - **Debug 构建**：组合根注册 `LogService`，NLog `minlevel="Trace"`，上表**五个级别全部输出**至 `Logs/` 目录
> - **Release 构建**：组合根注册 `NullLogService`（空对象模式），**Fatal / Error / Warn / Info / Debug 一律静默**——不存在"Release 下仍输出 Error/Fatal"的例外（详见 §6.2、§6.4）
>
> 故上表在 Release 下仅具**语义约定**意义：它规定代码**如何选择级别**，而非承诺产生任何输出。

### 6.2 日志环境隔离（组合根决策）🔴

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
- 🔴 Release 构建：注册 `NullLogService`（空对象模式），所有日志方法为空操作，**不初始化 NLog、不创建 `Logs/` 目录、不触碰文件系统**
- 🔴 调用方一律依赖 `ILogService` 抽象，**禁止**在业务代码内用 `#if DEBUG` 判断构建配置，也禁止新增 `[Conditional]` 日志包装特性
- 🟢 无 DI 通道的基础设施类经 `LogService.DefaultInstance` 静态兜底；Release 下该静态实例为 `null`，调用点 `?.` 天然 no-op

### 6.3 日志内容规范 🟡

- 日志消息必须包含上下文信息：
  - 操作对象 (硬件类型、通道号、CAN ID)
  - 操作结果 (成功/失败、耗时)
  - 错误信息 (异常消息、错误码)
- Fatal/Error 级别日志必须包含完整堆栈信息
- 使用 `CallerMemberName` / `CallerFilePath` / `CallerLineNumber` 自动记录调用位置
- **禁止** 日志中包含敏感数据（密码、密钥、完整配置内容）

### 6.4 日志输出通道约束 🔴

- 🔴 业务/服务代码**禁止**直接使用 `Console.WriteLine` / `Debug.WriteLine` / `Trace.WriteLine` 输出日志，统一经 `ILogService`（NLog 异步文件通道）：
  - `Debug.WriteLine` 带 `[Conditional("DEBUG")]`，Release 编译时被剔除，导致开发与生产行为不一致
  - `Trace.WriteLine` 在 Release 仍生效，绕过 NLog 级别控制与异步文件通道，发布产物仍会输出
- 🔴 唯一例外：日志基础设施自身（`LogService`）在 NLog 初始化失败时的兜底输出（仅 Debug 构建存在）
- 🔴 发布产物（Release 单文件 exe）**不产生任何日志输出**：组合根在 Release 构建注册 `NullLogService`（空对象），物理上无任何写入，不生成 `Logs/` 目录；禁止向 `NLog.config` 添加 Console / Debugger / OutputDebugString 等输出 target
- 🔴 DI 尚未就绪（App 构造早期）或已销毁（OnExit 后）阶段的日志，走 `LogService.DefaultInstance` 静态兜底（Release 下为 null，天然静默），不得在调用点散落直接打印
## 九、性能与资源规则

### 9.1 内存管理 🔴

- CAN 报文消息队列上限 10000 条（ViewModel 层）
- 发送队列上限 1000 条（Manager 层）
- Excel 解析文件上限 10 MB
- 大对象（≥ 85,000 字节即 .NET LOH 阈值）使用后必须释放引用；需长期反复持有同类大缓冲时应改用 `ArrayPool<T>` 等池化方案，避免 LOH 碎片与 Gen2 压力
- **禁止** 在高频回调中创建新对象（使用对象池或预分配）

### 9.2 CPU 使用 🔴

- 定时器周期不低于 100ms
- 批量刷新使用 `DispatcherTimer` 合并更新
- 日志格式化在日志级别启用时才执行（避免无效字符串拼接）
- 使用 `Stopwatch` 而非 `DateTime.Now` 测量耗时

### 9.3 WPF 性能 🔴

- 使用 `VirtualizingWrapPanel` 处理大量数据
- `ObservableCollection` 批量更新使用 `BatchObservableCollection`
- 避免在 `ItemTemplate` 中使用复杂转换器
