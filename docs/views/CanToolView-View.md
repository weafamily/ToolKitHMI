# CanToolView 规格文档（CAN 工具页）

> 本文以代码为唯一依据，只描述实际存在的类型、属性与调用关系。凡代码中未确认的行为，均显式标注"未确认"，不做设计推测。
>
> 核对基线：`Allinone/Views/CanToolView.xaml`（1268 行）、`Allinone/ViewModels/CanToolViewModel.cs`、`Allinone/Services/Can/**`（36 个 .cs）、`Allinone/App.xaml.cs` L382-L398。
> 最后核对日期：2026-11-26。

---

## 1. 需求规格

### 1.1 视图职责

CanToolView 是 CAN 总线调试页，提供一条完整链路：选择硬件驱动与通道 → 打开总线 → 观察收发报文 → 单次或周期发送 → 查看总线统计。页面本身不持久化任何数据，全部状态随页面生命周期存在。

### 1.2 用户场景

| 场景 | 操作路径 | 可观察结果 |
|---|---|---|
| 连接并观察 | 选驱动 → 选通道 → 选波特率 →（可选）CAN FD / BRS / 扩展帧 → 点 Bus 开关 | 按钮切运行态、统计行出现配置文本、配置控件锁定；DataGrid 持续追加报文并自动贴底 |
| 单次发送 | 展开右侧面板 → 填 CanId / DLC / 通道 / 帧格式 → 在 8×8 矩阵填数据 → 发送 | 报文列表出现一条 Tx 记录 |
| 周期发送 | 勾选 Periodic Send 并设定周期 | 按周期重复发送；期间 CanId、DLC、帧格式锁定，数据矩阵仍可编辑 |
| 切换硬件 / 热插拔 | 总线关闭后改驱动类型；或直接插拔 USB-CAN 设备 | 旧服务断开并注销、新服务创建、通道强制重枚举；热插拔触发重扫描并回 UI 更新通道列表 |
| TOSUN 映射维护 | 选中 TOSUN 且总线未运行时，点 Channel Mapping / 刷新按钮 | 打开 TSMaster 界面或刷新真实通道映射 |

### 1.3 功能清单

| 编号 | 功能 | 实现位置 | 说明 |
|---|---|---|---|
| F1 | 驱动类型选择 | View 工具行 ComboBox → `DriverTypes` / `SelectedDriverType` | 取值 `CanHardwareType`：`KVASER`、`TOSUN` |
| F2 | TOSUN 专属操作组 | View L678-L699 | 仅 `IsTosunSelected` 为真时可见 |
| F3 | 通道 / 波特率 / FD 波特率选择 | View L702-L731 | 数据源来自 `CanChannels`、`CanBaudrates`、`CanfdBaudrates` |
| F4 | CAN FD / BRS / 扩展帧开关 | View L734-L762 | 三个 `LabeledCheckBox`，可编辑性受 `IsBrsEnabled`、`IsExtFrameEditable` 控制 |
| F5 | 总线开关 | View L779-L839 | `ToggleBusCommand`，按钮模板按 `IsBusOn` 切换图标、前景色与文字 |
| F6 | 总线统计展示 | View L842-L862 | 单 TextBlock 五个 Run：`BusConfigText`、`BusLoadText`、`ErrorFrameText` |
| F7 | 报文列表 | View L899-L1040 | `Messages` + 9 个文本列 + 1 个模板列 `RawData` |
| F8 | 报文自动滚动 | `DataGridAutoScrollBehavior` | 100 ms 节流，距底部 48 px 内视为贴底 |
| F9 | 发送面板折叠 | View L1060-L1122 | `IsSendPanelExpanded`，Header 点击经 `ToggleSendPanelCommand` 切换 |
| F10 | 发送参数编辑 | View L1122-L1199 | CanId（`CanIdInputBehavior`）、DLC、通道、帧格式、周期 |
| F11 | 数据矩阵 | View L1213-L1256 | 外层按行、内层 `UniformGrid Columns=8`，单元格 `HexByteInputBehavior`（`MaxBytes=1`） |
| F12 | 周期发送开关 | View L1200 附近 Periodic Send | `IsPeriodicSendChecked`，可用性受 `CanSendEnabled` 约束 |
| F13 | 通道热插拔响应 | `IHardwareDeviceMonitor.DeviceChanged` | 触发重扫描，结果经 `UiDispatcher` 回 UI |
| F14 | TOSUN 通道映射 | `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | 两个命令都要求 TOSUN 驱动且总线未运行 |

### 1.4 非功能需求

| 维度 | 实际约束 |
|---|---|
| 报文吞吐 | 接收侧先入 `ConcurrentQueue`，再由 `DispatcherTimer` 批量刷入 `Messages`，避免逐帧触发 UI 更新 |
| UI 响应 | 命令统一经 `AsyncCommandGuard.RunAsync(..., OnCommandFailure)` 执行，异常不逃逸到 UI 线程 |
| 内存 | 同 ID 报文经 `ConcurrentDictionary` 合并计数；过期条目由 `CleanupStaleMessages` 清理 |
| 降级 | `CanServiceManager` 构造失败时降级为 `NullCanService` 单例；统计查询失败、未连接或硬件不支持时 `BusLoad` / `ErrorFrameCount` 为 `-1`，界面统一显示 `--` |
| 背压 | 发送队列有界 1000，观察者派发队列有界 4096，满时显式丢弃并记 Warn |

### 1.5 术语与前提

| 术语 | 含义 |
|---|---|
| CAN FD | 支持更长数据段（最多 64 字节）与更高比特率的 CAN 协议变体 |
| BRS | Bit Rate Switch，FD 帧数据段切换高速率；仅在 FD 开启且总线未运行时可改 |
| DLC | 数据长度码，决定本报文携带的字节数 |
| 扩展帧 | 29 位标识符帧；与 11 位标准帧互斥，由 `SendIsExtended` 控制 |
| 总线负载 | 总线占用率百分比；查询不可用时为 `-1` |
| 错误帧 | 控制器累计接收错误帧计数；不可用时为 `-1` |
| TCS | `TaskCompletionSource`，发送队列用它向调用方回报每条报文的结果 |
| 空对象 | `NullCanService`，无硬件时的降级实现，不抛异常、返回安全默认值 |

---

## 2. 设计

### 2.1 分层与类职责

```mermaid
graph TD
    V["CanToolView.xaml<br/>视图，无 code-behind 逻辑"] --> VM["CanToolViewModel<br/>BindableBase / INavigationAware / IDestructible"]
    VM --> MGR["ICanServiceManager<br/>门面契约"]
    MGR --> IM["CanServiceManager<br/>切硬件 / 转发事件 / 发送队列"]
    IM --> FAC["ICanServiceFactory → CanServiceFactory"]
    FAC --> KV["KvaserCanService<br/>HardwareServiceBase"]
    FAC --> TS["TosunCanService<br/>HardwareServiceBase"]
    KV --> ST["NormalCanStrategy / CanFdStrategy"]
    TS --> ST
    IM --> Q["CanSendQueue<br/>有界 1000 + TCS"]
    IM --> SUB["CanMessageSubject<br/>有界 4096 / 每批 64"]
    MGR -.降级.-> NULL["NullCanService<br/>空对象单例"]
```

依赖方向的真实情况（含与"仅依赖抽象"不一致的地方）：

| 层 | 依赖 | 备注 |
|---|---|---|
| View | 仅绑定 VM | `prism:ViewModelLocator.AutoWireViewModel="True"` |
| VM | `ILogService`、`ICanServiceManager`、`IHardwareDeviceMonitor` | 构造函数注入 |
| Manager | Abstractions、Observer、Common、Manager | 只依赖能力接口；厂商映射/GUI 经 `ICanChannelMapping` / `ICanVendorGui` 多态分派，空对象经 `ICanService.IsNullObject` 识别 |
| Factory | Abstractions + Common | 只通过 `IContainerProvider` 解析实例 |
| Hardware | Abstractions、Common、Observer、Strategy、Logging | 发送能力经 `ICanTransmitter` 注入 |
| Strategy | Abstractions + Common | 不依赖 Hardware |
| Abstractions | Common、`Models.Can`（`CanChannelInfo`） | — |
| Common | 无 Can 内部依赖 | 最底层 |

### 2.2 状态管理

| 状态类别 | 承载 | 说明 |
|---|---|---|
| 总线配置 | `SelectedDriverType`、`SelectedCanChannel`、`SelectedCanBaudrate`、`SelectedCanfdBaudrate`、`CanfdSupported`、`BrsEnabled`、`SendIsExtended` | Bus On 后整体锁定 |
| 运行态 | `IsBusOn`、`IsNotBusOn`、`IsBrsEnabled`、`IsExtFrameEditable`、`IsSendConfigEditable`、`CanSendEnabled` | 派生属性，驱动 XAML 的 `IsEnabled` / `Visibility` |
| 统计 | `BusConfigText`、`BusLoadText`、`ErrorFrameText` | 只读；`-1` 统一显示 `--` |
| 报文 | `Messages`、`ConcurrentQueue` 待刷缓冲、`ConcurrentDictionary` 合并表 | 展示集合与内部缓冲分离 |
| 发送配置 | `SendId`、`SendDlc`、`SendChannel`、`SendFrameFormat`、`SendPeriod`、`IsPeriodicSendChecked`、`SendDataRows` | `SendDataRows` 为二维结构：行首 `Header`，单元格含 `Value` / `IsActive` |
| 面板 | `IsSendPanelExpanded` | 折叠动画与内容可见性共用 |

### 2.3 依赖注入

`App.xaml.cs` L382-L398 的实际注册顺序：

1. `TosunCanService`、`KvaserCanService` 注册为具体实现（单例）
2. `ICanServiceFactory` → `CanServiceFactory(containerProvider)`，随后 `Register<T>` 声明 `TOSUN` / `KVASER` 映射
3. `ICanServiceManager` → `CanServiceManager`
4. `IHardwareDeviceMonitor` → `WpfDeviceChangeMonitor`

`CanServiceManager` 默认硬件类型为 `KVASER`；构造失败时降级为 `NullCanService`（`Instance` 单例），页面仍可打开但不能收发。这是构造期降级：运行期断开连接或设备消失不会替换服务实例，只体现为 `IsAvailable` 与连接状态变化。

### 2.4 生命周期

`CanToolViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime`。

`Destroy` 的清理顺序（按代码实际顺序）：

1. 退订 `IHardwareDeviceMonitor.DeviceChanged`
2. 停止清理用 `DispatcherTimer`
3. 取消并释放硬件切换 `CancellationTokenSource`
4. 停止周期发送（`PeriodicLoopRunner`）
5. 异步断开总线
6. 注销消息观察者
7. 停止统计定时器
8. 清空合并字典与消息列表

清理过程中多处 `try/catch` 记录日志；`ConcurrentDictionary.Clear` 的致命异常不吞掉，其余清理异常仅日志化。

### 2.5 关键设计取舍（均为代码中已存在的实现）

| 取舍 | 体现 |
|---|---|
| 门面 + 工厂 | 页面只认 `ICanServiceManager`，硬件类型切换在 Manager 内部完成，VM 不感知具体 SDK |
| 策略模式 | `NormalCanStrategy`（≤8 字节）与 `CanFdStrategy`（≤64 字节、支持 BRS）由 `HardwareServiceBase` 按 `IsCanFd` 选择 |
| 观察者模式 | 硬件 → Manager 唯一转发器 `ManagerForwarder` → Manager 层 `CanMessageSubject` → 页面；切换硬件时先 Detach 旧服务再挂新服务，避免重复通知 |
| 空对象模式 | `NullCanService.Instance`，查询返回安全默认值（`GetConnectedChannel` = -1），使无硬件环境可运行 |
| 有界队列 + TCS | `CanSendQueue` 默认策略 `DropOldest`（构造参数可改 `RejectNew`），每条入队必被完成：发送成功、被淘汰、取消、队列已释放四条路径都回填结果，杜绝调用方永久挂起 |

---

## 3. 详细设计

### 3.1 模块清单

#### 3.1.1 视图区域

| 区域 | x:Name | 关键控件 | 行号 |
|---|---|---|---|
| 资源与样式 | 无 | 27 个画刷、2 个渐变、12 个 Style | L13-L610 |
| 顶部工具区 | 无 | 内层 3 行 Grid（44 / 1 / 44） | L621-L865 |
| ├ 工具行 | 无 | 14 列：驱动下拉、TOSUN 按钮组、通道、波特率、FD 波特率、3 个复选 | L639-L763 |
| └ Bus 行 | 无 | Bus 开关按钮（含 32×32 图标模板）+ 统计 TextBlock | L768-L863 |
| 主内容区 | 无 | 2 列（`*` / 280） | L871-L877 |
| ├ 报文表格 | 无 | DataGrid，圆角裁剪 6,0,0,6 | L880-L1041 |
| └ 右侧面板 | 无 | ScrollViewer + 发送面板，裁剪 0,6,6,0 | L1044-L1265 |

整页无 `x:Name`；命名控件仅出现在 `ControlTemplate` 内部（`BtnBorder`、`AccentLine`、`MainToggleButton`、`Arrow`、`ThumbBorder` 等）。

#### 3.1.2 ViewModel 职责分组

| 分组 | 方法 |
|---|---|
| 连接管理 | `ToggleBusAsync`、`DisconnectBusAsync`、`SwitchHardwareAsync`、`SafeSwitchHardwareAsync`、`BuildChannelConfig` |
| 通道/设备 | `RefreshChannelsAsync`、`RescanChannelsOnDeviceChangeAsync`、`ApplyScannedChannels`、`OnHardwareDeviceChanged` |
| 发送 | `SendMessageAsync`、`StartPeriodicAsync`、`StopPeriodic`、`RestartPeriodic`、`RunPeriodicTickAsync`、`BuildTxFrame` |
| 接收/显示 | `AttachMessageObserver`、`OnMessageReceived`、`EnqueueMessage`、`FlushMessages`、`MapToViewModel` |
| 统计/清理 | `StartStatisticsTimer`、`QueryBusLoadAsync`、`QueryErrorFrameCountAsync`、`CleanupStaleMessages` |
| 生命周期 | `OnNavigatedTo`、`OnNavigatedFrom`、`Destroy` |

#### 3.1.3 Services/Can 类型职责

| 类型 | 子目录 | 职责 |
|---|---|---|
| `ICanService` | Abstractions | 单硬件服务契约：连接、发送、启动接收、查询 |
| `ICanServiceManager` | Abstractions | 门面：当前硬件类型、可用性、切换、发送、连接快照 |
| `ICanServiceFactory` | Abstractions | 按 `CanHardwareType` 创建/缓存服务 |
| `ICanDeviceScanner` | Abstractions | 强制重枚举通道 |
| `ICanMessageObserver` | Abstractions | 报文与通道状态回调 |
| `IHardwareDeviceMonitor` | Abstractions | 系统设备变更监听 |
| `ITransmissionStrategy` | Abstractions | 发送策略契约（`StrategyName`、`SupportsCanFd`、`TransmitAsync`） |
| `ICanTransmitter` | Strategy | 向策略注入底层发送能力 |
| `CanMessage` | Common | 不可变报文模型（Id、Data、IsCanFd、IsExtended） |
| `CanMessageFormatter` | Common | 格式化/解析纯函数（`FormatRawData`、`ParseHexData`、`DlcToByteLength`） |
| `CanChannelConfig` | Common | 通道配置不可变值，支持 `WithChannel` |
| `CanConnectionSnapshot` | Common | 连接快照，含 `Unavailable()` 降级工厂 |
| `CanOperationResult` / `TransmitResult` | Common | 结构化结果，替代裸 bool |
| `CanServiceException` | Common | 带 `ErrorCode`、`HardwareType` 的自定义异常 |
| `ChannelStatusInfo` | Common | 通道状态通知值，可比较 |
| `CanServiceFactory` | Factory | 注册表 + 容器解析 + 实例缓存 |
| `HardwareServiceBase` | Hardware | 模板方法基类：同步、观察者管理、生命周期、原生调用保护 |
| `KvaserCanService` | Hardware | CANlib 实现，含总线统计采样与错误帧差分 |
| `TosunCanService` | Hardware | TSMaster 实现，含通道映射反查与 GUI 拉起 |
| `NullCanService` | Abstractions | 空对象降级，internal 单例（阶段 2 从 Hardware 下移，供 Manager 零反向依赖使用） |
| `WpfDeviceChangeMonitor` | Hardware | `WM_DEVICECHANGE` 监听 |
| `CanServiceManager` | Manager | 门面实现：切硬件、事件转发、队列消费循环 |
| `CanSendQueue` | Manager | 有界队列（1000），`DropOldest` / `RejectNew` |
| `CanMessageSubject` | Observer | 写时复制观察者快照，批量异步派发 |
| `ObserverExtensions` | Observer | `CreateMessageObserver` 匿名观察者工厂 |
| `NormalCanStrategy` / `CanFdStrategy` | Strategy | 经典帧 ≤8 字节 / FD 帧 ≤64 字节 |

### 3.2 关键流程

**A. 打开总线**

1. `ToggleBusCommand` → `ToggleBusAsync`，`CanExecute` 校验驱动、通道、波特率与连接状态
2. `BuildChannelConfig` 组装 `CanChannelConfig`（通道号、波特率、FD 波特率、是否 FD/扩展）
3. `ICanServiceManager.ConnectChannelDetailedAsync` 返回 `CanOperationResult`
4. 成功则置 `IsBusOn`、刷新统计文本并锁定配置控件；失败按 `CanServiceException.ErrorCode` 提示

**B. 关闭总线**

`DisconnectBusAsync` 停止周期发送 → 断开通道 → 置 `IsBusOn=false` → 解除配置锁定。切换硬件类型时走 `SwitchHardwareAsync`：先断开旧服务、Detach 转发观察者，再由工厂创建新服务、`RescanChannels` 强制重枚举。

**C. 单次发送**

`SendMessageAsync` → `BuildTxFrame`（`CanMessageFormatter.ParseHexData` 按 DLC 取字节）→ `ICanServiceManager.SendAsync` → 入 `CanSendQueue` → Manager 后台 `RunSendLoopAsync` 经 `SemaphoreSlim(10,10)` 限并发逐条 `TransmitAsync` → 回填 TCS。

**D. 周期发送**

`StartPeriodicAsync` 由 `PeriodicLoopRunner` 承载 timer / CTS / task 生命周期；每 tick 调 `RunPeriodicTickAsync`，失败计数用 `Interlocked` 累加并熔断。

运行期 `IsSendConfigEditable = !IsPeriodicRunning`，锁定 CanId、DLC、帧格式，但数据矩阵保持可编辑。代码注释给出的理由是：运行中改配置会发出"ID 已改、数据仍是旧长度"这类中间状态帧，而实时改数据属于合理用法。扩展帧开关另由 `IsExtFrameEditable = !IsBusOn && !IsPeriodicRunning` 控制；BRS 由 `IsBrsEnabled = CanfdSupported && !IsBusOn` 控制。

**E. 接收与显示**

硬件回调 → `ManagerForwarder` → `CanMessageSubject.NotifyMessageReceived`（有界 4096，每批 64 条）→ VM `OnMessageReceived` → `EnqueueMessage` 入 `ConcurrentQueue` 并按 ID 更新 `ConcurrentDictionary` 计数 → `DispatcherTimer` 触发 `FlushMessages` → `MapToViewModel` → 写入 `Messages`。DataGrid 的 `DataGridAutoScrollBehavior` 负责贴底。

```mermaid
sequenceDiagram
    participant HW as 硬件 SDK
    participant FWD as ManagerForwarder
    participant SUB as CanMessageSubject
    participant VM as CanToolViewModel
    participant UI as DataGrid
    HW->>FWD: 报文回调（硬件线程）
    FWD->>SUB: NotifyMessageReceived
    SUB->>VM: OnMessageReceived（派发任务线程）
    VM->>VM: EnqueueMessage → ConcurrentQueue / 按 ID 计数
    Note over VM: 此处不触碰 UI 集合
    VM->>UI: DispatcherTimer 触发 FlushMessages（UI 线程）
    UI->>UI: DataGridAutoScrollBehavior 贴底
```

**F. 统计刷新**

`StartStatisticsTimer` 周期调用 `QueryBusLoadAsync` / `QueryErrorFrameCountAsync`；异常（非 `OperationCanceledException`）记为 Warn 并把对应值置 `-1`。

两种硬件都实现了统计接口：Kvaser 基于 `canRequestBusStatistics` 采样计算负载、用错误帧计数差分；TOSUN 在库不可用或未连接时直接返回 `-1.0` / `-1L`，连接后错误帧计数取自 `_rxErrorFrameCount`。因此 `--` 的完整判定条件是：值为 `-1`（未连接、库不可用、查询失败三者之一）。

**G. 热插拔**

`IHardwareDeviceMonitor.DeviceChanged` → `OnHardwareDeviceChanged` → `RescanChannelsOnDeviceChangeAsync` → `ICanDeviceScanner.RescanChannels` → `ApplyScannedChannels` 经 `UiDispatcher` 更新 `CanChannels`。TOSUN 侧另有原生 USB 移除回调，重扫时对已连接通道做活跃性校验并 `MarkChannelFaulted`。

### 3.3 线程模型

| 线程/机制 | 用途 |
|---|---|
| UI 线程 | 视图绑定、`Messages` 集合写入（经 `FlushMessages`）、命令 Execute |
| Manager 后台消费循环 | `RunSendLoopAsync` + `ReadAllAsync` 取队列条目 |
| `SemaphoreSlim(10,10)` | 限制并发发送数 |
| 硬件接收线程 | Kvaser 每通道 `canReadWait` 轮询；TOSUN 默认原生回调（字段防 GC） |
| `CanMessageSubject` 派发任务 | 单消费者有界 Channel（4096），逐条 try-catch 隔离观察者异常 |
| `DispatcherTimer` | 报文批量刷新、过期清理、统计轮询 |
| `PeriodicLoopRunner` | 周期发送的 timer/CTS/task 封装 |

线程切换点（按代码实际顺序）：

1. 硬件回调线程：只把报文交给 `ManagerForwarder`，不碰 UI。
2. 派发任务：`CanMessageSubject` 用单消费者有界 Channel 异步派发，回调（VM 的 `OnMessageReceived`）运行在派发任务线程，此处只写线程安全的 `ConcurrentQueue` 与 `ConcurrentDictionary`。
3. UI 线程（`DispatcherTimer`）：`FlushMessages` 把缓冲批量写入 `Messages`，这是报文进入 DataGrid 的唯一 UI 线程写入点。
4. UI 线程（`UiDispatcher.TryBeginInvoke`，`DispatcherPriority.Background`）：统计值（`BusLoad`、`ErrorFrameCount`）与热插拔后的通道列表（`ApplyScannedChannels`）通过它回写属性。

### 3.4 错误处理与降级

| 场景 | 处理 |
|---|---|
| 命令执行异常 | `AsyncCommandGuard.RunAsync(..., OnCommandFailure)` 统一捕获；`OnCommandFailure` 只记 Error 日志，不弹窗、不改变状态 |
| 连接失败 | 捕获 `CanServiceException`，按 `ErrorCode` 记日志；`IsBusOn` 保持 false，统计行回落为 `--`。页面未使用 `MessageBox` 或 `IDialogService`，用户可见反馈仅限状态与日志 |
| 统计查询失败 | 记 Warn，`BusLoad` / `ErrorFrameCount` 置 `-1`，显示 `--` |
| 无硬件 | Manager 降级 `NullCanService`，连接返回 false、`GetConnectedChannel` 返回 -1 |
| 发送队列满 | `DropOldest` 弹出最旧条目并 `TrySetResult(false)` + Warn；`RejectNew` 直接拒绝 |
| 派发队列满 | 丢弃新帧并 Warn（背压显式化） |
| 硬件切换中断 | `SafeSwitchHardwareAsync` 用独立 CTS 取消，`Destroy` 时一并释放 |

已知与约定不一致的实现（记录事实，不做修改建议）：`CanServiceManager.ApplyPhysicalDeviceRemoval` 已退化为调用 `RefreshAvailableChannels`，物理设备裁剪下沉到各驱动；接口保留仅为兼容。

### 3.5 视觉状态

页面样式集中在 `UserControl.Resources`：27 个 `CanTool*` 画刷、2 个渐变、12 个 Style。关键状态规则：

| 元素 | 状态 | 实际表现 |
|---|---|---|
| Bus 开关按钮 | 运行 / 停止 | `CanBusRunStopIcon` 切换图标源；文字由 `BoolToBusTextConverter` 生成；前景色由 `BoolToBusForegroundConverter`（MultiBinding：`IsBusOn` + `IsMouseOver`）决定 |
| Bus 开关按钮 | 禁用 | `CanBusButtonStyle` 的 `IsEnabled=False` 触发器把 Opacity 降为 0.55 |
| 工具栏按钮组 | 禁用时悬停 | `MultiTrigger(IsMouseOver & IsEnabled)`，禁用态不响应悬停配色 |
| 报文行 | Rx | 背景 `#F5F5F5`（`CanToolRxRowBrush`） |
| 报文行 | Tx | 背景 `#E8F5E9`（`CanToolTxRowBrush`） |
| 报文行 | 悬停且未选中 | Rx `#E4EAF0` / Tx `#D7EFDA`；声明顺序晚于方向触发器，以保证覆盖方向底色 |
| 报文行 | 选中 / 键盘焦点 | 由 `IsSelected`、`IsKeyboardFocusWithin` 触发器接管，色值继承 `MaterialDataGridRowStyle`（未逐项核对） |
| 发送面板 | 展开 / 折叠 | Header 箭头 Path 旋转动画与内容 `Visibility` 共用 `IsSendPanelExpanded`，二者同步 |

---

## 4. 数据接口

### 4.1 绑定属性清单

| 属性 | 绑定目标 | 区域 |
|---|---|---|
| `DriverTypes` / `SelectedDriverType` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `IsNotBusOn` | 驱动类型、通道、CAN 波特率、FD 波特率、Canfd 复选的 IsEnabled | 工具行 |
| `IsTosunSelected` | TOSUN 按钮组 Visibility | 工具行 |
| `CanChannels` / `SelectedCanChannel` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanBaudrates` / `SelectedCanBaudrate` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanfdBaudrates` / `SelectedCanfdBaudrate` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanfdSupported` | LabeledCheckBox.IsChecked | 工具行 |
| `BrsEnabled` / `IsBrsEnabled` | IsChecked / IsEnabled | 工具行 |
| `SendIsExtended` / `IsExtFrameEditable` | IsChecked / IsEnabled | 工具行 |
| `IsBusOn` | 图标 Fill（MultiBinding）、状态文字（Converter）、前景色（MultiBinding） | Bus 行 |
| `CanBusRunStopIcon` | Image.Source、ImageBrush.ImageSource | Bus 行 |
| `BusConfigText` / `BusLoadText` / `ErrorFrameText` | Run.Text（OneWay） | Bus 行 |
| `Messages` | DataGrid.ItemsSource | 报文表格 |
| `Timestamp`、`Count`、`Identifier`、`Channel`、`Direction`、`FrameFormatDisplay`、`IdFormatDisplay`、`Length`、`BrsDisplay` | 各 DataGridTextColumn.Binding | 报文表格 |
| `RawData` | 模板列 TextBlock.Text + SortMemberPath | 报文表格 |
| `Direction` | 行样式 DataTrigger（Rx / Tx 着色） | 报文表格 |
| `IsSendPanelExpanded` | Header 箭头 DataTrigger（动画）+ 内容 Border.Visibility | 发送面板 |
| `SendId` | TextBox.Text（PropertyChanged） | 发送面板 |
| `IsSendConfigEditable` | SendId / DLC / Frame Format 的 IsEnabled | 发送面板 |
| `DlcOptions` / `SendDlc` | ComboBox.ItemsSource / SelectedItem | 发送面板 |
| `SendChannelOptions` / `SendChannel` | ComboBox.ItemsSource / SelectedValue | 发送面板 |
| `FrameFormats` / `SendFrameFormat` | ComboBox.ItemsSource / SelectedItem | 发送面板 |
| `PeriodOptions` / `SendPeriod` | ComboBox.ItemsSource / SelectedItem（`{0} ms`） | 发送面板 |
| `IsPeriodicSendChecked` / `CanSendEnabled` | IsChecked（TwoWay）/ IsEnabled | 发送面板 |
| `SendDataRows` | 外层 ItemsControl.ItemsSource | 发送面板 |
| `Header` / `Cells` | 行标签 TextBlock / 内层 ItemsControl | 发送面板 |
| `IsActive` / `Value` | 单元格 TextBox.IsEnabled / Text | 发送面板 |

### 4.2 命令清单

| 命令 | 触发控件 | CanExecute 实际条件 | 行为 |
|---|---|---|---|
| `ToggleBusCommand` | Bus 开关按钮 | 依赖驱动、通道、波特率、CAN FD 配置与连接状态 | 异步开/关总线，带失败回调 |
| `ToggleSendPanelCommand` | 面板 Header（`MouseLeftButtonDown` 触发器） | 无显式条件 | 同步切换 `IsSendPanelExpanded` |
| `OpenTMasterCommand` | TOSUN 组左按钮 | TOSUN 驱动且总线未运行 | 异步拉起 TSMaster 界面 |
| `RefreshTosunMappingsCommand` | TOSUN 组右按钮 | TOSUN 驱动且总线未运行 | 异步刷新真实通道映射，返回 `CanMappingRefreshResult` |

全页面命令均无 `CommandParameter`。

### 4.3 ICanServiceManager 调用面

| VM 意图 | 调用 |
|---|---|
| 开总线 | `ConnectChannelDetailedAsync(CanChannelConfig, ct)` → `CanOperationResult` |
| 关总线 | `DisconnectChannelAsync(int channel, ct)`（VM 内由 `DisconnectBusAsync` 调用） |
| 单次/周期发送 | `SendAsync(CanMessage, ct)` → `Task<bool>` |
| 切换驱动 | `SwitchHardwareAsync(CanHardwareType, ct)` |
| 状态展示 | `GetConnectionSnapshot()` → `CanConnectionSnapshot` |
| 通道刷新 | 经 `ICanDeviceScanner.RescanChannels()` |

`CanServiceManager` 内部另提供队列监控（`CanSendQueue`）与 `AttachObserver`，页面层不直接使用。

### 4.4 数据契约

| 契约 | 关键字段 |
|---|---|
| `CanMessage` | `Id`、`Data`、`IsCanFd`、`IsExtended`（不可变） |
| `CanChannelConfig` | `ChannelNumber`、`Baudrate`、FD 参数；`WithChannel` 派生新实例 |
| `CanConnectionSnapshot` | `DriverType`、`IsAvailable`、`Channel`、`ChannelName`；`Unavailable()` |
| `CanOperationResult` | `IsSuccess`、`ErrorMessage`、`Exception`、`ErrorCode`，可隐式转 bool |
| `ChannelStatusInfo` | `ChannelNumber`、`State`（`ChannelConnectionState`）、`IsConnected` |
| `CanMappingRefreshResult` | `Status`（`Success=0` / `NotSupported=1` / `Failed=2`）、`ChannelCount` |

---

## 5. 文件交互格式

- 页面自身不读写任何配置文件、日志文件或导出文件。
- 日志：所有输出经 `ILogService`，统一 `[CAN]` 前缀（如 `[CAN] 开始周期触发 | ID=... 周期=...ms`）；是否落盘由 §6.4 决定，Release 产物不产生日志输出。
- 运行时外部状态来源：
  - Kvaser：CANlib 原生库与已连接硬件
  - TOSUN：TSMaster 库、TSMaster server 提供的通道映射、TSMaster GUI 进程
  - 设备变更：系统 `WM_DEVICECHANGE` 消息
- 部署目录中厂商 SDK 文件的具体清单未确认，不在本文范围内。

---

## 6. 测试规格

### 6.1 验收点

| 编号 | 验收点 | 判定 |
|---|---|---|
| A1 | 选驱动后通道列表随之刷新 | `CanChannels` 非空且与驱动匹配 |
| A2 | Bus On 后配置控件全部禁用 | 驱动/通道/波特率/FD 波特率/Canfd 复选 `IsEnabled=false` |
| A3 | Bus On 且通道已连接后统计行显示配置文本 | `BusConfigText` 非空；负载与错误帧非 `--`。未连接、库不可用或查询失败时为 `--` |
| A4 | 单次发送后列表出现 Tx 记录 | `Messages` 新增一条 `Direction=Tx` |
| A5 | 周期发送期间 DLC / 帧格式被锁定 | `IsSendConfigEditable=false` |
| A6 | 无硬件时页面可打开且不抛异常 | Bus 开关可点，连接失败有提示，`BusLoadText` 为 `--` |
| A7 | 发送队列满时不挂起 | 被淘汰（`DropOldest`）或拒绝（`RejectNew`）的条目 TCS 立即完成 false，调用方不会永久等待；日志出现 Warn |
| A8 | 切换驱动后无重复报文 | 同一帧只出现一次（转发观察者已切换） |
| A9 | 关闭页面后无残留订阅 | `Destroy` 后设备事件与消息观察者均已注销 |
| A10 | TOSUN 命令可见性 | 非 TOSUN 驱动时按钮组不可见；总线运行时两个命令不可用 |

### 6.2 边界与异常场景

| 场景 | 预期 |
|---|---|
| 发送数据超过 DLC | `CanMessageFormatter.ParseHexData` 截断或拒绝（以实际实现为准） |
| FD 帧超过 64 字节 | 策略层 `CanFdStrategy` 拒绝 |
| 经典帧超过 8 字节 | `NormalCanStrategy` 拒绝 |
| 设备中途拔出 | 重扫后通道列表剔除，已连接通道标记 `Faulted` |
| 统计查询抛非取消异常 | 值降为 `-1`，不弹窗，仅日志 |
| 硬件切换过程中关闭页面 | CTS 取消，`Destroy` 不等待无界超时 |

### 6.3 可测性说明

- VM 的依赖全部来自构造函数注入，`ICanServiceManager` 可在测试中以 stub 替代。
- `NullCanService` 提供了无硬件环境的确定性基线。
- 发送队列的 TCS 完成契约可在单元测试中直接断言（成功 / 淘汰 / 取消三条路径）。
- 报文格式化与 DLC 换算是纯函数，无需 UI 即可覆盖。
- 视图层行为（自动滚动节流、矩阵输入过滤、折叠动画）依赖真实 UI，目前无自动化覆盖。
