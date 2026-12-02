# AGENTS.md — Allinone 项目指南

> **版本**: 2.4   
> **适用范围**: 全项目代码编写、Bug 修复、Review   
> **强制级别**: 🔴 强制遵守 / 🟡 建议遵守 / 🟢 参考建议

---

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

> 🔴 **目录结构强制规范**：新增任何文件前，必须先查阅 [docs/Directory-Structure.md](docs/Directory-Structure.md)——按其第四章"归位映射表"确定唯一归属目录；存量错位文件按该规范第六章 backlog 渐进收敛，禁止顺手迁移混入功能提交。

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

---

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

---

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

---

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

---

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

---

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

---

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

---

## 七、CAN 协议规则

### 7.1 硬件切换规范 🔴

- 切换前必须断开所有已连接通道
- 切换必须通过 `CanServiceManager.SwitchHardwareAsync`（使用 `_switchLock` 串行化）
- **禁止** 绕过 Manager 直接操作硬件 Service
- 切换完成后必须重新注册观察者转发

### 7.2 报文发送规范 🔴

- 所有发送必须通过 `CanServiceManager.SendAsync`（经过队列 + 流控）
- **禁止** 直接调用硬件 Service 的 `TransmitAsync`
- `SendAsync` 等待条目完成信号后返回：`true`=硬件发送成功；`false`=入队被拒绝/条目被淘汰/硬件发送失败
- 队列满时 `DropOldest`，Warning 日志记录丢弃事件

### 7.3 观察者模式规范 🔴

- 观察者只能注册到 `CanServiceManager.MessageSubject`（Manager 层）
- **禁止** 直接注册到硬件层 `MessageSubject`（会导致双重通知）
- 观察者 ID 必须唯一且可追踪
- 观察者异常必须隔离（不影响其他观察者）

---

## 八、UDS 协议规则

### 8.1 诊断服务执行规范 🔴

- 所有 UDS 请求必须通过 `UdsProtocolStack.ExecuteAsync` 执行
- **禁止** 绕过协议栈直接构造 ISO-TP 帧发送
- 并发请求通过 `_executionLock` 串行化
- 会话切换自动处理（Phase 2 自动切换到所需会话）

### 8.2 安全访问规范 🔴

- 安全访问必须使用 `RequestSecurityAccessAsync`（自动请求种子→计算密钥→发送密钥）
- 安全算法选择由 OEM 类型决定
- 收到全 0 种子视为 ECU 已解锁，跳过密钥验证
- 安全访问失败后必须调用 `_sessionState.LockSecurity()`

### 8.3 TesterPresent 规范 🔴

- TesterPresent 使用功能寻址 (0x7DF) + SuppressPositiveResponse
- **禁止** TesterPresent 与诊断请求共用物理寻址 CAN ID
- TesterPresent 必须通过 `StartTesterPresentAsync` / `StopTesterPresentAsync` 管理
- 关闭协议栈前必须先停止 TesterPresent

### 8.4 ISO-TP 传输规范 🔴

- 单帧（SF）≤ 7 字节净荷（经典 CAN）或 ≤ 62 字节净荷（CAN FD）
- 多帧（FF+CF）> 7 字节（经典 CAN）或 > 62 字节（CAN FD）
- 流控帧（FC）必须正确设置 BS/STmin 参数
- **禁止** 手动构建 ISO-TP 帧（由 `UdsTransportLayer` 自动处理）

---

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

---

## 十、代码审查检查清单

### 10.1 Bug 修复检查项 🔴

- [ ] 是否有回归测试覆盖修改点
- [ ] 是否检查了并发场景下的线程安全
- [ ] 是否有内存泄漏风险（新增的订阅是否有对应取消）
- [ ] 是否在异常路径上也能正确释放资源
- [ ] 是否影响其他模块的功能
- [ ] 是否需要更新相关文档
- [ ] 日志级别是否合理（Fatal 不滥用，Debug 不过度）

### 10.2 新增代码检查项 🔴

- [ ] 是否遵循命名规范
- [ ] 是否通过 DI 获取依赖（而非手动 new）
- [ ] 是否实现了 IDisposable（持有 IDisposable 字段时）
- [ ] 注释是否完整且与实现一致（新增类型/公共成员有 XML 注释、修改点注释已同步，见 1.4）
- [ ] 是否有单元测试覆盖
- [ ] 是否使用了 async/await + CancellationToken
- [ ] 是否在 UI 线程操作中正确使用 Dispatcher

### 10.3 高危操作检查项 🔴

涉及以下操作时必须 Code Review：

- [ ] 新增硬件驱动适配
- [ ] 修改 DI 注册逻辑
- [ ] 调整锁的获取顺序
- [ ] 修改全局异常处理策略
- [ ] 更改持久化页面的 KeepAlive 设置
- [ ] 修改 ISO-TP 传输层逻辑
- [ ] 调整安全算法实现

### 10.4 Bug 修复全链路检查强制规则 🔴

**适用范围**：所有 Bug 修复、Issue 处理、Hotfix 提交。

#### 修复前检查（修改代码前必须执行）

- [ ] **影响范围分析**：使用 Grep/Glob 等搜索工具，确认修改涉及的文件列表、方法签名变更、属性变更
- [ ] **调用方全链路扫描**：搜索所有调用被修改方法的代码位置，评估兼容性影响
- [ ] **并发场景评估**：评估修改是否影响多线程安全（锁竞争、竞态条件、死锁风险）
- [ ] **接口变更影响面**：本仓为单一应用、无外部消费者（不对外发布 API），内部接口签名可直接修改——但必须完成全链路调用方修补并复核无遗漏（见第 2 项）；仅当变更触及**外部契约**（嵌入资源 `LogicalName`、导出/生成物格式、配置文件结构）时才需要兼容层或迁移说明
- [ ] **对外格式迁移**：配置文件结构或生成物格式变更时，提供迁移说明与回滚方式（本仓无数据库）

#### 修复中检查（代码编写时必须执行）

- [ ] **最小化变更原则**：仅修改与 Bug 直接相关的代码，不做额外重构或优化
- [ ] **异常处理完整性**：新增的 catch 块必须捕获具体异常类型，不使用裸 catch
- [ ] **日志同步更新**：修改业务逻辑时同步更新对应的日志输出（级别、上下文信息）
- [ ] **注释同步更新**：被修改成员的 XML 注释/行内注释与实现保持一致，禁止过期注释跨提交（联动 1.4 / 11.1）
- [ ] **资源清理对称性**：新增的 IDisposable 对象必须在对应的 Dispose/finally 中释放

#### 修复后检查（提交代码前必须执行）

- [ ] **编译通过验证**：执行 `dotnet build` 确保无编译错误和警告
- [ ] **引用链完整性**：再次检查被修改方法的所有调用方，确保无遗漏的适配代码
- [ ] **回归测试覆盖**：执行现有测试套件，确保修复未引入新的回归 Bug
- [ ] **手工验证场景**：覆盖正常流程、异常流程、边界条件三类场景
- [ ] **审查记录**：在提交信息中附全链路分析摘要与验证结论（本仓单分支直接推 `main`，无 PR 流程，见 §20.4）

### 10.5 修复方案设计原则（OOP 优先）🔴

- 🔴 问题修复**优先选择满足 OOP 设计思想的方案**，而非过程式补丁：
  - **依赖注入优于内部获取**：新增依赖经构造函数/方法参数注入抽象接口（如 `ILogService`），禁止在类内部 `new` 实现、抓静态单例或 Service Locator（依赖倒置：高层依赖抽象，不依赖实现）
  - **多态优于类型分支**：同一行为的不同实现用策略/模板方法/虚方法分派，禁止在调用点散布 `if (type == X)` / `switch (枚举)` 分支
  - **封装优于外部判断**：状态判定与状态变更收进类型内部（方法/属性），禁止暴露内部字段由调用方读取后再决定行为
  - **在根因层次修复**：缺陷出在哪一层就在哪一层修正契约，禁止只在调用点绕过（补丁会随调用方增加而繁殖）
- 🔴 修复引入的新类型必须构造可注入、可替换，从而可单测（联动 12.1/12.2：不 Mock 被测类型的前提是依赖已抽象）
- 🔴 OOP 优先与最小化变更（10.4）并行不悖：**方案按 OOP 设计，改动范围按最小化控制**；确需结构性调整才能根治时，先打最小安全修复并标注 `// TODO` 说明根治方案，重构另行提交
- 🟡 参考：本仓日志通道治理（直打 `Debug.WriteLine` → 全链路构造注入 `ILogService`，基础设施类经 `LogService.DefaultInstance` 兜底）即"依赖注入优于内部获取"的范例

---

## 十一、工程治理与文档一致性规则

### 11.1 文档与实现一致性 🔴

- 🔴 修改行为时必须同步更新对应注释、XML 文档与架构 MD，注释只能描述"当前实际行为"，禁止描述"期望/规划行为"
- 🔴 架构文档中的设计模式、流程阶段、DI 生命周期需与代码逐一核对；删除或废弃的功能必须同步删除文档描述
- 🔴 指南文件（含本文件）中的行为描述必须与代码实现保持一致，实现变更时同步修订

### 11.2 死代码治理 🟡

- 🟡 未使用/未被调用的成员必须删除；确需预留的必须标注 `// TODO 预留` 并说明接入计划
- 🟡 禁止"声明了设计模式但从未接入"的代码以完整实现形式存在，避免误导维护者与测试覆盖假象

### 11.3 异步生命周期守卫 🔴

- 🔴 所有 `KeepAlive=false` 页面中跨越 `await` 的异步方法，续体在写 VM 状态或订阅事件前，必须用 `ActivationScope.IsCurrent` 或 `CTS + ReferenceEquals 代际` 校验，防止 zombie 续体写已销毁 ViewModel
- 🔴 异步解析/生成必须传递 `CancellationToken`，`OnNavigatedFrom`/`Destroy` 取消令牌

### 11.4 安全算法测试向量隔离 🔴

- 🔴 加密/安全算法实现的测试向量必须隔离到测试项目，生产路径禁止硬编码"已知种子 → 密钥"短路逻辑

### 11.5 重复代码治理 🟡

- 🟡 同一业务逻辑在**第三处**出现时抽取到 `Common/` 共享工具（Rule of Three：仅两处先各自保留，过早抽象的成本常高于重复）；抽取前确认语义差异（如 OR vs XOR）需保留
- 🟡 路径校验逻辑必须统一（含长路径 `\\?\` 前缀行为），禁止同一类文件在不同服务中可处理路径长度不一致

---

## 十二、单元测试规范

### 12.1 命名与结构 🔴

- 测试类命名 `{被测类名}Tests`，放 `Allinone.Tests` 下**按层平铺**（`Services/`、`ViewModels/`、`Globals/`、`Behaviors/`、`Styles/`），不镜像源码子目录——如 `Allinone/Services/Can/Observer/CanMessageSubject.cs` → `Allinone.Tests/Services/CanMessageSubjectTests.cs`；目录清单以 `docs/Directory-Structure.md` §2 / §3.2 为准
- 测试方法三段式命名：`{方法}_{场景}_{预期结果}`，如 `Attach_NullObserver_ThrowsArgumentNullException`、`SendAsync_QueueFull_OldestQueuedEntryCompletesFalse_WithoutHang`
- 方法体按 AAA 分段：Arrange（构造）/ Act（执行）/ Assert（断言）
- 断言统一使用 FluentAssertions；依赖替身使用 Moq

### 12.2 测试隔离与 Mock 边界 🔴

- 只 Mock 接口与外部依赖（`ILogService`、`ICanServiceFactory`、硬件适配器）；**禁止 Mock 被测类型本身**
- 每个测试独立构造被测对象（SUT），测试之间无共享可变状态、无执行顺序依赖
- 异步通知类验证使用带超时的轮询等待辅助方法（参考 `WaitForAsyncCall` 模式），**禁止**固定 `Task.Delay` 假设时序
- 观察者/回调类测试必须覆盖异常隔离场景（单个观察者抛异常不影响其他观察者）

### 12.3 构建集成 🔴

- **构建与测试严格分离**：`dotnet build` 只做编译，不触发测试；测试由 `dotnet test` 显式执行（CI 中作为独立门禁阶段）
- 🔴 **禁止在 MSBuild 目标内嵌 `dotnet test`**：嵌套调用会与外层构建**并发**触碰同一 WPF 项目，导致 `MarkupCompilePass` 临时工程（`*_wpftmp.csproj`）竞争覆盖，表现为 `.xaml.cs` 找不到 `InitializeComponent`；同时 `Exec` 的 `IgnoreExitCode` 会让测试失败被静默吞掉，形成"构建绿灯 ≠ 测试通过"的假安全网
- 提交前运行全量测试：`dotnet test Allinone.Tests/Allinone.Tests.csproj`

### 12.4 覆盖要求 🔴

- 🔴 Bug 修复必须附带回归测试（联动 10.1 / 10.4）
- 🔴 新增 Service 公共方法必须提供正/反两类用例（正常流程 + 异常/边界条件）
- 🟡 覆盖率由 `coverlet.collector` 采集，关键路径（协议栈、安全算法、发送队列）建议 ≥ 80%

---

## 十三、XAML / View 层规范

### 13.1 数据绑定 🔴

- 绑定模式优先级：`OneTime`（源不变）> `OneWay`（只读展示）> `TwoWay`（仅用户可编辑控件）；模式由**可编辑语义**决定，性能仅作次要权衡（高频刷新场景避免 `TwoWay`，防止 setter 递归与校验抖动）
- **省略 `Mode` 时不存在全局默认值**——实际模式由目标依赖属性的元数据决定：
  - 默认 `TwoWay`：仅「用户可编辑值」类属性，如 `TextBox.Text`、`ToggleButton.IsChecked`、`Selector.SelectedItem`/`SelectedValue`、`Slider.Value`、`DatePicker.SelectedDate`
  - 默认 `OneWay`：其余绝大多数属性，如 `TextBlock.Text`、`ItemsSource`、`IsEnabled`、`Visibility`、`Content`、`DataTrigger.Binding`
  - 只读展示场景**必须显式写出** `Mode=OneWay`，避免读者误判实际模式
- 只绑定 ViewModel 公共属性；**禁止**绑定 code-behind 字段/方法
- `FallbackValue`/`TargetNullValue` 用于占位显示，避免 UI 出现空白/绑定错误输出

### 13.2 样式与资源 🟡

- 全局样式、主题资源统一放 `Styles/` 目录；页面级样式仅在确无复用价值时内联
- 颜色、尺寸、间距等魔法值必须提取为资源（`x:Key`），禁止在多处硬编码
- 资源字典按功能域拆分，`App.xaml` 合并入口保持精简

### 13.3 转换器 🟡

- 转换器集中在 `Converters/` 目录，实现必须无状态
- 同一转换逻辑在**第三处**复用时才抽 `IValueConverter`（Rule of Three）；1–2 处优先在 VM 暴露计算属性
- 转换器抛异常必须返回 `Binding.DoNothing` / `DependencyProperty.UnsetValue`，不得向上传播

### 13.4 code-behind 约束 🔴

- code-behind 只允许纯 UI 行为：焦点控制、动画、拖拽事件、视觉状态切换
- **禁止**在 code-behind 中编写业务逻辑、IO、硬件操作——一律归属 ViewModel
- 事件处理器保持最小化，转调 VM 命令；视图生命周期钩子（Loaded/Unloaded）只做 UI 资源操作

### 13.5 MVVM 纯绑定 + 零硬编码 🔴

> 核心原则：**View 是 VM 状态的纯投影**。View 层（XAML + code-behind）不得承载可被单元测试的逻辑，
> 不得嵌入任何"魔法"常量、字符串、业务分支判断；所有交互走 Command 绑定、所有状态走 Property 绑定、
> 所有列表走 ItemsSource 绑定、所有外观映射走 Style/DataTrigger/Converter。

#### 13.5.1 事件 → Command 绑定 🔴

- 🔴 **禁止 XAML 中使用 `Click=` / `SelectionChanged=` / `Checked=` / `TextChanged=` 等事件处理器
  直接挂接 code-behind 方法**；统一改用：
  - 按钮/菜单：`Command="{Binding XxxCommand}"`，如需参数加 `CommandParameter`
  - 选择/文本变更：`TwoWay` 绑定到 VM 属性，属性 setter 内触发逻辑（含 `OnNavigatedTo` 初值保护，避免递归/循环赋值）
  - 必须用事件触发的 UI 交互（如 Drop、KeyDown、右键菜单打开）：**仅允许
    `Microsoft.Xaml.Behaviors.Wpf` 的 `EventTrigger` + `InvokeCommandAction`**，
    在 XAML 内把事件路由到 VM 的 `ICommand`
- 🔴 **code-behind 仅保留 `InitializeComponent()`**（Window/UserControl），额外代码
  **仅限** AttachedProperty / Behavior 注册、`IDisposable.Dispose`、以及无任何业务分支的
  `Loaded` 一次性焦点设置；若出现 `if` / `switch` / 循环 / 字符串拼接 / 算法计算，
  一律视为业务逻辑，必须下沉到 ViewModel

#### 13.5.2 禁止 `x:Name` 充当状态/逻辑通道 🔴

> 判定原则：给控件起名（`x:Name`）本身不是问题，**用名字取到控件再读写它的状态**才是问题——
> 那等于在 View 内私自开一条绕过 VM 的隐式状态通道：不可单测，且绑定失效时无人察觉。

- 🔴 **禁止在 ViewModel/Service 中访问任何 `x:Name` 控件字段**（包括通过 FindName、
  名称强转、View 接口暴露控件）—— 破坏 MVVM 分层
- 🔴 code-behind 内部也**禁止用 `x:Name` 读写控件属性作为逻辑的输入或输出**（`TextBox.Text` /
  `TextBlock.Foreground` / `ItemsControl.ItemsSource` 等）；等价绑定写法：
  - 文本/数值：`{Binding XxxProperty, Mode=TwoWay}`
  - ItemsSource：`{Binding XxxCollection}`
  - 外观（颜色、可见性、样式切换）：`Style.Triggers` / `DataTrigger` / `IValueConverter`
- 🟡 允许的纯 UI 用途（不承载业务状态，仅作 WPF 基础设施的引用目标）：`Style`/`ControlTemplate`
  内的 `Setter TargetName`、`ElementName` 绑定、模板部件命名（如 `PART_ContentHost`）、
  `Loaded` 一次性焦点目标、以及 Behavior/AttachedProperty 内部对关联控件对象的访问——但
  **不得**把控件引用向上传递给 VM，也不得借此读写业务状态

#### 13.5.3 弹窗/对话框的打开与回调 🔴

- 🔴 **禁止 View 层（UserControl/Window）直接 `new DialogWindow()` + `ShowDialog()`**，
  也**禁止在 code-behind 中捕获 Dialog 结果并处理业务**
- 弹窗打开必须通过下列任一方式解耦（优先级从高到低）：
  1. **IDialogService 交互服务**：抽象 `IDialogService.ShowDialog<TViewModel>(params)`
     ，VM 构造注入该接口并在命令内调用，View 层通过 `ViewModelLocator` 按命名约定找到
     对应 Dialog Window 并显示
  2. **Interaction.TriggerAction + DialogHost**：在 XAML 内用
     `EventTrigger` → `ShowDialogAction`（或 MaterialDesign `DialogHost`）绑定，
     参数/结果均经过 VM 属性与 Command
  3. **IEventAggregator 弹窗事件**：VM 发布 `ShowXxxDialogEvent`，View 订阅后在
     code-behind 纯 UI 地 ShowDialog（**回调必须走 VM Command/CommandParameter**，
     code-behind 不处理结果）；订阅必须在 `OnNavigatedFrom`/`Destroy` 中退订

#### 13.5.4 零硬编码（魔法值） 🔴

- 🔴 **禁止 XAML/C# 内散落"魔法字符串"与"魔法数值"**，所有常量必须走如下任一规范化路径：
  1. 颜色/尺寸/间距/字体 → `Styles/*.xaml` 资源（`SolidColorBrush x:Key="PrimaryBrush"`），
     引用用 `{StaticResource Xxx}`
  2. 枚举/选项集合 → 对应 `enum` 类型 + XAML `ObjectDataProvider` 绑定 / VM 暴露只读
     集合属性，**禁止 XAML 内硬编码 `ComboBoxItem Content="XXX"`**
  3. 消息文本/状态提示 → ViewModel 计算属性（可单测），或资源层 `Resx`（多语种时）
  4. CAN ID/超时时间/批大小等业务常量 → 对应 Service 层 `const int` / `readonly`
     字段 + XML 文档注释，或经 `IOptions<T>` / 配置文件注入；**禁止 `case 0x5FF:` /
     `if (timeout > 3000)` 直接出现**
  5. 十六进制图标 Unicode（如 `&#x2699;` 齿轮）→ 允许内嵌（=纯 UI 数据，非业务常量），
     但多处复用时必须抽 `Canvas/Geometry` 资源或 `IconPacks` 包
- 🔴 字符串拼接（如 `"帧 " + f + " = 0x" + id.ToString("X3")`）不得出现在 code-behind
  或 XAML Converter 以外的层——属于"可单测逻辑"，统一放在 VM 计算属性 / Model 的
  `ToString()` / 专用格式化方法

#### 13.5.5 违规判定 Checklist（Code Review 必查） 🔴

提交前逐项复核，任一命中即视为违规：
- [ ] `*.xaml.cs` 中出现 §13.5.1 许可范围（`InitializeComponent()` / `Dispose()` /
  AttachedProperty 与 Behavior 注册 / 无任何业务分支的 `Loaded` 一次性焦点设置）之外的非空方法
- [ ] `*.xaml` 中出现 `Click="` / `Checked="` / `TextChanged="` / `SelectionChanged="`
  等事件挂接
- [ ] `*.xaml.cs` 中用 `x:Name` 读写控件属性作为逻辑输入/输出（`.Text` / `.ItemsSource`
  / `.Foreground` / `.IsEnabled` 等；纯 UI 引用目标见 13.5.2 🟡 许可清单）
- [ ] 同一常量（色值、间距、帧计数、超时毫秒）在 2 处以上硬编码而未抽资源/常量
- [ ] `ComboBoxItem Content="中文选项"`、`<TextBlock Text="固定提示">` 等固定文本未经
  VM 属性或资源输出（纯 UI 装饰图标 / 静态 Label 可豁免，但业务含义文本必须绑定）

### 13.6 列表与虚拟化 🟢

- 大数据量列表使用 `VirtualizingWrapPanel`（已在依赖中），禁止关闭虚拟化（`VirtualizationMode="Standard"` 需说明理由）
- `ItemTemplate` 保持简单，复杂转换逻辑下沉 VM 或预计算模型

---

## 十四、Prism 使用细则

### 14.1 Region 导航 🔴

- 页面通过 `regionManager.RequestNavigate` 进入；VM 实现 `INavigationAware` 接收导航参数与感知离开
- 页面间传参经 `NavigationParameters`（键值对），**禁止** VM 之间直接持有引用
- `IsNavigationTarget` 返回 true 复用实例时，必须确保 `OnNavigatedTo` 能完整刷新状态

### 14.2 EventAggregator 🔴

- 跨 VM/模块的松耦合通信用 `IEventAggregator`；Pub/Sub 事件类按域归位——有对应域时进 `Models/{域}/`，无则平铺 `Models/`（`XxxEvent.cs`），**事件类达 3 个及以上**时才建 `Models/Events/`（受 `Directory-Structure.md` §5.3 单文件目录禁令约束）。禁止散放在 `ViewModels/`。本仓当前尚未接入事件类，首个事件类出现时按 `docs/Directory-Structure.md` §4 映射表归位
- 🔴 订阅与退订必须配对：`OnNavigatedFrom` / `Destroy` 中退订，防止内存泄漏
- 事件载体为不可变 record/class；订阅回调内异常自行捕获，不中断发布方

### 14.3 命令 🔴

- 命令属性只读，`DelegateCommand` / `DelegateCommand<T>` + `CanExecute` 控制可用性
- 🔴 异步命令体必须经 `AsyncCommandGuard.RunAsync`（`Globals/AsyncCommandGuard.cs`）包裹（等价的手写 try-catch 全覆盖亦可），**禁止**异常逃逸到 UI 线程。依据：Prism 9 的 `DelegateCommand` 仅有 `(Action)` / `(Action, Func<bool>)` 两个构造，**无 `Func<Task>` 重载**（Prism 8 的 `FromAsyncHandler` 已移除），故 `async () => await ...` 实为 async void，未捕获异常直接抛到 UI 同步上下文；守卫把该契约收敛为唯一入口，`OperationCanceledException` 与非取消异常分别落 `onCanceled` / `onFailure`
- `CanExecute` 依赖的状态变化后调用 `RaiseCanExecuteChanged`（或使用 `ObservesProperty`）

---

## 十五、资源文件与资产管理

### 15.1 图标与图片 🔴

- 图标/图片统一放 `Allinone/Assets/`，文件名小写；csproj 中以 `<Resource>` 嵌入
- XAML 引用格式 `pack://application:,,,/Allinone;component/Assets/xxx.png`

### 15.2 嵌入配置 JSON 🔴

- 随应用分发的配置放 `Allinone/Files/*.json`，csproj 以 `EmbeddedResource` 嵌入，`LogicalName` 命名为 `Files.xxx.json`
- 读取必须走程序集资源流（`Assembly.GetManifestResourceStream`），**禁止**依赖安装目录文件存在

### 15.3 硬件驱动依赖 🔴

- CAN 硬件驱动的托管封装统一经 NuGet 引用，仓库不保存本地 interop DLL：
  - TOSUN：`TSMaster.API`（官方 TOSUNTechnology 包，`lib/net40/Interop.TSMasterAPI.dll`）
  - Kvaser：`Kvaser.CanLib`（原生 `canlib32.dll` 仍由已安装的 Kvaser 驱动提供）
- `TSMaster.API` 版本必须与目标机器安装的 TSMaster 一致（包内 DLL 与安装目录同名文件逐字节相同），避免 P/Invoke 入口缺失
- `TSMaster.API` 仅提供 .NET Framework 4.0 资产，项目以 `<NoWarn>NU1701</NoWarn>` 显式接受该兼容告警
- 禁止回退为 `Libraries/` 本地 DLL + `HintPath` + `EmbeddedResource`：单文件发布会自动打包 NuGet 托管程序集，无需自解压

### 15.4 变更验证 🔴

- 新增或调整任何嵌入资源后，必须执行一次 Release 单文件发布并在干净目录启动验证资源可加载

### 15.5 外部参考文件目录 🔴

- 🔴 项目根目录下 `TestResources/` 为外部原始参考文件的统一存放点（如 ECU 通信矩阵、DBC 文件、规格书 PDF、参考代码片段等）
- 🔴 `TestResources/` 已在 `.gitignore` 中忽略，**不纳入版本控制**——仅为本地工作辅助，禁止将其中文件作为编译依赖或运行时资源引用
- 🔴 需要查找或阅读某个外部参考文件时，**优先从 `TestResources/` 目录下查找**；该目录不存在所需文件时，再向用户索取并放入该目录后续统一查找
- 🟡 文件按来源/用途分子目录组织（如 `TestResources/DBC/`、`TestResources/Specs/`），避免散堆

---

## 十六、文档体系维护

### 16.1 何时必须写文档 🔴

- 🔴 文档统一放 `docs/`；落位目录与文件命名以 `docs/Directory-Structure.md` 第四章映射表为唯一依据，本节只规定"什么情况下必须写"，不重复目录细节
- 🔴 新增页面：必须创建 `docs/views/{PageName}-View.md`；页面交互、绑定属性、命令发生变更时同步更新该文档
- 🔴 新增、重命名或删除页面文档：必须同步更新 `docs/views/README.md` 的视图清单，保持索引与文件一一对应
- 🔴 架构级变更（协议栈、服务分层、DI 生命周期、线程模型）：必须同步更新 `docs/{域}/` 下对应架构文档
- 🟡 面向使用者的操作流程变化：更新 `docs/guides/UsageGuide-Xxx.md`
- 🟡 跨多个文件的功能开发：在 `docs/` 根写实施计划，骨架见 `docs/Plan-Template.md`

### 16.2 页面规格文档的结构 🔴

- 🔴 固定六大章节：需求规格 / 设计 / 详细设计与模块划分 / 数据接口 / 文件交互格式 / 测试规格（与 `docs/views/README.md` 声明一致，供自动化测试取用）
- 🔴 其中必须显式呈现四要素：功能说明、交互流程、绑定属性清单、命令清单；四要素不得只隐含在章节叙述里
- 🟡 文档不得与同目录既有文档结构分叉：新增页面文档先对齐 `docs/views/README.md` 的约定，再补充个性化章节

### 16.3 文档头部基线 🔴

- 🔴 架构文档与页面规格文档开头必须写明：核对依据（被核对的源码文件路径）、最后核对日期
- 🔴 无法从代码确认的内容显式标注"未确认"，禁止用推测或"规划中的设计"填充
- 🔴 文档只描述当前实际行为；设计意图仅在代码注释已有明确说明时引用

### 16.4 一致性维护 🔴

- 🔴 本节与 11.1 同源：行为变更必须同步注释、XML 文档与架构 MD；删除或废弃功能必须同步删除对应文档描述
- 🔴 文档与实现不一致时以实现为准并**立即修正文档**，不留"文档待更新"状态跨提交
- 🔴 文档中出现的类名、方法名、属性名必须能在代码中检索到；代码重命名时同批次修订文档

### 16.5 编码 🔴

- 🔴 `docs/` 下文档同样适用 §1.2 编码规则（UTF-8 无 BOM，全仓强制，此处不降级）

---

## 十七、版本与发布

### 17.1 版本号 🟡

- `Allinone.csproj` 中 `Version` / `FileVersion` / `AssemblyVersion` 三处同步修改
- 语义化版本：主版本（架构/协议不兼容变更）. 次版本（功能新增）. 修订号（Bug 修复）

### 17.2 发布配置 🔴

- Release 发布即 win-x64 自包含单文件（`SelfContained` + `PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`，csproj 已固定，**禁止**改为框架依赖或裁剪模式）
- 发布命令：`dotnet publish Allinone/Allinone.csproj -c Release`，产物在 `publish` 目录

### 17.3 发布前检查清单 🔴

- [ ] 全量单元测试通过（`dotnet test`）
- [ ] Release 构建零警告零错误
- [ ] 发布产物在干净目录冒烟验证：应用启动、各页面导航、无硬件环境下降级提示正常
- [ ] 日志行为符合 6.4：Release 产物不生成 `Logs/` 目录、不产生任何日志输出
- [ ] 新增嵌入资源已按 15.4 验证
- [ ] csproj 版本号三处已更新

---

## 十八、新功能开发流程（端到端 checklist）

> 新增页面 / 服务 / 模块时按序执行，完成后逐项勾选。

**Service 层**：
- [ ] 接口定义放 `Abstractions/`，方法数 ≤ 8 且带 XML 注释（2.2）
- [ ] 实现类遵循 IDisposable 规范（4.1）、异常分层策略（5.1）
- [ ] `App.xaml.cs.RegisterTypes` 完成 DI 注册（2.3）

**ViewModel 层**：
- [ ] 继承 `BindableBase`，实现 `INavigationAware` / `IDestructible` / `IRegionMemberLifetime`（2.4）
- [ ] 按 2.5 判定 KeepAlive；`KeepAlive=false` 页面补齐异步代际守卫（11.3）
- [ ] 异步方法遵循 3.4；UI 更新走 UiDispatcher（3.3）
- [ ] 命令遵循 14.3；EventAggregator 订阅/退订配对（14.2）

**View 层**：
- [ ] XAML 遵循十三章（绑定模式、样式资源、code-behind 约束）
- [ ] 新增页面按十九章固定流程完成 View/VM 配对、DI 注册、日志注入与菜单接入

**收尾**：
- [ ] 新增公共方法有正/反测试用例（12.4）
- [ ] 创建/更新 `docs/views/{PageName}-View.md`（十六章）
- [ ] 新增资产按十五章嵌入并验证
- [ ] 编译零警告 + 全量测试通过 + 本清单逐项复核

---

## 十九、新增页面（View + ViewModel）固定流程

> 新增一个导航页面必须按本流程逐项完成。核心机制：Prism `ViewModelLocator` 按命名约定自动配对 View/VM，`RegisterForNavigation` 注册后 VM 由容器构造——**构造函数声明的 `ILogService`（NLog 的 `LogService` 实现）等依赖即自动注入，VM 内禁止自建日志对象**。

### 19.1 文件与命名约定 🔴

- 文件成对创建：`Views/XxxView.xaml`（+.cs）与 `ViewModels/XxxViewModel.cs`，命名必须满足约定 `XxxView` ↔ `XxxViewModel`（`ViewModelLocator.AutoWireViewModel` 靠此约定配对）
- 每文件一个类型（1.3）；页面专属模型放 `Models/`，不放 VM 同文件

### 19.2 View（XAML）固定要点 🔴

```xml
<UserControl x:Class="Allinone.Views.XxxView"
             xmlns:prism="http://prismlibrary.com/"
             prism:ViewModelLocator.AutoWireViewModel="True">
    <!-- 绑定一律指向 VM 公共属性；code-behind 仅限纯 UI 行为（13.4） -->
</UserControl>
```

- `prism:ViewModelLocator.AutoWireViewModel="True"` 必须设置——DataContext 自动绑定为对应 VM
- View 构造函数只留 `InitializeComponent()`；**禁止**在 code-behind `new` ViewModel

### 19.3 ViewModel 标准骨架 🔴

```csharp
public class XxxViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
{
    private readonly ILogService _log;

    // 日志包装方法（6.2，可选便利写法，非强制）：仅转发到 _log，也可直接调用 _log.Xxx(...)；
    // Debug/Release 输出差异由组合根注册的实现决定
    private void LogDebug(string message) => _log.Debug(message);
    private void LogInfo(string message) => _log.Info(message);
    private void LogWarn(string message) => _log.Warn(message);
    private void LogError(string message) => _log.Error(message);
    private void LogError(Exception ex, string message) => _log.Error(ex, message);

    public XxxViewModel(ILogService log)   // 依赖自动注入：容器解析 LogService（NLog）
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        // 仅字段赋值/命令初始化/观察者注册（2.4）；禁止硬件操作与长耗时任务
    }

    public bool KeepAlive => false;        // 按 2.5 判定：工具页 false / 运行时页 true

    // INavigationAware：OnNavigatedTo 刷新状态；OnNavigatedFrom 取消订阅/停定时器
    // IDestructible：Destroy 兜底释放 CTS/Timer/Task（4.2 三重清理）
    // KeepAlive=false 的页面：跨越 await 的续体必须过 ActivationScope 代际校验（11.3）
}
```

- 🔴 `ILogService` 必经构造注入（10.5 依赖注入原则）；**禁止** `new LogService()`、`LogService.DefaultInstance`（仅限无 DI 通道的基础设施类）、`Debug/Trace/Console.WriteLine`（6.4）
- 🔴 KeepAlive=false 页面异步解析/生成传 `CancellationToken`，`OnNavigatedFrom`/`Destroy` 取消（11.3）

### 19.4 注册与接入（缺一页面无法到达）🔴

1. **DI/导航注册**：`App.xaml.cs.RegisterTypes` 中添加
   ```csharp
   containerRegistry.RegisterForNavigation<XxxView, XxxViewModel>();
   ```
   注册后 Prism 构造 VM 时自动注入 `ILogService` 等构造依赖
2. **侧边栏菜单**：`SidebarViewModel` 菜单集合添加 `MenuItemModel { TargetView = nameof(XxxView), ... }`——导航经 `_regionManager.RequestNavigate(RegionNames.ContentRegion, ...)` 到达
3. **页面文档**：创建 `docs/views/XxxView-View.md`（十六章）

### 19.5 完成自检 🔴

- [ ] View/VM 命名满足配对约定，`AutoWireViewModel` 已设置
- [ ] VM 构造注入 `ILogService` 且非空校验；日志一律经 `_log` 记录（`LogXxx` 包装方法为可选便利写法，非强制）
- [ ] `RegisterForNavigation` + 侧边栏菜单两处登记齐全
- [ ] KeepAlive 已按 2.5 判定；`KeepAlive=false` 页面有 11.3 代际守卫
- [ ] `docs/views/XxxView-View.md` 已创建
- [ ] 编译零警告，应用启动后页面可导航、`Logs/` 有该页日志输出

---

## 二十、版本控制与提交规范

> 🔴 **前置条件（适用范围）**：本章全部条款仅当项目目录处于 Git 仓库内（项目根目录存在 `.git/`）时生效。执行任何 `git commit` / `git push` 前先确认：`Test-Path .git` 为 `True`（或 `git rev-parse --is-inside-work-tree` 返回 `true`）。若不存在 `.git/`（如解压得到的源码副本、发布产物目录、被剔除版本库的交付目录），禁止执行任何提交/推送操作，应停止并提示用户确认当前工作目录。

### 20.1 提交粒度 🔴

- 🔴 **单主题单提交**：一次提交只承载一个 Bug 修复 / 一个功能 / 一类重构；禁止在同一提交中混合语义无关的改动（依据：可独立回滚、可 `git bisect` 二分定位、可 cherry-pick）
- 🔴 修复与"顺手重构"分离提交；同一变更语义的测试适配（如因默认值变更导致的断言更新）随主提交一起提交，不留独立尾巴
- 🟡 提交前运行 `git status` / `git diff --stat` 复核暂存内容，确认无无关文件混入；暂存使用显式路径（`git add <path>`），避免 `git add .` / `git add -A` 误收无关文件与生成物

### 20.2 Commit Message 规范

- 🔴 **主题行（必填，本节唯一强制项）**：一句话概括"模块 + 动作"，中文，如 `UDS 0x78 等待策略重构为 ISO 14229-2 标准语义`；建议 ≤50 字符、**硬上限 72 字符**（`git log --oneline` 与 GitHub 提交列表均按此长度截断），超出的理由与细节一律移入正文；不加句末句号
- 🟡 **正文（可选；存在"为什么"需要交代时建议补全）**：说明**为什么改**与**关键设计取舍**，而非代码流水账；可按逻辑域分节（`小标题：`）；单行宽度建议 ≤72 字符
- 🟡 **验证结论（可选，推荐）**：结尾单独一行记录**实际执行过**的检查结果（如 `验证：dotnet build 0 警告 0 错误；全量测试通过`）；未执行的检查禁止写入；避免写死会随迭代漂移的统计数字（如测试总数），必要时以"全量测试通过"表述
- 🟡 多行消息提交方式（PowerShell 环境禁止 bash heredoc 语法）：
  ```powershell
  # 消息写入临时文件 → git commit -F → 用后删除
  git commit -F .git/COMMIT_MSG_TMP
  Remove-Item .git/COMMIT_MSG_TMP
  ```

### 20.3 提交前置检查 🔴

执行 `git commit` 前必须逐项确认：

- [ ] 处于 Git 仓库内（项目根存在 `.git/`，见本章前置条件；不存在时禁止提交）
- [ ] `dotnet build Allinone/Allinone.csproj` 零警告零错误
- [ ] `dotnet test Allinone.Tests/Allinone.Tests.csproj` 全量通过（联动 §10.4 / §12.3）
- [ ] 文档已同步（架构 MD / `docs/views/*.md`，联动 §11.1 / §16）
- [ ] 回归测试已覆盖修改点（联动 §10.1 / §12.4）
- [ ] 新增/修改的文本文件均为 UTF-8 无 BOM 编码（联动 §1.2；`.editorconfig` 生效范围外的手工创建文件需逐一确认）
- [ ] 工作区无未暂存的遗漏文件（`git status` 干净后再提交）

### 20.4 Push 审批 🔴

- 🔴 **本地 commit 完成后不得自动 push**：必须先向用户展示提交摘要（commit 主题、文件数、增删行数、验证结论），经用户明确 review / approval 后方可执行 `git push`
- 🔴 本仓为单分支模型（直接推 `main`，无 PR 流程）：用户的 push 批准即等价于 Code Review 通过
- 🔴 push 失败（网络 / 凭据问题）重试不超过 1 次，仍失败则如实报告并等待用户处理；禁止静默反复重试或使用 `--force` / `reset --hard` 类破坏性操作
- 🟡 push 成功后向用户回报推送区间（如 `aae559e..f7307a6 main -> main`）