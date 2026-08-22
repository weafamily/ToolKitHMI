# MainWindow 规格文档（主窗口壳）

> 本文档把 `MainWindow` + `MainWindowViewModel` 视为**一个独立应用（应用外壳）**，为全功能自动化测试提供规格依据。所有断言以代码事实为准，关键处标注 `文件:行号`。

| 项目 | 值 |
|---|---|
| View | `ToolKitHMI/Views/MainWindow.xaml`（35 行）+ `MainWindow.xaml.cs`（14 行） |
| ViewModel | `ToolKitHMI/ViewModels/MainWindowViewModel.cs`（24 行） |
| VM 装配 | **构造注入** + 手动 `DataContext = viewModel`（MainWindow.xaml.cs:8-12），**未使用** `AutoWireViewModel` |
| DI 注册 | `Register<MainWindowViewModel>()`（App.xaml.cs:424，瞬态）；Shell 由 `Container.Resolve<MainWindow>()` 创建（App.xaml.cs:87-92） |
| 承载 Region | `SideBarRegion`（MainWindow.xaml:23）、`ContentRegion`（MainWindow.xaml:32），常量见 Constants/RegionNames.cs:7-10 |
| 窗口属性 | `Height=850`、`Width=1400`、`CenterScreen`、`Icon=/Assets/car.ico`、`Background=#EBEDF3`（MainWindow.xaml:8-12） |

---

## 1. 需求规格

### 1.1 视图职责（一句话）

作为应用唯一顶层窗口，提供"左侧导航 + 右侧内容"的双 Region 宿主骨架，并把窗口标题绑定为带版本号的应用名。

### 1.2 用户场景（Use Case）

| UC | 场景 | 交互路径 | 代码依据 |
|---|---|---|---|
| UC-01 | 启动应用 | 屏幕居中弹出 1400×850 窗口，标题 `ToolKit v<版本>`，左栏侧边栏已加载，右栏内容区为空 | App.xaml.cs:87-92；MainWindowViewModel.cs:14；SidebarModule.cs:21 |
| UC-02 | 侧边栏导航 | 点击菜单项 → 右侧 `ContentRegion` 切换为目标视图 | SidebarViewModel.cs:255 `RequestNavigate(ContentRegion, TargetView, callback)` |
| UC-03 | 导航失败可观测 | 目标视图未注册或构造抛异常 | 导航回调记 Error 日志（SidebarViewModel.cs:255-263），窗口不崩溃 |
| UC-04 | 普通异常提示 | 任意页面在 UI 线程抛非致命异常 | 吞掉异常 + 以 `MainWindow` 为 owner 弹「错误」对话框（App.xaml.cs:162-187、311-350） |
| UC-05 | 致命异常终止 | OOM/StackOverflow/AV/SEH/ThreadAbort/纯 `TypeInitializationException` | Fatal 日志后**不吞**（`e.Handled=false`）；后台任务路径直接 `Environment.FailFast`（App.xaml.cs:165-176、195-206） |
| UC-06 | 关闭应用 | 关闭窗口 → 遍历所有 Region 的所有 View 调 `IDestructible.Destroy` | App.xaml.cs:101-133 |

### 1.3 功能清单

| # | 功能 | 实现 | 约束 |
|---|---|---|---|
| F-01 | 双 Region 布局 | `Grid` 两列：列 0 `Width=Auto` 承载 `SideBarRegion`；列 1 `Width=*` 的圆角 `Border` 内承载 `ContentRegion`（MainWindow.xaml:14-33） | Region 名用 `x:Static`，禁止字面量 |
| F-02 | 标题版本号 | `Title = $"ToolKit v{GetVersionString()}"`（MainWindowViewModel.cs:14）；`Title="{Binding Title}"`（MainWindow.xaml:10） | 只读、构造期一次性求值，无 setter/无通知 |
| F-03 | 版本回退链 | `AssemblyInformationalVersion` → `AssemblyName.Version` → `"0.0.0"`（MainWindowViewModel.cs:16-22） | 避免渲染成 4 段 `1.0.0.0` |
| F-04 | 侧边栏装载 | `RegisterViewWithRegion(SideBarRegion, typeof(SidebarView))`（SidebarModule.cs:21） | 模块目录仅注册 `SidebarModule`（App.xaml.cs:352-355） |
| F-05 | 内容区导航目标 | 8 个页面经 `RegisterForNavigation` 注册（App.xaml.cs:427-434） | 启动时 `ContentRegion` 为空，首个视图由点击触发 |
| F-06 | 全局异常三件套 + 退出回收 | `DispatcherUnhandledException` / `TaskScheduler.UnobservedTaskException` / `AppDomain.UnhandledException`（App.xaml.cs:156-231）；`OnExit` 用 `HashSet<object>(ReferenceEqualityComparer)` 去重防重复 `Destroy`（:108-124） | `Interlocked` 幂等注册（:158-159）；单个 `Destroy` 异常隔离为 Debug 输出 |

> **与常见预期的差异**：MainWindow **没有**菜单栏/工具栏/状态栏控件，也没有任何命令。"全局菜单"由 `SidebarView` 实现，"全局状态"由各页面自身 `StatusText` 呈现；壳层唯一对外可见状态是窗口标题。

### 1.4 非功能需求

| 类别 | 要求 | 依据 |
|---|---|---|
| 启动健壮性 | 异常处理器注册早于 `InitializeComponent` 与容器初始化（App 实例构造函数内），保证启动早期异常有日志 | App.xaml.cs:52-60 |
| 日志解耦 | 异常处理器惰性解析 `ILogService`，容器不可用时返回 null 而非二次抛出 | App.xaml.cs:238-250 |
| 弹窗不阻塞 | 错误弹窗经 `Dispatcher.BeginInvoke` 调度，`Interlocked` 互斥防堆叠 | App.xaml.cs:302-349 |
| 依赖加载与资源释放 | 静态构造注册 `AssemblyResolve` 从嵌入式资源加载 TOSUN/Kvaser DLL，失败返回 null 不崩溃；`OnExit` 整体流程与单个 `Destroy` 均包 try/catch，不影响进程退出 | App.xaml.cs:46-85、103-132 |
| 视觉一致性 | 6 个应用级样式字典 + `IconFont` 在 `App.xaml` 合并，供全部视图共享 | App.xaml:7-20 |

---

## 2. 设计

### 2.1 MVVM 结构

```
MainWindow.xaml (Window, Title="{Binding Title}")
  ├─ Grid[列0] ContentControl  RegionName=SideBarRegion ──► SidebarView（SidebarModule 装载，KeepAlive=true）
  └─ Grid[列1] Border→ContentControl RegionName=ContentRegion ──► 8 个可导航页面之一
MainWindow.xaml.cs：构造注入 MainWindowViewModel → DataContext
MainWindowViewModel : BindableBase（无服务依赖、无命令、无 Prism 生命周期接口）
```

### 2.2 状态管理

唯一状态是 `Title`（`public string { get; }`，构造期初始化器一次性求值，不可写、无 `PropertyChanged`）；`BindableBase` 仅为项目约定继承，本类未使用 `SetProperty`。无命令、无 `CanExecute`；未实现 `INavigationAware`/`IDestructible`/`IRegionMemberLifetime`（MainWindowViewModel.cs:6-23）——壳层不参与导航生命周期，`App.OnExit` 的 `Destroy` 遍历只作用于 Region 内视图，对它无效果。

### 2.3 依赖注入

| 类型 | 注册 | 生命周期 | 备注 |
|---|---|---|---|
| `MainWindowViewModel` | App.xaml.cs:424 | 瞬态 | 无构造参数 |
| `MainWindow` | 未显式注册，按具体类型解析（App.xaml.cs:91） | 每次 Resolve 新建 | 构造参数 `MainWindowViewModel` 由容器注入 |
| `IRegionManager` | Prism 内置 | Singleton | `SidebarModule`、`SidebarViewModel`、`App.OnExit` 共用 |
| `SidebarModule` | `ConfigureModuleCatalog`（App.xaml.cs:354） | 模块 | 唯一模块 |

### 2.4 生命周期

| 阶段 | 行为 | 依据 |
|---|---|---|
| 静态/实例构造 | 静态构造注册 `AssemblyResolve`（嵌入式驱动 DLL）；实例构造调 `RegisterGlobalExceptionHandlers()` | App.xaml.cs:46-49、57-60 |
| 引导注册 | `RegisterTypes`（服务 + VM + 8 个导航视图）→ `ConfigureModuleCatalog` → `ConfigureRegionAdapterMappings`（仅 `base`） | App.xaml.cs:352-440 |
| `CreateShell` | 幂等兜底注册 → `Resolve<MainWindow>()` → `DataContext` 赋值 → `Title` 求值 | App.xaml.cs:87-92 |
| 模块初始化 | `SidebarView` 注入 `SideBarRegion` | SidebarModule.cs:19-22 |
| 运行期 | `ContentRegion` 由 `SidebarViewModel.OnNavigate` 切换 | SidebarViewModel.cs:241-264 |
| `OnExit` | 遍历 Region → View → `DataContext as IDestructible` → `Destroy()`（去重 + 异常隔离）→ `base.OnExit` | App.xaml.cs:101-133 |

### 2.5 关键 OOP 决策

1. **Prism Region 宿主（壳与内容解耦）**：Shell 只声明两个 `ContentControl` + Region 名常量，不引用任何具体 View 类型；页面由 `RegisterForNavigation` / `RegisterViewWithRegion` 后置装配，新增页面零改动 Shell（MainWindow.xaml:23/32、App.xaml.cs:427-434）。`{x:Static inf:RegionNames.*}` 让 XAML 与 C# 共用常量源，杜绝拼写漂移。
2. **全局异常三件套 + 分级策略**：三个入口统一走 `FatalExceptionClassifier.IsFatal` —— 致命者 Fatal 日志后崩溃（UI 路径 `e.Handled=false`，Task 路径 `FailFast`），非致命者 Error 日志 + 吞掉 + 弹窗（App.xaml.cs:162-231）。
3. **包装异常递归展开**：`UnwrapToInnerMost` 用 `while` 迭代（不递归，避免自身栈溢出）展开 `AggregateException`/`TypeInitializationException`/`TargetInvocationException`，`ReferenceEquals` 防成环死循环；展开后仍为纯 `TypeInitializationException` 判为致命。P0 提取：分级逻辑自 App 私有方法迁移至公共工具类 `Globals/FatalExceptionClassifier.cs`，ViewModel/Service 层 `catch (Exception)` 经异常过滤器 `when (!IsFatal(ex))` 复用同一分级标准（FatalExceptionClassifier.cs:24-90）。
4. **注册幂等 + 日志惰性 + 弹窗防堆叠**：`Interlocked.Exchange` 保证处理器只注册一次；`ResolveLog()` 容器不可用时返回 null；`_errorDialogShowing` 互斥且弹窗绑定 `MainWindow` owner（App.xaml.cs:158-159、238-250、302-341）。
5. **退出兜底销毁**：Prism 仅在 Region 移除视图时调 `Destroy`，故 `OnExit` 主动补齐持久化页面（KeepAlive=true）的资源释放（App.xaml.cs:94-100）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| Shell 视图 + code-behind | Views/MainWindow.xaml、MainWindow.xaml.cs | 两列 Grid + 两个 Region 宿主 + 窗口外观；`InitializeComponent` 后赋 `DataContext` | `SideBarRegion`(xaml:23)、`ContentRegion`(xaml:32)、构造参数 `MainWindowViewModel`(cs:8) |
| Shell ViewModel | ViewModels/MainWindowViewModel.cs | 提供 `Title` | `GetVersionString()`(:16-22) |
| 应用宿主 | App.xaml.cs | DI 注册、模块目录、Shell 创建、全局异常、退出清理 | `CreateShell`(:87)、`OnExit`(:101)、`RegisterGlobalExceptionHandlers`(:160) |
| 致命异常分级 | Globals/FatalExceptionClassifier.cs | 致命异常判定（OOM/SEH/StackOverflow 等）+ 包装链递归展开；App 全局处理器与 VM/Service 层 `catch` 异常过滤器共用 | `IsFatal`(:31)、`UnwrapToInnerMost`(:66) |
| 侧边栏模块 | Modules/SidebarModule.cs | 把 `SidebarView` 注册进 `SideBarRegion` | `OnInitialized`(:19-22) |
| 导航发起方 | ViewModels/SidebarViewModel.cs | `RequestNavigate` 到 `ContentRegion` + 失败日志 | `OnNavigate`(:241-264)、`KeepAlive=true`(:285) |
| 常量与资源 | Constants/RegionNames.cs、App.xaml | Region 名常量；6 个样式字典 + `IconFont` | RegionNames:7/10、App.xaml:7-20 |

### 3.2 关键方法流程

**初始化（启动）**：`static App()` 注册 `AssemblyResolve` → `new App()` 首次注册异常三件套（标志置 1）→ `RegisterTypes`/`ConfigureModuleCatalog` → `CreateShell()` 幂等兜底注册后 `Resolve<MainWindow>()`，构造注入 VM 并求值 `Title` → 模块初始化装载 `SidebarView` → 窗口居中显示，`ContentRegion` 为空。

**导航（运行期）**：
1. 点击菜单项 → `OnNavigate(item)`；`item==null` / `IsGroup` / `TargetView` 为空 → 直接返回（SidebarViewModel.cs:243-244）；
2. 刷新全部菜单项 `IsSelected` 高亮（:249-252）→ `RequestNavigate(ContentRegion, item.TargetView, callback)`；
3. 回调检查 `result.Success`，失败记 Error 日志（`result.Exception?.Message` 或 `"未知原因"`）；
4. 目标页 `IsNavigationTarget=true` 时复用实例；`KeepAlive=false` 的页面（如 HWA 代码生成页）离开时被移除并触发 `Destroy`。

**退出**：`TryResolveRegionManager()`（`IsRegistered`+`Resolve`，异常/未注册返回 null，App.xaml.cs:139-148）→ `Regions.ToList()` / `Views.ToList()` 双层快照 → `(view as FrameworkElement)?.DataContext is IDestructible` 且首次出现（`HashSet` 去重）→ `Destroy()`；单个失败仅 `Debug.WriteLine`，整体失败被外层 catch 兜住 → `base.OnExit(e)`。

### 3.3 模块依赖图

```
App (PrismApplication)
 ├─ RegisterTypes ──► 全部 Service / ViewModel / 8 个 RegisterForNavigation
 ├─ ConfigureModuleCatalog ──► SidebarModule ──► IRegionManager.RegisterViewWithRegion(SideBarRegion)
 ├─ CreateShell ──► MainWindow ──► MainWindowViewModel（构造注入，无下游依赖）
 │        ├─ SideBarRegion ◄── SidebarView / SidebarViewModel ──► IRegionManager.RequestNavigate
 │        └─ ContentRegion ◄── InputData / OutputData / AnalogData / HwaCodeGeneration /
 │                             CanTool / UdsTool / HwaJsonGeneration / Excel2NvmSignal
 ├─ 全局异常三件套 ──► ResolveLog() ⇢ ILogService（惰性、可缺失）
 └─ OnExit ──► IRegionManager.Regions ⇢ IDestructible.Destroy()

依赖方向：Shell 不依赖任何具体页面，页面不依赖 Shell，两者只通过 Region 名常量耦合。
```

### 3.4 线程模型

| 工作 | 线程 | 说明 |
|---|---|---|
| Shell 构造 / `Title` 求值 / Region 装载 / 导航 / `OnExit` 清理 | UI（主 STA） | `RequestNavigate` 同步执行，回调也在 UI 线程；清理顺序遍历并逐个隔离异常 |
| `DispatcherUnhandledException` | UI | 判级 → 日志 → 吞或不吞 |
| `TaskScheduler.UnobservedTaskException` | 终结器/线程池线程 | 致命 → `FailFast`；非致命 → Error + `SetObserved` |
| `AppDomain.UnhandledException` | 抛异常的任意线程 | 仅 Fatal 日志，无法阻止进程终止；错误弹窗经 `Dispatcher.BeginInvoke` 封送回 UI 并带 owner |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 说明 |
|---|---|---|
| `Title` | `public string Title { get; }` | `"ToolKit v" + 版本串`；不可写、无通知 |
| `GetVersionString` | `private static string` | 三级回退，见 §4.3 |

无命令、无事件、无公共方法、无依赖服务 —— 全项目最薄的 ViewModel（24 行）。

### 4.2 依赖服务调用

| 消费方 | 服务/接口 | 方法 | 用途 | 依据 |
|---|---|---|---|---|
| `MainWindow`（View） | `MainWindowViewModel` | 构造注入 | 赋 `DataContext`（VM 自身不依赖任何 Service，MainWindowViewModel.cs:6-23） | MainWindow.xaml.cs:8-12 |
| `SidebarModule` | `IRegionManager` | `RegisterViewWithRegion` | 装载侧边栏 | SidebarModule.cs:21 |
| `SidebarViewModel` | `IRegionManager` | `RequestNavigate(region, target, callback)` | 内容区导航 | SidebarViewModel.cs:255 |
| `App` | `IRegionManager` | `IsRegistered` / `Resolve` / `Regions` | 退出清理 | App.xaml.cs:109-111、139-148 |
| `App` | `ILogService` | `Fatal` / `Error` | 全局异常日志（惰性解析，可为 null） | App.xaml.cs:169/180/199/211/224 |

### 4.3 契约细节

**版本串解析**（MainWindowViewModel.cs:16-22）：优先 `AssemblyInformationalVersionAttribute.InformationalVersion`（对应 csproj `<Version>1.0.0</Version>`，ToolKitHMI.csproj:15，SDK 可能追加 `+<commit>`）→ 回退 `Assembly.GetName().Version?.ToString()`（4 段 `1.0.0.0`）→ 兜底 `"0.0.0"`。

**Region 契约**：`SideBarRegion`（列 0 `ContentControl`，`RegisterViewWithRegion` 装载 `SidebarView`，`KeepAlive=true`）；`ContentRegion`（列 1 圆角 `Border` 内 `ContentControl`，`RequestNavigate` 装载 8 个已注册页面之一，启动时为空）。

**致命异常集合**（App.xaml.cs:258-272）：`StackOverflowException`、`OutOfMemoryException`、`SEHException`、`ThreadAbortException`、`AccessViolationException`、展开后仍为 `TypeInitializationException`。

---

## 5. 文件交互格式

MainWindow 自身**不读写任何数据文件**，仅间接消费下列资源：

| 类型 | 路径/来源 | 用途 | 约束 |
|---|---|---|---|
| 窗口图标 + 样式资源 | `/Assets/car.ico`（MainWindow.xaml:11）；`Styles/*.xaml` 6 个 + `IconFont`（App.xaml:10-18） | 标题栏/任务栏图标；应用级视觉资源 | 必须作为 Resource 打包；缺失或语法错误 → 启动期 XAML/资源解析异常，由构造期已注册的处理器记录 |
| 程序集版本 | 自身程序集元数据 | 标题版本号 | `<Version>1.0.0</Version>`（ToolKitHMI.csproj:15），发布时由 `publish.ps1` 注入 |
| 嵌入式驱动 DLL | 清单资源（`Interop.TSMasterAPI` / `Kvaser.CanLib` / `Kvaser.KvrLib`） | 独立 EXE 发布时按需加载 | 流长度须 `>0 且 ≤ int.MaxValue`，否则返回 null（App.xaml.cs:74-75） |
| 编码约定 | 全项目 UTF-8 无 BOM；运行时 `System.Text.Encoding.Default=true`（ToolKitHMI.csproj:89） | 避免中文 Windows 上 GBK 乱码 | 本页无文件 IO，仅继承约定 |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-MW-001 | 可反射当前程序集 | 读 `new MainWindowViewModel().Title` 两次 | 以 `"ToolKit v"` 开头、版本串非空、两次值相等（只读初始化器无重复计算） |
| TC-MW-002 | 同上 | 断言版本来源 | `AssemblyInformationalVersion` 存在时，`Title` 中版本串等于该特性值（非 `x.y.z.0` 形式） |
| TC-MW-004 | `[Collection("WpfDispatcher")]` UI 线程 | `new MainWindow(new MainWindowViewModel())` | 构造成功；`DataContext` 与传入实例引用相等；`Title == vm.Title`；`Width==1400`、`Height==850`、`WindowStartupLocation==CenterScreen` |
| TC-MW-006 | 承接 004 | 遍历可视树查 `RegionManager.RegionNameProperty`，并读 `RegionNames` 常量 | 恰好 2 个宿主，值分别为 `"SideBarRegion"` 与 `"ContentRegion"`，与常量一致（防漂移） |
| TC-MW-008 | mock `IRegionManager` | `new SidebarModule(mock).OnInitialized(null)` | 收到一次 `RegisterViewWithRegion("SideBarRegion", typeof(SidebarView))` |
| TC-MW-009 | mock `IRegionManager`，回调返回 `Success=true` | 触发 `SidebarViewModel` 导航（非分组项） | 调用参数为 `("ContentRegion", item.TargetView, callback)`；无 Error 日志 |
| TC-MW-010 | 同上，回调返回 `Success=false` + Exception | 触发导航 | `ILogService.Error` 调用一次，消息含 `导航失败` 与目标视图名 |
| TC-MW-011 | 同上 | 对 `IsGroup=true` 或 `TargetView` 为空的项触发导航 | `RequestNavigate` **零调用** |
| TC-MW-012 | 直调 `FatalExceptionClassifier.IsFatal`（P0 提取后为公共 API，无需反射） | 依次传 `OutOfMemoryException` / `StackOverflowException` / `AccessViolationException` / `SEHException` / `ThreadAbortException` | 每例返回 `true` |
| TC-MW-013 | 同上 | 传 `AggregateException(OOM)`、`TargetInvocationException(AV)`、`TypeInitializationException("T", null)` | 每例返回 `true`（递归展开 + 纯包装判致命） |
| TC-MW-014 | 同上 | 传 `new InvalidOperationException()` | 返回 `false` |
| TC-MW-015 | 直调 `FatalExceptionClassifier.IsFatal` | 传空 `AggregateException`（`InnerExceptions.Count==0`）与 `InnerException` 指向自身的异常 | 均原样返回同一引用且不死循环 |
| TC-MW-016 | 新建 `App` 实例（不启动） | 连续两次反射调 `RegisterGlobalExceptionHandlers` | `DispatcherUnhandledException` 订阅数不增加（幂等） |
| TC-MW-017 | `App` 实例，容器未初始化/未注册 | 反射调 `ResolveLog()` 与 `TryResolveRegionManager()` | 均返回 `null`，不抛异常 |
| TC-MW-018 | 假 `IRegionManager`：1 Region、1 View（`DataContext` 实现 `IDestructible`） | 调 `OnExit` | 该 VM 的 `Destroy()` 被调用恰好 1 次 |
| TC-MW-019 | 同一 VM 实例出现在 2 个 Region 的 View 上 | 调 `OnExit` | `Destroy()` 仍只调用 1 次（`HashSet` 去重） |
| TC-MW-020 | 一个 VM 的 `Destroy()` 抛异常，另一个正常 | 调 `OnExit` | 两个 `Destroy` 都被调用；`OnExit` 不抛出 |
| TC-MW-021 | 完整容器 | 校验 8 个导航键（`InputDataView`/`OutputDataView`/`AnalogDataView`/`HwaCodeGenerationView`/`CanToolView`/`UdsToolView`/`HwaJsonGenerationView`/`Excel2NvmSignalView`） | 全部可 `Resolve` 成功 |
| TC-MW-022 | 反射 `App.LoadEmbeddedAssembly` | 传不存在的程序集名 | 返回 `null`，不抛异常 |
| TC-MW-023 | 集成（可选，需 UI 会话） | 启动后依次点击每个菜单项 | 左栏 `SidebarView` 已渲染；每次 `ContentRegion.ActiveViews` 含且仅含目标视图类型；无 Error 日志 |

### 6.2 边界与异常场景

| 场景 | 触发方式 | 期望行为 | 依据 |
|---|---|---|---|
| 版本特性缺失 | 剥离 `AssemblyInformationalVersionAttribute` | 回退 `AssemblyVersion`；两者皆无 → `"0.0.0"`，`Title` 仍非空 | MainWindowViewModel.cs:19-21 |
| 导航目标未注册 / 页面构造抛异常 | `RequestNavigate` 未注册键；目标 VM 构造抛 `ArgumentNullException` | 回调 `Success=false` → Error 日志；不冒泡为未处理异常，其它 Region 不受影响 | SidebarViewModel.cs:258-262 |
| UI 线程非致命异常 | 页面命令内抛 `InvalidOperationException` | `e.Handled=true` + Error 日志 + 单个「错误」弹窗（含"建议保存数据后重启"文案） | App.xaml.cs:178-186、331-332 |
| 异常风暴 / 无 UI 上下文 | 连续抛多个非致命异常；`Application.Current` 为 null（应用关闭中） | 只弹一个对话框其余仅日志，关闭后标志复位可再弹；无 UI 上下文时放弃弹窗并复位标志，不抛异常 | App.xaml.cs:314-323、344-348 |
| UI 线程致命异常 | 抛 `OutOfMemoryException` | Fatal 日志；`e.Handled=false`；进程崩溃且不弹窗 | App.xaml.cs:165-176 |
| 后台任务异常 | fire-and-forget 中抛致命/非致命异常 | 致命：Fatal + `SetObserved()` + `FailFast`；非致命：Error + `SetObserved()`，进程继续 | App.xaml.cs:195-215 |
| 日志服务不可用 / 嵌入式 DLL 缺失或超大 | 容器未就绪或 `Resolve` 抛异常；资源流为 null 或长度非法 | `ResolveLog()` 返回 null → `?.` 短路 → 处理链继续；`LoadEmbeddedAssembly` 返回 null 交回 CLR 常规探测，均不崩溃 | App.xaml.cs:72-79、238-250 |
| 退出期 Region 不可用或并发变更 | 启动失败后退出；退出时其它逻辑移除视图 | `TryResolveRegionManager()` 返回 null 则跳过清理；已 `ToList()` 快照，不抛 `InvalidOperationException` | App.xaml.cs:105-125 |

### 6.3 可测性说明

| 项 | 说明 |
|---|---|
| 无 mock 依赖 | `MainWindowViewModel` 无构造参数，可直接 `new`，是最易测的 VM |
| Mock 点 | `IRegionManager`（导航与退出清理）、`ILogService`（异常/导航日志）、`IDestructible`（退出清理断言） |
| UI 线程要求 | 实例化 `MainWindow`、遍历可视树须在 STA/Dispatcher 环境：`[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync`（基线用法见 `ToolKitHMI.Tests/ViewModels/HwaParseBackgroundTests.cs:23、62`） |
| 私有静态方法 | `LoadEmbeddedAssembly` 为 `private static`，需 `BindingFlags.Static \| NonPublic` 反射（P0 提取后 `IsFatalException`/`UnwrapToInnerMost` 已迁移至公共 `FatalExceptionClassifier`，测试直调公共 API 无反射脆性） |
| `OnExit` 可测性 | `protected override void OnExit(ExitEventArgs)`：需继承 `App` 的测试子类或反射调用，并注入含假 Region/View 的 `IRegionManager` |
| 不宜自动化 | 真实 `MessageBox.Show`（模态阻塞）与 `Environment.FailFast`（终止进程）不可在测试进程内直接触发，应通过 `FatalExceptionClassifier.IsFatal` 分级判定 + 日志断言间接覆盖 |
| 既有基线 | `ToolKitHMI.Tests` 目前无 MainWindow/App 专项用例 —— 本章 TC-MW-001~022 全部为新增覆盖点 |
