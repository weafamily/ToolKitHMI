# MainWindowViewModel 架构分析

> 生成日期：2026-08-01
> 分析对象：`ToolKitHMI/ViewModels/MainWindowViewModel.cs`
> 配套视图：`ToolKitHMI/Views/MainWindow.xaml`
> 依赖服务：无（空壳 ViewModel，未注入任何服务）

---

## 一、功能总览

`MainWindowViewModel` 是应用主窗口的 ViewModel，当前为**空壳实现**（类体为空，仅继承 `BindableBase`）。`MainWindow` 作为应用外壳窗口，通过 Prism Region 机制承载左侧导航栏（`SideBarRegion`）与右侧内容区（`ContentRegion`），所有实际业务逻辑由各 Region 内的子 ViewModel 承担。本 ViewModel 不承载任何业务功能。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **窗口外壳** | 承载 Prism Region 容器 | 无（由 View 层 `RegionManager.RegionName` 实现） |
| **区域托管** | `SideBarRegion` + `ContentRegion` 双区域 | 无（View 层 `ContentControl` 配置） |

> 说明：当前 ViewModel 无任何属性、命令或服务依赖，所有功能委托给 Region 内的模块化 ViewModel。

### 1.2 依赖注入关系

```
MainWindowViewModel
└── （无注入服务）
```

> 说明：`MainWindow` 通过 Prism `ViewModelLocator` 约定或 DI 注册关联 ViewModel，但 ViewModel 本身未声明任何构造参数或字段。

---

## 二、生命周期与资源管理

### 2.1 持久化策略
- KeepAlive: 不适用（未实现 `IRegionMemberLifetime`，作为窗口级 ViewModel 随主窗口生命周期存在）
- 生命周期: 应用主窗口生命周期
- 清理机制: 无（未实现 `IDestructible` / `INavigationAware`）

### 2.2 资源释放

无需释放资源。ViewModel 未持有任何 `IDisposable` 字段、CTS、Timer、Task 引用或观察者订阅，`Destroy`/`Dispose` 无实现必要性。资源清理责任由各 Region 内子 ViewModel 自行承担（如 `CanToolViewModel`、`SettingsViewModel` 等）。

---

## 三、核心命令与属性

### 3.1 命令列表

无命令。

### 3.2 关键属性

无属性。

> ViewModel 类体完全为空：`public class MainWindowViewModel : BindableBase { }`。

---

## 四、工作流详解

### 4.1 主窗口初始化流程

```
应用启动
    │
    ▼
Prism Bootstrapper 创建 MainWindow
    ├── ViewModelLocator 约定解析 MainWindowViewModel（空实现）
    │   └── 或通过 DI 容器注册关联
    │
    ▼
MainWindow.xaml 渲染（双列布局）
    ├── 左列（Width=Auto）：ContentControl
    │   └── prism:RegionManager.RegionName = SideBarRegion
    │       └── SidebarModule 注册并导航侧边栏视图
    └── 右列（Width=*）：Border + ContentControl
        └── prism:RegionManager.RegionName = ContentRegion
            └── 各功能模块（CanTool/UDSTool/Settings 等）按导航注入
    │
    ▼
窗口就绪，等待用户通过侧边栏导航
```

**设计亮点**：`MainWindow` 作为纯外壳窗口，业务功能完全模块化注入 Region，实现"壳-内容"解耦；窗口固定尺寸 `1400×850`，居中启动（`CenterScreen`），背景色 `#EBEDF3`。

### 4.2 区域导航流程

```
侧边栏菜单点击
    │
    ▼
SidebarModule 发起 Region 导航请求
    │
    ▼
IRegionManager.RequestNavigate(RegionNames.ContentRegion, targetView)
    │
    ▼
Prism 解析目标 View + ViewModel
    ├── ViewModelLocator.AutoWireViewModel 自动装配
    └── DI 容器注入子 ViewModel 依赖
    │
    ▼
目标 View 渲染到 ContentRegion
    └── 子 ViewModel 接管业务逻辑
        ├── 实现 INavigationAware / IDestructible / IRegionMemberLifetime
        └── 独立管理自身资源与生命周期
```

**说明**：`MainWindowViewModel` 不参与导航决策，仅作为窗口 DataContext 占位。导航逻辑由 `SidebarModule` 与 `IRegionManager` 协作完成。

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| （无并发场景） | — | ViewModel 无状态、无字段，不存在线程安全问题 |

ViewModel 为空实现，不存在 UI 线程封送、CTS 取消、异步编排等需求。所有并发控制由各 Region 内子 ViewModel 自行管理（参见 `CanToolViewModel_ANALYSIS.md`、`SettingsViewModel_ANALYSIS.md`）。

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `RegionNames.SideBarRegion` | View 层 Region | `ContentControl` 绑定 `RegionName`，由 `SidebarModule` 加载侧边栏视图 |
| `RegionNames.ContentRegion` | View 层 Region | `ContentControl` 绑定 `RegionName`，承载各业务功能视图 |
| `SidebarModule` | Prism 模块（间接） | 注册并初始化侧边栏区域，发起内容区导航请求 |
| 各业务 ViewModel（`CanToolViewModel` 等） | 间接 | 通过 `ContentRegion` 导航间接关联，无直接代码引用 |
| `RegionNames` 常量 | View 层 `x:Static` | `inf:RegionNames.SideBarRegion` / `ContentRegion` 引用 |

**交互特点**：`MainWindowViewModel` 自身不直接交互任何模块，所有交互通过 View 层的 `RegionManager` 机制完成。ViewModel 与 View 之间也无数据绑定关系（`MainWindow.xaml` 中无任何 `{Binding}` 表达式）。

---

> **备注**：当前 `MainWindowViewModel` 为空壳实现，符合"外壳窗口 ViewModel 不承载业务逻辑"的架构原则。若后续需要在主窗口层级添加全局状态（如窗口标题动态化、全局状态栏、主题切换等），可在此基础上扩展属性与命令，并按需注入 `ILogService` 等服务。
