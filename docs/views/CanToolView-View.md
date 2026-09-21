# CanToolView 规格文档（CAN 工具页）

> 代码基线：`Allinone/Views/CanToolView.xaml`（1115 行）、`Allinone/ViewModels/CanToolViewModel.cs`（1785 行）、`Allinone/Services/Can/**`、`Allinone.Tests/ViewModels/CanToolViewModelTests.cs`（820 行）。
> 文档内所有行号均指向上述文件的当前版本，格式为 `文件:行号`。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

CanToolView 是 CAN/CAN FD 总线在线工具页：在同一页面完成**驱动选择与硬件切换、通道/波特率配置、总线开关、实时报文监控（合并去重 + 速率统计）、周期报文发送、TOSUN TSMaster GUI 与通道映射刷新**。

### 1.2 用户场景（Use Case）

| UC | 场景 | 入口（View） | 主要实现（ViewModel） |
|---|---|---|---|
| UC-01 | 开启总线（连接） | Bus 按钮 `CanToolView.xaml:772-802` | `ToggleBusAsync` 连接分支 `CanToolViewModel.cs:685-748` |
| UC-02 | 关闭总线（断开） | 同一 Bus 按钮（状态切换） | `ToggleBusAsync` 断开分支 + `DisconnectBusAsync` `CanToolViewModel.cs:669-684,751-768` |
| UC-04 | 周期发送启停（Cycle） | "Periodic Send" 复选框（TwoWay 绑 `IsPeriodicSendChecked`）`CanToolView.xaml:1080-1083` | `StartPeriodicAsync` / `StopPeriodic` `CanToolViewModel.cs:1468-1534` |
| UC-06 | 硬件切换（KVASER ⇄ TOSUN） | 驱动类型下拉框 `CanToolView.xaml:668-674` | `SelectedDriverType` setter → `SafeSwitchHardwareAsync` `CanToolViewModel.cs:161-176,599-620` |
| UC-07 | 总线负载/流量观察 | 统计区"消息速率 xx.x msg/s \| 总线负载率 xx.x %" `CanToolView.xaml:805-824` | `StartRateCounter`（2 秒窗口，速率 + `QueryBusLoadAsync` 负载率轮询）`CanToolViewModel.cs:1221-1280` |
| UC-08 | 打开 TSMaster GUI | "TSMaster GUI" 按钮 `CanToolView.xaml:684-691` | `OpenTMasterAsync`（1 秒消抖；**总线运行中禁用**）`CanToolViewModel.cs:1368-1418` |
| UC-09 | 刷新 TOSUN 通道映射 | 刷新图标按钮 `CanToolView.xaml:692-699` | `RefreshTosunMappingsAsync`（**总线运行中禁用**）`CanToolViewModel.cs:1428-1466` |
| UC-10 | 发送面板折叠 | 面板 Header 点击 `CanToolView.xaml:948-952,975-996` | `ToggleSendPanelCommand` `CanToolViewModel.cs:542` |
| UC-11 | CAN FD / BRS 联动配置 | Canfd、Brs 复选框 `CanToolView.xaml:735-756` | `CanfdSupported` / `SelectedCanfdBaudrate` / `IsBrsEnabled` `CanToolViewModel.cs:242-284` |

> **UC-07 负载率接入说明**：统计区同时展示 VM 自算的消息速率（msg/s）与硬件侧总线负载率（%）——后者经 `ICanServiceManager.GetBusLoadAsync` 查询（Kvaser `canBusStatistics` / TOSUN `tsapp_get_bus_statistics` 的 `cbsBusLoad`，统计引擎在 `tsapp_connect` 成功后由 `ConnectHardwareAsync` 经 `tsapp_enable_bus_statistics(true)` 启用），由 `_rateTimer`（2 秒周期）回调内经 `QueryBusLoadAsync` 异步获取并封送 UI；`-1`（不支持/未连接/查询失败）经 `BusLoadText` 计算属性显示为 `--`。

### 1.3 功能清单

| # | 功能 | 绑定/命令 | 关键约束 |
|---|---|---|---|
| F-01 | 驱动类型选择（KVASER/TOSUN） | `DriverTypes` / `SelectedDriverType` | 枚举名来源 `CanHardwareType`（`CanToolViewModel.cs:158`）；**默认选中 KVASER**（与 Manager 构造期默认硬件一致，避免"下拉未选中却加载 KVASER 通道"的状态不一致）；总线运行时禁用（`IsNotBusOn`） |
| F-02 | 通道枚举与选择 | `CanChannels` / `SelectedCanChannel` | 后台线程枚举，成功后自动选中首条（`CanToolViewModel.cs:778-826`）。**热插拔**：`IHardwareDeviceMonitor` 监听 WM_DEVICECHANGE，设备插入/拔出时调 `ICanServiceManager.RefreshAvailableChannels()` 强制驱动重扫描（Kvaser 无连接时 unload+re-initialize 重建 CANlib 通道表、TOSUN 重读 server 映射），连发事件经 `Interlocked` 去重。**跨类型切换补扫**：设备插拔事件只重扫"当前激活驱动"，非激活驱动在此期间收不到重扫，其设备视图会停留在上次激活时刻（Kvaser 的 CANlib 通道表在库加载时建立、TOSUN 的 server 映射缓存同理），表现为"TOSUN 激活时插入 Kvaser 设备，再切回 Kvaser 通道列表为空"；`CanServiceManager.SwitchHardwareAsync` 因此在激活新驱动后**强制重枚举其设备通道**（`Task.Run` 后台执行 `RefreshAvailableChannels()`），覆盖所有切换入口（驱动下拉、打开 TSMaster GUI 前的自动切换等），无需调用点逐个补扫。首次进页面（`OnNavigatedTo`）按当前选中驱动走完整硬件切换流程（`SafeSwitchHardwareAsync`，同时加载通道与波特率，三者状态一致）覆盖"启动前已插设备"。**总线运行中拔出设备**：统一经 `HardwareServiceBase.MarkChannelFaulted`（幂等）上报 `Faulted` 状态，VM 的 `OnChannelStatusChanged` Faulted 分支自动执行断开清理（`IsBusOn=false` + 退订观察者 + 停速率计时器 + 硬件断开 + **强制重扫通道列表**），用户无需手动关总线。两种驱动的检测点不同：
  - **Kvaser**：接收循环 `canReadWait` 返回设备级致命错误（`canERR_INVHANDLE/NOTFOUND/DRIVER/NOTINITIALIZED/NOCHANNELS`）即时上报；连续错误达 10 次兜底上报；`RescanChannels` 有连接时用 `canGetChannelData` 探测存在性再兜底。**拔出后通道不再残留**：`ProbeAvailableChannels` 仅收录 `canGetChannelData(CHANNEL_NAME)` 成功且名称非空的通道索引，设备拔出后陈旧索引查询失败即跳过（不再以 fallback 名 "Channel i" 残留）；Faulted 断开后再 `force` 重扫一次刷新下拉框。**虚拟通道过滤**：`canGetNumberOfChannels` 把**物理通道**与驱动内置**软件虚拟通道**（用于 offline replay/仿真，名称形如 `Virtual #0`）**合并计数**，故外接单台双通道设备可能枚举出 4 条（2 物理 + 2 虚拟）；`ProbeAvailableChannels` 按 `canCHANNELDATA_CHANNEL_CAP` 能力位图的 `canCHANNEL_CAP_VIRTUAL`（`0x10000`）标志剔除虚拟通道（背后无真实总线，不能连接/发送）。**仅当查询成功且明确命中该标志才跳过**，查询失败视为"能力未知"而**保守保留**——旧驱动可能不支持该查询项，激进过滤会误杀真实通道（`KvaserCanService.cs:638-699`）。
  - **TOSUN**：设备由 TSCAN server 管理，回调接收在拔出时无错误回调（仅不再来帧），故检测点在热插拔事件触发的 `RescanChannels`——**双重失效判定**：①重枚举后已连接通道对应的映射从 server 消失（`GetCurrentChannelMappings` 过滤掉已移除硬件）；②`IsHardwareDeviceOnline` 显式枚举在线物理设备，连接时引用的硬件设备名（`HardwareDeviceName`）不在在线集合中（覆盖"映射残留但物理设备已离线"边缘情况，枚举 API 失败时保守视为在线防误报）。任一命中即上报 Faulted；FIFO 模式（预留路径）连续错误/异常达上限时对称上报。 |
| F-03 | CAN 波特率选择 | `CanBaudrates` / `SelectedCanBaudrate` | 默认自动选 `500K`（`CanToolViewModel.cs:634-650`） |
| F-04 | CAN FD 波特率选择 | `CanfdBaudrates` / `SelectedCanfdBaudrate` | 选中即打开 `CanfdSupported`，清空即关闭（`CanToolViewModel.cs:214-229`） |
| F-05 | CAN FD / BRS 开关 | `CanfdSupported` / `BrsEnabled` / `IsBrsEnabled` | FD ON→默认 `2M`+BRS ON；FD OFF→清 FD 波特率+BRS OFF（`CanToolViewModel.cs:242-274`） |
| F-06 | 总线开关 | `ToggleBusCommand` | CanExecute：驱动+通道+波特率齐备、FD 开启时需 FD 波特率、非 `IsConnecting`（`CanToolViewModel.cs:126-131`） |
| F-07 | 报文列表展示（9 列） | `Messages`（`BatchObservableCollection`） | 行/列虚拟化 + Recycling（`CanToolView.xaml:857-872`） |
| F-08 | 报文合并去重 | `MergeKey = 通道|ID|方向` | `CanToolViewModel.cs:1015,1351`；合并累加 `Count`（`:1071-1087`） |
| F-09 | 统计展示 | `MessageRateText` / `BusLoadText` | 速率为 VM 自算（-1 统计未启动 → `--`）；负载率为硬件侧查询值（-1 → `--`）；2 秒周期同步刷新 |
| F-11 | 周期发送 | "Periodic Send"复选框 `IsChecked` **TwoWay** 绑 `IsPeriodicSendChecked`（可写 setter 内启停：勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；**不再用 Checked/Unchecked 命令事件**） | 周期下限 100ms，低于则重置；**运行中修改 Period 即时重启循环**（新间隔生效，无需取消重勾，`SendPeriod` setter→`RestartPeriodic`）；总线断开时 `IsBusOn` setter 置 `IsPeriodicSendChecked=false`→setter 停循环并自动取消勾选 |
| F-12 | DLC 感知的数据输入 | `SendDataMaxBytes` + `CanDataHexInputBehavior` | STD 0-8；FD 9-15→12/16/20/24/32/48/64 字节（`CanMessageFormatter.cs:63-77`） |
| F-14 | 超时清除 | 内部 `DispatcherTimer`（10s 扫描） | 移除 15 分钟（`StaleTimeoutMs = 900000` ms）未更新报文；**定时器与页面生命周期绑定**（`OnNavigatedTo` 启动 / `Destroy` 停止），总线断开或热插拔 Faulted 后仍持续清理残留报文（`CanToolViewModel.cs:107,1568-1595`） |
| F-15 | TOSUN GUI / 映射刷新 | `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | 仅 TOSUN 可见/可用（`CanToolView.xaml:683`、`CanToolViewModel.cs:141-152`）；**总线运行中禁用**（与其余工具栏配置控件一致）：映射窗口会改变 server 端映射使在跑连接与映射失配，刷新映射会无条件覆盖通道缓存并经 `RefreshChannelsAsync` 重建列表（`ItemsSource` 清空会把 `SelectedCanChannel` 回写 null → 默认波特率/发送通道复位），两条路径均会使 UI 显示与实际连接脱钩；命令体内另有 `IsBusOn` 兜底守卫 |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能-UI 刷新 | 报文批量刷新周期 50ms，提交为逐条增量 Add 通知（无 Reset 全量重建） | `BatchIntervalMs=50`（`CanToolViewModel.cs:105`）；`BatchObservableCollection.AddRange`（`BatchObservableCollection.cs:111-147`） |
| 性能-速率统计 | 统计定时器 2000ms（降低 Dispatcher 封送频次） | `CanToolViewModel.cs:1228,1260` |
| 性能-内存上限 | 待刷新队列 10000、UI 列表 10000、发送队列 1000 | `:82`、`:104`、`CanSendQueue.cs:24` |
| 性能-硬件 IO | 通道枚举/波特率查询/TOSUN 映射刷新全部 `Task.Run` 后台化 | `CanToolViewModel.cs:571-572,782,1447` |
| 并发-硬件切换 | 快速切换取消上一次操作；Manager 侧执行门串行化 | `CanToolViewModel.cs:599-620`；`CanServiceManager.cs:29,152,214,288` |
| 并发-周期发送 | 周期循环状态内聚，Start/Stop 无竞态；`Stop` 非阻塞（取消+释放 CTS，不再 `Task.Wait`，避免 UI 线程死锁） | `PeriodicLoopRunner.cs:19-24,53-126,151-178` |
| 并发-观察者 | 单消费者批量派发 + 逐条异常隔离；队列满丢新帧告警 | `CanMessageSubject.cs:156-162,168-209` |
| 异常 | 观察者回调 try/catch 隔离；连接/发送失败转日志不抛；OCE 向上传播 | `CanToolViewModel.cs:1008-1027,733-747,1356-1363,557` |
| 异常-驱动缺失 | 驱动加载失败降级为空对象，连接路径给出精确错误 | `CanServiceManager.cs:42,230-233`；`NullCanService.cs:22-77` |
| 资源 | 三重清理：`OnNavigatedFrom` 清数据、`Destroy` 释放、`App.OnExit` 兜底 | `CanToolViewModel.cs:1689-1711,1717-1780`；`App.xaml.cs:104-140` |
| 日志 | `ENABLE_LOG_CANTOOL` 条件编译；Error/Fatal 无条件输出 | `CanToolViewModel.cs:35-41`；`Allinone.csproj:8` |

---

## 2. 设计

### 2.1 MVVM 结构

```
CanToolView.xaml (UserControl, AutoWireViewModel=True :9)
   ├─ 顶部工具区 Border（合并单一灰色区段，内部分隔线分两行）                 (:625-827)
   │    ├─ 工具行 ── 驱动/TOSUN 按钮组/通道/波特率/FD 波特率/Canfd/Brs   (高36)
   │    └─ Bus+统计行 ── Bus 开关按钮 + 速率/负载率                  (高36)
   └─ 主内容 Grid
        ├─ DataGrid（Messages，9 列，虚拟化）                                  (:857-924)
        └─ 右侧 ScrollViewer
             └─ 报文发送面板（CanId/DLC/Channel/Frame Type/Period/Periodic Send/Data/发送按钮）      (:944-1108)
```

ViewModel 继承与契约：`BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime`（`CanToolViewModel.cs:28`）。View 无 code-behind 业务逻辑，输入约束由 Behavior 承担：`CanIdInputBehavior`（`CanToolView.xaml:1019-1020`，上限 `0x1FFFFFFF`）、`CanDataHexInputBehavior MaxBytes={Binding SendDataMaxBytes}`（`:1101`）。

### 2.2 状态管理

**可观察属性（工具栏/状态）**

| 属性 | 类型 | 说明 | 行号 |
|---|---|---|---|
| `DriverTypes` | `ObservableCollection<string>` | 驱动枚举名列表 | :158 |
| `SelectedDriverType` | `string` | setter 触发硬件切换 + 刷新 `IsTosunSelected` | :161-176 |
| `CanChannels` | `ObservableCollection<CanChannelInfo>` | Bus 连接通道源 | :178 |
| `SendChannelOptions` | `ObservableCollection<int>` | 发送通道源（去重升序） | :181 |
| `SelectedCanChannel` | `CanChannelInfo?` | setter 触发默认波特率选择 | :187-198 |
| `CanBaudrates` / `SelectedCanBaudrate` | `CanBaudrateInfo` | 标准波特率 | :201-208 |
| `CanfdBaudrates` / `SelectedCanfdBaudrate` | `CanBaudrateInfo` | FD 波特率（与 `CanfdSupported` 双向联动） | :211-229 |
| `IsTosunSelected` | `bool`（只读派生） | `SelectedDriverType == "TOSUN"`（大写不敏感） | :240 |
| `CanfdSupported` / `BrsEnabled` / `IsBrsEnabled` | `bool` | FD 三向联动；BRS 仅在 FD 且未运行时可用 | :242-284 |
| `IsBusOn` / `IsNotBusOn` | `bool` | 总线状态；切换图标、停周期、刷新命令态 | :287-313 |
| `CanBusRunStopIcon` | `Uri` | `play.png` / `pause.png` | :317-321 |
| `IsConnecting` | `bool` | 连接/断开进行中（Bus 按钮灰化） | :383-387 |

**可观察属性（监控/面板/发送）**

| 属性 | 类型 | 说明 | 行号 |
|---|---|---|---|
| `Messages` | `BatchObservableCollection<CanMessageModel>` | DataGrid 数据源 | :328 |
| `MessageRate` / `MessageRateText` | `double`（可写）/ `string { get; }` | 统计栏速率原始值（-1 统计未启动）与显示文本（`--` / `xx.x`） | :334,351 |
| `BusLoad` / `BusLoadText` | `double` / `string` | 统计栏负载率原始值与显示文本（-1 → `--`，单位 % 固定在视图层） | :359,376 |
| `IsSendPanelExpanded` | `bool` | 发送面板折叠态 | :390 |
| `SendId` / `SendDlc` / `SendDataMaxBytes` | `string` / `string` / `int` | 默认 `0x400` / `8` / 由 DLC 派生 | :401-435 |
| `SendChannel` / `SendPeriod` | `int?` / `string` | 默认 `0` / `"100"` | :438-460 |
| `IsPeriodicSendChecked` / `SendFrameType` / `SendData` / `CanSendEnabled` | `bool`(可写,TwoWay) / 枚举 / `string` / `bool` | "Periodic Send"（周期发送）复选框 **TwoWay** 绑定（setter 启停周期，不再派生自 `IsPeriodicRunning`）；STD 时 DLC>8 重置为 8 | :473-520,1295 |
| `FrameTypes` / `DlcOptions` / `PeriodOptions` | 集合 | 选项源；`DlcOptions` 随帧类型整体替换（原 `TriggerModes` 已随触发方式下拉移除） | :523-526 |
| `IsPeriodicRunning` | `bool`（派生） | `_periodicRunner?.IsRunning ?? false` | :536 |

**命令与 CanExecute**

| 命令 | 执行体 | CanExecute | 通知机制 |
|---|---|---|---|
| `ToggleBusCommand` | `ToggleBusAsync` | 驱动非空 && 通道非空 && 波特率非空 && (!FD ‖ FD 波特率非空) && !`IsConnecting` | `NotifyCommandState()` 手动 Raise（`:1291-1292`） |
| ~~`StartPeriodicCommand`/`StopPeriodicCommand`~~ | ~~`StartPeriodicAsync`/`StopPeriodic`~~ | **已移除**：周期启停改由 `IsPeriodicSendChecked`（TwoWay 可写属性）setter 驱动——勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；运行中改 `SendPeriod` 即时重启（新间隔生效）；`CanSendEnabled` 门控发送按钮 | — |
| `ToggleSendPanelCommand` | 取反发送面板状态 | 恒真 | — |
| `OpenTMasterCommand` | `OpenTMasterAsync` | `IsTosunSelected && IsNotBusOn`（体内另有 `IsBusOn` 兜底守卫 + 1s 消抖） | `ObservesProperty(IsTosunSelected)` / `ObservesProperty(IsBusOn)`（`:146-147`） |
| `RefreshTosunMappingsCommand` | `RefreshTosunMappingsAsync` | `IsTosunSelected && IsNotBusOn`（体内另有 `IsBusOn` 兜底守卫） | `ObservesProperty(IsTosunSelected)` / `ObservesProperty(IsBusOn)`（`:151-152`） |

### 2.3 依赖注入

| 依赖 | 注册 | 说明 |
|---|---|---|
| `ILogService` | `containerRegistry.RegisterSingleton<ILogService, LogService>()`（`App.xaml.cs:320`） | 分级日志 |
| `ICanServiceManager` | `RegisterSingleton<ICanServiceManager, CanServiceManager>()`（`App.xaml.cs:367`） | CAN 门面，唯一硬件出口 |
| `ICanServiceFactory` | 工厂委托注册，注册 TOSUN/KVASER（`App.xaml.cs:358-364`） | Manager 内部按需创建 |
| View↔VM | `RegisterForNavigation<CanToolView, CanToolViewModel>()`（`App.xaml.cs:417`） | Prism 自动装配 |

构造函数仅做非空校验、热插拔订阅（`deviceMonitor` 非空时挂 `DeviceChanged`）、命令初始化，**不做硬件操作**（`CanToolViewModel.cs:111-152`），符合 AGENTS §2.4。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 导航进入 | `OnNavigatedTo` | 首次进入按当前选中驱动（默认 KVASER）走 `SafeSwitchHardwareAsync` 完整切换：加载通道 + 波特率；日志（`:1662-1682`） |
| 复用判定 | `IsNavigationTarget` → `true` | `:1684` |
| 持久化 | `KeepAlive => true`（常驻） | `:1687`，符合"运行时持续任务页"约定 |
| 导航离开 | `OnNavigatedFrom` | **仅在 `!IsBusOn` 时**清 `_messageQueue`/`_mergeDict`/`Messages`；总线运行时保留历史（`:1689-1711`） |
| 销毁 | `Destroy()` | 顺序：退订热插拔事件 → `StopStaleCleanupTimer`（停止超时清理）→ 取消并释放切换 CTS → `StopPeriodic` → 异步断开通道（fire-and-forget，避免 UI 线程死锁）→ `DetachMessageObserver` → `StopRateCounter` → 清合并字典 → `Messages.ClearItemsBatch()` |
| 应用退出 | `App.OnExit` 遍历 Region 调 `Destroy` | `App.xaml.cs:104-140` |

### 2.5 关键 OOP 决策

1. **周期任务封装（`PeriodicLoopRunner`）**：`timer/cts/loopTask` 全部内聚私有，循环体只持有局部引用，`Start` 幂等（内部先停旧循环），`Stop` 非阻塞（取消+释放 CTS，火并遗忘续体观察任务完成，不再 `Task.Wait` 以避免 UI 线程死锁），单次 tick 异常经 `onTickFaulted` 回调后循环继续 —— 根除"Stop 置 null 后循环 NRE"与"未观察任务异常"（`PeriodicLoopRunner.cs:19-178`；VM 用法 `:1493-1498`）。
2. **批量集合（`BatchObservableCollection`）**：`AddRange` / `RemoveRangeBatch` 对内静默完成、对外**逐条增量 Add/Remove 通知**（`RemoveRangeBatch` 原为单次 `Reset`，H-1 改为逐条 `Remove`——Reset 会让 DataGrid 丢弃行容器全量重建、重置滚动与选中态；报文饱和后每帧都要裁剪，逐帧 Reset 是卡顿主因）；`ReplaceAll` / `ClearItemsBatch` 保持单次 `Reset`；非 UI 线程操作统一 `BeginInvoke(Background)` 异步封送（不用同步 `Invoke`，规避死锁）（`BatchObservableCollection.cs:111-147,153-165,174-186,230-274`）。
3. **空对象降级**：驱动构造失败时 Manager 以 `NullCanService.Instance` 替代 null，查询路径零判空返回安全默认值，连接路径由 `IsCurrentServiceAvailable` 给精确错误（`CanServiceManager.cs:42,230-233`；`NullCanService.cs:22-77`）。
4. **观察者仅注册到 Manager 层**：硬件层消息经内部转发器 `ManagerForwarder` 汇总到 `MessageSubject`，避免双重通知（`CanServiceManager.cs:533-550`；VM 仅调 `AttachObserver` `:978`）。
5. **线程归属明确化（P1-3）**：后台线程只做"只读合并决策"，`CanMessageModel` 属性写入与集合变更统一回 UI 线程执行，消除非 UI 线程 `PropertyChanged` 与 `DateTime` 撕裂读（`:1046-1134`）。
6. **发送时间戳单调化**：以 `Stopwatch` 相对基准计算微秒时间戳，避免依赖墙钟（`:90-94`）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 关键字段/成员 | 职责 |
|---|---|---|
| 配置区 | `_selectedDriverType`、`_selectedCanChannel`、`_selectedCanBaudrate`、`_selectedCanfdBaudrate`、`_canfdSupported`、`_brsEnabled`（`:47-52`） | 采集连接参数，构建 `CanChannelConfig` |
| 连接控制 | `_isBusOn`、`_isConnecting`、`_switchHardwareCts`（`:53,56,79`） | 总线开关、硬件切换竞态控制 |
| 接收管道 | `_observer`、`_receiveCts`、`_messageQueue`、`_mergeDict`、`_mergeLock`、`_isFlushing`、`_batchTimer`（`:73-103`） | 观察者接入、入队、合并去重、批量刷新 |
| 淘汰/清理 | `MaxQueueSize=10000`、`MaxMessages=10000`、`StaleTimeoutMs=900000`（15 分钟）、`_staleCleanupTimer`、`_droppedCount`（`:82,104,107,108,83`） | 队列软上限、列表溢出批量移除、超时清除（15 分钟未更新则移除） |
| 速率统计 | `_rateTimer`、`_totalMessageCount`、`_lastTickCount`、`_lastMessageCount`、`_busLoad`（`:55,96-99`） | 2 秒窗口计算 msg/s；同周期经 `QueryBusLoadAsync` 轮询硬件总线负载率 |
| 发送区 | `_sendId`、`_sendDlc`、`_sendChannel`、`_sendPeriod`、`_sendFrameType`、`_sendData`、`_periodicRunner`（`:64-70,77`） | 周期发送参数与执行器 |
| TOSUN 专属 | `IsTosunSelected`、`_lastOpenGuiClickMs`（`:240,102`） | GUI 打开消抖、映射刷新可用性 |

### 3.2 关键方法流程（步骤级）

**A. 开启总线 `ToggleBusAsync`（连接分支，`:685-748`）**
1. `ParseHardwareType(SelectedDriverType)`，为 null → `LogWarn` 并返回（`:688-693`）。
2. `IsConnecting = true` 并 `RaiseCanExecuteChanged()`（Bus 按钮灰化，`:695-696`）。
3. `BuildChannelConfig()` 收集 9 个参数（`:699,942-960`）。
4. `await _canManager.SwitchHardwareAsync(driverType)` 确保底层驱动一致（`:703`）。
5. TOSUN 专用校验：`IsTosunSelected && !IsTosunMappingLoaded()` → Warn + `DetachMessageObserver()` + 返回（`:707-712`）。驱动层 `ConnectHardwareAsync` 另有 fail-fast 兜底：server 缓存中查不到目标通道映射时直接抛 `CanServiceException`（不再用 config 合成 deviceName/deviceType 等理论值硬连，避免误连虚拟设备/code=81），连接参数唯一权威来源为 TSCAN server 真实映射。
6. `AttachMessageObserver()`：创建观察者、注册到 Manager、启动 50ms 批量定时器（`:715,967-987`）。注：10s 超时清除定时器由 `OnNavigatedTo` 启动（页面生命周期），不在此启动。
7. `await ConnectChannelDetailedAsync(config)`；失败 → Error（含 `ErrorCode`/堆栈）+ `DetachMessageObserver()` + 返回（`:717-726`）。
8. 成功 → `IsBusOn = true`（切图标、刷新发送按钮态）→ `StartRateCounter()`（`:729-730`）。
9. `catch CanServiceException` / `catch Exception` → Error + 卸载观察者；`finally` 恢复 `IsConnecting=false` 并 Raise（`:733-746`）。

**B. 关闭总线 `ToggleBusAsync`（断开分支）+ `DisconnectBusAsync`（`:669-684,751-768`）**
1. `IsConnecting = true`。
2. `DisconnectBusAsync()`：`GetConnectedChannel()`，`ch >= 0` 时 `DisconnectChannelAsync(ch)`；异常仅 Warn。
3. `finally`：`DetachMessageObserver()`（停 `_batchTimer`、Detach、取消并释放 `_receiveCts`；**不停超时清除定时器**——其属页面生命周期，断开后仍清理残留报文）+ `StopRateCounter()`（`MessageRate=-1`、`BusLoad=-1`，统计栏显示 `--`）。
4. `IsBusOn = false`（setter 内置 `IsPeriodicSendChecked = false`：TwoWay 回写 → setter 调 `StopPeriodic` 停循环 + UI 自动取消勾选；已为未勾选时 `SetProperty` 短路不重复停，`:301-302`）；`finally` 恢复 `IsConnecting=false`。

**C. 单帧发送 `SendMessageAsync`（`:1300-1365`）**
1. `!IsBusOn` → Warn 返回。
2. 解析：`channel = SendChannel ?? 0`、`ParseHexId(SendId)`、`ParseHexData(SendData)`。
3. `NormalizeDataLength(data, dlc)`：不足补 `0x00`，超出截断（FD 编码值映射实际字节数）。
4. `isCanFd = data.Length > 8 || SendFrameType == FD`。
5. `data.Length == 0` → Warn 返回（解析非法时 `ParseHexData` 返回空数组）。
6. `!CanfdSupported && (FD 帧)` → Warn 返回（防驱动层异常）。
7. 构造 `CanMessage(CurrentTimestampUs(), channel, id, data, Tx, frameType, isCanFd, isCanFd && BrsEnabled)`。
8. `await _canManager.SendAsync(message)`：`true` → Info + 将 TX 报文 `MapToViewModel` + `MergeKey` + `EnqueueMessage`（列表显示 TX）；`false` → Warn。
9. `CanServiceException` / `Exception` → Error（不抛出）。

**D. 批量刷新与合并去重 `FlushMessages`（`:1046-1134`，UI 线程 50ms 触发）**
1. 队列空或 `Interlocked.Exchange(ref _isFlushing, 1) != 0` → 跳过本轮（防重入）。
2. UI 线程快速 `TryDequeue` 全量到 `batch`（μs 级）。
3. `Task.Run` 后台：按 `MergeKey` 在 `lock (_mergeLock)` 内决策 —— 命中→加入 `updates`；未命中→`Count=1`、`LastUpdated=Now`、写入 `_mergeDict`、加入 `toAdd`。
4. `UiDispatcher.TryBeginInvoke(Background)`：先对 `updates` 执行 `Count++` 与 `RawData/Timestamp/Length/FrameTypeDisplay/FrameType/BrsDisplay/LastUpdated` 写入（属性通知归 UI 线程）。
5. `toAdd.Count > 0` → `Messages.AddRange(toAdd)`（逐条 Add 通知）。
6. 溢出处理：`overflow = Messages.Count - MaxMessages > 0` → 锁内移除前 `overflow` 项的 `MergeKey` → `Messages.RemoveRangeBatch(overflow)`（逐条增量 Remove 通知，H-1：不再 Reset）。
7. 无筛选：统计栏展示 `MessageRateText`（速率）与 `BusLoadText`（负载率）——两者均为 VM 计算属性，-1 时显示 `--` 占位（统计未启动/不支持/未连接）。
8. `finally` 复位 `_isFlushing = 0`。

**E. 周期发送（`IsPeriodicSendChecked` setter → `StartPeriodicAsync`/`StopPeriodic`，`:473-495,1468-1534`）**
> **入口**：用户勾/取消"Periodic Send"复选框（TwoWay）→ 进 `IsPeriodicSendChecked` setter（UI→VM）；VM 程序化置值（如 `IsBusOn` 断开置 false、启动失败回滚置 false）也进 setter，但 WPF TwoWay 绑定下 VM 改值仅推送 UI、**不回触发本 setter**，故无事件回环（Checked/Unchecked 命令已移除）。

`StartPeriodicAsync`（`:1468-1503`）：
1. `!IsBusOn` → Warn 返回 `Task.CompletedTask`（启动失败，setter 回滚置 `IsPeriodicSendChecked=false`）。
2. `IsPeriodicRunning` → 幂等短路返回 `Task.CompletedTask`（已在运行，防重复启动）。
3. `int.TryParse(SendPeriod)` 失败或 `< 100` → Warn，`periodMs = 100` 且回写 `SendPeriod = "100"`。
4. 新建 `PeriodicLoopRunner(tick: SendMessageAsync, interval: periodMs, onTickFaulted: Warn, onLoopFaulted: Error)` 并 `Start()`。
5. `RaisePropertyChanged(nameof(IsPeriodicRunning))` → 派生态刷新（UI 入口为 "Periodic Send" 复选框，`CanToolView.xaml:1080-1083`；当前 XAML 无按钮文案切换，`IsPeriodicRunning` 无绑定）。

`StopPeriodic`（`:1523-1534`）：
1. `_periodicRunner == null` → 幂等短路返回。
2. `_periodicRunner?.Stop()`（**非阻塞**：取消+释放 CTS，火并遗忘续体观察任务完成，不再 `Task.Wait`，避免 UI 线程死锁）→ 置 null → `RaisePropertyChanged(nameof(IsPeriodicRunning))` → Info。

**F. 硬件切换 `SelectedDriverType` → `SafeSwitchHardwareAsync` → `SwitchHardwareAsync`（`:161-176,553-593,599-620`）**
1. setter 变更成功 → `ParseHardwareType` → 非空即 `_ = SafeSwitchHardwareAsync(...)`（fire-and-forget）→ `NotifyCommandState()` → Raise `IsTosunSelected`。
2. `SafeSwitchHardwareAsync`：取消并释放旧 `_switchHardwareCts`，新建 CTS（快速切换时上一次被取消）。
3. `SwitchHardwareAsync`：`ct.ThrowIfCancellationRequested()` → 若 `IsBusOn` 先 `DisconnectBusAsync()` 并置 `IsBusOn=false`。
4. `await _canManager.SwitchHardwareAsync(hardwareType)`（Manager 内 `AsyncExecutionGate` 与连接/断开互斥，`CanServiceManager.cs:147`）。
5. `await RefreshChannelsAsync()`（后台 `GetAvailableChannels`）。
6. `Task.Run` 并行查询标准/FD 波特率 → 清空并重填 `CanBaudrates` / `CanfdBaudrates`（UI 线程续体）。
7. `TrySelectDefaultBaudrates()` 补默认选中（500K / 2M）→ Info 记录通道数。
8. `OperationCanceledException` 向上传播由 `SafeSwitchHardwareAsync` 记 Info"已取消"；其他异常记 Error（不抛给 UI）。


**H. TOSUN 映射刷新 `RefreshTosunMappingsAsync`（`:1428-1466`）**
1. `!IsTosunSelected` → Warn 返回。
2. `IsBusOn` → Warn"总线运行中无法刷新通道映射"返回（兜底守卫；命令 `CanExecute` 已禁用按钮，此处覆盖程序化调用）。连接态 server 映射视图滞后且抖动，重扫会覆盖 `_cachedChannels` 并经 `RefreshChannelsAsync` 重建列表，使显示通道/波特率/发送通道与硬件实际连接脱钩（同 `RescanChannelsOnDeviceChangeAsync` 的连接态跳过约定）。
3. `await Task.Run(() => _canManager.RefreshTosunMappings())`（后台 server 通信）。
4. `Success` → Info（映射条数）+ `await RefreshChannelsAsync()`；`NotTosunDriver` → Warn；`Failed` → Error（**不级联刷新**）。
5. 异常 → Error。

### 3.3 模块依赖图

```
CanToolView.xaml
   │ Binding / Command / Behavior
   ▼
CanToolViewModel ──uses──> Globals.PeriodicLoopRunner   （周期发送生命周期）
   │                 ├────> Globals.BatchObservableCollection<CanMessageModel>
   │                 ├────> Globals.UiDispatcher         （TryBeginInvoke 封送）
   │                 └────> Common.CanMessageFormatter   （解析/格式化纯函数）
   │ ILogService                     ICanServiceManager
   ▼                                    ▼
LogService                        CanServiceManager
                                     ├─ AsyncExecutionGate（切换/连接/断开互斥）
                                     ├─ CanSendQueue（容量 1000，DropOldest）
                                     ├─ CanMessageSubject（单消费者派发 + 异常隔离）
                                     └─ ICanServiceFactory
                                            ├─ KvaserCanService ──P/Invoke──> canlib32
                                            ├─ TosunCanService  ──P/Invoke──> TSMaster
                                            └─ NullCanService（降级空对象）
硬件 RX → 硬件 MessageSubject → ManagerForwarder → Manager.MessageSubject → VM._observer
```

### 3.4 线程模型

| 执行体 | 线程 | 说明 |
|---|---|---|
| 属性 setter / 命令回调 | UI 线程 | Prism 绑定与 `DelegateCommand` |
| `_batchTimer.Tick` → `FlushMessages` 出队 | UI 线程（`DispatcherPriority.Background`） | `:981-986` |
| 合并去重决策 | 线程池（`Task.Run`） | 只读决策，不写已绑定模型（`:1062-1086`） |
| 模型属性写入 + 集合变更 | UI 线程（`UiDispatcher.TryBeginInvoke`，Background） | `:1090-1127` |
| `_staleCleanupTimer.Tick` → `CleanupStaleMessages` | UI 线程 | 逐条 `RemoveAt`，锁内清 `MergeKey`（`:1568-1595`） |
| `_rateTimer` 回调 | `System.Threading.Timer` 线程池 | 计算后 `TryBeginInvoke` 更新 `MessageRate`；同周期触发 `QueryBusLoadAsync`（fire-and-forget，内部 `TryBeginInvoke` 更新 `BusLoad`）（`:1221-1280`） |
| 观察者回调 `OnMessageReceived` | `CanMessageSubject` 派发消费者线程 | VM 内 try/catch 隔离；仅入队，不触碰 UI（`:1008-1027`） |
| 观察者回调 `OnChannelStatusChanged` | 同上 → 立即 `TryBeginInvoke` 转 UI | `:1136-1177` |
| 硬件枚举/波特率/映射刷新 | 线程池（`Task.Run`） | `:571,782,1447` |
| 周期发送 tick | `PeriodicLoopRunner` 内部循环任务 | 调 `SendMessageAsync`（`:1493-1498`） |
| Manager 实际发送 | Manager 后台消费循环（并发上限 10） | `CanServiceManager.cs:572-600,36` |
| `Destroy` 中的硬件断开 | 线程池（fire-and-forget） | 避免 UI 线程同步等待死锁（`:1744-1755`） |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 说明 |
|---|---|---|
| 构造 | `CanToolViewModel(ILogService log, ICanServiceManager canManager, IHardwareDeviceMonitor? deviceMonitor = null)` | `log`/`canManager` 非空校验抛 `ArgumentNullException`（`:114-115`）；`deviceMonitor` 为可选参数（DI 注入热插拔监视器单例），非空时订阅 `DeviceChanged`（`:121-122`），`Destroy` 退订（`:1725`） |
| `DriverTypes` | `ObservableCollection<string> { get; }` | `Enum.GetNames<CanHardwareType>()` = `["KVASER","TOSUN"]` |
| `SelectedDriverType` | `string { get; set; }` | 设值触发硬件切换（异步、不阻塞 setter） |
| `CanChannels` | `ObservableCollection<CanChannelInfo> { get; }` | 显示 `ChannelName` |
| `SendChannelOptions` | `ObservableCollection<int> { get; }` | 发送通道共用 |
| `PeriodOptions` | `ObservableCollection<string> { get; }` | `1/10/20/100/1000`（值保持纯数字，`SendPeriod` 不含单位；下拉项与选中区经 `ItemStringFormat` 显示 `N ms`）（注意：<100 会被 `StartPeriodicAsync` 纠正为 100） |
| `SelectedCanChannel` | `CanChannelInfo? { get; set; }` | 设值触发默认波特率 |
| `CanBaudrates` / `CanfdBaudrates` | `ObservableCollection<CanBaudrateInfo> { get; }` | 显示 `DisplayName` |
| `SelectedCanBaudrate` / `SelectedCanfdBaudrate` | `CanBaudrateInfo? { get; set; }` | FD 项与 `CanfdSupported` 联动 |
| `IsTosunSelected` | `bool { get; }` | TOSUN 按钮组可见性/命令可用性 |
| `CanfdSupported` / `BrsEnabled` / `IsBrsEnabled` | `bool` | 三向联动 |
| `IsBusOn` / `IsNotBusOn` / `IsConnecting` | `bool` | 状态与控件可用性 |
| `CanBusRunStopIcon` | `Uri { get; set; }` | `pack://application:,,,/Assets/{play|pause}.png` |
| `Messages` | `BatchObservableCollection<CanMessageModel> { get; }` | DataGrid 源 |
| `MessageRate` / `MessageRateText` | `double`（可写）/ `string { get; }` | 统计栏速率：原始值（-1 统计未启动）与显示文本（`--` / `xx.x`） |
| `BusLoad` / `BusLoadText` | `double`（可写）/ `string { get; }` | 统计栏负载率：原始值 0.0~100.0（-1 不支持/未连接）与显示文本（`--` / `xx.x`，单位 % 固定在视图层）；由 `_rateTimer` 2 秒周期经 `QueryBusLoadAsync` 刷新 |
| `IsSendPanelExpanded` | `bool` | 折叠态 |
| `SendId` / `SendDlc` / `SendData` / `SendPeriod` | `string` | 默认 `0x400` / `8` / `00 ×8` / `100` |
| `SendChannel` | `int?` | 默认 `0`；无通道时置 null |
| `SendDataMaxBytes` | `int { get; }` | 由 DLC 派生，绑定 Behavior |
| `IsPeriodicSendChecked` | `bool`（可写,TwoWay） | "Periodic Send"（周期发送）复选框绑定；setter 内启停周期（勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；启动失败回滚未勾选） |
| `SendFrameType` / `CanSendEnabled` | `CanFrameType`/`bool` | `STD|FD`、发送可用条件 |
| `FrameTypes` / `DirectionOptions` | 枚举集合 | 下拉源 |
| `DlcOptions` | `ObservableCollection<string> { get; private set; }` | STD 9 项 / FD 16 项 |
| `IsPeriodicRunning` | `bool { get; }` | 派生自 `_periodicRunner?.IsRunning`；无 XAML 绑定，用于 Start/Stop 幂等判定与状态通知（`:536`） |
| `IsSendIdEditable` | `bool { get; }` | `!IsPeriodicRunning`（`:539`）；"SendId" 输入框 `IsEnabled` 绑定（`CanToolView.xaml:1018`）——周期发送运行中锁定 ID，停止后方可修改 |
| `ToggleBusCommand` / `ToggleSendPanelCommand` / `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | `ICommand { get; }` | 见 2.2（周期启停已无独立命令，由 `IsPeriodicSendChecked` setter 驱动） |
| `OnNavigatedTo` / `IsNavigationTarget` / `OnNavigatedFrom` | `INavigationAware` | 见 2.4 |
| `KeepAlive` | `bool { get; }` → `true` | `IRegionMemberLifetime` |
| `Destroy()` | `void` | `IDestructible` |

> 事件：ViewModel **不对外暴露自定义事件**，对外通知全部经 `INotifyPropertyChanged`（`BindableBase`）与集合 `CollectionChanged`。

### 4.2 依赖服务调用表（`ICanServiceManager`）

| 方法 | VM 调用点 | 用途 |
|---|---|---|
| `SwitchHardwareAsync(type, ct)` | `:566`（VM `SwitchHardwareAsync` 内，切换流程与"打开 GUI 前补切"共用）、`:703`（连接前确保） | 切换底层驱动；激活新驱动后强制其重枚举设备通道（`Task.Run` 后台调 `RefreshAvailableChannels()`），覆盖跨类型热插拔。**打开 TSMaster GUI 前的补切不再直调本方法**，改走 VM 守卫版 `SwitchHardwareAsync`（`:1401`）——直调只换服务引用并断开通道，会让 `IsBusOn` 与实际连接状态脱钩 |
| `GetAvailableChannels()` | `:782`（`Task.Run` 内） | 枚举通道（缓存读取），填充 `CanChannels`/`SendChannelOptions` |
| `RefreshAvailableChannels()` | `:881`（热插拔 `Task.Run` 内） | 强制重扫描通道：Manager 多态分派到 `ICanDeviceScanner.RescanChannels()`（Kvaser 重初始化 CANlib、TOSUN 重读 server 映射），不支持则降级普通枚举；保证不抛异常 |
| `IHardwareDeviceMonitor.DeviceChanged` | 构造函数订阅、`Destroy` 退订（`:122`/`:1725`） | WM_DEVICECHANGE 设备插拔事件 → `RescanChannelsOnDeviceChangeAsync` 重扫描；连发事件经 `_channelsRescanning` Interlocked 去重 |
| `GetBaudrates(bool isCanFd)` | `:572`（`Task.Run` 内，两次） | 填充标准/FD 波特率列表 |
| `ConnectChannelDetailedAsync(config)` | `:717` | 连接 + 启动接收（结构化结果） |
| `GetConnectedChannel()` | `:755`（断开）、`:1746`（Destroy） | 取当前通道号 |
| `DisconnectChannelAsync(ch)` | `:757`、`:1157`（Faulted 后）、`:1753`（Destroy） | 断开通道 |
| `SendAsync(message)` | `:1343` | 入队发送（返回 true 仅表示入队/队列完成信号，非硬件确认） |
| `AttachObserver(observer)` | `:978` | 注册报文/状态观察者（仅 Manager 层） |
| `DetachObserver(observer)` | `:1000` | 注销观察者 |
| `IsTosunMappingLoaded()` | `:707` | TOSUN 连接前校验 |
| `OpenTosunGuiAsync()` | `:1404` | 打开 TSMaster GUI |
| `RefreshTosunMappings()` | `:1447`（`Task.Run` 内） | 读回 server 真实映射（结构化结果） |
| `CurrentHardwareType` | `:1396` | 判断是否需要先切换硬件 |
| `GetBusLoadAsync` / `GetConnectionSnapshot` / `ConnectChannelAsync` / `IsAvailable` | **未调用** | 本页未使用（UDS 页使用快照） |

### 4.3 消息与数据契约

**`CanMessage`（服务层不可变模型，`CanMessage.cs:9-64`）**

| 字段 | 类型 | 约束/说明 |
|---|---|---|
| `TimestampUs` | `long` | 微秒；VM 发送侧用 `Stopwatch` 相对基准（`:90-94`） |
| `Channel` | `int` | 构造校验 `0..31`，越界抛 `ArgumentOutOfRangeException`（`:40-41`） |
| `Id` | `uint` | 校验 `<= 0x1FFFFFFF`（`:44-45`） |
| `Data` | `byte[]` | 校验非空且 `1..64` 字节，构造内 `Clone()`（`:42-43,50`） |
| `Direction` / `FrameType` / `IsCanFd` / `BitRateSwitch` | 枚举/bool | `BitRateSwitch = isCanFd && bitRateSwitch`（`:54`） |

**`CanMessageModel`（展示模型，`CanMessageModel.cs:9-39`）**

| 属性 | DataGrid 列 | 来源（`MapToViewModel` `:1187-1215`） |
|---|---|---|
| `Timestamp` | 时间戳 | `DateTime.Now` → `HH:mm:ss.fff` |
| `Count` | 计数 | 首帧置 1，合并时 `++` |
| `Identifier` | 标识符 | `>0x7FF` → `0xXXXXXXXX`，否则 `0xXXX` |
| `Channel` | 通道 | `message.Channel` |
| `Direction` | 方向 | `Rx` 原样，其余映射 `Tx`（防御性） |
| `FrameTypeDisplay` | 帧类型 | `FD` > `EXT`(>0x7FF) > `STD` |
| `Length` | DLC | `message.DataLength`（实际字节数） |
| `BrsDisplay` | BRS | `BitRateSwitch ? "1" : "—"` |
| `RawData` | 原始数据 | 每 16 字节换行的 `XX XX` 串 |
| `MergeKey` / `LastUpdated` / `FrameType` / `Countdown` | 不显示 | 合并键 `Ch|ID:X3|(int)Direction`；超时清除依据 |

> **行着色（方向区分）**：`Messages` DataGrid 使用派生样式 `CanToolMessageRowStyle`（`BasedOn MaterialDataGridRowStyle`，`CanToolView.xaml` `UserControl.Resources`），依据 `Direction` 列着色 —— `Rx` **默认**柔蓝灰 `#F5F5F5`、**悬停**柔蓝灰 `#E4EAF0`（默认/悬停已互换，悬停高亮更直观）、`Tx` **默认**浅绿 `#E8F5E9`、**悬停**更深一档绿 `#D7EFDA`（与 Rx 对称，保持发送绿身份，避免悬停被全局灰 `#F5F5F5` 覆盖）；`Rx`/`Tx` 悬停均用「方向 + IsMouseOver + IsSelected=False」的 `MultiDataTrigger`（声明顺序最后、不抢占选中态）覆盖全局 `IsMouseOver`（`#F5F5F5`，仅作用于无色行）；**选中行效果参考 UdsToolView**（`UdsLogRowStyle`）但**去除整行连续浅蓝背景**：`IsSelected` → **无整行背景填充**（保留方向底色 Rx `#F5F5F5` / Tx `#E8F5E9`），仅底部 3px `#90CAF9` 主色边；`IsSelected && !IsKeyboardFocusWithin` → 同样**无背景填充**，仅底部 2px `#BBDEFB`（失焦覆盖，声明晚于聚焦态），均直接在 `CanToolMessageRowStyle` 实现。`DataGrid` 同时开启 `GridLinesVisibility="Horizontal"` + `HorizontalGridLinesBrush="{StaticResource MaterialDividerBrush}"`（`#E0E0E0`），与 UdsToolView 一致；并设 `SelectionUnit="FullRow"` 保证点击整行选中。注意：之前单元格级方案曾误将 `BorderThickness="0,0,3,0"` 当成底部（实为右侧）导致列间竖线，已纠正为行级 `0,0,0,3`。单元格使用原始 `MaterialDataGridCellStyle`（透明背景，无 IsSelected 底色）。

**`ChannelStatusInfo` 事件契约（`ChannelStatusInfo.cs:9-48`，VM 处理 `:1136-1177`）**

| 字段 | 说明 | VM 反应 |
|---|---|---|
| `ChannelNumber` | 通道号 | 日志上下文；`Faulted` 时用于断开 |
| `State` | `Disconnected/Connecting/Connected/Faulted` | `Faulted` → Error + `IsBusOn=false` + Detach + `StopRateCounter` + 后台 `DisconnectChannelAsync`；`Disconnected` 且 `IsBusOn` → `IsBusOn=false` + Detach |
| `ErrorMessage` | 故障描述 | 写入 Error 日志 |
| `Timestamp` | `DateTime.UtcNow` | 仅记录 |

---

## 5. 文件交互格式

### 5.1 无配置文件

CanToolView / CanToolViewModel **不读写任何配置或数据文件**：驱动类型、通道、波特率、FD/BRS、发送参数全部为运行时内存状态，进程退出即丢弃（`Destroy` 只清理资源，不持久化，`:1717-1780`）。因此本页无 JSON/XLSX/CSV 输入输出契约，也无导入导出用例。若后续新增持久化，须遵循 AGENTS §1.2：UTF-8 无 BOM 且显式指定 `Encoding.UTF8`。

### 5.2 页面外部状态来源

| 来源 | 载体 | 说明 |
|---|---|---|
| TOSUN 通道映射 | TSCAN/TSMaster **server 侧内存**（非本项目文件） | 用户在 TSMaster 的 Channel Mapping 窗口修改并保存后，点刷新按钮由 `TosunCanService.RefreshChannelMappingsFromServer()` 读回（`TosunCanService.cs:901`）；未加载时 `GetAvailableChannels()` 返回空列表（`:936`，`IsMappingLoaded` `:105`），下拉框保持空白且连接被拒（`CanToolViewModel.cs:707-712`） |
| 波特率列表 | **代码常量**（非文件） | Kvaser：标准 `100K/125K/250K/500K`，FD `1M/2M/4M`（`KvaserCanService.cs:818-836`）；TOSUN：标准 `100000/125000/250000/500000`，FD `1M/2M/4M`（`TosunCanService.cs:1823-1844`） |
| 通道列表 | 硬件枚举 | Kvaser 经 `canGetNumberOfChannels`+`canGetChannelData`（`KvaserCanService.cs:638-699`），库未加载返回空集合（`:640-641`）；**虚拟通道（`Virtual #0` 等驱动内置软件通道）按 `canCHANNEL_CAP_VIRTUAL` 能力位剔除**，详见 F-02 |
| 图标资源 | `pack://application:,,,/Assets/play.png`、`pause.png` | `CanToolViewModel.cs:317-321` |
| 日志文件 | `ILogService`（NLog） | 页面所有 Info/Warn/Error 输出目的地；`ENABLE_LOG_CANTOOL` 控制 Debug/Info/Warn 条件编译（`Allinone.csproj:8`） |

---

## 6. 测试规格

### 6.1 验收点清单（可直接转自动化用例）

| 编号 | 前置条件 | 操作 | 期望 |
|---|---|---|---|
| AC-01 | 无 | `new CanToolViewModel(null!, manager)` | 抛 `ArgumentNullException`，`ParamName == "log"`（已覆盖：`CanToolViewModelTests.cs:74-79`） |
| AC-02 | 无 | `new CanToolViewModel(log, null!)` | 抛 `ArgumentNullException`，`ParamName == "canManager"`（`:82-87`） |
| AC-03 | 构造成功 | 读 `Messages` | 非 null 且为空（`:90-95`） |
| AC-04 | 构造成功 | 读 `DriverTypes` | 恰含 `["KVASER","TOSUN"]` 两项 |
| AC-05 | 构造成功 | 读默认值 | `SendId=="0x400"`、`SendDlc=="8"`、`SendPeriod=="100"`、`SendChannel==0`、`IsPeriodicRunning==false`（默认未运行）、`SendFrameType==STD` |
| AC-06 | 构造成功 | `SelectedDriverType = "TOSUN"` | `IsTosunSelected == true`（`:102-107`） |
| AC-07 | 构造成功 | `SelectedDriverType = "KVASER"` | `IsTosunSelected == false`（`:110-115`） |
| AC-08 | mock `SwitchHardwareAsync` | `SelectedDriverType = "TOSUN"` 后等待 | `SwitchHardwareAsync(TOSUN, default)` 至少调用一次（`:118-127`） |
| AC-09 | mock 返回 `500K/250K` | 等待通道填充后 `SelectedCanChannel = CanChannels[0]` | `SelectedCanBaudrate.DisplayName == "500K"`（`:134-152`） |
| AC-10 | mock 通道为空列表 | `RefreshChannelsAsync()` | `CanChannels` 空、`SendChannelOptions` 空、`SendChannel == null` |
| AC-11 | 构造成功 | `SelectedDriverType = ""` | `ToggleBusCommand.CanExecute(null) == false`（`:159-164`） |
| AC-12 | 驱动/通道/波特率均已选 | 读 `ToggleBusCommand.CanExecute(null)` | `true`（`:167-181`） |
| AC-13 | 驱动+通道+标准波特率已选，`CanfdSupported=true` 且 `SelectedCanfdBaudrate=null` | 读 `CanExecute` | `false`（FD 开启必须有 FD 波特率） |
| AC-14 | 同 AC-12 | 反射置 `IsConnecting = true` | `CanExecute == false`（连接中禁用） |
| AC-15 | `CanfdBaudrates` 含 `2M` | `CanfdSupported = true` | `SelectedCanfdBaudrate.DisplayName=="2M"` 且 `BrsEnabled==true` |
| AC-16 | 承 AC-15 | `CanfdSupported = false` | `SelectedCanfdBaudrate == null` 且 `BrsEnabled == false` |
| AC-17 | `CanfdSupported=false` | 读 `IsBrsEnabled` | `false`；置 `CanfdSupported=true` 且 `IsBusOn=false` 后为 `true` |
| AC-18 | 构造成功 | `SendFrameType = FD` | `DlcOptions.Count == 16`，末项 `"15"`（`:238-244`） |
| AC-19 | 承 AC-18 | `SendFrameType = STD` | `DlcOptions.Count == 9`，末项 `"8"`（`:247-258`） |
| AC-20 | `SendFrameType=FD, SendDlc="15"` | `SendFrameType = STD` | `SendDlc == "8"`（`:261-271`） |
| AC-21 | 构造成功 | `SendDlc = "8"` | `SendData == "00 00 00 00 00 00 00 00"`（`:274-286`） |
| AC-22 | `SendFrameType=FD` | `SendDlc = "15"` | `SendData` 分割后 64 段（`:289-299`）；`SendDataMaxBytes == 64` |
| AC-23 | `SendDlc="9"`，`SendFrameType=FD` | 读 `SendDataMaxBytes` | `12`（DLC 编码映射） |
| AC-24 | `IsBusOn=false` | 读 `CanSendEnabled` | `false` |
| AC-25 | `IsBusOn=true`、`SendChannel=0`、`SendDlc="8"` | 读 `CanExecute` | `true`；置 `SendDlc="0"` 后为 `false` |
| AC-27 | `IsBusOn=false` | 执行 `SendMessageAsync()` | 不调用 `SendAsync`，记录 Warn |
| AC-28 | `IsBusOn=true`、`CanfdSupported=false`、`SendFrameType=FD` | `SendMessageAsync()` | 不调用 `SendAsync`（拒发 FD 帧），记录 Warn |
| AC-29 | `IsBusOn=true`、`SendData="ZZ"`（非法） | `SendMessageAsync()` | `ParseHexData` 返回空 → 不调用 `SendAsync` |
| AC-30 | `IsBusOn=true`、`SendDlc="8"`、`SendData="11 22"` | `SendMessageAsync()` | 发送数据被补齐为 8 字节（后 6 字节 `0x00`） |
| AC-31 | `IsBusOn=true`、`SendPeriod="1"` | 勾选"Periodic Send"复选框（`IsPeriodicSendChecked` setter→`StartPeriodicAsync()`） | `SendPeriod == "100"` 且 `IsPeriodicRunning == true`（`:473-495,1468-1503`） |
| AC-32 | 承 AC-31 | `StopPeriodic()` | `IsPeriodicRunning == false`，可重复调用不抛异常 |
| AC-33 | `IsBusOn=true`、Cycle、慢速 `SendAsync`（30ms） | 连续 10 次 `StartPeriodicAsync()`+`StopPeriodic()` | 不抛异常，最终 `IsPeriodicRunning == false`（`:524-547`） |
| AC-34 | Cycle 已启动 | 再次 `StartPeriodicAsync()` | 不抛异常，`IsPeriodicRunning == true`（幂等短路，`:572-593`） |
| AC-35 | 周期发送正在运行 | 取消勾选"Periodic Send"复选框（`IsPeriodicSendChecked` setter→`StopPeriodic`） | `IsPeriodicRunning == false`（`:473-495`） |
| AC-36 | Cycle 正在运行 | `IsBusOn = false` | `IsPeriodicRunning == false`（`IsBusOn` setter 置 `IsPeriodicSendChecked=false`→setter 调 `StopPeriodic`，`:301-302`） |
| AC-37 | `IsBusOn=true`、`IsPeriodicRunning=true`、`SendPeriod="100"` | 运行中设 `SendPeriod="200"`（触发 `SendPeriod` setter→`RestartPeriodic`：`StopPeriodic`→`StartPeriodicAsync`） | 不抛异常；`IsPeriodicRunning == true`、`IsPeriodicSendChecked == true` 持续；后续 tick 按 200ms 新间隔发送（新间隔即时生效，无需取消重勾，`:449-460` `RestartPeriodic`） |
| AC-42 | 构造成功 | 反射入队同 `MergeKey` 两条 + 不同键一条后 `FlushMessages()` | `Messages.Count == 2`，同键条目 `Count == 2`，另一条 `Count == 1`（`:408-431`） |
| AC-43 | mock `GetAvailableChannels` 返回 CH0/CH1 | 在 UI 线程启动 `RefreshChannelsAsync()` | 硬件枚举线程 ID ≠ UI 线程 ID；`CanChannels.Count==2`；`SendChannelOptions` 含 `0,1`；`SelectedCanChannel != null`（`:632-658`） |
| AC-44 | TOSUN 已选，mock `RefreshTosunMappings` → `Success(2)` | `RefreshTosunMappingsAsync()` | 映射调用在后台线程；级联 `GetAvailableChannels` 至少一次；`CanChannels.Count==1`（`:661-692`） |
| AC-45 | TOSUN 已选，mock → `Failed("server 无响应")` | `RefreshTosunMappingsAsync()` | `GetAvailableChannels` 调用次数为 0（不级联）（`:695-716`） |
| AC-46 | 非 TOSUN（KVASER） | 读 `RefreshTosunMappingsCommand.CanExecute(null)` | `false`；切到 TOSUN 后变 `true`（`ObservesProperty`） |
| AC-47 | TOSUN 已选，mock `OpenTosunGuiAsync` → true | 连续两次执行 `OpenTMasterCommand`（间隔 <1s） | `OpenTosunGuiAsync` 仅调用一次（1s 消抖，`:1383-1391`） |
| AC-48 | KVASER 已选 | 执行 `OpenTMasterCommand` | 不调用 `OpenTosunGuiAsync`，记录 Warn |
| AC-49 | TOSUN 已选，`IsTosunMappingLoaded()` → false，参数齐备 | 执行 `ToggleBusCommand` | 不调用 `ConnectChannelDetailedAsync`，`IsBusOn == false`，记录 Warn |
| AC-50 | 参数齐备，mock `ConnectChannelDetailedAsync` → `Fail("占用")` | 执行 `ToggleBusCommand` | `IsBusOn == false`，`DetachObserver` 被调用，`IsConnecting` 复位为 false |
| AC-51 | 参数齐备，mock → `Success` | 执行 `ToggleBusCommand` | `IsBusOn == true`；`AttachObserver` 调用一次；`CanBusRunStopIcon` 含 `pause.png`；`_rateTimer != null` |
| AC-52 | 承 AC-51，`GetConnectedChannel()` → 0 | 再次执行 `ToggleBusCommand` | `DisconnectChannelAsync(0)` 被调用；`IsBusOn == false`；`MessageRate == -1`（`MessageRateText == "--"`）；`DetachObserver` 被调用 |
| AC-53 | 已 `StartRateCounter` + `AttachMessageObserver` | 观察者回调 `ChannelStatusInfo(0, Faulted, "模拟总线故障")` | `_rateTimer == null` 且 `MessageRate == -1`（`:449-478`）；`IsBusOn == false` |
| AC-54 | `IsBusOn=true`，观察者已注册 | 回调 `ChannelStatusInfo(0, Disconnected)` | `IsBusOn == false`，观察者被注销 |
| AC-55 | `Messages` 含 2 条，`IsBusOn=false` | `OnNavigatedFrom(ctx)` | `Messages` 为空（`:306-321`） |
| AC-56 | `Messages` 含 1 条，`IsBusOn=true` | `OnNavigatedFrom(ctx)` | `Messages.Count == 1`（保留历史）（`:324-338`） |
| AC-57 | 构造成功 | 读 `KeepAlive` | `true`（`:345-349`） |
| AC-58 | 构造成功 | `IsNavigationTarget(ctx)` | `true`（`:352-358`） |
| AC-59 | 构造成功 | `OnNavigatedTo(ctx)` | 不抛异常（`:361-365`） |
| AC-60 | 构造成功 | `Destroy()` | 不抛异常（`:372-376`）；`Messages` 被清空（`:379-389`） |
| AC-61 | Cycle 运行中、`IsBusOn=true` | `Destroy()` | `IsPeriodicRunning == false`、`IsBusOn == false`、观察者注销、`_rateTimer == null` |
| AC-62 | 构造成功 | 连续两次 `Destroy()` | 不抛异常（幂等） |
| AC-63 | TOSUN 已选、总线关闭 | 读 `OpenTMasterCommand.CanExecute(null)` → 置 `IsBusOn = true` 后再读 | 前者 `true`，后者 `false`（`ObservesProperty(IsBusOn)` 即时通知）；命令被程序化 `Execute(null)` 时体内守卫拦截，不调用 `OpenTosunGuiAsync`（`:184-199`） |
| AC-64 | TOSUN 已选、总线关闭 | 读 `RefreshTosunMappingsCommand.CanExecute(null)` → 置 `IsBusOn = true` 后再读 | 前者 `true`，后者 `false`；程序化 `Execute(null)` 不调用 `RefreshTosunMappings()`（连接态不得重读 server 映射覆盖通道缓存，`:202-218`） |
| AC-65 | KVASER 已选 | 读两个 TOSUN 工具命令 `CanExecute(null)` | 均为 `false`（命令可用性与按钮组可见性同步收敛，`:221-231`） |

### 6.2 边界与异常场景

| 场景 | 触发方式 | 期望行为 | 依据 |
|---|---|---|---|
| 驱动不可用（DLL 缺失） | mock `ConnectChannelDetailedAsync` → `Fail("当前硬件服务不可用（驱动加载失败）...")` | 记录 Error（含 ErrorCode/堆栈）、卸载观察者、`IsBusOn` 保持 false，不抛异常到 UI | `:718-726`；`CanServiceManager.cs:230-235` |
| 通道枚举失败/抛异常 | mock `GetAvailableChannels` 抛异常 | `RefreshChannelsAsync` 捕获记 Warn，不崩溃，集合保持原值 | `:822-825` |
| Kvaser 虚拟通道（`Virtual #0`） | 外接双通道 Kvaser 设备，`canGetNumberOfChannels` 返回 4（2 物理 + 2 虚拟） | 按 `canCHANNEL_CAP_VIRTUAL` 能力位剔除 2 条虚拟通道，下拉仅剩 2 条物理通道；记 Info"已过滤"。**无法自动化**（依赖原生 API），仅可人工验证 | `KvaserCanService.cs:668-680` |
| Kvaser 能力位图查询失败 | 旧驱动不支持 `canCHANNELDATA_CHANNEL_CAP`（返回非 canOK） | **保守保留**该通道（判定为"能力未知"），不因无法判定而误杀真实通道 | `KvaserCanService.cs:673-676` |
| 硬件切换竞态 | 快速连续设置 `SelectedDriverType`（TOSUN→KVASER→TOSUN） | 上一次操作被 CTS 取消并记 Info"已取消"，最终列表与最后一次选择一致 | `:599-620` |
| 切换期间总线在运行 | `IsBusOn=true` 时改驱动 | 先 `DisconnectBusAsync()` 再切换，`IsBusOn` 置 false | `:559-564` |
| 总线运行中触发 TOSUN 工具 | `IsBusOn=true` 时点"TSMaster GUI"/"刷新映射"（或程序化调用命令） | 按钮经 `CanExecute` 禁用；命令体内 `IsBusOn` 守卫再拦一次（记 Warn 并返回），不打开映射窗口、不重读 server 映射 | `:1377-1381,1438-1442` |
| 报文队列超软上限 | 入队 >10000 条后再入队 | 丢弃最旧（`TryDequeue`）并累加 `_droppedCount`，不抛异常 | `:1036-1040` |
| UI 列表超上限 | `Messages.Count > 10000` | 批量移除溢出量（一次 Reset），同步清理 `_mergeDict` 键 | `:1112-1124` |
| Flush 重入 | 上轮后台合并未完成时定时器再触发 | `_isFlushing` 门控跳过本轮，不重复处理 | `:1049-1050` |
| 周期过短 | `SendPeriod = "1"/"0"/"abc"` | 统一纠正为 100ms 并回写属性，记 Warn | `:1482-1487` |
| 周期发送单次失败 | mock `SendAsync` 抛异常 | `onTickFaulted` 记 Warn，循环继续，`IsPeriodicRunning` 仍为 true | `:1496`；`PeriodicLoopRunner.cs:165-169` |
| 周期循环故障退出 | tick 内不可恢复故障 | `onLoopFaulted` 记 Error（无未观察任务异常） | `:1497`；`PeriodicLoopRunner.cs:96-101` |
| 通道 Faulted | 观察者回调 `Faulted` | Error + `IsBusOn=false` + Detach + `StopRateCounter` + 后台断开硬件通道 | `:1142-1166` |
| 发送队列满（Manager 层） | 高频 `SendAsync` 超 1000 条 | 丢弃最旧并完成其信号（Warn），调用方不挂起 | `CanSendQueue.cs:24,100-116` |
| 观察者派发队列满 | 观察者消费过慢 | 丢弃新帧并 Warn，不阻塞硬件线程 | `CanMessageSubject.cs:156-162` |
| 观察者回调抛异常 | 让 `OnMessageReceived` 处理失败 | VM 内 try/catch 记 Error；Subject 侧逐条隔离，其他观察者不受影响 | `:1008-1027`；`CanMessageSubject.cs:180-195` |
| 超时清除并发 | 清除定时器与 Flush 同时运行 | 二者均在 UI 线程执行且 `_mergeDict` 操作在 `_mergeLock` 内，无撕裂 | `:1112-1124,1578-1585` |
| 无 Dispatcher（关闭中） | `Application.Current == null` | `StartStaleCleanupTimer` 直接返回；`_rateTimer` 回调跳过本轮；`UiDispatcher.TryBeginInvoke` 安全失败 | `:1541-1542,1231-1232` |
| CAN ID 越界输入 | 输入 > `0x1FFFFFFF` | `CanIdInputBehavior` 拦截并标红（`MaxValue=0x1FFFFFFF`）；VM 侧 `ParseHexId` 失败返回 0 | `CanIdInputBehavior.cs:20`；`CanMessageFormatter.cs:106-114` |
| 数据超 DLC 字节数 | 粘贴超长 hex | Behavior 按 `MaxBytes` 截断并提示"最大 N 字节"；发送前再 `NormalizeDataLength` 截断 | `CanDataHexInputBehavior.cs:85,173-184`；`:1314-1315` |

### 6.3 可测性说明

**Mock 点（构造函数注入，2 个）**
- `ILogService`：`Mock<ILogService>(MockBehavior.Loose)`，仅需存在（VM 内所有日志调用无返回值依赖）。
- `ICanServiceManager`：`Mock<ICanServiceManager>(MockBehavior.Strict)`，需预设 `CurrentHardwareType`、`GetAvailableChannels`、`GetBaudrates(false/true)`、`SwitchHardwareAsync`、`IsTosunMappingLoaded`、`GetConnectedChannel`、`AttachObserver`、`DetachObserver`、`SendAsync`、`ConnectChannelDetailedAsync`、`RefreshTosunMappings`、`OpenTosunGuiAsync`（既有基线见 `CanToolViewModelTests.cs:39-69`）。

**UI 线程要求**
- 必须使用 `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync` 在 UI 线程构造 VM 与操作 `Messages`（`BatchObservableCollection` 的跨线程调度取自 `Application.Current.Dispatcher`）（`CanToolViewModelTests.cs:29,39-69`）。
- 异步链（`SafeSwitchHardwareAsync`、`FlushMessages` 后台段、`Task.Run` 枚举）需轮询等待或 `await` 反射返回的 `Task`，参考 `:121-124,137-141,585-586`。

**私有成员反射入口（既有基线已用）**
`EnqueueMessage`、`FlushMessages`、`StartRateCounter`、`AttachMessageObserver`、`StartPeriodicAsync`、`StopPeriodic`、`RefreshChannelsAsync`、`RefreshTosunMappingsAsync`，字段 `_rateTimer`、`_observer`（`CanToolViewModelTests.cs:410-413,453-466,595-629`）。新增用例可复用同一模式访问 `_periodicRunner`、`_messageQueue`、`_mergeDict` 等做白盒断言。

**纯函数直测（无需 mock）**
`CanMessageFormatter` 的 `FormatRawData`/`FormatTimestamp`/`FormatIdentifier`/`FormatFrameTypeDisplay`/`DlcToByteLength`/`NormalizeDataLength`/`ParseHexId`/`ParseHexData`/`GenerateDefaultData` 全部静态无副作用，可直接覆盖 AC-21~AC-23、AC-29、AC-30 的等价类（`CanMessageFormatter.cs:12-155`）。
Kvaser 侧的 `KvaserCanService.TryGetChannelCapability`（私有静态，装箱值→能力位图）同为纯函数，经反射覆盖 int/uint/未知类型与虚拟标志位判定组合（`KvaserCanServiceTests.cs:102-167`）——这是 `ProbeAvailableChannels` 虚拟通道过滤唯一可自动化的环节（原生 `canGetChannelData` 无法 mock）。

**既有测试文件**
`Allinone.Tests/ViewModels/CanToolViewModelTests.cs`（688 行）已覆盖：构造校验、驱动切换、默认波特率、命令可用性、DLC/帧类型联动、`OnNavigatedFrom` 双分支、`KeepAlive`/导航、`Destroy`、合并去重线程归属（P1-3）、Faulted 停计时器（P1-1）、周期发送三项（P0-2/P2-7）、硬件 IO 后台化三项（P1-15）。**未覆盖且建议补齐**：AC-13/14、AC-15~AC-17（FD/BRS 联动）、AC-27~AC-30（发送路径）、AC-47~AC-52（GUI 消抖与连接/断开全流程）、AC-54、AC-61、AC-62。
