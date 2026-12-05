# Allinone 视图规格文档集

> 本文档集将每个 **View + ViewModel 视为一个独立应用**，为后续**全功能自动化测试**提供规格依据。
> 每个视图文档包含六大章节：**需求规格 / 设计 / 详细设计与模块划分 / 数据接口 / 文件交互格式 / 测试规格**。
>
> 文中源码行号用于快速定位，重构后可能漂移；与代码冲突时以类型/方法名为准。

---

## 一、项目总览

Allinone 是 WPF + Prism 9（Unity）+ .NET 8 的 CAN/UDS 诊断工具。分层架构：

```
View (XAML) → ViewModel (BindableBase) → Service 接口 → Service 实现 → 硬件 P/Invoke
                                            ↑ 依赖注入（App.xaml.cs RegisterTypes）
```

| 层次 | 约定 |
|---|---|
| 依赖方向 | View 不得直连 Service；ViewModel 不得直连硬件 DLL；低层不得反向依赖高层 |
| 生命周期 | 运行时持续页（CAN/UDS）KeepAlive=true；数据采集/工具页 KeepAlive=false |
| 线程 | 属性变更必须在 UI 线程；硬件/IO 全异步（CancellationToken 贯穿）；集合跨线程用 BatchObservableCollection |
| 异常 | 致命异常不吞（OOM/StackOverflow/AV/SEH）；订阅者异常隔离；OCE 向上传播或转结果对象 |
| 资源 | IDisposable 用 Interlocked `_disposed` 幂等；Dispose 顺序：取消 → 关闭 → 等待退出 → 释放 |

---

## 二、视图清单

| # | 视图 | ViewModel | 职责 | 规格文档 |
|---|---|---|---|---|
| 1 | MainWindow | MainWindowViewModel | 主窗口壳（Region 宿主/导航） | [MainWindow-View.md](MainWindow-View.md) |
| 2 | SidebarView | SidebarViewModel | 侧边栏导航（菜单树/分组折叠） | [SidebarView-View.md](SidebarView-View.md) |
| 3 | CanToolView | CanToolViewModel | CAN 工具（收发/周期发送/驱动切换/总线统计） | [CanToolView-View.md](CanToolView-View.md) |
| 4 | UdsToolView | UdsToolViewModel | UDS 诊断（服务请求/命令序列/TP/配置） | [UdsToolView-View.md](UdsToolView-View.md) |
| 5 | InputDataView | InputDataViewModel | 输入信号监控（input.json 驱动） | [InputDataView-View.md](InputDataView-View.md) |
| 6 | OutputDataView | OutputDataViewModel | 输出控制（测试帧发送/卡片点击） | [OutputDataView-View.md](OutputDataView-View.md) |
| 7 | AnalogDataView | AnalogDataViewModel | 模拟量监控（analog.json 驱动） | [AnalogDataView-View.md](AnalogDataView-View.md) |
| 8 | EprmSignalMappingView | EprmSignalMappingViewModel | Excel → NVM 信号转换（解析/导出/生成 C） | [EprmSignalMappingView-View.md](EprmSignalMappingView-View.md) |
| 9 | HwaCodeGenerationView | HwaCodeGenerationViewModel | HWA 代码生成（头文件解析/枚举/生成 C） | [HwaCodeGenerationView-View.md](HwaCodeGenerationView-View.md) |
| 10 | HwaJsonGenerationView | HwaJsonGenerationViewModel | IO 源解析 → 3 个 JSON 配置生成 | [HwaJsonGenerationView-View.md](HwaJsonGenerationView-View.md) |
| 11 | CddSignalMappingView | CddSignalMappingViewModel | RTE 接口映射检查 | —（待补） |

> `CddSignalMappingView` 已在 `App.xaml.cs` 注册，规格文档 `CddSignalMappingView-View.md` 尚未创建。

---

## 三、通用数据接口（跨视图共享）

| 接口 | 所在目录 | 职责 | 主要消费者 |
|---|---|---|---|
| `ILogService` | Services/Logging/Abstractions/ILogService.cs | 分级日志（Debug/Info/Warn/Error/Fatal） | 全部 |
| `ICanServiceManager` | Services/Can/Abstractions | CAN 门面：连接/断开/发送/观察者/快照/硬件切换 | CAN/UDS/输入/输出/模拟页 |
| `ICanService` / `ICanTransmitter` | Services/Can/Abstractions | 硬件服务契约 | CanServiceManager |
| `ICanMessageObserver` | Services/Can/Abstractions | CAN 报文观察者（OnMessageReceived/OnChannelStatusChanged） | 各监控页 |
| `IUdsProtocolStack` | Services/Uds/Abstractions | UDS 协议栈门面（AsyncExecute/ChangeSession/TP/事件） | UDS 页 |
| `ICanControllerAdapter` | Services/Uds/Abstractions | UDS 层 CAN 适配（Send/Receive/帧缓存） | UdsProtocolStack |
| `IUdsConfigService` | Services/Uds/Abstractions  | UDS 配置仓储（Load/Save/Export 模板） | UDS 页 |
| `IE2SignalPipelineService` | Services/Excel/Abstractions | E2 信号解析管道 | EprmSignalMapping 页 |
| `IExcelService` | Services/Excel/Abstractions | Excel 读写 | EprmSignalMapping 页 |
| `ICddE2CodeGeneratorService` | Services/Excel/Abstractions | CDD_E2_Cfg.c 生成 | EprmSignalMapping 页 |
| `IHeaderParser` / `IDoutConfigParser` | Services/HwaIoGen | C 头文件/输出配置解析 | HWA 代码页 |
| `IIoSourceParser` | Services/HwaIoGen | IO 源解析 | HWA JSON 页 |

公共组件（Globals/）：`AsyncExecutionGate`（RAII 执行门）、`PeriodicLoopRunner`（周期任务）、`BatchObservableCollection`（批量集合）、`ActivationScope`（激活会话）、`NativeCallGuard`（原生调用租约）、`UiDispatcher`（UI 调度）。

---

## 四、文档模板（六章节）

1. **需求规格**：视图职责一句话、用户场景（Use Case 编号）、功能清单（命令/交互/展示）、非功能需求（性能/并发/异常/资源）；
2. **设计**：MVVM 结构、状态管理（可观察属性/命令）、依赖注入清单、生命周期（导航/销毁）、关键 OOP 设计决策；
3. **详细设计与模块划分**：模块/类清单（职责、关键字段）、关键方法流程（步骤级）、模块依赖图（文本）、线程模型；
4. **数据接口**：ViewModel 公共接口表（属性/命令/事件签名）、依赖服务调用表、消息与事件契约（CAN 报文字段、UDS 事件载荷）；
5. **文件交互格式**：读写文件路径、JSON/二进制结构（带示例）、编码（UTF-8 无 BOM）、大小上限与校验规则；
6. **测试规格**：验收点清单（前置条件 → 操作 → 期望，可直接转自动化用例）、边界/异常场景、可测性说明（依赖注入 mock 点）。

---

## 五、测试准备导图

```
视图规格文档（本文档集）
    ├─ 需求规格     → 功能测试用例（UI 行为验收）
    ├─ 数据接口     → 单元测试 mock 点（Service 接口契约测试）
    ├─ 文件交互格式 → 数据驱动测试（输入文件样例/非法样例）
    ├─ 详细设计     → 集成测试（模块流程/线程模型/竞态场景）
    └─ 测试规格     → 自动化测试直接映射（每条验收点 → 一个测试用例）
```

现有测试基线：Allinone.Tests（xUnit + Moq + FluentAssertions，`[Collection("WpfDispatcher")]` 提供 UI 线程）。

---

## 六、自动化测试环境与文件输入准备

> 汇总自各视图文档第 6 章「测试规格」与既有测试工程 `Allinone.Tests`（当前基线 2290 条，2026-12-05；以 `dotnet test` 实际结果为准）。

### 6.1 环境清单

| 项 | 要求 | 说明 |
|---|---|---|
| 操作系统 | Windows 10/11 | WPF（net8.0-windows）无法在 Linux/macOS 运行测试 |
| SDK | .NET 8 SDK（Windows Desktop 负载） | `dotnet test` 直接运行 `Allinone.Tests` |
| 测试框架 | xUnit + Moq + FluentAssertions | 已在测试工程引用，无需额外安装 |
| UI 线程设施 | `WpfApplicationFixture`（STA 线程 + `Dispatcher.Run` 泵）+ `[Collection("WpfDispatcher")]` | 凡涉及 `Dispatcher`/`ObservableCollection` 跨线程的 VM 测试必须加入该 Collection（`TestInfrastructure/WpfApplicationFixture.cs`） |
| 调度辅助 | `DispatcherHelper.InvokeAsync`（Action/Func——异步任务须在委托内启动、委托外 `await task`）；`WaitUntilAsync` 超时轮询；`PrivateMethodInvoker` | 位于 `TestInfrastructure/`；禁止 `async () => await` 模式（不被等待） |
| 硬件 | **单元/集成测试不需要硬件**：mock `ICanServiceManager`（`SetupGet(IsAvailable)`、`AttachObserver(...).Callback(...)` 捕获观察者即可驱动全链路解析） | 真实联调需 Kvaser 设备或 TOSUN TSMaster 虚拟通道 |
| UI 冒烟（可选） | FlaUI 等桌面 UI 自动化库 | 现有测试为 VM 层；真实界面验收（卡片点击、模板渲染）可另建 UI 自动化层 |

### 6.2 文件输入清单（按视图）

| 视图 | 输入文件 | 放置位置 / 加载顺序 | 结构与校验见 |
|---|---|---|---|
| InputDataView | `input.json` | 默认嵌入资源 `Files.input.json`；页面右键菜单可手动选择外部 JSON（失败回退内嵌） | `InputDataView-View.md` §5 |
| OutputDataView | `output.json` | 同上（`Files.output.json`） | `OutputDataView-View.md` §5 |
| AnalogDataView | `analog.json` | 同上（`Files.analog.json`） | `AnalogDataView-View.md` §5 |
| EprmSignalMappingView | `SignalList.xlsx`（EPRM Sheet）、`Rte_Type.h`、上次导出 Excel（LastExport Sheet） | 浏览/拖拽选择；单文件 ≤10 MB | `EprmSignalMappingView-View.md` §5 |
| HwaCodeGenerationView | 样例 `.h`/`.c`（enum 定义、`OUTPUTS_DEFINE`/`OUTPUTS_TABLE` 宏、`c_s_DOUT_CONFIG`） | 拖拽/浏览；10 MB 上限 | `HwaCodeGenerationView-View.md` §5 |
| HwaJsonGenerationView | IO 源 `.h` | 拖拽/浏览；10 MB 上限（加载阶段校验） | `HwaJsonGenerationView-View.md` §5 |
| UdsToolView | `UdsConfig.json`（连接参数/参数预设/`$Cmd:` 命令序列/DTC 描述库） | 配置服务目录加载 | `UdsToolView-View.md` §5 |

### 6.3 数据驱动测试约定

- **配置注入可选两种方式**：① 注入 `IJsonConfigLoader` 替身直接控制加载结果（完全隔离，推荐）；② 走真实文件——三个数据页默认只加载内嵌资源（`AsyncLoad`），外部文件仅在页面右键菜单选定后经 `AsyncLoadFromFile` 读取，测试可直接调用 `AsyncReloadConfiguration(路径)` 驱动；配置驱动用例可注入内嵌读取替身供给大体量 JSON（参照 `TestInfrastructure/DataPageConfigFixture.cs` 生成 10000 信号），并行写文件用例须靠 Collection 串行化避免互相污染。
- **编码**：所有样例文件 UTF-8 无 BOM；Excel 样例可用 ClosedXml 在测试内生成，也可手工维护样例文件。
- **断言风格**：卡片颜色比较 `SolidColorBrush.Color` 值而非引用；PWM 随机占空比只能断言区间 `[1,100]`；异步收敛用 `WaitUntilAsync` 轮询而非固定 `Task.Delay`；`async void OnNavigatedTo` 无法 await，以 `Cards.Count`/`AttachObserver` 次数/`AsyncSend` 次数轮询收敛。
- **验收点映射**：各视图文档 §6.1 的 AC/TC 编号表（共约 270 条）逐条对应一个可执行用例；§6.2 边界异常场景补充非法输入样例；§6.3 已标注 mock 点与当前覆盖缺口（如 FD/BRS 联动、JSON 页 `AsyncExecuteParse` 状态机、发送路径等），作为后续用例补齐清单。
