# SidebarView 规格文档（侧边栏导航页）

> 视图：`Allinone/Views/SidebarView.xaml`（429 行）+ `SidebarView.xaml.cs`（12 行，仅 `InitializeComponent`）
> ViewModel：`Allinone/ViewModels/SidebarViewModel.cs`（295 行）
> 模块注册：`Modules/SidebarModule.cs:21` → `RegisterViewWithRegion(RegionNames.SideBarRegion, typeof(SidebarView))`
> 宿主：`Views/MainWindow.xaml` 左列 `ContentControl`（`SideBarRegion`），导航目标落到右列 `ContentRegion`
> 本文档把 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

以「分组 + 子项」两级菜单树承载全应用导航入口，支持侧边栏展开/折叠与分组折叠，并把用户点击转换为 Prism 对 `ContentRegion` 的 `RequestNavigate` 调用，同时维护唯一选中高亮。

### 1.2 用户场景（Use Case）

| UC | 场景 | 前置 | 主流程 | 结果 |
|---|---|---|---|---|
| UC-SB-01 | 应用启动默认落地 | 应用启动、Sidebar 模块初始化 | 自动选中第一个子项 | 「CAN」高亮，`ContentRegion` 显示 `CanToolView` |
| UC-SB-02 | 切换功能页 | 侧边栏可见 | 点击任一子项（如 ANALOG） | 该项高亮（其余取消），导航到对应 View |
| UC-SB-03 | 折叠侧边栏取得更大内容区 | 侧边栏展开（默认折叠） | 点击顶部汉堡按钮 | 宽度 220 ↔ 56 切换，标题/分隔线/分组标题隐藏，仅留放大图标 |
| UC-SB-04 | 折叠某个分组 | 侧边栏展开 | 点击分组标题 | 该分组子项隐藏，箭头由 0° 转 -90° |
| UC-SB-05 | 折叠态直接切页 | 侧边栏折叠 | 点击图标 | 正常导航（折叠态直接铺开所有子项图标，不显示分组标题） |
| UC-SB-06 | 导航失败可诊断 | 目标 View 未注册或 Region 未就绪 | 点击子项 | 高亮已更新，Error 日志记录 `导航失败: {TargetView} — {原因}`，不弹窗、不崩溃 |
| UC-SB-07 | 长期驻留 | 任意导航往复 | 反复切换页面 | Sidebar 实例常驻（`KeepAlive=true`），菜单状态（展开/折叠/选中）保持 |

### 1.3 功能清单

| # | 功能 | 触发 | 实现位置 | 说明 |
|---|---|---|---|---|
| F-01 | 构建菜单树（3 分组 / 8 子项） | 构造函数 | `SidebarViewModel.cs:46, 113-230` | 硬编码，不读配置文件 |
| F-02 | 默认选中并导航首项 | 构造函数末尾 | `SidebarViewModel.cs:223-229` | 首项 = 「CAN」→ `CanToolView` |
| F-03 | 侧边栏展开/折叠 | 汉堡按钮 | `SidebarViewModel.cs:84-88`；`SidebarView.xaml:385` | `IsSidebarExpanded` 默认 `false`（:23） |
| F-04 | 分组展开/折叠 | 分组标题左键 | `SidebarViewModel.cs:91-95`；`SidebarView.xaml:131-136` | 仅 `IsGroup==true` 生效 |
| F-05 | 选中子项 | 子项左键（展开态/折叠态两套模板） | `SidebarViewModel.cs:98-102`；`SidebarView.xaml:178, 303` | 分组项被显式拒绝 |
| F-06 | Prism 导航 | `SelectedItem` 变更 | `SidebarViewModel.cs:58-62, 241-264` | `RequestNavigate(ContentRegion, TargetView, callback)` |
| F-07 | 唯一高亮维护 | 导航时 | `SidebarViewModel.cs:249-252` | 遍历全部子项设 `IsSelected` |
| F-08 | 导航结果回调校验 | 导航完成 | `SidebarViewModel.cs:255-263` | Prism 9：`INavigationResult.Success` / `.Exception` |
| F-09 | 三态图标渲染 | 数据绑定 | `SidebarView.xaml:190-234, 307-348` | `IconKind`：FontIcon（默认）/ Geometry / Image |
| F-10 | 宽度/箭头/可见性转换 | 数据绑定 | `Converters/ExpandToWidthConverter.cs`、`ExpandToAngleConverter.cs`、`BoolToVisibilityConverter.cs` | 单向（`ConvertBack` 抛 `NotSupportedException`） |
| F-11 | 覆盖式滚动条 | 模板 | `SidebarView.xaml:53-123` | 折叠态窄宽下避免滚动条挤压图标 |
| F-12 | 生命周期契约 | Prism | `SidebarViewModel.cs:270-293` | `KeepAlive=true`；`Destroy` 空实现（无资源） |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能 | 菜单项固定 8 个，`ItemsControl` 不启用虚拟化即可（无大数据） | `SidebarView.xaml:412-425` |
| 性能 | 转换器为单例静态实例，避免每次绑定新建 | 各转换器 `public static readonly ... Instance` |
| 线程 | 全部逻辑在 UI 线程同步执行；无 Timer / Task / 锁 | `SidebarViewModel.cs` 全文无 `async`/`Task`/`lock` |
| 异常 | 导航失败只记日志，不抛出、不弹窗；`result` 为 null 也安全 | `SidebarViewModel.cs:258-262` |
| 资源 | 无订阅、无 Timer、无 CTS → `Destroy` 空实现符合接口契约 | `SidebarViewModel.cs:289-293` |
| 生命周期 | 常驻页：`KeepAlive => true` | `SidebarViewModel.cs:285` |
| 可靠性 | 构造参数非空校验 | `SidebarViewModel.cs:37-38` |
| 日志 | Debug/Info/Warn 受 `ENABLE_LOG_SIDEBAR` 控制，Error 始终输出 | `SidebarViewModel.cs:25-32`；`Allinone.csproj:8` |
| 一致性 | `TargetView` 字符串必须与 `App.xaml.cs` 的 `RegisterForNavigation` 名称一致 | `App.xaml.cs:427-434` |

---

## 2. 设计

### 2.1 MVVM 结构

```
MainWindow.xaml
   ├─ ContentControl RegionName=SideBarRegion ──> SidebarView（由 SidebarModule 注册）
   └─ ContentControl RegionName=ContentRegion  <── 导航目标落点

SidebarView.xaml（纯模板 + 行为触发，无 code-behind 逻辑）
    │ prism:ViewModelLocator.AutoWireViewModel=True   (SidebarView.xaml:10)
    ▼
SidebarViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime  (:18)
    ├── IRegionManager  —— RequestNavigate（唯一导航出口）
    └── ILogService     —— 分级日志
数据：MenuItems: ObservableCollection<MenuItemModel>（分组）→ Children（子项）
```

View 通过 `Microsoft.Xaml.Behaviors` 的 `EventTrigger(MouseLeftButtonDown) + InvokeCommandAction` 把点击转为命令（`SidebarView.xaml:131-136, 176-181, 301-306`），并以 `RelativeSource AncestorType=UserControl` 定位 `DataContext` 上的命令——模板内的数据项是 `MenuItemModel`，命令在 ViewModel 上，这是绑定路径的关键设计。

### 2.2 状态管理

| 状态 | 类型 | 默认 | 变更来源 | 影响 |
|---|---|---|---|---|
| `MenuItems` | `ObservableCollection<MenuItemModel>`（:50） | 3 个分组 | 构造函数一次性构建 | 顶层 `ItemsControl.ItemsSource` |
| `SelectedItem` | `MenuItemModel?`（:53-63） | 首个子项 | `SelectItem` 命令 | setter 内联触发 `OnNavigate` |
| `IsSidebarExpanded` | `bool`（:23, :66-70） | `false`（启动即折叠） | `ToggleSidebar` | 根 `Border.Width`、标题/分隔线可见性、`ItemTemplate` 切换 |
| `MenuItemModel.IsSelected` | `bool`（`MenuItemModel.cs:41-45`） | false | `OnNavigate` 统一刷新 | 背景、左侧 3px 强调边、字重、图标颜色、右侧指示方块 |
| `MenuItemModel.IsExpanded` | `bool`（`MenuItemModel.cs:48-52`） | `true` | `ToggleGroup` | 展开态子项 `ItemsControl` 可见性 + 箭头角度 |
| `MenuItemModel.IsPersistent` | `bool`（`MenuItemModel.cs:64`） | 按项设定 | 静态数据 | **仅设计意图标记 + 日志文案**，不参与运行逻辑 |

**命令集**（均在构造函数初始化，`SidebarViewModel.cs:41-43`）：

| 命令 | 类型 | 参数 | 处理 |
|---|---|---|---|
| `ToggleSidebarCommand` | `DelegateCommand` | 无 | `ToggleSidebar()`（:84） |
| `ToggleGroupCommand` | `DelegateCommand<MenuItemModel?>` | 分组项 | `ToggleGroup()`（:91） |
| `SelectItemCommand` | `DelegateCommand<MenuItemModel?>` | 子项 | `SelectItem()`（:98） |

三个命令均未设置 `CanExecute` 断言，恒可执行；非法参数（null / 分组 / 子项混淆）在处理函数内做卫语句过滤。

### 2.3 依赖注入

| 依赖 | 注册位置 | 生命周期 | 用途 |
|---|---|---|---|
| `IRegionManager` | Prism 内建 | Singleton | `RequestNavigate` |
| `ILogService` | `App.xaml.cs:360` | Singleton | 日志 |
| `SidebarViewModel` | `App.xaml.cs:423`（`Register<SidebarViewModel>()`） | Transient 注册，但视图常驻 Region 故实际只解析一次 | AutoWire |
| `SidebarView` | `SidebarModule.cs:21`（`RegisterViewWithRegion`） | Region 视图 | 左侧栏加载 |
| 模块 | `App.xaml.cs:354`（`AddModule<SidebarModule>()`） | 启动期初始化 | 视图注入 Region |

### 2.4 生命周期（常驻页 vs Analog 非持久化页）

| 维度 | SidebarView（本页） | AnalogDataView（对比） |
|---|---|---|
| `IRegionMemberLifetime.KeepAlive` | `true`（:285） | `false`（`AnalogDataViewModel.cs:288`） |
| 进入方式 | 模块初始化时 `RegisterViewWithRegion` 注入，非按需导航 | 每次 `RequestNavigate` 解析新实例 |
| 实例数量 | 应用生命周期内 1 个 | 每次进入 1 个新实例，离开即弃 |
| `OnNavigatedTo/From` | 仅记 Debug 日志（:270-280），不承担初始化/清理 | 承担配置加载、观察者注册/注销 |
| `Destroy()` | 空实现（无 Timer/CTS/订阅，:289-293） | 注销观察者 + 复位行状态 |
| 状态保持 | 展开态、分组折叠态、选中项跨导航保持 | 无状态保持（重新加载配置） |
| 资源风险 | 无（无外部资源持有） | 观察者泄漏风险 → 由 `ActivationScope` + 双重清理防护 |

> 一致性说明：`MenuItemModel.IsPersistent`（`MenuItemModel.cs:57-64`）与 `InitializeMenu` 注释（`SidebarViewModel.cs:110-112`）称"生命周期由 `IsNavigationTarget` 决定、所有页面均被缓存"，该注释相对当前实现已过时——各 ViewModel 已实现 `IRegionMemberLifetime.KeepAlive`（CAN/UDS/Sidebar = true，Input/Output/Analog/工具页 = false），恰好与 `IsPersistent` 取值一致但不存在代码关联。测试断言应以各 VM 的 `KeepAlive` 为准。

### 2.5 关键 OOP 决策

1. **菜单分组折叠的组合结构**：`MenuItemModel` 自身既是分组也是子项（`IsGroup` + `Children`，`MenuItemModel.cs:38, 55`），组合模式的轻量实现——只有两级、无递归模板，因此展开态用 `GroupTemplate`（标题 + 子项 `ItemsControl`，`SidebarView.xaml:281-289`）静态嵌套即可，避免 `HierarchicalDataTemplate` 的开销。
2. **展开/折叠双模板切换**：顶层 `ItemsControl` 用 `Style.Triggers` 依 `IsSidebarExpanded` 在 `GroupTemplate` 与 `CollapsedGroupTemplate` 间切换（`SidebarView.xaml:415-424`）。折叠态模板**直接铺开 `Children` 且不渲染分组标题**（:364-367），因此折叠态下 `IsExpanded` 不影响可见性、`ToggleGroupCommand` 也无入口——这是刻意的信息密度取舍。
3. **图标渲染策略（`ContentControl` + `DataTrigger`）**：默认字体图标（`IconFont` = `Segoe MDL2 Assets`，`App.xaml:18`），`IconKind==Geometry` 换 `Path`，`IconKind==Image` 换 `Image`（`SidebarView.xaml:194-233`）。当前所有子项均为 `Image`（pack 相对路径 `/Allinone;component/Assets/*.png`），汉堡按钮用字体图标 `&#xE700;`（:388）。
4. **导航单出口**：只有 `SelectedItem` 的 setter 会调用 `OnNavigate`（:58-62），`SelectItem` 命令只负责合法性过滤后赋值（:100-101）。由 `SetProperty` 的相等判断天然去重——**重复点击同一项不会重复导航**。
5. **导航结果回调而非返回值**：`RequestNavigate` 的第三参回调判定 `result == null || !result.Success` 并记录 `result?.Exception?.Message`（:255-263），适配 Prism 9 的 `INavigationResult` 属性改名（注释 :257）。
6. **条件编译日志包装**：`[Conditional("ENABLE_LOG_SIDEBAR")]` 修饰 `LogDebug/LogInfo/LogWarn`（:25-30），未定义符号时调用点被编译期擦除，零运行时开销；`LogError` 无条件保留（:31-32）。
7. **单向转换器 + 静态单例**：四个转换器均暴露 `Instance` 并在 XAML 用 `{x:Static ...Instance}`（如 :372），`ConvertBack` 一律抛 `NotSupportedException`，从类型层面约束只读绑定（AGENTS 9.3 建议 OneWay）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图模板 | `Views/SidebarView.xaml` | 颜色资源、5 个 DataTemplate、2 个滚动条样式、主布局 | :128 / :169 / :281 / :294 / :364 |
| 视图代码 | `Views/SidebarView.xaml.cs` | 仅 `InitializeComponent`（无事件处理、无逻辑） | :7-10 |
| ViewModel | `ViewModels/SidebarViewModel.cs` | 菜单构建、命令、导航、高亮 | 见 3.2 |
| 菜单模型 | `Models/MenuItemModel.cs` | `Title/IconKind/Icon/TargetView/IsGroup/IsSelected/IsExpanded/Children/IsPersistent` | :20-65 |
| 图标枚举 | `Models/MenuItemModel.cs:7-15` | `MenuIconType`：Geometry / Image / FontIcon | 默认 `FontIcon`（:29） |
| 模块 | `Modules/SidebarModule.cs` | 把视图注册到 `SideBarRegion` | :19-22 |
| 区域常量 | `Constants/RegionNames.cs` | `SideBarRegion` / `ContentRegion` | :7, :10 |
| 转换器 | `Converters/ExpandToWidthConverter.cs` | true→220.0，false→56.0 | `Convert` |
| 转换器 | `Converters/ExpandToAngleConverter.cs` | true→0.0，false→-90.0 | `Convert` |
| 转换器 | `Converters/BoolToVisibilityConverter.cs` | true→Visible，false→Collapsed | `Convert` |
| 转换器 | `Converters/BoolToIconColorConverter.cs` | 选中→#1A1C2E，未选中→#7A7D8C | 预建 `SolidColorBrush` |

### 3.2 关键方法流程

**A. `InitializeMenu()`（:113-230，构造函数中调用）**

1. 追加分组「通信工具」（:118-144）：`CAN` → `CanToolView`（`IsPersistent=true`）、`UDS` → `UdsToolView`（true）。
2. 追加分组「输入采集输出控制」（:147-182）：`INPUT` → `InputDataView`、`OUTPUT` → `OutputDataView`、`ANALOG` → `AnalogDataView`（均 `IsPersistent=false`）。
3. 追加分组「工具箱」（:185-220）：`HWA测试配置工具` → `HwaJsonGenerationView`、`ENUM代码生成工具` → `HwaCodeGenerationView`、`EPRM信号提取工具` → `Excel2NvmSignalView`。
4. 三个分组均 `IsGroup=true`、`IsExpanded=true`；子项 `IconKind=Image` 且 `Icon` 为 pack 相对路径。
5. `MenuItems.SelectMany(g => g.Children).FirstOrDefault()` 取首项（:223）→ 设 `IsSelected=true` → 赋值 `SelectedItem` → **在构造函数阶段即触发一次 `RequestNavigate`**（:226-228）+ Info 日志。

**B. `ToggleSidebar()`（:84-88）**：取反 `IsSidebarExpanded` → `SetProperty` 触发 `PropertyChanged` → 根 `Border.Width` 220/56、`Allinone` 标题与分隔线可见性、顶层 `ItemTemplate` 切换 → Info 日志"侧边栏 展开/折叠"。

**C. `ToggleGroup(group)`（:91-95）**：`group != null && group.IsGroup` → 取反 `IsExpanded`；否则静默忽略（无日志）。UI 侧联动：子项 `ItemsControl.Visibility`（:287）与箭头 `RotateTransform.Angle`（:160-161，`CenterX=4, CenterY=3`）。

**D. `SelectItem(item)`（:98-102）→ `SelectedItem` setter（:53-63）→ `OnNavigate(item)`（:241-264）**

1. `SelectItem`：`item != null && !item.IsGroup` 才赋值给 `SelectedItem`（分组点击不导航）。
2. setter：`SetProperty` 返回 true（引用变化）且 `value != null && !value.IsGroup` → 调用 `OnNavigate`。
3. `OnNavigate` 卫语句：`item == null || item.IsGroup || string.IsNullOrEmpty(item.TargetView)` → 直接返回（:243-244）。
4. Info 日志：`导航到: {Title} ({TargetView}) [持久化={IsPersistent}]`（:246）。
5. 高亮刷新：遍历 `MenuItems.SelectMany(g => g.Children)`，`menuItem.IsSelected = (menuItem == item)`（:249-252）——**引用相等**判定，保证全局唯一高亮。
6. `_regionManager.RequestNavigate(RegionNames.ContentRegion, item.TargetView, callback)`（:255）；回调中 `result == null || !result.Success` → `LogError($"导航失败: {TargetView} — {error}")`，`error = result?.Exception?.Message ?? "未知原因"`（:258-262）。

**E. `INavigationAware` / `IDestructible`（:270-293）**：`OnNavigatedTo`、`OnNavigatedFrom` 仅 Debug 日志（Sidebar 作为 Region 注册视图，通常不经导航管道）；`IsNavigationTarget` 恒 `true`（:275）；`KeepAlive` 恒 `true`（:285）；`Destroy()` 仅 Debug 日志（:289-293）。

### 3.3 模块依赖图

```
App.ConfigureModuleCatalog ──> SidebarModule ──RegisterViewWithRegion──> SideBarRegion
                                                          │
MainWindow.xaml(SideBarRegion) ────────────────────────────┘
       │
       ▼
SidebarView.xaml ──DataTemplate/Behaviors──> SidebarViewModel
       │                                        ├──> IRegionManager ──RequestNavigate──> ContentRegion
       │                                        │                                            │
       │                                        │                          CanToolView / UdsToolView /
       │                                        │                          InputDataView / OutputDataView /
       │                                        │                          AnalogDataView / HwaJsonGenerationView /
       │                                        │                          HwaCodeGenerationView / Excel2NvmSignalView
       │                                        ├──> ILogService
       │                                        └──> MenuItemModel（MenuItems → Children）
       └──Converters──> ExpandToWidth / ExpandToAngle / BoolToVisibility / BoolToIconColor
       └──Resources──> App.xaml: IconFont(Segoe MDL2 Assets)、Assets/*.png
```

### 3.4 线程模型

| 阶段 | 线程 | 说明 |
|---|---|---|
| 模块初始化 → 视图/VM 构造 | UI 线程（Prism 启动序列 `CreateShell` → `InitializeModules`） | 构造函数内即完成菜单构建与首次导航 |
| `ToggleSidebar` / `ToggleGroup` / `SelectItem` | UI 线程（`InvokeCommandAction` 同步执行） | 无 `await`，无跨线程 |
| `RequestNavigate` | UI 线程同步；回调同步执行 | Prism Region 导航在 UI 线程完成 |
| 属性变更通知 | UI 线程 | 满足 AGENTS 3.3（无需 Dispatcher 封送） |
| 后台任务/定时器/锁 | **无** | 因此无竞态、无死锁面、`Destroy` 无需清理 |

**已知时序敏感点**：首次导航发生在 ViewModel 构造函数中（:227），此时 `ContentRegion` 是否已完成 Region 注册取决于 Prism 启动时序（`CreateShell`/`InitializeShell` 与 `InitializeModules` 的先后）。若区域尚未就绪，`RequestNavigate` 回调会以失败路径记录 Error 日志（:261）而不抛异常——测试须覆盖该路径（AC-SB-20）。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 方向 | 说明 |
|---|---|---|---|
| `MenuItems` | `ObservableCollection<MenuItemModel> { get; }` | 只读 | 3 个分组；每组 `Children` 为子项 |
| `SelectedItem` | `MenuItemModel? { get; set; }` | 读写 | setter 副作用：非分组则触发导航 |
| `IsSidebarExpanded` | `bool { get; set; }` | 读写 | 默认 false |
| `ToggleSidebarCommand` | `ICommand`（`DelegateCommand`） | 输入 | 无参 |
| `ToggleGroupCommand` | `ICommand`（`DelegateCommand<MenuItemModel?>`） | 输入 | 参数为分组项 |
| `SelectItemCommand` | `ICommand`（`DelegateCommand<MenuItemModel?>`） | 输入 | 参数为子项 |
| `OnNavigatedTo` / `OnNavigatedFrom` | `void (NavigationContext)` | 输入 | 仅日志 |
| `IsNavigationTarget` | `bool (NavigationContext) => true` | 输出 | 恒真 |
| `KeepAlive` | `bool => true` | 输出 | 常驻 |
| `Destroy` | `void ()` | 输入 | 空实现，幂等 |

`MenuItemModel` 契约（`Models/MenuItemModel.cs`）：`Title: string`、`IconKind: MenuIconType`、`Icon: string?`、`TargetView: string?`、`IsGroup: bool`、`IsSelected: bool`（可观察）、`IsExpanded: bool`（可观察，默认 true）、`Children: ObservableCollection<MenuItemModel>`、`IsPersistent: bool`。

### 4.2 依赖服务调用

| 服务 | 方法 | 调用点 | 参数 | 失败处理 |
|---|---|---|---|---|
| `IRegionManager` | `RequestNavigate(string regionName, string source, Action<INavigationResult>)` | :255 | `"ContentRegion"`, `item.TargetView`, 回调 | 回调内 Error 日志，不抛出 |
| `ILogService` | `Info/Debug` | :45, :87, :228, :246, :272, :279, :292 | 文本 | 受 `ENABLE_LOG_SIDEBAR` 控制 |
| `ILogService` | `Error(string)` | :261 | 导航失败原因 | 始终输出 |

**本页不调用 `ICanServiceManager`、不做文件 IO、不触碰硬件**——是纯导航壳，测试隔离成本最低。

### 4.3 消息与事件契约

| 契约 | 载荷 | 生产者 | 消费者 |
|---|---|---|---|
| `PropertyChanged`（`BindableBase`） | `IsSidebarExpanded` / `SelectedItem` | ViewModel | XAML 绑定（宽度、模板、可见性） |
| `PropertyChanged`（`MenuItemModel`） | `IsSelected` / `IsExpanded` | `OnNavigate` / `ToggleGroup` | `DataTemplate.Triggers`、`Visibility` 绑定、图标颜色转换器 |
| `INavigationResult`（Prism 9） | `Success: bool`、`Exception: Exception?` | `IRegionManager` 回调 | `OnNavigate` 回调（:258-262） |
| 命令参数 | `MenuItemModel`（由 `CommandParameter="{Binding}"` 传入模板数据项） | XAML 行为触发 | `ToggleGroup` / `SelectItem` |

---

## 5. 文件交互格式

### 5.1 文件 IO 说明

本页**不读写任何数据文件**：菜单树硬编码在 `InitializeMenu()`（`SidebarViewModel.cs:113-230`），无 JSON/XML/INI 配置。因此"文件交互"体现为三类**编译期资源与名称契约**，它们是自动化测试的静态校验对象。

### 5.2 导航区域注册名与目标名映射（核心契约表）

| 分组 | 菜单标题 | `TargetView` | `App.xaml.cs` 注册 | ViewModel `KeepAlive` | `IsPersistent` 标记 |
|---|---|---|---|---|---|
| 通信工具 | CAN | `CanToolView` | :431 | `true`（`CanToolViewModel.cs:1576`） | true |
| 通信工具 | UDS | `UdsToolView` | :432 | `true`（`UdsToolViewModel.cs:2539`） | true |
| 输入采集输出控制 | INPUT | `InputDataView` | :415 | `false`（`InputDataViewModel.cs:240`） | false |
| 输入采集输出控制 | OUTPUT | `OutputDataView` | :416 | `false`（`OutputDataViewModel.cs:628`） | false |
| 输入采集输出控制 | ANALOG | `AnalogDataView` | :417 | `false`（`AnalogDataViewModel.cs:288`） | false |
| 工具箱 | HWA测试配置工具 | `HwaJsonGenerationView` | :433 | `false`（`HwaJsonGenerationViewModel.cs:517`） | false |
| 工具箱 | ENUM代码生成工具 | `HwaCodeGenerationView` | :430 | `false`（`HwaCodeGenerationViewModel.cs:865`） | false |
| 工具箱 | EPRM信号提取工具 | `Excel2NvmSignalView` | :434 | `false`（`Excel2NvmSignalViewModel.cs:809`） | false |

区域名常量（`Constants/RegionNames.cs`）：

| 常量 | 值 | 用途 | 依据 |
|---|---|---|---|
| `RegionNames.SideBarRegion` | `"SideBarRegion"` | 本视图宿主区域 | :7；`SidebarModule.cs:21`；`MainWindow.xaml` 左列 |
| `RegionNames.ContentRegion` | `"ContentRegion"` | 导航目标区域 | :10；`SidebarViewModel.cs:255`；`MainWindow.xaml` 右列 |

### 5.3 图标与字体资源清单

| 资源 | 值 | 类型 | 依据 |
|---|---|---|---|
| 汉堡按钮图标 | `&#xE700;` | 字体字形 | `SidebarView.xaml:388` |
| 图标字体 | `Segoe MDL2 Assets`（`x:Key="IconFont"`，全局） | `FontFamily` | `App.xaml:18` |
| CAN | `/Allinone;component/Assets/canoe.png` | pack 相对路径 | `SidebarViewModel.cs:130` |
| UDS | `/Allinone;component/Assets/iso.png` | 同上 | :139 |
| INPUT / OUTPUT / ANALOG | `input.png` / `output.png` / `analog.png` | 同上 | :159, :168, :177 |
| 工具箱三项 | `json.png` / `enum.png` / `xlsx.png` | 同上 | :197, :206, :215 |
| 资源打包 | `<Resource Include="Assets\*.png" />` | MSBuild Resource | `Allinone.csproj:111-115` |

### 5.4 编码与样式常量

| 项 | 值 | 依据 |
|---|---|---|
| 源文件编码 | UTF-8 无 BOM（`.editorconfig` `charset=utf-8`；本规格文档同样为 UTF-8 无 BOM） | AGENTS 1.2 |
| 展开宽度 / 折叠宽度 | 220.0 / 56.0（double） | `ExpandToWidthConverter.cs` |
| 箭头角度 | 0° / -90° | `ExpandToAngleConverter.cs` |
| 选中图标色 / 常态图标色 | `#1A1C2E` / `#7A7D8C` | `BoolToIconColorConverter.cs` |
| 背景 / 悬停 / 选中底色 | `#F0F1F5` / `#E4E6ED` / `#DADDE8` | `SidebarView.xaml:16-18` |
| 强调色（左侧 3px 边、指示方块、滚动条悬停） | `#6C63FF` | `SidebarView.xaml:19, 23, 79` |
| 展开态图标尺寸 / 折叠态图标尺寸 | 17×17（字体 14）/ 24×24（字体 20） | `SidebarView.xaml:190, 201, 307, 318` |

### 5.5 校验规则（静态一致性，可脚本化断言）

| 规则 | 违反后果 | 校验方式 |
|---|---|---|
| 每个子项 `TargetView` 必须在 `App.xaml.cs` 有 `RegisterForNavigation` | 点击时导航失败 + Error 日志 | 比对 5.2 表 |
| `TargetView` 非空且非分组 | `OnNavigate` 卫语句直接返回，无任何反馈 | 单测断言 |
| 分组项不得设置 `TargetView` | 无影响（分组点击被拒） | 结构检查 |
| 图标 pack 路径对应文件必须存在于 `Assets\` 且打包为 `Resource` | 运行期图标空白（绑定失败不抛异常） | 文件存在性 + csproj 检查 |
| `RegionNames` 常量必须与 `MainWindow.xaml` 中 `RegionName` 一致 | Region 不存在 → 导航失败 | 静态字符串比对 |
| 子项 `Title` 在全局唯一（便于自动化按名定位） | UI 自动化选择器歧义 | 集合唯一性断言 |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-SB-01 | Mock `IRegionManager`、`ILogService` | `new SidebarViewModel(rm, log)` | `MenuItems.Count == 3`；标题依次为「通信工具」「输入采集输出控制」「工具箱」 |
| AC-SB-02 | 同上 | 统计所有 `Children` | 共 8 个子项；顺序为 CAN, UDS, INPUT, OUTPUT, ANALOG, HWA测试配置工具, ENUM代码生成工具, EPRM信号提取工具 |
| AC-SB-03 | 同上 | 检查每个分组 | `IsGroup==true`、`IsExpanded==true`、`TargetView==null` |
| AC-SB-04 | 同上 | 检查每个子项 | `IsGroup==false`、`IconKind==MenuIconType.Image`、`Icon` 以 `/Allinone;component/Assets/` 开头、`TargetView` 非空 |
| AC-SB-05 | 构造完成 | 检查 `SelectedItem` 与高亮 | `SelectedItem.Title=="CAN"`；仅该项 `IsSelected==true` |
| AC-SB-06 | 构造完成 | 断言 `RequestNavigate` 调用 | 被调用 1 次，参数 `("ContentRegion", "CanToolView", <callback>)` |
| AC-SB-07 | 构造完成 | 执行 `SelectItemCommand`（ANALOG 项） | `RequestNavigate` 以 `("ContentRegion","AnalogDataView",...)` 调用；`SelectedItem` 为 ANALOG |
| AC-SB-08 | 同 AC-SB-07 | 检查高亮 | ANALOG `IsSelected==true`；CAN 及其余全部 `false`（唯一性） |
| AC-SB-09 | 已选中 ANALOG | 再次执行 `SelectItemCommand`（同一 ANALOG 实例） | `RequestNavigate` **不再新增调用**（`SetProperty` 去重，:58） |
| AC-SB-10 | 构造完成 | 执行 `SelectItemCommand(null)` | 无导航、无异常（:100） |
| AC-SB-11 | 构造完成 | 执行 `SelectItemCommand(分组项)` | 无导航、`SelectedItem` 不变（:100） |
| AC-SB-12 | 构造完成 | 直接设 `SelectedItem = 分组项` | 属性被赋值但**不导航**（:58 条件） |
| AC-SB-13 | 构造完成（`IsSidebarExpanded==false`） | 执行 `ToggleSidebarCommand` | `IsSidebarExpanded==true`，`PropertyChanged` 触发 1 次 |
| AC-SB-14 | 已展开 | 再次执行 `ToggleSidebarCommand` | 回到 `false`（幂等往复） |
| AC-SB-15 | 分组「工具箱」`IsExpanded==true` | 执行 `ToggleGroupCommand(该分组)` | `IsExpanded==false`，`PropertyChanged` 触发 |
| AC-SB-16 | 同上 | 执行 `ToggleGroupCommand(子项)` | 无变化（`IsGroup==false` 被拒，:93） |
| AC-SB-17 | 同上 | 执行 `ToggleGroupCommand(null)` | 无异常、无变化 |
| AC-SB-18 | Mock 回调返回 `Success=false` + `Exception("Region 不存在")` | 执行任一 `SelectItemCommand` | `ILogService.Error` 被调用，消息含 `导航失败`、`TargetView`、异常文本（:261） |
| AC-SB-19 | Mock 回调传入 `null` 结果 | 同上 | Error 日志含 `未知原因`，不抛 `NullReferenceException`（:260） |
| AC-SB-20 | Mock `RequestNavigate` 抛异常（模拟 Region 未就绪） | 构造 VM | 构造抛出（当前无 try-catch 包裹）——用于固化"首次导航在构造函数内"的行为契约，回归时若改为延迟导航需同步更新此用例 |
| AC-SB-21 | 构造参数 | `new SidebarViewModel(null, log)` / `(rm, null)` | 抛 `ArgumentNullException`（:37-38） |
| AC-SB-22 | 生命周期属性 | 读 `KeepAlive` / `IsNavigationTarget(ctx)` | `true` / `true`（:275, :285） |
| AC-SB-23 | 构造完成 | 调用 `OnNavigatedTo` / `OnNavigatedFrom` / `Destroy` | 均不改变 `MenuItems`/`SelectedItem`/`IsSidebarExpanded`；`Destroy` 可重复调用无副作用 |
| AC-SB-24 | 转换器 | `ExpandToWidthConverter.Instance.Convert(true/false/null, ...)` | `220.0` / `56.0` / `56.0`（非 true 均为折叠宽） |
| AC-SB-25 | 转换器 | `ExpandToAngleConverter.Instance.Convert(true/false, ...)` | `0.0` / `-90.0` |
| AC-SB-26 | 转换器 | 任一转换器 `ConvertBack(...)` | 抛 `NotSupportedException`（只读绑定契约） |
| AC-SB-27 | 转换器 | `BoolToIconColorConverter.Instance.Convert(true/false, ...)` | `#1A1C2E` / `#7A7D8C` 的 `SolidColorBrush`（同一实例复用） |
| AC-SB-28 | UI 集成（`[Collection("WpfDispatcher")]`） | 加载 `SidebarView`，设 `IsSidebarExpanded=true/false` | 根 `Border.ActualWidth` 约为 220 / 56；折叠态不渲染分组标题文本 |
| AC-SB-29 | UI 集成 | 折叠态检查子项可见性 | 即使某分组 `IsExpanded==false`，其子项图标在折叠态**仍可见**（`CollapsedGroupTemplate` 无可见性绑定，:364-367） |
| AC-SB-30 | 静态一致性 | 遍历所有子项 `TargetView` | 每个名称都能在 `App.xaml.cs` `RegisterForNavigation` 清单中找到（见 5.2） |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-SB-01 | 导航目标未注册 | 传入不存在的 `TargetView`（反射改写菜单项） | 高亮已切换但内容区不变；Error 日志；不崩溃 |
| EX-SB-02 | `TargetView` 为空串 | 反射置 `TargetView=""` 后点击 | `OnNavigate` 卫语句返回；**无日志、无高亮更新**（:243-244） |
| EX-SB-03 | 折叠态下尝试折叠分组 | `IsSidebarExpanded=false` 后 UI 点击图标区域 | 无分组标题可点，`ToggleGroupCommand` 不被触发；仅子项选择生效 |
| EX-SB-04 | 快速连续切页 | 连续执行 5 次不同 `SelectItemCommand` | `RequestNavigate` 调用 5 次，顺序一致；最终仅最后一项 `IsSelected==true` |
| EX-SB-05 | 导航到当前页后再切回 | A→B→A | 3 次导航调用；每次高亮唯一 |
| EX-SB-06 | 同名子项（假设扩展） | 反射添加 `Title` 重复的子项 | 高亮判定按**引用相等**（:251），同名不误选——固化引用语义 |
| EX-SB-07 | 图标资源缺失 | 反射置 `Icon` 为不存在路径 | WPF 图片绑定失败不抛异常，图标空白，菜单仍可点击 |
| EX-SB-08 | `MenuItems` 为空（假设配置化改造后） | 反射清空 `MenuItems` 后构造流程 | `FirstOrDefault()` 返回 null → 不导航、不抛异常（:223-224） |
| EX-SB-09 | 常驻页销毁 | `App.OnExit` 遍历调用 `Destroy` | `SidebarViewModel.Destroy` 被调用且无异常（`App.xaml.cs:113-121`） |
| EX-SB-10 | 日志服务抛异常 | Mock `ILogService.Info` 抛出 | 当前实现**不包裹 try-catch**，异常将向上传播——记录为已知偏差（AGENTS 5.4 建议日志调用自带保护），测试固化现状并作为改进项 |

### 6.3 可测性说明（mock 点）

| Mock 点 | 类型 | 用法 |
|---|---|---|
| `IRegionManager` | Prism 接口 | `Mock<IRegionManager>`；`Setup(m => m.RequestNavigate(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Action<INavigationResult>>()))` 并在 `Callback` 中捕获参数、主动回调注入成功/失败结果 |
| `ILogService` | 接口（`Services/Logging/Abstractions/ILogService.cs:10`） | `Mock<ILogService>(MockBehavior.Loose)`；用 `Verify` 断言导航失败日志 |
| `INavigationResult` | Prism 接口 | `Mock<INavigationResult>`：`SetupGet(Success)`、`SetupGet(Exception)`；也可直接传 `null` 覆盖 :260 分支 |
| 命令入口 | `ICommand.Execute(object?)` | 三个命令均为公共属性，测试可直接 `Execute`，无需 UI |
| 菜单结构 | 公共属性 `MenuItems` / `SelectedItem` | 结构断言与高亮唯一性断言 |
| UI 层（模板/宽度/可见性） | `[Collection("WpfDispatcher")]` + `WpfApplicationFixture` | 需 STA + Dispatcher；`DispatcherHelper.InvokeAsync` 泵消息后读 `ActualWidth` / 可视树 |
| 私有方法 | `PrivateMethodInvoker`（`Tests/TestInfrastructure/PrivateMethodInvoker.cs`） | 可直连 `OnNavigate` / `ToggleGroup` / `InitializeMenu` 做白盒验证 |
| 静态一致性 | 反射 + 源码扫描 | 用反射读取 `MenuItems` 的 `TargetView` 集合，与 `App.RegisterTypes` 注册名做集合比较（AC-SB-30） |

**测试成本评估**：本页无文件 IO、无硬件、无并发、无定时器，**纯 Mock 即可覆盖 6.1 中除 AC-SB-28/29 之外的全部用例**；UI 集成用例仅 2 条，用于验证双模板切换与宽度转换的可视结果。与 AnalogDataView 相比（需注入报文、泵 Dispatcher、轮询 `async void` 副作用），Sidebar 的自动化优先级应设为"高覆盖率、低成本"的基线套件。
