# ToolKitHMI 代码 Wiki

> 生成日期：2026-07-05
> 项目路径：`d:\ATECH\ToolKitHMI\ToolKitHMI\`
> 解决方案：`d:\ATECH\ToolKitHMI\ToolKitHMI.sln`
> 文档范围：项目整体架构、模块职责、关键类与函数、依赖关系、运行方式

---

## 目录

- [一、项目概览](#一项目概览)
- [二、技术栈与依赖](#二技术栈与依赖)
- [三、解决方案结构](#三解决方案结构)
- [四、整体架构与分层](#四整体架构与分层)
- [五、启动与依赖注入流程](#五启动与依赖注入流程)
- [六、MVVM 与导航结构](#六mvvm-与导航结构)
- [七、Services 层详解](#七services-层详解)
  - [7.1 CAN 通信服务 (`Services/Can/`)](#71-can-通信服务-servicescan)
  - [7.2 UDS 协议栈 (`Services/Uds/`)](#72-uds-协议栈-servicesuds)
  - [7.3 HWA IO 代码生成 (`Services/HwaIoGen/`)](#73-hwa-io-代码生成-serviceshwaiogen)
  - [7.4 Excel 服务 (`Services/Excel/`)](#74-excel-服务-servicesexcel)
  - [7.5 日志服务 (`Services/LogService`)](#75-日志服务-serviceslogservice)
- [八、Models 层](#八models-层)
- [九、Views / Styles / Behaviors / Converters](#九views--styles--behaviors--converters)
- [十、关键运行流程](#十关键运行流程)
- [十一、项目运行方式](#十一项目运行方式)
- [十二、设计模式应用汇总](#十二设计模式应用汇总)
- [十三、目录索引（快速跳转）](#十三目录索引快速跳转)

---

## 一、项目概览

**ToolKitHMI** 是一套基于 WPF + Prism + .NET 8 构建的汽车电子工具链上位机软件，集成以下核心能力：

| 能力域 | 说明 |
|--------|------|
| **CAN 通信** | 同时支持 Kvaser（CANlib）和 TOSUN（TSMaster）两大硬件驱动，统一门面 API |
| **UDS 诊断** | 完整的 ISO 14229-1 / ISO 15765-2 协议栈，支持 13 个标准诊断服务 |
| **IO 数据采集** | 通过 CAN 报文解析数字输入/模拟输入信号，实时卡片化展示 |
| **HWA 代码生成** | 拖拽 C 头文件自动生成 HWA 测试 / 监控 C 源码（支持 CAN 与 CAN-FD） |
| **Excel 解析** | 解析 EPRM 类别信号 Excel 模板，导出标准 Excel/CSV |
| **日志系统** | 基于 NLog 的异步文件日志，按日期归档 |

软件主窗口采用左侧菜单 + 右侧内容区的经典布局，使用 Prism Region 进行模块化导航，部分页面（INPUT/OUTPUT/ANALOG）持久化以保持连续数据采集。

---

## 二、技术栈与依赖

### 2.1 目标框架

- **.NET 8.0** (`net8.0-windows`)，WPF 桌面应用
- 输出类型：`WinExe`
- 启用 `Nullable` 与 `ImplicitUsings`

### 2.2 NuGet 包依赖（参见 [ToolKitHMI.csproj](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ToolKitHMI.csproj)）

| 包名 | 版本 | 用途 |
|------|------|------|
| `Prism.Core` / `Prism.Wpf` / `Prism.Unity` / `Prism.Events` | 9.0.537 | MVVM 框架 + 模块化 + 依赖注入（Unity 容器） |
| `Microsoft.Xaml.Behaviors.Wpf` | 1.1.142 | XAML 行为（Behaviors） |
| `NLog` | 6.1.3 | 日志后端 |
| `ClosedXML` | 0.105.0 | Excel 读写 |
| `Interop.TSMasterAPI` | 2026.3.16.1898 | TOSUN TSMaster 驱动互操作 |
| `VirtualizingWrapPanel` | 2.5.1 | 大数据量虚拟化 WrapPanel |
| `jQuery` | 3.7.1 | （残留引用，未实际使用） |

### 2.3 本地 DLL 引用（`ToolKitHMI/Librarys/`）

| DLL | 用途 |
|-----|------|
| `Interop.TSMasterAPI.dll` | TOSUN TSMaster 原生 API 互操作 |
| `Kvaser.CanLib.dll` | Kvaser CANlib 互操作 |
| `Kvaser.KvrLib.dll` | Kvaser K-Vector 配置库 |

### 2.4 配置文件

- [NLog.config](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/NLog.config) — 异步文件日志，按日归档，保留 30 份
- `Configs/UdsServiceConfig.json` — UDS 服务配置（CAN ID、DID 预设等），运行时由 [UdsConfigService](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs) 自动创建
- `Files/analog.json` / `input.json` / `output.json` — IO 信号映射配置（始终复制到输出目录）

---

## 三、解决方案结构

```
ToolKitHMI.sln
└── ToolKitHMI/                        ← 唯一项目
    ├── App.xaml / App.xaml.cs          ← Prism 应用入口（DI 注册中心）
    ├── AssemblyInfo.cs
    ├── NLog.config
    ├── ToolKitHMI.csproj
    │
    ├── Assets/                         ← 图标与图片资源（PNG/ICO）
    ├── Librarys/                       ← 本地 DLL 引用
    ├── Files/                          ← 运行时 JSON 配置
    │
    ├── Constants/                      ← 常量定义
    │   └── RegionNames.cs              ← Prism Region 名称
    │
    ├── Modules/                        ← Prism 模块
    │   └── SidebarModule.cs            ← 侧边栏模块
    │
    ├── Globals/                        ← 全局辅助类
    │   ├── BatchObservableCollection.cs ← 批量更新 ObservableCollection
    │   └── CodeGenHelpers.cs           ← 代码生成辅助
    │
    ├── Behaviors/                      ← XAML 行为
    │   ├── DataGridAutoScrollBehavior.cs
    │   ├── DropZoneFileDropBehavior.cs ← 拖拽文件行为
    │   ├── HexByteInputBehavior.cs     ← 十六进制字节输入
    │   ├── MouseLeftButtonDownCommandBehavior.cs
    │   └── WatermarkHelper.cs
    │
    ├── Converters/                     ← XAML 值转换器（9 个）
    │   ├── BoolToBackgroundConverter.cs
    │   ├── BoolToBusForegroundConverter.cs
    │   ├── BoolToBusTextConverter.cs
    │   ├── BoolToCollapsedConverter.cs
    │   ├── BoolToIconColorConverter.cs
    │   ├── BoolToVisibilityConverter.cs
    │   ├── EnumDescriptionConverter.cs
    │   ├── ExpandToAngleConverter.cs
    │   └── ExpandToWidthConverter.cs
    │
    ├── Styles/                         ← XAML 样式资源字典
    │   ├── ButtonStyles.xaml
    │   ├── ComboBoxStyles.xaml
    │   ├── DataGridStyles.xaml
    │   ├── TextBoxStyles.xaml
    │   ├── InputDataCardStyles.xaml
    │   └── AnalogDataCardStyles.xaml
    │
    ├── Models/                         ← 数据模型
    │   ├── ExcelParser/                ← Excel 解析模型
    │   ├── Uds/                        ← UDS 模型
    │   ├── CanChannelInfo.cs
    │   ├── CanMessageModel.cs
    │   ├── AnalogDataCardModel.cs
    │   ├── AnalogSignalConfigModel.cs
    │   ├── InputDataCardModel.cs
    │   ├── InputSignalConfigModel.cs
    │   ├── DoutConfigModel.cs
    │   ├── EnumMemberModel.cs
    │   ├── MemberCategory.cs
    │   └── MenuItemModel.cs
    │
    ├── Services/                       ← 业务服务层（详见第七章）
    │   ├── Can/                        ← CAN 通信（5 子目录）
    │   ├── Uds/                        ← UDS 诊断协议栈
    │   ├── HwaIoGen/                   ← HWA 代码生成
    │   ├── Excel/                      ← Excel 读写/解析
    │   ├── ILogService.cs
    │   └── LogService.cs
    │
    ├── ViewModels/                     ← MVVM ViewModel（10 个）
    ├── Views/                          ← MVVM View（XAML + code-behind）
    │
    ├── bin/Debug/net8.0-windows/       ← 编译输出（含 Logs/Configs/Files）
    └── obj/                            ← 中间产物
```

---

## 四、整体架构与分层

ToolKitHMI 采用 **MVVM + 分层服务 + Prism 模块化** 架构，自上而下分为 4 层：

```
┌────────────────────────────────────────────────────────────────┐
│  Presentation 层（Views + ViewModels + Behaviors + Converters） │
│  • 基于 Prism BindableBase / DelegateCommand                    │
│  • Region 导航（SideBarRegion / ContentRegion）                  │
│  • 通过 DI 注入 ICanServiceManager / IUdsProtocolStack 等服务    │
└─────────────────────────────┬──────────────────────────────────┘
                              │ 依赖接口（构造函数注入）
┌─────────────────────────────▼──────────────────────────────────┐
│  Services 层（业务服务）                                          │
│  ├── Can/      — CAN 通信门面（Manager → Factory → Hardware）   │
│  ├── Uds/      — UDS 协议栈（Facade → Core → Services/Handlers）│
│  ├── HwaIoGen/ — HWA 代码生成（Parser → Context → Generator）   │
│  ├── Excel/    — Excel 读写与 EPRM 解析                          │
│  └── LogService — NLog 日志封装                                  │
└─────────────────────────────┬──────────────────────────────────┘
                              │
┌─────────────────────────────▼──────────────────────────────────┐
│  Models 层（数据模型与枚举）                                      │
│  • CanMessage / CanChannelConfig / CanMessageModel               │
│  • UdsLogEntry / UdsSessionInfo / UdsDidDefinition               │
│  • EnumMemberModel / DoutConfigModel / SignalRecord              │
│  • MenuItemModel / AnalogDataCardModel / InputDataCardModel      │
└─────────────────────────────┬──────────────────────────────────┘
                              │
┌─────────────────────────────▼──────────────────────────────────┐
│  Infrastructure 层（原生驱动互操作）                              │
│  ├── Interop.TSMasterAPI.dll  — TOSUN TSMaster (Delphi COM)     │
│  ├── Kvaser.CanLib.dll        — Kvaser CANlib                   │
│  └── NLog.dll / ClosedXML.dll / Prism.dll                       │
└────────────────────────────────────────────────────────────────┘
```

**关键设计原则：**
1. **接口隔离** — 上层只依赖 `ICanServiceManager` / `IUdsProtocolStack` 等接口，具体实现通过 DI 注入。
2. **门面模式** — `CanServiceManager` 和 `UdsProtocolStack` 作为统一入口，屏蔽内部复杂性。
3. **观察者模式** — CAN 报文通过 `ICanMessageObserver` 多播给 ViewModel，避免轮询。
4. **持久化策略** — 需持续采集的页面（INPUT/OUTPUT/ANALOG）跨导航保留 ViewModel，其他页面切换时销毁。

---

## 五、启动与依赖注入流程

入口文件：[App.xaml.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml.cs)

```csharp
public partial class App : PrismApplication
{
    protected override Window CreateShell() => Container.Resolve<MainWindow>();

    protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        => moduleCatalog.AddModule<SidebarModule>();

    protected override void RegisterTypes(IContainerRegistry containerRegistry)
    {
        // 1. 通用服务
        containerRegistry.RegisterSingleton<ILogService, LogService>();
        // 2. Excel 服务
        containerRegistry.RegisterSingleton<IExcelService, ClosedXmlExcelService>();
        containerRegistry.RegisterSingleton<IExcelParserService, ExcelParserService>();
        // 3. HWA 解析器
        containerRegistry.RegisterSingleton<IHeaderParser, HeaderParser>();
        containerRegistry.RegisterSingleton<IDoutConfigParser, DoutConfigParser>();
        // 4. CAN 硬件服务（具体类直接注册为 Singleton）
        containerRegistry.RegisterSingleton<TosunCanService>();
        containerRegistry.RegisterSingleton<KvaserCanService>();
        // 5. CAN 工厂（接口注册，构造时注册两种硬件类型）
        containerRegistry.RegisterSingleton<ICanServiceFactory>(sp => {
            var f = new CanServiceFactory(sp);
            f.Register<TosunCanService>(CanHardwareType.TOSUN);
            f.Register<KvaserCanService>(CanHardwareType.KVASER);
            return f;
        });
        // 6. CAN 管理器（门面）
        containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>();
        // 7. UDS 协议栈相关
        containerRegistry.RegisterSingleton<UdsServiceFactory>();
        containerRegistry.RegisterSingleton<IUdsServiceFactory>(sp => sp.Resolve<UdsServiceFactory>());
        containerRegistry.RegisterSingleton<ICanControllerAdapter, CanControllerAdapter>();
        containerRegistry.RegisterSingleton<ISecurityAlgorithmFactory, SecurityAlgorithmFactory>();
        containerRegistry.RegisterSingleton<SecurityAlgorithmManager>();
        containerRegistry.RegisterSingleton<IUdsProtocolStack, UdsProtocolStack>();
        containerRegistry.RegisterSingleton<IUdsConfigService>(sp => /* 加载 UdsServiceConfig.json */);
        // 8. 导航注册
        containerRegistry.RegisterForNavigation<InputDataView, InputDataViewModel>();
        containerRegistry.RegisterForNavigation<AnalogDataView, AnalogDataViewModel>();
        // ... 其他 View-ViewModel 映射
    }
}
```

**启动时序：**

1. `App` 继承 `PrismApplication`，XAML 中合并 5 个样式资源字典。
2. `CreateShell()` 解析 `MainWindow` 作为主窗口。
3. `ConfigureModuleCatalog()` 注册 `SidebarModule`。
4. `RegisterTypes()` 注册所有服务（绝大多数为 Singleton）。
5. `SidebarModule.OnInitialized()` 将 `SidebarView` 注册到 `SideBarRegion`。
6. `MainWindow` 加载后，`SidebarViewModel` 构建菜单树并默认导航到第一个菜单项。

---

## 六、MVVM 与导航结构

### 6.1 主窗口布局（[MainWindow.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/MainWindow.xaml)）

- 窗口尺寸 1300×800，居中显示，背景 `#EBEDF3`
- 左列（Auto 宽度）：`ContentControl` 承载 `SideBarRegion`
- 右列（Star 宽度）：`ContentControl` 承载 `ContentRegion`，带 10px 圆角白底卡片

### 6.2 Region 定义（[RegionNames.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Constants/RegionNames.cs)）

| 常量 | 值 | 用途 |
|------|----|----|
| `SideBarRegion` | `"SideBarRegion"` | 左侧侧边栏 |
| `ContentRegion` | `"ContentRegion"` | 右侧主内容区 |

### 6.3 菜单与导航映射（[SidebarViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/SidebarViewModel.cs)）

菜单分 3 组，通过 `IRegionManager.RequestNavigate(RegionNames.ContentRegion, item.TargetView)` 触发导航：

| 分组 | 菜单项 | TargetView | IsPersistent |
|------|--------|------------|--------------|
| 输入采集输出控制 | INPUT | InputDataView | true |
| 输入采集输出控制 | OUTPUT | OutputDataView | true |
| 输入采集输出控制 | ANALOG | AnalogDataView | true |
| 通信工具 | CAN | CanToolView | false |
| 通信工具 | LIN / 串口 | LinToolView | false |
| 通信工具 | UDS | UdsToolView | false |
| 系统配置 | 参数设置 | SettingsView | false |
| 系统配置 | 枚举类型解析器 | HwaCodeGenerationView | false |
| 系统配置 | Excel解析器 | ExcelParserView | false |

> **持久化策略**：`IsPersistent=true` 的页面在导航离开时不销毁 ViewModel（保留采集状态），`false` 的页面切换时销毁释放资源。

### 6.4 ViewModel 一览

| ViewModel | 文件 | 依赖 | 职责 |
|-----------|------|------|------|
| `MainWindowViewModel` | [MainWindowViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/MainWindowViewModel.cs) | 无 | 空占位（窗口状态由 Region 管理） |
| `SidebarViewModel` | [SidebarViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/SidebarViewModel.cs) | `IRegionManager`, `ILogService` | 构建菜单树 + 触发导航 |
| `CanToolViewModel` | [CanToolViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs) | `ILogService`, `ICanServiceManager` | CAN 总线连接/收发/过滤/周期发送（最大 VM，~1500 行） |
| `UdsToolViewModel` | [UdsToolViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs) | `ILogService`, `ICanServiceManager`, `IUdsProtocolStack`, `IUdsConfigService` | UDS 诊断服务执行 + 配置管理 |
| `AnalogDataViewModel` | [AnalogDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/AnalogDataViewModel.cs) | `ILogService`, `ICanServiceManager` | 加载 analog.json，按字节解析 CAN 报文为 AD 值 |
| `InputDataViewModel` | [InputDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/InputDataViewModel.cs) | `ILogService`, `ICanServiceManager` | 加载 input.json，按位解析 CAN 报文为数字输入 |
| `OutputDataViewModel` | [OutputDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/OutputDataViewModel.cs) | `ILogService` | 占位实现（18 个样例卡片） |
| `HwaCodeGenerationViewModel` | [HwaCodeGenerationViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/HwaCodeGenerationViewModel.cs) | `ILogService`, `IHeaderParser`, `IDoutConfigParser` | 拖拽 .h/.c 生成 HWA 测试 C 代码 |
| `ExcelParserViewModel` | [ExcelParserViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/ExcelParserViewModel.cs) | `IExcelParserService`, `IExcelService`, `ILogService` | 解析 EPRM Excel + 导出 |
| `SettingsViewModel` | [SettingsViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/SettingsViewModel.cs) | `ILogService` | 空占位 |

### 6.5 ViewModel 生命周期接口

非占位 ViewModel 普遍实现：
- `INavigationAware` — `OnNavigatedTo` / `OnNavigatedFrom` / `IsNavigationTarget`（控制持久化）
- `IDestructible` — `Destroy()` 在销毁时清理资源（断开连接、停止定时器、解除观察者）

---

## 七、Services 层详解

### 7.1 CAN 通信服务 (`Services/Can/`)

> 详细架构参见 [CAN_ARCHITECTURE_ANALYSIS.md](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/CAN_ARCHITECTURE_ANALYSIS.md)

#### 7.1.1 目录结构

```
Services/Can/
├── Abstractions/                    ← 接口抽象层
│   ├── ICanService.cs               ← 硬件服务核心接口
│   ├── ICanServiceFactory.cs        ← 工厂接口
│   ├── ICanServiceManager.cs        ← 管理器门面接口
│   ├── ICanMessageObserver.cs       ← 观察者接口
│   └── ITransmissionStrategy.cs     ← 发送策略接口 + TransmitResult
├── Common/                          ← 公共数据模型
│   ├── CanMessage.cs                ← 报文模型（不可变，防御性拷贝）
│   ├── CanChannelConfig.cs          ← 通道配置（不可变，ICloneable）
│   ├── ChannelStatusInfo.cs         ← 通道状态（IEquatable）
│   ├── CanServiceException.cs       ← 自定义异常
│   ├── CanBaudrateInfo.cs           ← 波特率信息
│   ├── CanHardwareType.cs           ← 硬件类型枚举
│   ├── CanFrameType.cs              ← 帧类型枚举
│   ├── CanDirectionType.cs          ← 方向枚举
│   ├── TriggerMode.cs               ← 触发模式枚举
│   └── RefreshTosunMappingsResult.cs ← TOSUN 映射刷新结果
├── Strategy/                        ← 策略层
│   ├── ICanTransmitter.cs           ← 硬件发送能力接口
│   ├── NormalCanStrategy.cs         ← 标准 CAN（≤8 字节）
│   └── CanFdStrategy.cs             ← CAN FD（≤64 字节）
├── Hardware/                        ← 硬件适配层（模板方法）
│   ├── HardwareServiceBase.cs       ← 抽象基类
│   ├── KvaserCanService.cs          ← Kvaser 实现
│   └── TosunCanService.cs           ← TOSUN 实现
├── Observer/                        ← 观察者层
│   ├── CanMessageSubject.cs         ← 消息主题
│   └── ObserverExtensions.cs        ← 匿名观察者工厂
├── Factory/
│   └── CanServiceFactory.cs         ← 硬件服务工厂
└── Manager/
    └── CanServiceManager.cs         ← 门面管理器
```

#### 7.1.2 关键接口

**`ICanService`** — 硬件服务核心契约，继承 `IDisposable`：
- `HardwareType` / `IsDisposed` 属性
- 连接：`ConnectAsync(CanChannelConfig, ct)` / `DisconnectAsync(channel, ct)`
- 收发：`TransmitAsync(CanMessage, ct)` / `StartReceiveAsync(channel, ct)` / `StopReceiveAsync(channel, ct)`
- 观察者：`AttachObserver` / `DetachObserver`
- 查询：`GetConnectedChannel()` / `GetAvailableChannels()` / `GetBaudrateInfos(isCanFd)` / `GetBusLoadAsync(channel, ct)`

**`ICanServiceManager`** — 门面接口，继承 `IDisposable`（**ViewModel 唯一依赖**）：
- 硬件切换：`SwitchHardwareAsync(CanHardwareType, ct)`
- 通道操作：`ConnectChannelAsync` / `DisconnectChannelAsync` / `SendAsync`（队列 + 流控）
- TOSUN 专用：`RefreshTosunMappings()` / `OpenTosunGuiAsync(ct)`
- 查询与观察者：`GetBaudrates` / `GetAvailableChannels` / `AttachObserver` / `DetachObserver`

**`ICanMessageObserver`** — 观察者契约：
- `ObserverId` / `OnMessageReceived(sender, CanMessage)` / `OnChannelStatusChanged(sender, ChannelStatusInfo)`

**`ITransmissionStrategy`** — 发送策略契约，含 `TransmitResult` 值类型：
- `StrategyName` / `SupportsCanFd` / `TransmitAsync` / `ValidateConfig`

#### 7.1.3 `HardwareServiceBase`（模板方法基类）

定义连接/断开/发送/接收标准流程，子类实现 6 个抽象方法：
- `ConnectHardwareAsync` / `DisconnectHardwareAsync` / `IsChannelConnectedAsync`
- `StartReceiveHardwareAsync` / `StopReceiveHardwareAsync`
- `OnTransmitAsync`（实际硬件发送）
- 抽象属性：`HardwareType` / `GetBaudrateInfos(isCanFd)`

关键成员：
- `_connectLock`（SemaphoreSlim 1,1）— 串行化连接操作
- `_connectedChannels`（ConcurrentBag<int>）— 已连接通道集合
- `_disposed`（int + Interlocked）— 内存可见性保证
- `SelectStrategy(message)` — 根据 `IsCanFd` 选择策略
- `FireMessageReceived` — 子类推送接收帧到 Subject

#### 7.1.4 `TosunCanService` vs `KvaserCanService`

| 维度 | TosunCanService | KvaserCanService |
|------|-----------------|------------------|
| 硬件类型 | `TOSUN` | `KVASER` |
| 原生库 | `Interop.TSMasterAPI.dll` | `Kvaser.CanLib.dll` (canlib32.dll) |
| 库初始化 | 静态引用计数 + 注册表修复 + 位宽匹配 | `canInitializeLibrary()` + 引用计数 |
| 通道发现 | 从 TSCAN server 读取真实映射 | `canGetNumberOfChannels` + `canGetChannelData` |
| 接收模式 | **回调模式**（`tsapp_register_event_canfd` 全局回调） | **轮询模式**（后台 Task + `canReadWait` 10ms） |
| 发送 | `tsapp_transmit_canfd_async`（统一 FD 帧） | `canWrite`（按帧类型设置 flag） |
| 总线负载 | 读取系统变量 `StatisticsCAN{ch}.BusLoad` | `canRequestBusStatistics` + `canGetBusStatistics` |
| 特殊功能 | TSMaster GUI 窗口（3 个，含 120s 超时 + 重入保护） | 无 |
| 错误解码 | `GetTsMasterErrorDescription`（含代码 81/97） | `GetKvaserErrorDesc`（canStatus 负码） |

#### 7.1.5 `CanServiceFactory`（工厂模式 + DI）

- 两个 `ConcurrentDictionary`：`_cache`（HardwareType → ICanService）+ `_registrations`（HardwareType → Func<ICanService>）
- `Register<T>()` 通过 `IContainerProvider.Resolve` 解析 DI 注册类型
- `GetOrCreate()` 使用 `_cache.GetOrAdd`，未注册抛 `ArgumentException`
- `Dispose` 释放所有缓存实例（不释放 DI 容器）

#### 7.1.6 `CanServiceManager`（门面模式）

ViewModel 唯一入口，核心职责：
- **硬件切换**（`SwitchHardwareAsync`）：`_switchLock` 串行化 → 解绑旧 forwarder → `DisconnectAllAsync` → `GetOrCreate(newType)` → `_serviceLock` 写锁切换 → 重新绑定 forwarder
- **发送队列**（`SendAsync`）：`Channel<SendEntry>` 容量 1000 + `DropOldest` + `SemaphoreSlim(10)` 并发流控
- **观察者枢纽**：单一 `MessageSubject`，内部 `_internalForwarder` 转发硬件事件到管理器级 Subject
- **生命周期**：`Dispose` 取消发送循环 → 完成 Channel → 等待 3s → 释放锁与 Subject（不释放工厂）

#### 7.1.7 `CanMessageSubject`（观察者模式）

- `ConcurrentDictionary<ObserverId, ICanMessageObserver>` 存储
- `NotifyMessageReceived` / `NotifyChannelStatus` 通过 `ThreadPool.QueueUserWorkItem` **异步投递**，避免阻塞硬件接收线程
- 单个观察者异常隔离（try/catch + `ILogService.Error`）
- `_disposed` 用 `Interlocked` 保证可见性

#### 7.1.8 策略对比

| | NormalCanStrategy | CanFdStrategy |
|---|---|---|
| `StrategyName` | `"NormalCAN"` | `"CANFD"` |
| `SupportsCanFd` | false | true |
| 长度校验 | ≤8 字节 | ≤64 字节 |
| `ValidateConfig` | Baudrate ≤1Mbps | IsCanFdEnabled + FdBaudrate>0 |

#### 7.1.9 关键数据模型

- **`CanMessage`** — 不可变，字段含 `TimestampUs`/`Channel`/`Id`(29位掩码)/`Data`(防御性拷贝)/`Direction`/`FrameType`/`IsCanFd`/`BitRateSwitch`
- **`CanChannelConfig`** — 不可变 + `ICloneable`，含 `WithChannel`/`WithBaudrate` 链式方法 + TOSUN 专用 `TosunDeviceSubType` 枚举（TC1013 默认等）
- **`ChannelStatusInfo`** — 不可变 + `IEquatable`，状态枚举 `Disconnected/Connecting/Connected/Faulted`
- **`CanServiceException`** — 含 `ErrorCode`(int) + `HardwareType`(string)
- **`RefreshTosunMappingsResult`** — `readonly struct`，状态 `Success/NotTosunDriver/Failed`

---

### 7.2 UDS 协议栈 (`Services/Uds/`)

> 详细架构参见 [UDS_PROTOCOL_STACK_ARCHITECTURE.md](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UDS_PROTOCOL_STACK_ARCHITECTURE.md)

基于 **12 种 GoF 设计模式** 构建的 ISO 14229-1 / ISO 15765-2 实现。

#### 7.2.1 目录结构

```
Services/Uds/
├── Interfaces/          ← 接口层（6 个抽象）
├── Core/                ← 协议栈核心
│   ├── UdsProtocolStack.cs        ← 门面主类
│   ├── UdsTransportLayer.cs       ← ISO 15765-2 传输层
│   └── UdsSessionStateMachine.cs  ← 会话状态机
├── Services/            ← 13 个 UDS 服务处理器
├── Factory/             ← 工厂层
├── Command/             ← 命令模式（撤销/重做）
├── Pipeline/            ← 责任链（请求预处理）
├── Events/              ← 观察者事件
├── Builder/             ← ISO-TP 帧构造器
├── Adapter/             ← CAN 控制器适配器
├── Decorator/           ← 装饰器
├── Security/            ← 安全算法（Seed-Key）
├── UdsEnums.cs / UdsConstants.cs / UdsResponse.cs / UdsServiceDescriptor.cs
├── UdsConfigModels.cs / UdsConfigService.cs / IUdsConfigService.cs
└── UDS_PROTOCOL_STACK_ARCHITECTURE.md
```

#### 7.2.2 核心类

**`UdsProtocolStack`**（[Core/UdsProtocolStack.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsProtocolStack.cs)）— 门面模式：
- `ExecuteAsync(sid, subFunction, ...)` 6 阶段流程：构建 Context → Pipeline 预验证 → 自动会话切换 → 工厂创建 handler → `BuildRequest` → 传输层发送 → 解析响应
- 自动会话切换：SID `{0x11,0x27,0x2E,0x2F,0x31,0x28,0x85,0x14,0x23}` 自动切到 Extended
- `OpenAsync`/`CloseAsync`、`UpdateAddresses`（热切换 CAN ID）、`RequestSecurityAccessAsync`（Seed→Key 2 步流程）
- `StartTesterPresentAsync`/`StopTesterPresentAsync`（功能寻址 0x3E 0x80 广播循环）
- 事件：`DiagnosticEvent` / `SessionChanged` / `StackError`

**`UdsTransportLayer`** — ISO 15765-2 实现：
- 支持 SF / SF-escape（CAN-FD `[0x00,len,data…]`）/ FF+FC+CF 多帧
- PDU 上限 4095 字节
- 单帧预注册接收避免 N_As 竞态，多帧先发后注册
- 兼容非标准 ECU FF 格式（前缀 `0x30`/`0x00`）

**`UdsSessionStateMachine`** — 状态模式：
- 状态：`Default → Extended → Programming`
- 线程安全（`_lock`），状态切换重置认证/安全级别
- `StateChanged` 在锁外触发避免死锁

#### 7.2.3 13 个 UDS 服务处理器（模板方法 + 工厂）

基类 `UdsServiceHandlerBase` 定义 `BuildRequest`/`ParsePositiveResponse` 骨架，区分正响应（`SID|0x40`）与负响应（`0x7F … NRC`）。

| SID | Handler | 服务名 |
|-----|---------|--------|
| 0x10 | SessionControlHandler | 诊断会话控制 |
| 0x11 | EcuResetHandler | ECU 复位 |
| 0x14 | ClearDiagnosticInfoHandler | 清除诊断信息 |
| 0x19 | ReadDtcInfoHandler | 读取 DTC 信息 |
| 0x22 | ReadDataByIdentifierHandler | 按标识符读取 |
| 0x23 | ReadMemoryAddressHandler | 按地址读内存 |
| 0x27 | SecurityAccessHandler | 安全访问 |
| 0x28 | CommunicationControlHandler | 通信控制 |
| 0x2E | WriteDataByIdentifierHandler | 按标识符写入 |
| 0x2F | InputOutputControlHandler | 输入输出控制 |
| 0x31 | RoutineControlHandler | 例程控制 |
| 0x3E | TesterPresentHandler | 诊断设备在线 |
| 0x85 | ControlDtcSettingHandler | DTC 设置控制 |

**`UdsServiceFactory`** — 静态 `Dictionary<byte, Type>` 映射 SID 到处理器类型，优先 DI 解析，回退 `Activator.CreateInstance`，支持运行时 `RegisterHandler` 扩展。

#### 7.2.4 责任链 `UdsRequestPipeline`

固定链路：`ParameterValidationHandler` → `TimingCheckHandler` → `SessionCheckHandler` → `SecurityCheckHandler`，返回 `null` 通过或错误字符串短路。

#### 7.2.5 命令模式 `UdsRequestCommand` + `UdsCommandHistory`

- `UdsRequestCommand` 包装 `UdsServiceContext` + 可选 `_rollbackContext`
- `UdsCommandHistory` 双栈实现 Undo/Redo，`MaxHistory=50`，FIFO 淘汰

#### 7.2.6 建造者 `IsoTpFrameBuilder`

流式 API：`SetData`/`SetTargetAddress`/`SetFlowControl` → `BuildSingleFrame()`（≤7B）/ `BuildMultiFrames()`（FF+CF），PDU 上限 4095。

#### 7.2.7 适配器 `CanControllerAdapter`

将项目 `ICanServiceManager` 适配为 UDS 专用 `ICanControllerAdapter`，实现 `ICanMessageObserver`：
- RX：`ConcurrentDictionary<CanId, ConcurrentQueue<PendingReceiver>>` 将观察者回调转 async/await
- TX：经典 CAN 填充至 8B，CAN-FD 填充至合法 DLC（`{0,1,…,8,12,16,20,24,32,48,64}`）

#### 7.2.8 安全算法（策略 + 工厂 + 管理器）

- `ISecurityAlgorithm` — 策略接口：`Name` / `Oem` / `CalculateKey(seed, accessLevel)`
- 三种实现：`GeneralSecurityAlgorithm`（通用，已知测试向量）/ `AvatrSecurityAlgorithm`（Avatr 4 字节 Seed-Key）/ `SupplierSecurityAlgorithm`（供应商算法）
- `SecurityAlgorithmFactory` — 按 OEM / 按名称查找，缺失回退 General
- `SecurityAlgorithmManager` — 门面，`Select(oem)` 切换当前算法，`CalculateKey` 代理调用

#### 7.2.9 配置服务 `UdsConfigService`

仓储模式，加载/保存 JSON：
- 连接配置 `RequestCanId`/`ResponseCanId`/`FunctionCanId`（默认 `0x7E4`/`0x7EC`/`0x7DF`）
- 13 个服务的显示名表
- `ParameterPreset` DID 列表（如 0x22 的 `0xF195` 软件版本、`0xF190` VIN 等）
- 文件不存在时自动创建默认配置

#### 7.2.10 关键常量（`UdsConstants.cs`）

`DefaultP2Ms` / `ExtendedP2Ms` / `TesterPresentP2Ms` / `MaxRetries` / `RetryDelayMs` / `CanFdSingleFrameMaxData=62` / `MaxPduSize=4095` / `BlockSize` / `STminMs` / `N_AsMs` / `N_BsMs`

---

### 7.3 HWA IO 代码生成 (`Services/HwaIoGen/`)

生成 HWA（硬件抽象层）IO 测试与监控 C 源码，**Parser → Context → Generator** 流水线架构。

#### 7.3.1 解析器

- **`HeaderParser`**（实现 `IHeaderParser`）— 从 C `.h` 文件提取枚举成员
  - 支持行/块注释剥离、`#if 0 … #else … #endif` 条件编译
  - 匹配 `typedef enum [Tag] { … } Alias;`
  - 支持显式值：十六进制、十进制、符号引用、`SYMBOL ± offset`
  - `InferTargetsAndCategories(fileName)`：`*input*` → `{(INPUTS_ENUM, Input), (AN_MCU_ENUM, AdcMcu), (AN_MUX_ENUM, AdcMux)}`；`*output*` → `{(OUTPUTS_ENUM, Output)}`
- **`DoutConfigParser`**（实现 `IDoutConfigParser`）— 用预编译正则从 `.c` 文件解析 `c_s_DOUT_CONFIG[] = { … };` 数组，提取 `{outputIndex, outputType, grpName, portName, pinIndex, activeLevel}`

#### 7.3.2 生成上下文 `GenerationContext`

密封 POCO，携带 `AllMembers`（枚举成员快照）、`DoutConfigByName`（输出名→配置）、`Bus`（`IBusStrategy`，默认 `CanStrategy`）。

#### 7.3.3 总线策略 `IBusStrategy`

| | CanStrategy | CanFdStrategy |
|---|---|---|
| `BytesPerFrame` | 8 | 64 |
| `CanIdFlagSuffix` | `""` | `" \| CANIF_FD_FLAG"` |
| 拷贝循环 | 单循环合并所有数组 | 每数组独立循环 |

#### 7.3.4 生成器（实现 `IFunctionGenerator`）

7 步流水线（在 [HwaCodeGenerationViewModel](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/HwaCodeGenerationViewModel.cs) 中按顺序执行）：

1. **`GlobalDeclarationsGenerator`** — 全局数组声明
2. **`BitPackMonitorGenerator(Input)`** — 输入位打包监控
3. **`HwaTestInputGenerator`** — 测试侧输入打包（XOR 语义）
4. **`BitPackMonitorGenerator(Output)`** — 输出位打包监控
5. **`HwaTestOutputGenerator`** — 测试侧输出解包（PWM H 桥 if/else 分支）
6. **`HwaRxCalloutGenerator`** — CAN RX 回调路由
7. **`AdcMonitorGenerator`** — ADC 监控（MCU 1 槽 + MUX 8 槽）

---

### 7.4 Excel 服务 (`Services/Excel/`)

| 文件 | 接口 | 实现要点 |
|------|------|---------|
| [ClosedXmlExcelService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Excel/ClosedXmlExcelService.cs) | `IExcelService` | 基于 ClosedXML；反射缓存 `ConcurrentDictionary<Type, PropertyColumnMap[]>`；行 1 为表头；支持 DataTable / `IEnumerable<T>` 互转；Sheet 名处理（≤31 字符、非法字符替换、唯一性） |
| [ExcelParserService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Excel/ExcelParserService.cs) | `IExcelParserService` | EPRM 信号解析：自动定位表头行（前 20 行内查找 "INPUT输入信号"/"OUTPUT输出信号"），收集 `Remark` 含 `CDD_E2` 且未删除线的信号；按接口名正则生成 `GroupName`；2 条记录的组强制保留，其余按 `DataTypeConsistent` 过滤 |
| [IExcelService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Excel/IExcelService.cs) | — | 接口契约：`SheetToDataTable` / `SheetToList<T>` / `WriteDataTableToSheet` / `ExportListToExcelAsync` 等，支持 .xlsx/.xls/.csv |

---

### 7.5 日志服务 (`Services/LogService`)

[ILogService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/ILogService.cs) + [LogService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/LogService.cs)

- 接口方法：`Debug/Info/Warn/Error/Fatal(string)` + `Error(Exception, string?)` + `Fatal(Exception, string?)`
- 所有方法使用 `[CallerMemberName]` / `[CallerFilePath]` / `[CallerLineNumber]` 自动捕获调用上下文
- 实现：基于 NLog，`Task.Run` 异步写入，不阻塞 UI 线程
- 输出格式：`[成员名 @ 文件名:行号] 消息`
- 配置（[NLog.config](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/NLog.config)）：异步文件日志，按日归档，保留 30 份，存储于 `Logs/${shortdate}.log`

---

## 八、Models 层

### 8.1 CAN 相关

| 模型 | 文件 | 说明 |
|------|------|------|
| `CanChannelInfo` | [CanChannelInfo.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/CanChannelInfo.cs) | 通道显示信息（用于 UI 列表） |
| `CanMessageModel` | [CanMessageModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/CanMessageModel.cs) | UI 绑定的报文模型（继承 BindableBase） |

> CAN 通信核心模型（`CanMessage` / `CanChannelConfig` 等）位于 [Services/Can/Common/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can)，参见 7.1.9

### 8.2 UDS 相关（[Models/Uds/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/Uds)）

| 模型 | 说明 |
|------|------|
| `OemType` | OEM 枚举（General/Avatr/Supplier） |
| `UdsDidDefinition` | DID 定义 |
| `UdsLogEntry` | 诊断日志条目 |
| `UdsResponseStatus` | 响应状态 |
| `UdsSessionInfo` | 会话信息快照 |

### 8.3 IO 与代码生成

| 模型 | 文件 | 说明 |
|------|------|------|
| `AnalogDataCardModel` / `AnalogSignalConfigModel` | [AnalogDataCardModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/AnalogDataCardModel.cs) / [AnalogSignalConfigModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/AnalogSignalConfigModel.cs) | 模拟信号卡片 + 配置 |
| `InputDataCardModel` / `InputSignalConfigModel` | [InputDataCardModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/InputDataCardModel.cs) / [InputSignalConfigModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/InputSignalConfigModel.cs) | 数字输入卡片 + 配置 |
| `DoutConfigModel` | [DoutConfigModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/DoutConfigModel.cs) | DOUT 配置（用于 HWA 生成） |
| `EnumMemberModel` / `MemberCategory` | [EnumMemberModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/EnumMemberModel.cs) / [MemberCategory.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/MemberCategory.cs) | 枚举成员 + 类别（Input/Output/AdcMcu/AdcMux/Legacy） |

### 8.4 Excel 解析（[Models/ExcelParser/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/ExcelParser)）

`SignalRecord` / `SignalType` / `DataTypeConsistency` — EPRM 信号记录与类型一致性检查

### 8.5 通用

| 模型 | 文件 | 说明 |
|------|------|------|
| `MenuItemModel` | [MenuItemModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models/MenuItemModel.cs) | 侧边栏菜单项（含 `IsPersistent` 标志、`MenuIconType` 枚举） |

---

## 九、Views / Styles / Behaviors / Converters

### 9.1 Views（[Views/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views)）

| View | 对应 ViewModel | 说明 |
|------|---------------|------|
| `MainWindow.xaml` | `MainWindowViewModel` | 主窗口（左 SideBarRegion + 右 ContentRegion） |
| `SidebarView.xaml` | `SidebarViewModel` | 侧边栏菜单树 |
| `CanToolView.xaml` | `CanToolViewModel` | CAN 工具（连接/报文/发送/过滤） |
| `UdsToolView.xaml` | `UdsToolViewModel` | UDS 诊断工具 |
| `InputDataView.xaml` / `AnalogDataView.xaml` / `OutputDataView.xaml` | 对应 VM | IO 数据卡片展示 |
| `HwaCodeGenerationView.xaml` | `HwaCodeGenerationViewModel` | HWA 代码生成器 |
| `ExcelParserView.xaml` | `ExcelParserViewModel` | Excel 解析器 |
| `SettingsView.xaml` | `SettingsViewModel` | 设置页（占位） |

### 9.2 Styles（[Styles/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Styles)）

在 [App.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml) 中合并的资源字典：
- `ButtonStyles.xaml` / `ComboBoxStyles.xaml` / `DataGridStyles.xaml` / `TextBoxStyles.xaml`
- `InputDataCardStyles.xaml` / `AnalogDataCardStyles.xaml`
- 应用级共享：`FontFamily x:Key="IconFont"` = Segoe MDL2 Assets

### 9.3 Behaviors（[Behaviors/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Behaviors)）

| 行为 | 用途 |
|------|------|
| `DataGridAutoScrollBehavior` | DataGrid 自动滚动到最新行 |
| `DropZoneFileDropBehavior` | 拖拽文件区，将文件路径绑定到 Command |
| `HexByteInputBehavior` | 十六进制字节输入约束 |
| `MouseLeftButtonDownCommandBehavior` | 将鼠标左键事件转 Command |
| `WatermarkHelper` | 输入框水印辅助 |

### 9.4 Converters（[Converters/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Converters)）

9 个布尔/枚举到 UI 属性的转换器：`BoolToBackground` / `BoolToBusForeground` / `BoolToBusText` / `BoolToCollapsed` / `BoolToIconColor` / `BoolToVisibility` / `EnumDescription` / `ExpandToAngle` / `ExpandToWidth`

### 9.5 Globals（[Globals/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Globals)）

- `BatchObservableCollection<T>` — 支持批量添加避免频繁通知
- `CodeGenHelpers` — 代码生成辅助（CAN ID 映射、帧后缀）

---

## 十、关键运行流程

### 10.1 CAN 总线连接与报文接收

```
用户在 CanToolView 选择硬件/通道/波特率 → 点击 Bus On
   │
   ▼
CanToolViewModel.ToggleBusCommand
   │  BuildChannelConfig() 构造 CanChannelConfig
   ▼
ICanServiceManager.ConnectChannelAsync(config, ct)
   │  _switchLock.Wait() 串行化
   ▼
CanServiceManager → _currentService.ConnectAsync(config, ct)
   │
   ▼
HardwareServiceBase.ConnectAsync
   │  _connectLock.Wait()
   │  ConnectHardwareAsync(config, ct)  ← 子类实现
   │  _connectedChannels.Add(ch)
   │  NotifyChannelStatus(Connected)
   │  StartReceiveAsync(ch, ct)
   ▼
硬件后台接收（TosunCanService 回调 / KvaserCanService 轮询）
   │  解析原始帧 → FireMessageReceived(CanMessage)
   ▼
CanMessageSubject.NotifyMessageReceived
   │  ThreadPool.QueueUserWorkItem 异步投递
   ▼
_internalForwarder (Manager 内部观察者) → Manager 级 MessageSubject
   │  再次 ThreadPool 异步投递
   ▼
所有已注册的 ICanMessageObserver.OnMessageReceived
   ├── CanToolViewModel: ConcurrentQueue 缓冲 → 50ms DispatcherTimer 批量刷新 UI
   ├── UdsToolViewModel: 触发 UDS 响应处理
   ├── AnalogDataViewModel: 按字节解析 → 更新卡片
   └── InputDataViewModel: 按位解析 → 更新卡片
```

### 10.2 CAN 报文发送

```
CanToolViewModel.ToggleSendCommand
   │  构造 CanMessage
   ▼
ICanServiceManager.SendAsync(message, ct)
   │  _sendChannel.Writer.TryWrite(SendEntry)
   │  若满则 DropOldest 并返回 false
   ▼
后台 RunSendLoopAsync
   │  _sendRateLimit.WaitAsync() (并发≤10)
   │  ProcessSendEntryAsync → _currentService.TransmitAsync
   ▼
HardwareServiceBase.TransmitAsync
   │  SelectStrategy(message) → NormalCanStrategy / CanFdStrategy
   │  strategy.TransmitAsync → ICanTransmitter.TransmitAsync
   │  TOCTOU 重新检查通道连接
   ▼
OnTransmitAsync (子类硬件调用)
   ├── TosunCanService: tsapp_transmit_canfd_async
   └── KvaserCanService: canWrite
   │
   ▼
Tcs.TrySetResult → SendAsync 返回
```

### 10.3 UDS 诊断请求

```
UdsToolViewModel.SendUdsCommand
   │  构造请求参数 (SID, SubFunction, DID, Payload...)
   ▼
IUdsProtocolStack.ExecuteAsync(sid, subFunction, ...)
   │  Phase 1: 构建 UdsServiceContext（按 SID 选择超时）
   │  Phase 2: UdsRequestPipeline 预验证（参数/时序/会话/安全）
   │  Phase 3: 自动会话切换到 Extended（特定 SID）
   │  Phase 4: UdsServiceFactory.Create(sid) → handler.BuildRequest
   │  Phase 5: IsoTpFrameBuilder.SetData → UdsTransportLayer.SendAndWaitAsync
   ▼
UdsTransportLayer
   │  单帧：直接发送 + 预注册接收
   │  多帧：FF → 等待 FC → CF 序列
   ▼
CanControllerAdapter.TransmitAsync
   │  经典 CAN 填充至 8B / CAN-FD 填充至合法 DLC
   ▼
ICanServiceManager.SendAsync → 硬件发送
   │
   ▼  ECU 响应
CanControllerAdapter.OnMessageReceived (观察者回调)
   │  ConcurrentQueue<PendingReceiver> → TaskCompletionSource.TrySetResult
   ▼
UdsTransportLayer 接收 → handler.ParseResponse
   │  正响应：发布 DiagnosticEvent，更新状态机
   │  负响应：抛 NRC 异常
   ▼
UdsToolViewModel 通过事件订阅更新 UI
```

### 10.4 HWA 代码生成

```
用户拖拽 .h/.c 文件 → DropZoneFileDropBehavior → DropFilesCommand
   │
   ▼
HwaCodeGenerationViewModel.LoadFiles
   │  HeaderParser.InferTargetsAndCategories(fileName)
   │  HeaderParser.ParseEnums(source, targetEnum, category, startIndex)
   │  若 .c: DoutConfigParser.Parse(source)
   ▼
用户勾选成员 → 选择 CAN/CAN-FD → GenerateCommand
   │  构建 GenerationContext(AllMembers, DoutConfigByName, Bus)
   ▼
按顺序执行 7 个 IFunctionGenerator:
   1. GlobalDeclarationsGenerator
   2. BitPackMonitorGenerator(Input)
   3. HwaTestInputGenerator
   4. BitPackMonitorGenerator(Output)
   5. HwaTestOutputGenerator
   6. HwaRxCalloutGenerator
   7. AdcMonitorGenerator
   │
   ▼
GeneratedCode 拼接 → SaveCommand → SaveFileDialog → UTF-8 (无 BOM) .c 文件
```

---

## 十一、项目运行方式

### 11.1 开发环境要求

- **.NET 8 SDK**（目标框架 `net8.0-windows`）
- **Visual Studio 2022**（推荐 17.x，已含 .NET 桌面开发工作负载）或同等 IDE
- **Windows 操作系统**（WPF 依赖 Windows）

### 11.2 硬件驱动（按需）

- **TOSUN 设备**：安装 TSMaster 软件（驱动 + GUI），确保 `Interop.TSMasterAPI.dll` 可加载，注册表 `HKCU\Software\TOSUN\TSMaster\bin64` 指向安装目录
- **Kvaser 设备**：安装 Kvaser 驱动包（含 `canlib32.dll`）

### 11.3 构建与运行

```bash
# 命令行构建
dotnet build d:\ATECH\ToolKitHMI\ToolKitHMI.sln -c Debug

# 运行
dotnet run --project d:\ATECH\ToolKitHMI\ToolKitHMI\ToolKitHMI.csproj
```

或在 Visual Studio 中打开 `ToolKitHMI.sln`，按 F5 调试运行。

### 11.4 输出目录结构

构建产物位于 `bin/Debug/net8.0-windows/`：
- `ToolKitHMI.exe` — 主程序
- `Configs/UdsServiceConfig.json` — UDS 配置（首次运行由 [UdsConfigService](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs) 自动生成）
- `Files/*.json` — IO 信号映射（始终从项目复制）
- `Logs/${shortdate}.log` — 运行日志（按日归档）
- `NLog.config` — 日志配置
- 各依赖 DLL（Prism / NLog / ClosedXML / Interop.TSMasterAPI / Kvaser.CanLib 等）

### 11.5 关键运行注意事项

> 以下来自项目工程经验（[project_memory](file:///c:/Users/haibo/.trae-cn/memory/projects/-d-ATECH-ToolKitHMI/project_memory.md)）：

1. **TSMaster GUI 必须先启动并打开设备**，再尝试 ToolKitHMI 连接
2. **TOSUN 通道映射**需在 TSMaster 中预先配置，ToolKitHMI 通过 `RefreshTosunMappings` 从 TSCAN server 读取
3. **TSMaster GUI 窗口**（主窗口/硬件配置/通道映射）通过 `Interlocked` 标志防止重复打开，超时 120 秒
4. **虚拟设备**会返回 64 条假映射，`tsapp_get_mapping` 行为在连接/断开状态下不同，需按映射数 <16 过滤
5. **`tsapp_set_mapping_verbose`** 在设备名不匹配时会覆盖用户配置，存在有效映射时应跳过
6. **CanToolViewModel** 报文刷新采用 50ms 批量更新 + ConcurrentQueue 合并去重，避免 UI 卡顿
7. **持久化页面**（INPUT/OUTPUT/ANALOG）切换导航不会销毁，确保数据采集连续性

---

## 十二、设计模式应用汇总

| 模式 | 应用位置 | 说明 |
|------|---------|------|
| **MVVM** | 整体架构 | Prism BindableBase + DelegateCommand + Region 导航 |
| **依赖注入** | [App.xaml.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml.cs) | Prism Unity 容器，全 Singleton 注册 |
| **模块化** | [SidebarModule](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Modules/SidebarModule.cs) | Prism IModule |
| **门面模式** | `CanServiceManager` / `UdsProtocolStack` | 统一入口屏蔽内部复杂性 |
| **工厂模式** | `CanServiceFactory` / `UdsServiceFactory` | 按类型创建并缓存实例 |
| **抽象工厂** | `UdsProtocolVariantFactory` | 协议变体族创建 |
| **模板方法** | `HardwareServiceBase` / `UdsServiceHandlerBase` | 定义骨架，子类实现差异步骤 |
| **策略模式** | `NormalCanStrategy`/`CanFdStrategy` / `IBusStrategy` / `ISecurityAlgorithm` | 算法族可互换 |
| **观察者模式** | `CanMessageSubject` + `ICanMessageObserver` / UDS Events | 解耦事件源与消费方 |
| **命令模式** | `UdsRequestCommand` + `UdsCommandHistory` | 封装请求 + 撤销/重做 |
| **责任链** | `UdsRequestPipeline` | 请求预处理链 |
| **状态模式** | `UdsSessionStateMachine` | 会话状态转换 |
| **建造者** | `IsoTpFrameBuilder` | 分步构建 ISO-TP 帧 |
| **适配器** | `CanControllerAdapter` | 适配 ICanServiceManager 到 UDS 接口 |
| **装饰器** | `UdsDecorators` | 日志/性能/DTC 快照增强 |
| **原型模式** | `CanChannelConfig`（ICloneable + With 方法） | 不可变链式修改 |
| **仓储模式** | `UdsConfigService` | 配置持久化 |

---

## 十三、目录索引（快速跳转）

### 项目根
- [ToolKitHMI.csproj](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ToolKitHMI.csproj)
- [App.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml) / [App.xaml.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml.cs)
- [NLog.config](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/NLog.config)
- [AssemblyInfo.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/AssemblyInfo.cs)

### 模块与常量
- [Modules/SidebarModule.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Modules/SidebarModule.cs)
- [Constants/RegionNames.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Constants/RegionNames.cs)

### ViewModels
- [MainWindowViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/MainWindowViewModel.cs)
- [SidebarViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/SidebarViewModel.cs)
- [CanToolViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs)
- [UdsToolViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs)
- [AnalogDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/AnalogDataViewModel.cs)
- [InputDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/InputDataViewModel.cs)
- [OutputDataViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/OutputDataViewModel.cs)
- [HwaCodeGenerationViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/HwaCodeGenerationViewModel.cs)
- [ExcelParserViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/ExcelParserViewModel.cs)
- [SettingsViewModel.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/SettingsViewModel.cs)

### Views
- [MainWindow.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/MainWindow.xaml)
- [SidebarView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/SidebarView.xaml)
- [CanToolView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/CanToolView.xaml)
- [UdsToolView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml)
- [InputDataView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/InputDataView.xaml)
- [AnalogDataView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/AnalogDataView.xaml)
- [OutputDataView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/OutputDataView.xaml)
- [HwaCodeGenerationView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/HwaCodeGenerationView.xaml)
- [ExcelParserView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/ExcelParserView.xaml)
- [SettingsView.xaml](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Views/SettingsView.xaml)

### CAN 服务
- [Abstractions/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Abstractions)
- [Common/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Common)
- [Strategy/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Strategy)
- [Hardware/HardwareServiceBase.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/HardwareServiceBase.cs)
- [Hardware/TosunCanService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs)
- [Hardware/KvaserCanService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/KvaserCanService.cs)
- [Factory/CanServiceFactory.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Factory/CanServiceFactory.cs)
- [Manager/CanServiceManager.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Manager/CanServiceManager.cs)
- [Observer/CanMessageSubject.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/Observer/CanMessageSubject.cs)
- [CAN_ARCHITECTURE_ANALYSIS.md](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/CAN_ARCHITECTURE_ANALYSIS.md)

### UDS 服务
- [Core/UdsProtocolStack.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsProtocolStack.cs)
- [Core/UdsTransportLayer.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsTransportLayer.cs)
- [Core/UdsSessionStateMachine.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsSessionStateMachine.cs)
- [Services/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Services) — 13 个 SID 处理器
- [Factory/UdsServiceFactory.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Factory/UdsServiceFactory.cs)
- [Pipeline/UdsRequestPipeline.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Pipeline/UdsRequestPipeline.cs)
- [Command/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Command)
- [Builder/IsoTpFrameBuilder.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Builder/IsoTpFrameBuilder.cs)
- [Adapter/CanControllerAdapter.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Adapter/CanControllerAdapter.cs)
- [Security/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/Security)
- [UdsConfigService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs)
- [UDS_PROTOCOL_STACK_ARCHITECTURE.md](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UDS_PROTOCOL_STACK_ARCHITECTURE.md)

### 其他服务
- [HwaIoGen/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/HwaIoGen)
- [Excel/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Excel)
- [ILogService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/ILogService.cs) / [LogService.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/LogService.cs)

### 模型与样式
- [Models/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Models)
- [Styles/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Styles)
- [Behaviors/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Behaviors)
- [Converters/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Converters)
- [Globals/](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Globals)

---

> **相关文档**
> - [CAN 架构分析报告](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Can/CAN_ARCHITECTURE_ANALYSIS.md) — CAN 模块详细设计
> - [UDS 协议栈架构文档](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/Services/Uds/UDS_PROTOCOL_STACK_ARCHITECTURE.md) — UDS 模块详细设计
> - [CanToolViewModel 分析](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel_ANALYSIS.md) — CanTool VM 详细分析
> - [ViewModel 分析](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/ViewModels/VIEWMODEL_ANALYSIS.md) — 全部 VM 分析
