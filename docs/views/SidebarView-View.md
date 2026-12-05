# SidebarView 规格文档（侧边栏导航页）

> 视图：`Allinone/Views/SidebarView.xaml`（229 行）+ `SidebarView.xaml.cs`（12 行，仅 `InitializeComponent`）
> 样式：`Allinone/Styles/SidebarStyles.xaml`（472 行：颜色/尺寸/按钮/滚动条/图标模板/角标，`App.xaml:17` 合并）
> ViewModel：`Allinone/ViewModels/SidebarViewModel.cs`（336 行）
> 模块注册：`Modules/SidebarModule.cs:21` → `RegisterViewWithRegion(RegionNames.SideBarRegion, typeof(SidebarView))`
> 宿主：`Views/MainWindow.xaml` 左列 `ContentControl`（`SideBarRegion`），导航目标落到右列 `ContentRegion`
> 本文档把 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

以「分组 + 子项」两级菜单树承载全应用导航入口，支持侧边栏展开/折叠与分组折叠，并把用户点击转换为 Prism 对 `ContentRegion` 的 `RequestNavigate` 调用，同时维护唯一选中高亮；导航失败时回滚高亮并给出可见错误提示。

### 1.2 用户场景（Use Case）

| UC | 场景 | 前置 | 主流程 | 结果 |
|---|---|---|---|---|
| UC-SB-01 | 应用启动默认落地 | 应用启动、Sidebar 视图 `Loaded` | `InitializeCommand` 选中第一个子项 | 「CAN调试」高亮，`ContentRegion` 显示 `CanToolView` |
| UC-SB-02 | 切换功能页 | 侧边栏可见 | 点击任一子项（如 ANALOG） | 该项高亮（其余取消），导航到对应 View |
| UC-SB-03 | 折叠侧边栏取得更大内容区 | 侧边栏展开（默认折叠） | 点击顶部汉堡按钮 | 宽度 220 ↔ 56 切换，标题/分组标题隐藏，仅留放大图标 |
| UC-SB-04 | 折叠某个分组 | 侧边栏展开 | 点击分组标题 | 该分组子项隐藏，箭头由 0° 转 -90° |
| UC-SB-05 | 折叠态直接切页 | 侧边栏折叠 | 点击图标 | 正常导航（折叠态直接铺开所有子项图标，不显示分组标题） |
| UC-SB-06 | 导航失败可诊断 | 目标 View 未注册或 Region 未就绪 | 点击子项 | 高亮回滚到上一项，侧边栏底部显示「无法打开...」，Error 日志记录 `导航失败: {TargetView} — {原因}`，不弹窗、不崩溃 |
| UC-SB-07 | 长期驻留 | 任意导航往复 | 反复切换页面 | Sidebar 实例常驻（`KeepAlive=true`），菜单状态（展开/折叠/选中）保持 |
| UC-SB-08 | 查看页面打开次数 | 任意页面导航成功 | 观察菜单图标左上角 | 该页 `OpenCount` +1，橙色圆形角标显示次数（0 次不显示） |

### 1.3 功能清单

| # | 功能 | 触发 | 实现位置 | 说明 |
|---|---|---|---|---|
| F-01 | 构建菜单树（3 分组 / 9 子项） | 构造函数 | `SidebarViewModel.cs:36, 149-257` | 硬编码，不读配置文件 |
| F-02 | 默认选中并导航首项 | 视图 `Loaded` → `InitializeCommand` | `SidebarViewModel.cs:96, 122-139`；`SidebarView.xaml:157-161` | 首项 = 「CAN调试」→ `CanToolView`；幂等，重复触发只导航一次 |
| F-03 | 侧边栏展开/折叠 | 汉堡按钮 | `SidebarViewModel.cs:101-105`；`SidebarView.xaml:173` | `IsSidebarExpanded` 默认 `false`（`:80-84`）；宽度切换由 `SidebarStyles.xaml:275-283` 的 `SidebarRootBorderStyle` 驱动 |
| F-04 | 分组展开/折叠 | 分组标题按钮 | `SidebarViewModel.cs:108-112`；`SidebarView.xaml:22-51` | 仅 `IsGroup==true` 生效；章节标签无整行悬停，仅标题/箭头变色；组内选中时左侧显示 2px 父组强调条 |
| F-05 | 选中子项 | 子项按钮（展开态/折叠态两套模板） | `SidebarViewModel.cs:115-119`；`SidebarView.xaml:54, 129` | 分组项、空 TargetView 被拒绝 |
| F-06 | Prism 导航 | `SelectItemCommand` / `InitializeCommand` | `SidebarViewModel.cs:266-301` | `RequestNavigate(ContentRegion, TargetView, callback)` |
| F-07 | 唯一高亮维护 | 导航前 | `SidebarViewModel.cs:273-279` | 仅取消上一项 + 选中新项，不再全量遍历 |
| F-08 | 导航失败回滚 | 导航回调 | `SidebarViewModel.cs:284-301` | 回滚高亮 + 写入 `NavigationError`；用户已切页时忽略旧回调 |
| F-09 | 三态图标渲染 | 数据绑定 | `SidebarStyles.xaml:322-356` | `IconKind`：FontIcon（默认）/ Geometry / Image；展开/折叠态共用同一套模板，仅外层尺寸不同（`SidebarView.xaml:75, 142`） |
| F-10 | 可见性转换 | 数据绑定 | `Converters/BoolToVisibilityConverter.cs` | 单向（`ConvertBack` 抛 `NotSupportedException`）；宽度/角度/图标色已改由 `SidebarStyles.xaml` 的资源与 DataTrigger 承担 |
| F-11 | 覆盖式滚动条 | 模板 | `SidebarStyles.xaml:359-429` | 折叠态窄宽下避免滚动条挤压图标 |
| F-12 | 导航错误提示 | 导航失败 | `SidebarViewModel.cs:66-77`；`SidebarView.xaml:213-214`；`SidebarStyles.xaml:285-301` | 折叠态隐藏；成功导航时清空 |
| F-13 | 生命周期契约 | Prism | `SidebarViewModel.cs:307-331` | `KeepAlive=true`；`Destroy` 空实现（无资源） |
| F-14 | 页面打开次数角标 | 导航回调成功 | `SidebarViewModel.cs:285-290`；`MenuItemModel.cs:44-49`；`SidebarView.xaml:89-92, 149-152`；`SidebarStyles.xaml:119-152` | 仅 `NavigationResult.Success=true` 时 `OpenCount++`（失败回滚不计数）；图标左上角橙色圆形角标显示次数（`SidebarOpenCountBadge` `#FF7A00`），`OpenCount==0` 时折叠；选中强调条为墨绿 `SidebarSelectionBar`（`#2E7D32`），两者色系互换；展开/折叠两套模板共用 `SidebarOpenCountBadgeStyle`，纯展示不拦截点击 |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能 | 菜单项固定 9 个，`ItemsControl` 不启用虚拟化即可（无大数据） | `SidebarView.xaml` 顶层 `ItemsControl` |
| 性能 | 仅保留 `BoolToVisibilityConverter` 单例；宽度/角度/图标色改由样式资源与 DataTrigger 驱动，无转换调用 | `BoolToVisibilityConverter.Instance`；`SidebarStyles.xaml` |
| 线程 | 全部逻辑在 UI 线程同步执行；无 Timer / Task / 锁 | `SidebarViewModel.cs` 全文无 `async`/`Task`/`lock` |
| 异常 | 导航失败不抛出、不弹窗；回滚选中并写入提示文本；`result` 为 null 也安全 | `SidebarViewModel.cs:285-300` |
| 资源 | 无订阅、无 Timer、无 CTS → `Destroy` 空实现符合接口契约 | `SidebarViewModel.cs:326-331` |
| 生命周期 | 常驻页：`KeepAlive => true` | `SidebarViewModel.cs:322` |
| 可靠性 | 构造参数非空校验 | `SidebarViewModel.cs:38-39` |
| 日志 | Debug/Info/Warn/Error 均直接透传 `ILogService`，无编译期裁剪 | `SidebarViewModel.cs:30-34` |
| 一致性 | `TargetView` 字符串必须与 `App.xaml.cs` 的 `RegisterForNavigation` 名称一致 | `App.xaml.cs:439-447` |

---

## 2. 设计

### 2.1 MVVM 结构

```
MainWindow.xaml
   ├─ ContentControl RegionName=SideBarRegion ──> SidebarView（由 SidebarModule 注册）
   └─ ContentControl RegionName=ContentRegion  <── 导航目标落点

SidebarView.xaml（纯模板 + 命令绑定，无 code-behind 逻辑）
    │ prism:ViewModelLocator.AutoWireViewModel=True   (SidebarView.xaml:10)
    ▼
SidebarViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
    ├── IRegionManager  —— RequestNavigate（唯一导航出口）
    └── ILogService     —— 分级日志
数据：MenuItems: ObservableCollection<MenuItemModel>（分组）→ Children（子项）
```

子项与分组标题均为 `Button`，命令通过 `RelativeSource AncestorType=UserControl` 定位到 ViewModel，`CommandParameter="{Binding}"` 传入 `MenuItemModel`。按钮设置 `Focusable="False"` / `IsTabStop="False"`，不参与 Tab 焦点与 Enter/Space 激活，交互仅响应鼠标；`AutomationProperties.Name/AutomationId` 保留，可用 `ButtonAutomationPeer` 定位与调用。

Root `Border` 仅保留一个行为触发器：`Loaded` → `InitializeCommand`（`SidebarView.xaml:157-161`），用于延后首次导航。外观全部来自 `App.xaml` 合并的 `Styles/SidebarStyles.xaml`：颜色/尺寸/间距/字体为资源键，按钮与滚动条为具名 `Style`，图标由 `SidebarIconTemplate` 统一按 `IconKind` 分发。

### 2.2 状态管理

| 状态 | 类型 | 默认 | 变更来源 | 影响 |
|---|---|---|---|---|
| `MenuItems` | `ObservableCollection<MenuItemModel>`（`:53`） | 3 个分组 | 构造函数一次性构建 | 顶层 `ItemsControl.ItemsSource` |
| `SelectedItem` | `MenuItemModel?`（`:59-63`） | `null`（Loaded 后首项） | `SelectAndNavigate` 私有赋值 | **外部只读**，setter 不再触发导航 |
| `IsSidebarExpanded` | `bool`（`:80-84`） | `false`（启动即折叠） | `ToggleSidebar` | 根 `Border.Width`、标题/分隔线可见性、`ItemTemplate` 切换 |
| `NavigationError` | `string`（`:66-75`） | `""` | 导航开始清空 / 失败写入 | 底部错误提示文本 |
| `HasNavigationError` | `bool`（`:77`） | `false` | 随 `NavigationError` 通知 | 底部提示 `Visibility` |
| `MenuItemModel.IsSelected` | `bool`（`MenuItemModel.cs:31-35`） | false | `SelectAndNavigate` / 失败回滚 | `Button` 满宽背景、3px 覆盖式选中条、字重、图标颜色、图标右上角选中角标 |
| `MenuItemModel.IsExpanded` | `bool`（`MenuItemModel.cs:38-42`） | `true` | `ToggleGroup` | 展开态子项 `ItemsControl` 可见性 + 箭头角度 |
| `MenuItemModel.OpenCount` | `int`（`MenuItemModel.cs:44-49`） | 0 | 导航回调成功 `OpenCount++` | 图标左上角次数角标文本与可见性（0 隐藏） |

**命令集**（均在构造函数初始化，`SidebarViewModel.cs:43-46`）：

| 命令 | 类型 | 参数 | 处理 |
|---|---|---|---|
| `ToggleSidebarCommand` | `DelegateCommand` | 无 | `ToggleSidebar()`（`:101`） |
| `ToggleGroupCommand` | `DelegateCommand<MenuItemModel?>` | 分组项 | `ToggleGroup()`（`:108`） |
| `SelectItemCommand` | `DelegateCommand<MenuItemModel?>` | 子项 | `SelectItem()`（`:115`） |
| `InitializeCommand` | `DelegateCommand` | 无 | `Initialize()`（`:122`），幂等 |

四个命令均未设置 `CanExecute`，恒可执行；非法参数（null / 分组 / 子项混淆）在处理函数内做卫语句过滤。

### 2.3 依赖注入

| 依赖 | 注册位置 | 生命周期 | 用途 |
|---|---|---|---|
| `IRegionManager` | Prism 内建 | Singleton | `RequestNavigate` |
| `ILogService` | `App.xaml.cs:346`（`RegisterSingleton<ILogService, LogService>`） | Singleton | 日志 |
| `SidebarViewModel` | `App.xaml.cs:435`（`Register<SidebarViewModel>()`） | Transient 注册，但视图常驻 Region 故实际只解析一次 | AutoWire |
| `SidebarView` | `SidebarModule.cs:21`（`RegisterViewWithRegion`） | Region 视图 | 左侧栏加载 |
| 模块 | `App.xaml.cs:338`（`AddModule<SidebarModule>()`） | 启动期初始化 | 视图注入 Region |

### 2.4 生命周期（常驻页 vs Analog 非持久化页）

| 维度 | SidebarView（本页） | AnalogDataView（对比） |
|---|---|---|
| `IRegionMemberLifetime.KeepAlive` | `true`（`:322`） | `false`（`AnalogDataViewModel.cs:425`） |
| 进入方式 | 模块初始化时 `RegisterViewWithRegion` 注入，非按需导航 | 每次 `RequestNavigate` 解析新实例 |
| 实例数量 | 应用生命周期内 1 个 | 每次进入 1 个新实例，离开即弃 |
| `OnNavigatedTo/From` | 仅记 Debug 日志（`:307-318`），不承担初始化/清理 | 承担配置加载、观察者注册/注销 |
| `Destroy()` | 空实现（无 Timer/CTS/订阅，`:326-331`） | 注销观察者 + 复位行状态 |
| 状态保持 | 展开态、分组折叠态、选中项跨导航保持 | 无状态保持（重新加载配置） |
| 资源风险 | 无（无外部资源持有） | 观察者泄漏风险 → 由 `ActivationScope` + 双重清理防护 |

> 生命周期唯一依据是各目标 ViewModel 的 `IRegionMemberLifetime.KeepAlive`：CAN/UDS/Sidebar = `true`，Input/Output/Analog/工具页 = `false`。侧边栏不维护任何持久化标记。

### 2.5 关键 OOP 决策

1. **菜单分组折叠的组合结构**：`MenuItemModel` 自身既是分组也是子项（`IsGroup` + `Children`，`MenuItemModel.cs:15, 44`），组合模式的轻量实现——只有两级、无递归模板，因此展开态用 `GroupTemplate`（标题 + 子项 `ItemsControl`，`SidebarView.xaml:106-124`）静态嵌套即可，避免 `HierarchicalDataTemplate` 的开销。
2. **展开/折叠双模板切换**：顶层 `ItemsControl` 用 `Style.Triggers` 依 `IsSidebarExpanded` 在 `GroupTemplate` 与 `CollapsedGroupTemplate` 间切换。折叠态模板**直接铺开 `Children` 且不渲染分组标题**（`SidebarView.xaml:147-150`），因此折叠态下 `IsExpanded` 不影响可见性、`ToggleGroupCommand` 也无入口——这是刻意的信息密度取舍。
3. **图标渲染策略（共享模板 + `DataTrigger`）**：`SidebarIconTemplate`（`SidebarStyles.xaml:322-356`）按 `IconKind` 在三个叶子模板间切换：FontIcon（默认，`Segoe MDL2 Assets`，`App.xaml:20`）/ Geometry（`Path`）/ Image（`Image`）。展开态与折叠态复用同一套叶子模板，仅外层 `ContentControl` 的尺寸与字号不同（17/14 与 24/20），消除了原来的 6 处重复分支。当前所有子项均为 `Image`（pack 相对路径 `/Allinone;component/Assets/*.png`），汉堡按钮用字体图标 `&#xE700;`。选中标记为图标右上角 5px 角标，覆盖层不占标题行宽度。
4. **导航单出口 + 引用去重**：唯一导航发生在 `SelectAndNavigate`（`:266`），`SelectItem` 与 `Initialize` 均汇聚到它；`ReferenceEquals(_selectedItem, item)` 判断保证**重复点击同一项不重复导航**（`:268`）。`SelectedItem` setter 不再有副作用，避免绑定赋值误触发导航。
5. **导航结果回调而非返回值**：`RequestNavigate` 第三参回调判定 `result is { Success: true }`，失败时记录 `result?.Exception?.Message`，并回滚到上一选中项（`:285-300`）。
6. **失败回滚防串台**：回调执行前校验 `ReferenceEquals(_selectedItem, item)`，若用户已切到别的页则直接返回，避免旧导航的失败回调覆盖最新选择。
7. **交互元素统一 Button**：子项、分组标题、汉堡按钮均为 `Button`，仅响应鼠标点击（`Focusable="False"` / `IsTabStop="False"`，不参与 Tab 焦点与 Enter/Space 激活），同时保留 UI 自动化属性（全页不显示 ToolTip，语义由 `AutomationProperties.Name` 承载）；子项背景左右满宽，选中强调条为 3px 覆盖层（`SelectionBar`，不参与布局），切换选中只改变其 `Visibility`，既无内容横移也无悬停边距差异。分组标题降级为章节标签，无整行悬停底色，仅标题/箭头随悬停变色；组内任一子项选中时，组标题左侧显示 2px 父组强调条（由 `ItemsControl` 重叠子项、仅选中项可见实现，无需额外模型状态）。选中项另在图标右上角显示 5px 角标，不占标题行宽度。
8. **零冗余转换器**：宽度 220/56、箭头 0°/-90°、图标选中/常态色原先由 3 个转换器硬编码，现全部收敛到 `SidebarStyles.xaml` 的资源与样式 DataTrigger；转换器仅保留通用的 `BoolToVisibilityConverter`（`ConvertBack` 抛 `NotSupportedException`）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图模板 | `Views/SidebarView.xaml` | 5 个 DataTemplate、主布局、`Loaded` 触发器（无内联颜色/尺寸） | `GroupHeaderTemplate:22` / `MenuItemTemplate:54` / `GroupTemplate:106` / `CollapsedItemTemplate:129` / `CollapsedGroupTemplate:147` |
| 样式资源 | `Styles/SidebarStyles.xaml` | 颜色/尺寸/间距/字体资源、按钮与滚动条样式、共享图标模板 | `SidebarBg:18` / 尺寸:34-53 / `SidebarItemButtonStyle:113` / `CollapsedItemButtonStyle:168` / `SidebarRootBorderStyle:275` / `SidebarIconTemplate:340` / `OverlayScrollViewerStyle:399` |
| 视图代码 | `Views/SidebarView.xaml.cs` | 仅 `InitializeComponent`（无事件处理、无逻辑） | `:7-10` |
| ViewModel | `ViewModels/SidebarViewModel.cs` | 菜单构建、命令、导航、高亮、错误提示 | 见 3.2 |
| 菜单模型 | `Models/MenuItemModel.cs` | `Title/IconKind/Icon/TargetView/IsGroup/IsSelected/IsExpanded/OpenCount/Children` | `:15-52` |
| 图标枚举 | `Models/MenuIconType.cs` | `MenuIconType`：Geometry / Image / FontIcon | 默认 `FontIcon` |
| 模块 | `Modules/SidebarModule.cs` | 把视图注册到 `SideBarRegion` | `:21` |
| 区域常量 | `Constants/RegionNames.cs` | `SideBarRegion` / `ContentRegion` | `:7, :10` |
| 转换器 | `Converters/BoolToVisibilityConverter.cs` | true→Visible，false→Collapsed | `Convert`；`ConvertBack` 抛 `NotSupportedException` |

### 3.2 关键方法流程

**A. `InitializeMenu()`（`:149-257`，构造函数中调用）**

1. 追加分组「通信工具」（`:152-177`）：`CAN调试` → `CanToolView`、`UDS诊断` → `UdsToolView`。
2. 追加分组「输入采集输出控制」（`:179-213`）：`INPUT` → `InputDataView`、`OUTPUT` → `OutputDataView`、`ANALOG` → `AnalogDataView`。
3. 追加分组「开发工具箱」（`:214-257`）：`解析源代码导出JSON文件` → `HwaJsonGenerationView`、`生成IO测试代码` → `HwaCodeGenerationView`、`NVM接口自动Mapping` → `EprmSignalMappingView`、`RTE接口映射检查` → `CddSignalMappingView`。
4. 三个分组均 `IsGroup=true`、`IsExpanded=true`；子项 `IconKind=Image` 且 `Icon` 为 pack 相对路径。
5. 构造函数**不再导航**；首次选中/导航由 `InitializeCommand`（视图 `Loaded`）触发。

**B. `Initialize()`（`:122-139`）**：`_isInitialized` 幂等守卫 → `MenuItems.SelectMany(g => g.Children).FirstOrDefault()` → 空则 Warn 日志并返回 → 调用 `SelectAndNavigate(firstItem)` + Info 日志。

**C. `ToggleSidebar()`（`:101-105`）**：取反 `IsSidebarExpanded` → `SetProperty` 触发 `PropertyChanged` → `SidebarRootBorderStyle` 将根 `Border.Width` 切到 220/56（`SidebarStyles.xaml:275-283`）、`Allinone` 标题与分隔线可见性、顶层 `ItemTemplate` 切换 → Info 日志"侧边栏 展开/折叠"。

**D. `ToggleGroup(group)`（`:108-112`）**：`group != null && group.IsGroup` → 取反 `IsExpanded`；否则静默忽略。UI 侧联动：子项 `ItemsControl.Visibility` 与箭头 `SidebarGroupArrowStyle` 在 0°/-90° 间切换（`SidebarStyles.xaml:75-78, 241-247`）。

**E. `SelectItem(item)`（`:115-119`）→ `SelectAndNavigate(item)`（`:266-301`）**

1. `SelectItem`：`item != null && !item.IsGroup` 才进入导航；空 `TargetView` 在 `SelectAndNavigate` 内有独立卫语句。
2. `SelectAndNavigate` 去重：与当前 `_selectedItem` 引用相等则直接返回。
3. 高亮刷新：取消上一项 `IsSelected` → 置新项 `IsSelected=true` → `SelectedItem` 赋值 → 清空 `NavigationError`（`:273-279`）——**引用相等**保证全局唯一高亮。
4. `_regionManager.RequestNavigate(RegionNames.ContentRegion, targetView, callback)`（`:283`）。
5. 成功：直接返回；`NavigationError` 已在导航开始时清空。
6. 失败：`error = result?.Exception?.Message ?? "未知原因"` → Error 日志 → 若 `_selectedItem` 仍是本项，则回滚上一项高亮与 `SelectedItem`，并写入 `NavigationError = "无法打开「{Title}」：{error}"`（`:285-300`）。

**F. `INavigationAware` / `IDestructible`（`:307-331`）**：`OnNavigatedTo`、`OnNavigatedFrom` 仅 Debug 日志（Sidebar 作为 Region 注册视图，通常不经导航管道）；`IsNavigationTarget` 恒 `true`（`:312`）；`KeepAlive` 恒 `true`（`:322`）；`Destroy()` 仅 Debug 日志（`:326-331`），可重复调用。

### 3.3 模块依赖图

```
App.ConfigureModuleCatalog ──> SidebarModule ──RegisterViewWithRegion──> SideBarRegion
                                                          │
MainWindow.xaml(SideBarRegion) ────────────────────────────┘
       │
       ▼
SidebarView.xaml ──Button.Command / Loaded Trigger──> SidebarViewModel
       │                                        ├──> IRegionManager ──RequestNavigate──> ContentRegion
       │                                        │                                            │
       │                                        │                          CanToolView / UdsToolView /
       │                                        │                          InputDataView / OutputDataView /
       │                                        │                          AnalogDataView / HwaJsonGenerationView /
       │                                        │                          HwaCodeGenerationView / EprmSignalMappingView /
       │                                        │                          CddSignalMappingView
       │                                        ├──> ILogService
       │                                        └──> MenuItemModel（MenuItems → Children）
       └──Converters──> BoolToVisibility（唯一转换器）
       └──Resources──> Styles/SidebarStyles.xaml（颜色/尺寸/按钮/滚动条/图标模板）
       └──Resources──> App.xaml: IconFont(Segoe MDL2 Assets)、Assets/*.png
```

### 3.4 线程模型

| 阶段 | 线程 | 说明 |
|---|---|---|
| 模块初始化 → 视图/VM 构造 | UI 线程（Prism 启动序列 `CreateShell` → `InitializeModules`） | 构造仅构建菜单，不导航 |
| 视图 `Loaded` → `InitializeCommand` | UI 线程 | 首次导航在 Region 就绪后执行 |
| `ToggleSidebar` / `ToggleGroup` / `SelectItem` | UI 线程（`Button.Command` 同步执行） | 无 `await`，无跨线程 |
| `RequestNavigate` | UI 线程同步；回调同步执行 | Prism Region 导航在 UI 线程完成 |
| 属性变更通知 | UI 线程 | 满足 Engineering §2.3（无需 Dispatcher 封送） |
| 后台任务/定时器/锁 | **无** | 因此无竞态、无死锁面、`Destroy` 无需清理 |

**已知时序敏感点**：首次导航依赖视图 `Loaded`；若此时 `ContentRegion` 仍未就绪，`RequestNavigate` 回调以失败路径回滚并显示错误提示，不抛异常（测试覆盖 AC-SB-20）。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 方向 | 说明 |
|---|---|---|---|
| `MenuItems` | `ObservableCollection<MenuItemModel> { get; }` | 只读 | 3 个分组；每组 `Children` 为子项 |
| `SelectedItem` | `MenuItemModel? { get; private set; }` | 只读 | 外部不可赋值；变更由命令驱动 |
| `NavigationError` | `string { get; private set; }` | 只读 | 导航失败提示，成功导航时清空 |
| `HasNavigationError` | `bool { get; }` | 只读 | 派生属性，随 `NavigationError` 通知 |
| `IsSidebarExpanded` | `bool { get; set; }` | 读写 | 默认 false |
| `ToggleSidebarCommand` | `ICommand`（`DelegateCommand`） | 输入 | 无参 |
| `ToggleGroupCommand` | `ICommand`（`DelegateCommand<MenuItemModel?>`） | 输入 | 参数为分组项 |
| `SelectItemCommand` | `ICommand`（`DelegateCommand<MenuItemModel?>`） | 输入 | 参数为子项 |
| `InitializeCommand` | `ICommand`（`DelegateCommand`） | 输入 | 视图 Loaded 触发；幂等 |
| `OnNavigatedTo` / `OnNavigatedFrom` | `void (NavigationContext)` | 输入 | 仅日志 |
| `IsNavigationTarget` | `bool (NavigationContext) => true` | 输出 | 恒真 |
| `KeepAlive` | `bool => true` | 输出 | 常驻 |
| `Destroy` | `void ()` | 输入 | 空实现，幂等 |

`MenuItemModel` 契约（`Models/MenuItemModel.cs`）：`Title: string`、`IconKind: MenuIconType`、`Icon: string?`、`TargetView: string?`、`IsGroup: bool`、`IsSelected: bool`（可观察）、`IsExpanded: bool`（可观察，默认 true）、`OpenCount: int`（可观察，默认 0，成功导航时累加）、`Children: ObservableCollection<MenuItemModel>`。

### 4.2 依赖服务调用

| 服务 | 方法 | 调用点 | 参数 | 失败处理 |
|---|---|---|---|---|
| `IRegionManager` | `RequestNavigate(string regionName, string source, Action<NavigationResult>)`（Prism 扩展最终落到 `RequestNavigate(string, Uri, Action<NavigationResult>, INavigationParameters)`） | `:283` | `"ContentRegion"`, `item.TargetView`, 回调 | 回调内回滚 + Error 日志 + `NavigationError`，不抛出 |
| `ILogService` | `Info/Debug/Warn` | `:42, :104, :136, :281, :309, :316, :329` | 文本 | 直接输出 |
| `ILogService` | `Error(string)` | `:289` | 导航失败原因 | 直接输出 |

**本页不调用 `ICanServiceManager`、不做文件 IO、不触碰硬件**——是纯导航壳，测试隔离成本最低。

### 4.3 消息与事件契约

| 契约 | 载荷 | 生产者 | 消费者 |
|---|---|---|---|
| `PropertyChanged`（`BindableBase`） | `IsSidebarExpanded` / `SelectedItem` / `NavigationError` / `HasNavigationError` | ViewModel | XAML 绑定（宽度、模板、可见性、错误文本） |
| `PropertyChanged`（`MenuItemModel`） | `IsSelected` / `IsExpanded` / `OpenCount` | `SelectAndNavigate` / 回滚 / `ToggleGroup` / 导航成功计数 | `DataTemplate.Triggers`、`Visibility` 绑定、图标前景/填充样式 DataTrigger、次数角标 |
| `NavigationResult`（Prism 9） | `Success: bool`、`Exception: Exception?` | `IRegionManager` 回调 | `SelectAndNavigate` 回调（`:285-300`） |
| 命令参数 | `MenuItemModel`（由 `CommandParameter="{Binding}"` 传入模板数据项） | XAML `Button` | `ToggleGroup` / `SelectItem` |

---

## 5. 文件交互格式

### 5.1 文件 IO 说明

本页**不读写任何数据文件**：菜单树硬编码在 `InitializeMenu()`（`SidebarViewModel.cs:149-257`），无 JSON/XML/INI 配置。因此"文件交互"体现为三类**编译期资源与名称契约**，它们是自动化测试的静态校验对象。

### 5.2 导航区域注册名与目标名映射（核心契约表）

| 分组 | 菜单标题 | `TargetView` | `App.xaml.cs` 注册 | ViewModel `KeepAlive` |
|---|---|---|---|---|
| 通信工具 | CAN调试 | `CanToolView` | :443 | `true`（`CanToolViewModel.cs:1889`） |
| 通信工具 | UDS诊断 | `UdsToolView` | :444 | `true`（`UdsToolViewModel.cs:2627`） |
| 输入采集输出控制 | INPUT | `InputDataView` | :439 | `false`（`InputDataViewModel.cs:419`） |
| 输入采集输出控制 | OUTPUT | `OutputDataView` | :440 | `false`（`OutputDataViewModel.cs:813`） |
| 输入采集输出控制 | ANALOG | `AnalogDataView` | :441 | `false`（`AnalogDataViewModel.cs:425`） |
| 开发工具箱 | 解析源代码导出JSON文件 | `HwaJsonGenerationView` | :445 | `false`（`HwaJsonGenerationViewModel.cs:541`） |
| 开发工具箱 | 生成IO测试代码 | `HwaCodeGenerationView` | :442 | `false`（`HwaCodeGenerationViewModel.cs:1311`） |
| 开发工具箱 | NVM接口自动Mapping | `EprmSignalMappingView` | :446 | `false`（`EprmSignalMappingViewModel.cs:806`） |
| 开发工具箱 | RTE接口映射检查 | `CddSignalMappingView` | :447 | `false`（`CddSignalMappingViewModel.cs:911`） |

区域名常量（`Constants/RegionNames.cs`）：

| 常量 | 值 | 用途 | 依据 |
|---|---|---|---|
| `RegionNames.SideBarRegion` | `"SideBarRegion"` | 本视图宿主区域 | :7；`SidebarModule.cs:21`；`MainWindow.xaml` 左列 |
| `RegionNames.ContentRegion` | `"ContentRegion"` | 导航目标区域 | :10；`SidebarViewModel.cs:283`；`MainWindow.xaml` 右列 |

### 5.3 图标与字体资源清单

| 资源 | 值 | 类型 | 依据 |
|---|---|---|---|
| 汉堡按钮图标 | `&#xE700;` | 字体字形 | `SidebarView.xaml:178-179` |
| 图标字体 | `Segoe MDL2 Assets`（`x:Key="IconFont"`，全局） | `FontFamily` | `App.xaml:20` |
| CAN | `/Allinone;component/Assets/canoe.png` | pack 相对路径 | `SidebarViewModel.cs:164` |
| UDS | `/Allinone;component/Assets/iso.png` | 同上 | `:172` |
| INPUT / OUTPUT / ANALOG | `input.png` / `output.png` / `analog.png` | 同上 | `:191, :199, :207` |
| 开发工具箱四项 | `json.png` / `enum.png` / `xlsx.png` / `check.png` | 同上 | `:226, :234, :242, :250` |
| 资源打包 | `<Resource Include="Assets\*.png" />`（逐个列出，含 `check.png`） | MSBuild Resource | `Allinone.csproj:117-129` |

### 5.4 编码与样式常量

| 项 | 值 | 依据 |
|---|---|---|
| 源文件编码 | UTF-8 无 BOM（`.editorconfig` `charset=utf-8`；本规格文档同样为 UTF-8 无 BOM） | Coding §1.2 |
| 展开宽度 / 折叠宽度 | 220.0 / 56.0（double） | `SidebarStyles.xaml:34-35`、`SidebarRootBorderStyle:275-283` |
| 箭头角度 | 0° / -90°（`RotateTransform` 资源，Center 4,3） | `SidebarStyles.xaml:75-78`、`SidebarGroupArrowStyle:241-247` |
| 选中图标色 / 常态图标色 | `#1A1C2E` / `#7A7D8C` | `SidebarStyles.xaml:32`（`SidebarIconFg`）、`:26`（`SidebarItemFgSelected`）与图标样式 `:304-312` |
| 背景 / 悬停 / 选中底色 / 选中悬停 | `#F0F1F5` / `#E4E6ED` / `#DADDE8` / `#D3D6E2` | `SidebarStyles.xaml:18-21` |
| 强调色（3px 覆盖式选中条、2px 父组强调条、图标角标、滚动条悬停） | `#6C63FF` | `SidebarStyles.xaml:22` |
| 错误提示色 | `#C0392B` | `SidebarStyles.xaml:23` |
| 选中条宽度 / 子项内边距 | 3px 覆盖层（不参与布局）；展开态 `Padding=16,10,10,10`、折叠态 `Padding=14,12` | `SidebarStyles.xaml:47, 55-56`、`SidebarItemButtonStyle:113-165` |
| 分组标题 / 父组强调条 | 章节标签无整行悬停；标题与箭头随悬停变色；组内选中时左侧 2px 强调条 | `SidebarStyles.xaml:48, 174-230, 232-238, 241-247`；`SidebarView.xaml:106-124` |
| 展开态图标尺寸 / 折叠态图标尺寸 | 17×17（字体 14）/ 24×24（字体 20） | `SidebarStyles.xaml:36-39`；`SidebarView.xaml:68-70, 136-142` |
| 图标选中角标 | 5×5、圆角 2.5、`Margin=0,-2,-2,0`，锚定图标右上角，不占标题宽度 | `SidebarStyles.xaml:46, 62, 67`；`SidebarView.xaml:77-87` |

### 5.5 校验规则（静态一致性，可脚本化断言）

| 规则 | 违反后果 | 校验方式 |
|---|---|---|
| 每个子项 `TargetView` 必须在 `App.xaml.cs` 有 `RegisterForNavigation` | 点击时导航失败 + 回滚 + 错误提示 | 比对 5.2 表 |
| `TargetView` 非空且非分组 | `SelectAndNavigate` 卫语句直接返回，无任何反馈 | 单测断言 |
| 分组项不得设置 `TargetView` | 无影响（分组点击被拒） | 结构检查 |
| 图标 pack 路径对应文件必须存在于 `Assets\` 且打包为 `Resource` | 运行期图标空白（绑定失败不抛异常） | 文件存在性 + csproj 检查 |
| `RegionNames` 常量必须与 `MainWindow.xaml` 中 `RegionName` 一致 | Region 不存在 → 导航失败 | 静态字符串比对 |
| 子项 `Title` 在全局唯一（便于自动化按名定位） | UI 自动化选择器歧义 | 集合唯一性断言 |
| 子项 `AutomationProperties.AutomationId == TargetView` | UI 自动化无法按目标名定位 | UI 集成断言 |
| 颜色/尺寸/字体不得在 View、模板或 C# 中内联 | 主题化失效、改色需多处修改 | 源码扫描：`SidebarView.xaml`、`SidebarStyles.xaml`、`Converters/` 中不得出现 `#RRGGBB`/魔术数值；颜色仅允许出现在 `SidebarStyles.xaml` 的资源键 |

---

## 6. 测试规格

### 6.1 验收点清单

实现位置：`Allinone.Tests/ViewModels/SidebarViewModelTests.cs`（14 例）、`Allinone.Tests/Styles/SidebarStyleResourceTests.cs`（37 例）、`Allinone.Tests/Converters/BoolToVisibilityConverterTests.cs`（4 例）。

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-SB-01 | Mock `IRegionManager`、`ILogService` | `new SidebarViewModel(rm, log)` | `MenuItems.Count == 3`；标题依次为「通信工具」「输入采集输出控制」「开发工具箱」 |
| AC-SB-02 | 同上 | 统计所有 `Children` | 共 9 个子项；顺序为 CAN调试, UDS诊断, INPUT, OUTPUT, ANALOG, 解析源代码导出JSON文件, 生成IO测试代码, NVM接口自动Mapping, RTE接口映射检查 |
| AC-SB-03 | 同上 | 检查每个分组 | `IsGroup==true`、`IsExpanded==true`、`TargetView==null` |
| AC-SB-04 | 同上 | 检查每个子项 | `IsGroup==false`、`IconKind==MenuIconType.Image`、`Icon` 以 `/Allinone;component/Assets/` 开头、`TargetView` 非空 |
| AC-SB-05 | 构造完成、未执行 Initialize | 检查 `SelectedItem` 与导航 | `SelectedItem==null`；`RequestNavigate` 未被调用 |
| AC-SB-06 | 同上 | 执行 `InitializeCommand` | 选中 CAN调试；`RequestNavigate("ContentRegion", "CanToolView", callback)` 调用 1 次 |
| AC-SB-07 | 已执行 Initialize | 再次执行 `InitializeCommand` | 不新增导航（幂等） |
| AC-SB-08 | 已执行 Initialize | 执行 `SelectItemCommand`（ANALOG 项） | `RequestNavigate` 以 `("ContentRegion","AnalogDataView",...)` 调用；`SelectedItem` 为 ANALOG |
| AC-SB-09 | 同 AC-SB-08 | 检查高亮 | ANALOG `IsSelected==true`；CAN调试 及其余全部 `false`（唯一性） |
| AC-SB-10 | 已选中 ANALOG | 再次执行 `SelectItemCommand`（同一 ANALOG 实例） | `RequestNavigate` **不再新增调用**（引用相等去重，`:268`） |
| AC-SB-11 | 构造完成 | 执行 `SelectItemCommand(null)` / 分组项 | 无导航、无异常、`SelectedItem` 不变 |
| AC-SB-12 | 构造完成 | `SelectedItem` 赋值 | 编译期不可赋值（private set）；导航仅由命令触发 |
| AC-SB-13 | 构造完成（`IsSidebarExpanded==false`） | 执行 `ToggleSidebarCommand` | `IsSidebarExpanded==true`，`PropertyChanged` 触发 |
| AC-SB-14 | 已展开 | 再次执行 `ToggleSidebarCommand` | 回到 `false`（幂等往复） |
| AC-SB-15 | 分组「开发工具箱」`IsExpanded==true` | 执行 `ToggleGroupCommand(该分组)` | `IsExpanded==false`，`PropertyChanged` 触发 |
| AC-SB-16 | 同上 | 执行 `ToggleGroupCommand(子项)` | 无变化（`IsGroup==false` 被拒） |
| AC-SB-17 | 同上 | 执行 `ToggleGroupCommand(null)` | 无异常、无变化 |
| AC-SB-18 | 回调返回 `Success=false` + `Exception("Region 不存在")` | 先选中 CAN调试，再选中 ANALOG 并触发回调 | `ILogService.Error` 被调用；`SelectedItem` 回滚为 CAN调试；ANALOG `IsSelected==false`；`NavigationError` 含标题与异常文本 |
| AC-SB-19 | 回调传入 `Success=false` 且 `Exception==null` | 同上 | 提示含 `未知原因`，不抛 `NullReferenceException` |
| AC-SB-20 | 旧导航回调延迟返回失败 | 已选中 ANALOG 后点击 INPUT，再触发 ANALOG 的失败回调 | 仍选中 INPUT，不回滚，不写 `NavigationError`（防串台） |
| AC-SB-21 | 导航成功后 | 先制造错误，再点击 OUTPUT | `NavigationError` 在导航开始时清空；`HasNavigationError==false` |
| AC-SB-22 | 构造参数 | `new SidebarViewModel(null, log)` / `(rm, null)` | 抛 `ArgumentNullException` |
| AC-SB-23 | 生命周期属性 | 读 `KeepAlive` / `IsNavigationTarget(ctx)` | `true` / `true` |
| AC-SB-24 | 构造完成 | 调用 `OnNavigatedTo` / `OnNavigatedFrom` / `Destroy` | 均不改变 `MenuItems`/`SelectedItem`/`IsSidebarExpanded`；`Destroy` 可重复调用 |
| AC-SB-25 | 样式资源 | 加载 `SidebarStyles.xaml`，检查全部 Thickness 键 | `SidebarItemPadding` / `SidebarCollapsedItemPadding` 等 11 个键均为 `Thickness` |
| AC-SB-26 | 样式资源 | 检查全部尺寸/字体键 | 20 个键均为 `double`（含宽度、图标尺寸、字号、选中条宽度、父组强调条宽度、图标角标尺寸、滚动条宽度） |
| AC-SB-27 | 转换器 | `BoolToVisibilityConverter.Instance.Convert(true/false/null, ...)` | `Visible` / `Collapsed` / `Collapsed` |
| AC-SB-28 | 转换器 | `BoolToVisibilityConverter.Instance.ConvertBack(...)` | 抛 `NotSupportedException`（只读绑定契约） |
| AC-SB-29 | 样式资源 | 检查预设画刷键 | 均为 `SolidColorBrush` 且 `IsFrozen==true`（`po:Freeze="True"`） |
| AC-SB-30 | UI 集成（`[Collection("WpfDispatcher")]`） | 加载 `SidebarView`，设 `IsSidebarExpanded=true/false` | 根 `Border.ActualWidth` 约为 220 / 56；折叠态不渲染分组标题文本 |
| AC-SB-31 | UI 集成 | 折叠态检查子项可见性 | 即使某分组 `IsExpanded==false`，其子项图标在折叠态**仍可见**（`CollapsedGroupTemplate` 无可见性绑定） |
| AC-SB-32 | 静态一致性 | 遍历所有子项 `TargetView` | 每个名称都能在 `App.xaml.cs` `RegisterForNavigation` 清单中找到（见 5.2） |
| AC-SB-33 | 样式行为 | `SidebarRootBorderStyle` 应用于 `Border`，切换 `IsSidebarExpanded` | `Width` 56 → 220；`Background` 为 `SidebarBg` 画刷 |
| AC-SB-34 | 样式行为 | `SidebarItemButtonStyle` 应用于 `Button`，切换 `Items.IsSelected` | `BorderThickness==0`（背景左右满宽）；未选中背景为透明、`SelectionBar` 宽 3px 且 `Collapsed`；选中后背景切到选中底色、`SelectionBar` 变 `Visible` |
| AC-SB-35 | 样式行为 | `SidebarIconForegroundStyle` 应用于 `TextBlock` | 未选中 `SidebarItemFg`、选中 `SidebarItemFgSelected` |
| AC-SB-36 | 共享图标模板 | 检查 `SidebarIconTemplate` / Font / Geometry / Image 四个键 | 均为 `DataTemplate`（展开/折叠态共用） |
| AC-SB-37 | 样式行为 | `SidebarGroupHeaderButtonStyle` 应用于分组按钮，切换子项 `IsSelected` | 分组标题背景始终透明（无整行悬停底色）；组内任一子项选中时，左侧 2px `ActiveBar` 可见 |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-SB-01 | 导航目标未注册 | 传入不存在的 `TargetView`（反射改写菜单项） | 高亮切换后回滚；Error 日志 + 底部错误提示；不崩溃 |
| EX-SB-02 | `TargetView` 为空串 | 反射置 `TargetView=""` 后点击 | 卫语句返回；**无日志、无高亮更新、无错误提示** |
| EX-SB-03 | 折叠态下尝试折叠分组 | `IsSidebarExpanded=false` 后 UI 点击图标区域 | 无分组标题可点，`ToggleGroupCommand` 不被触发；仅子项选择生效 |
| EX-SB-04 | 快速连续切页 | 连续执行 5 次不同 `SelectItemCommand` | `RequestNavigate` 调用 5 次，顺序一致；最终仅最后一项 `IsSelected==true` |
| EX-SB-05 | 导航到当前页后再切回 | A→B→A | 3 次导航调用；每次高亮唯一 |
| EX-SB-06 | 同名子项（假设扩展） | 反射添加 `Title` 重复的子项 | 高亮判定按**引用相等**，同名不误选 |
| EX-SB-07 | 图标资源缺失 | 反射置 `Icon` 为不存在路径 | WPF 图片绑定失败不抛异常，图标空白，菜单仍可点击 |
| EX-SB-08 | `MenuItems` 为空（假设配置化改造后） | 反射清空 `MenuItems` 后执行 Initialize | `FirstOrDefault()` 返回 null → Warn 日志、不导航、不抛异常 |
| EX-SB-09 | 常驻页销毁 | `App.OnExit` 遍历调用 `Destroy` | `SidebarViewModel.Destroy` 被调用且无异常（`App.xaml.cs:103-131`） |
| EX-SB-10 | 日志服务抛异常 | Mock `ILogService.Info` 抛出 | 当前实现**不包裹 try-catch**，异常将向上传播——记录为已知偏差（Engineering §4.4 建议日志调用自带保护），测试固化现状并作为改进项 |

### 6.3 可测性说明（mock 点）

| Mock 点 | 类型 | 用法 |
|---|---|---|
| `IRegionManager` | Prism 接口 | `Mock<IRegionManager>`；**注意** `RequestNavigate(string, string, ...)` 是扩展方法，Moq 必须落到接口重载 `RequestNavigate(It.IsAny<string>(), It.IsAny<Uri>(), It.IsAny<Action<NavigationResult>>(), It.IsAny<INavigationParameters>())`，在 `Callback` 中记录目标与回调 |
| `NavigationResult` | Prism 具体类 | 成功 `new NavigationResult(true)`；失败 `new NavigationResult(new InvalidOperationException("..."))` |
| `ILogService` | 接口（`Services/Logging/Abstractions/ILogService.cs:10`） | `Mock<ILogService>(MockBehavior.Loose)`；用 `Verify` 断言导航失败日志 |
| 命令入口 | `ICommand.Execute(object?)` | 四个命令均为公共属性，测试可直接 `Execute`，无需 UI |
| 菜单结构 | 公共属性 `MenuItems` / `SelectedItem` | 结构断言与高亮唯一性断言 |
| UI 层（模板/宽度/可见性） | `[Collection("WpfDispatcher")]` + `WpfApplicationFixture` | 需 STA + Dispatcher；`DispatcherHelper.InvokeAsync` 泵消息后读 `ActualWidth` / 可视树 |
| 私有方法 | `PrivateMethodInvoker`（`Tests/TestInfrastructure/PrivateMethodInvoker.cs`） | 可直连 `SelectAndNavigate` / `ToggleGroup` / `InitializeMenu` 做白盒验证 |
| 静态一致性 | 反射 + 源码扫描 | 用反射读取 `MenuItems` 的 `TargetView` 集合，与 `App.RegisterTypes` 注册名做集合比较（AC-SB-32） |

**测试成本评估**：本页无文件 IO、无硬件、无并发、无定时器，**纯 Mock/资源字典即可覆盖 6.1 中除 AC-SB-30/31 之外的全部用例**；当前已落地 55 例（VM 14 + 样式 37 + 转换器 4），UI 集成用例 2 条待补。与 AnalogDataView 相比，Sidebar 的自动化优先级应设为"高覆盖率、低成本"的基线套件。

---

## 7. 后续优化

| 优先级 | 事项 | 说明 |
|---|---|---|
| P2 | ✅ 图标模板去重（已完成 2026-11-04） | 收敛为 3 个共享叶子模板 + `SidebarIconTemplate` 分发（`SidebarStyles.xaml:322-356`），展开/折叠态不再各复制三分支 |
| P2 | ✅ 分组标题章节化（已完成 2026-11-04） | 分组标题移除整行悬停底色，改为细分隔线 + 标题/箭头变色；组内选中时左侧显示 2px 父组强调条（`SidebarStyles.xaml:174-230`、`SidebarView.xaml:106-124`） |
| P2 | ✅ 选中标记移至图标角标（已完成 2026-11-05） | 删除右侧 `Auto` 列方块，改为图标右上角 5px 角标；角标为覆盖层、不占标题宽度，长菜单名不再贴住标记（`SidebarView.xaml:68-88`、`SidebarStyles.xaml:46, 62, 67`） |
| P2 | ✅ 颜色/尺寸集中管理（已完成 2026-11-04） | 颜色/尺寸/间距/字体收敛到 `Styles/SidebarStyles.xaml`；宽度 220/56、箭头 0°/-90°、图标色改由样式 DataTrigger 驱动，删除 `ExpandToWidthConverter`、`ExpandToAngleConverter`、`BoolToIconColorConverter` 三个死转换器 |
| P2 | 菜单单一来源 | 菜单硬编码 + `TargetView` 裸字符串；建议改用 `nameof(...)`，再演进为 `Files/menu.json` + `IMenuRegistry`（复用 `IJsonConfigLoader`） |
| P2 | 折叠态可辨识性 | 已移除全部 ToolTip，工具页在折叠态仅剩图标；可考虑自绘悬浮标签或折叠态分组分隔线 |
| P2 | 折叠态错误反馈 | 错误提示在折叠态强制隐藏，失败只能看日志；建议改为全局 Toast/顶部横幅 |
| P3 | 过渡动画 | 展开/折叠与箭头旋转目前为瞬变，可加 180ms `DoubleAnimation` |
| P3 | 状态持久化 | 启动固定折叠且总是回 CAN，可持久化展开态与上次选中项 |
| P3 | 滚动条模板清理 | 模板内保留横向 `ScrollBar` 且复用竖直样式（`Width=8`），启用横向滚动前需拆分样式 |
