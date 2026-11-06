# CanToolView 规格文档（CAN 工具页）

> 代码基线：`Allinone/Views/CanToolView.xaml`（1161 行）、`Allinone/ViewModels/CanToolViewModel.cs`（1994 行）、`Allinone/Services/Can/**`、`Allinone.Tests/ViewModels/CanToolViewModelTests.cs`（约 900 行）。
> 文档内所有行号均指向上述文件的当前版本，格式为 `文件:行号`。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

CanToolView 是 CAN/CAN FD 总线在线工具页：在同一页面完成**驱动选择与硬件切换、通道/波特率配置、总线开关、实时报文监控（合并去重 + 速率统计）、周期报文发送、TOSUN TSMaster GUI 与通道映射刷新**。

### 1.2 用户场景（Use Case）

| UC | 场景 | 入口（View） | 主要实现（ViewModel） |
|---|---|---|---|
| UC-01 | 开启总线（连接） | Bus 按钮 `CanToolView.xaml:699-728` | `ToggleBusAsync` 连接分支 `CanToolViewModel.cs:698-761` |
| UC-02 | 关闭总线（断开） | 同一 Bus 按钮（状态切换） | `ToggleBusAsync` 断开分支 + `DisconnectBusAsync` `CanToolViewModel.cs:674-697,764-781` |
| UC-04 | 周期发送启停（Cycle） | "Periodic Send" 复选框（TwoWay 绑 `IsPeriodicSendChecked`）`CanToolView.xaml:1076-1079` | `StartPeriodicAsync` / `StopPeriodic` `CanToolViewModel.cs:1507-1573` |
| UC-06 | 硬件切换（KVASER ⇄ TOSUN） | 驱动类型下拉框 `CanToolView.xaml:594-600` | `SelectedDriverType` setter → `SafeSwitchHardwareAsync` `CanToolViewModel.cs:167-182,605-626` |
| UC-07 | 总线负载/流量观察 | 统计区"消息速率 xx.x msg/s \| 总线负载率 xx.x % \| RX ACK ErrorCount: xx" `CanToolView.xaml:730-766` | `StartRateCounter`（2 秒窗口，速率 + `QueryBusLoadAsync` 负载率轮询 + `QueryErrorFrameCountAsync` 错误帧轮询）`CanToolViewModel.cs:1382-1470` |
| UC-08 | 打开 TSMaster GUI | "TSMaster GUI" 按钮 `CanToolView.xaml:610-617` | `OpenTMasterAsync`（1 秒消抖；**总线运行中禁用**）`CanToolViewModel.cs:1407-1457` |
| UC-09 | 刷新 TOSUN 通道映射 | 刷新图标按钮 `CanToolView.xaml:618-625` | `RefreshTosunMappingsAsync`（**总线运行中禁用**）`CanToolViewModel.cs:1467-1505` |
| UC-10 | 发送面板折叠 | 面板 Header 点击 `CanToolView.xaml:942-947,949-995` | `ToggleSendPanelCommand` `CanToolViewModel.cs:137` |
| UC-11 | CAN FD / BRS 联动配置 | Canfd、Brs 复选框 `CanToolView.xaml:661-682` | `CanfdSupported` / `SelectedCanfdBaudrate` / `IsBrsEnabled` `CanToolViewModel.cs:248-290` |

> **UC-07 负载率/错误帧接入说明**：统计区同时展示 VM 自算的消息速率（msg/s）、硬件侧总线负载率（%）与自本次连接起累计的 RX 错误帧数（`RX ACK ErrorCount`）——负载率经 `ICanServiceManager.GetBusLoadAsync` 查询（Kvaser `canBusStatistics` / TOSUN `tsapp_get_bus_statistics` 的 `cbsBusLoad`，统计引擎在 `tsapp_connect` 成功后由 `ConnectHardwareAsync` 经 `tsapp_enable_bus_statistics(true)` 启用），错误帧经 `GetErrorFrameCountAsync` 查询（Kvaser `canBusStatistics.errFrame` 差分累加 + `canSTAT_TXERR` 上升沿补计；TOSUN `rawId=0x1FFFFFFF` 幽灵帧/错误帧回调计数），二者与负载率同在 `_rateTimer`（2 秒周期）回调内经 `QueryBusLoadAsync` / `QueryErrorFrameCountAsync` 异步获取并封送 UI；`-1`（不支持/未连接/查询失败）经 `BusLoadText` / `ErrorFrameText` 显示为 `--`，`ErrorFrameCount > 0` 时 `ErrorFrameBrush` 转告警红 `#E53935`。

### 1.3 功能清单

| # | 功能 | 绑定/命令 | 关键约束 |
|---|---|---|---|
| F-01 | 驱动类型选择（KVASER/TOSUN） | `DriverTypes` / `SelectedDriverType` | 枚举名来源 `CanHardwareType`（`CanToolViewModel.cs:164`）；**默认选中 KVASER**（与 Manager 构造期默认硬件一致，避免"下拉未选中却加载 KVASER 通道"的状态不一致）；总线运行时禁用（`IsNotBusOn`） |
| F-02 | 通道枚举与选择 | `CanChannels` / `SelectedCanChannel` | 后台线程枚举，成功后自动选中首条（`CanToolViewModel.cs:791-839`）。**热插拔**：`IHardwareDeviceMonitor` 监听 WM_DEVICECHANGE，设备插入/拔出时调 `ICanServiceManager.RefreshAvailableChannels()` 强制驱动重扫描（Kvaser 无连接时 unload+re-initialize 重建 CANlib 通道表、TOSUN 重读 server 映射），连发事件经 `Interlocked` 去重。**跨类型切换补扫**：设备插拔事件只重扫"当前激活驱动"，非激活驱动在此期间收不到重扫，其设备视图会停留在上次激活时刻（Kvaser 的 CANlib 通道表在库加载时建立、TOSUN 的 server 映射缓存同理），表现为"TOSUN 激活时插入 Kvaser 设备，再切回 Kvaser 通道列表为空"；`CanServiceManager.SwitchHardwareAsync` 因此在激活新驱动后**强制重枚举其设备通道**（`Task.Run` 后台执行 `RefreshAvailableChannels()`），覆盖所有切换入口（驱动下拉、打开 TSMaster GUI 前的自动切换等），无需调用点逐个补扫。首次进页面（`OnNavigatedTo`）按当前选中驱动走完整硬件切换流程（`SafeSwitchHardwareAsync`，同时加载通道与波特率，三者状态一致）覆盖"启动前已插设备"。**总线运行中拔出设备**：统一经 `HardwareServiceBase.MarkChannelFaulted`（幂等）上报 `Faulted` 状态，VM 的 `OnChannelStatusChanged` Faulted 分支自动执行断开清理（`IsBusOn=false` + 退订观察者 + 停速率计时器 + 硬件断开 + **强制重扫通道列表**），用户无需手动关总线。两种驱动的检测点不同：
  - **Kvaser**：接收循环 `canReadWait` 返回设备级致命错误（`canERR_INVHANDLE/NOTFOUND/DRIVER/NOTINITIALIZED/NOCHANNELS`）即时上报；连续错误达 10 次兜底上报；`RescanChannels` 有连接时用 `canGetChannelData` 探测存在性再兜底。**拔出后通道不再残留**：`ProbeAvailableChannels` 仅收录 `canGetChannelData(CHANNEL_NAME)` 成功且名称非空的通道索引，设备拔出后陈旧索引查询失败即跳过（不再以 fallback 名 "Channel i" 残留）；Faulted 断开后再 `force` 重扫一次刷新下拉框。**虚拟通道过滤**：`canGetNumberOfChannels` 把**物理通道**与驱动内置**软件虚拟通道**（用于 offline replay/仿真，名称形如 `Virtual #0`）**合并计数**，故外接单台双通道设备可能枚举出 4 条（2 物理 + 2 虚拟）；`ProbeAvailableChannels` 按 `canCHANNELDATA_CHANNEL_CAP` 能力位图的 `canCHANNEL_CAP_VIRTUAL`（`0x10000`）标志剔除虚拟通道（背后无真实总线，不能连接/发送）。**仅当查询成功且明确命中该标志才跳过**，查询失败视为"能力未知"而**保守保留**——旧驱动可能不支持该查询项，激进过滤会误杀真实通道（`KvaserCanService.cs:638-699`）。
  - **TOSUN**：设备由 TSCAN server 管理，回调接收在拔出时无错误回调（仅不再来帧），故检测点在热插拔事件触发的 `RescanChannels`——**双重失效判定**：①重枚举后已连接通道对应的映射从 server 消失（`GetCurrentChannelMappings` 过滤掉已移除硬件）；②`IsHardwareDeviceOnline` 显式枚举在线物理设备，连接时引用的硬件设备名（`HardwareDeviceName`）不在在线集合中（覆盖"映射残留但物理设备已离线"边缘情况，枚举 API 失败时保守视为在线防误报）。任一命中即上报 Faulted；FIFO 模式（预留路径）连续错误/异常达上限时对称上报。 |
| F-03 | CAN 波特率选择 | `CanBaudrates` / `SelectedCanBaudrate` | 默认自动选 `500K`（`CanToolViewModel.cs:640-656`） |
| F-04 | CAN FD 波特率选择 | `CanfdBaudrates` / `SelectedCanfdBaudrate` | 选中即打开 `CanfdSupported`，清空即关闭（`CanToolViewModel.cs:220-235`） |
| F-05 | CAN FD / BRS 开关 | `CanfdSupported` / `BrsEnabled` / `IsBrsEnabled` | FD ON→默认 `2M`+BRS ON；FD OFF→清 FD 波特率+BRS OFF（`CanToolViewModel.cs:248-290`） |
| F-06 | 总线开关 | `ToggleBusCommand` | CanExecute：驱动+通道+波特率齐备、FD 开启时需 FD 波特率、非 `IsConnecting`（`CanToolViewModel.cs:132-136`） |
| F-07 | 报文列表展示（9 列） | `Messages`（`BatchObservableCollection`） | 行/列虚拟化 + Recycling（`CanToolView.xaml:783-798`）；新报文自动滚底（`DataGridAutoScrollBehavior` `CanToolView.xaml:799-803`：100ms 节流 + 智能贴底——用户处于/接近底部（48px 内）时跟随滚动，上翻查看历史不打断） |
| F-08 | 报文合并去重 | `MergeKey = 通道|ID|方向` | `CanToolViewModel.cs:1033,1390`；合并累加 `Count`（`:1087-1108`） |
| F-09 | 统计展示 | `MessageRateText` / `BusLoadText` / `ErrorFrameText` / `ErrorFrameBrush` | 速率为 VM 自算（-1 统计未启动 → `--`）；负载率与 RX 错误帧数为硬件侧查询值（-1 → `--`）；2 秒周期同步刷新；错误帧数 >0 时红色告警（`ErrorFrameBrush`，`CanToolViewModel.cs:402-424`） |
| F-11 | 周期发送 | "Periodic Send"复选框 `IsChecked` **TwoWay** 绑 `IsPeriodicSendChecked`（可写 setter 内启停：勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；**不再用 Checked/Unchecked 命令事件**） | 周期下限 **10ms**（0x320 等实车周期帧为 10/20ms；非法或更低输入重置为 10ms）；**运行中修改 Period 即时重启循环**（新间隔生效，无需取消重勾，`SendPeriod` setter→`RestartPeriodic`）；**失败熔断**：连续失败 ≥5 次且持续 ≥200ms 自动停止并取消勾选（避免 10ms 节拍下短暂抖动误停）、同一轮只报一次 Error；**积压保护**：发送队列积压 >200 帧跳过本拍，持续积压 ≥5s 判定发送停滞并自动停止；成功日志首拍 + 每 100 拍一条汇总；总线断开时 `IsBusOn` setter 置 `IsPeriodicSendChecked=false`→setter 停循环并自动取消勾选 |
| F-12 | DLC 感知的数据输入（8×8 字节矩阵） | `SendDataRows`（`CanDataRow`/`CanDataCell`）+ `SendData` + `HexByteInputBehavior MaxBytes="1"` | STD 0-8；FD 9-15→12/16/20/24/32/48/64 字节（`CanMessageFormatter.cs:63-77`）；8 行×8 列共 64 格，`byte index = row*8 + col`，下标 ≥ `SendDataMaxBytes` 的格子置灰不可编辑；单格编辑增量回写 `SendData`，DLC 扩长保留已有字节并按默认模板 `00 40 3F 00 00 00 00 00` 补位、超 8 字节补 `0x00`，截短仅保留前 N 字节（`CanToolViewModel.cs:581-651,1817-1842`）；发送前 `NormalizeDataLength` 再次兜底，数据超出 DLC 对应长度时按「源长度>目标长度」签名只告警一次（不按 10ms 拍频刷屏，恢复后重置签名，`CanToolViewModel.cs:2002-2070`） |
| F-14 | 超时清除 | 内部 `DispatcherTimer`（10s 扫描） | 移除 15 分钟（`StaleTimeoutMs = 900000` ms）未更新报文；**定时器与页面生命周期绑定**（`OnNavigatedTo` 启动 / `Destroy` 停止），总线断开或热插拔 Faulted 后仍持续清理残留报文（`CanToolViewModel.cs:105,1607-1634`） |
| F-15 | TOSUN GUI / 映射刷新 | `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | 仅 TOSUN 可见/可用（`CanToolView.xaml:605-609`、`CanToolViewModel.cs:146-158`）；**总线运行中禁用**（与其余工具栏配置控件一致）：映射窗口会改变 server 端映射使在跑连接与映射失配，刷新映射会无条件覆盖通道缓存并经 `RefreshChannelsAsync` 重建列表（`ItemsSource` 清空会把 `SelectedCanChannel` 回写 null → 默认波特率/发送通道复位），两条路径均会使 UI 显示与实际连接脱钩；命令体内另有 `IsBusOn` 兜底守卫 |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能-UI 刷新 | 报文批量刷新周期 100ms，提交为逐条增量 Add 通知（无 Reset 全量重建） | `BatchIntervalMs=100`（`CanToolViewModel.cs:103`）；`BatchObservableCollection.AddRange`（`BatchObservableCollection.cs:111-147`） |
| 性能-速率统计 | 统计定时器 2000ms（速率/负载率/错误帧数同周期刷新，降低 Dispatcher 封送频次）；Kvaser 总线统计采样 1s 内复用同一快照，避免连续 `canRequestBusStatistics` 切薄统计窗口 | `CanToolViewModel.cs:1382-1470`；`KvaserCanService.SampleBusStatistics`（`MinStatsSampleIntervalMs=1000`） |
| 性能-内存上限 | 待刷新队列 10000、UI 列表 10000、发送队列 1000 | `:79`、`:101`、`CanSendQueue.cs:24` |
| 性能-硬件 IO | 通道枚举/波特率查询/TOSUN 映射刷新全部 `Task.Run` 后台化，均传入取消令牌（AGENTS §3.4） | `CanToolViewModel.cs:577-578,795,1486` |
| 并发-硬件切换 | 快速切换取消上一次操作；Manager 侧执行门串行化 | `CanToolViewModel.cs:605-626`；`CanServiceManager.cs:29,152,214,288` |
| 并发-周期发送 | 周期循环状态内聚，Start/Stop 无竞态；`Stop` 非阻塞（取消+释放 CTS，不再 `Task.Wait`，避免 UI 线程死锁） | `PeriodicLoopRunner.cs:19-24,53-126,151-178` |
| 并发-观察者 | 单消费者批量派发 + 逐条异常隔离；队列满丢新帧告警 | `CanMessageSubject.cs:156-162,168-209` |
| 异常 | 观察者回调 try/catch 隔离；连接/发送失败转日志不抛；OCE 向上传播；批量刷新后台任务自带 catch 观察点（无未观察任务异常，§4.1）；`_isFlushing` 取消路径改为操作体内判断，保证 `finally` 必然复位 | `CanToolViewModel.cs:1196-1298` |
| 异常-驱动缺失 | 驱动加载失败降级为空对象，连接路径给出精确错误 | `CanServiceManager.cs:42,230-233`；`NullCanService.cs:22-77` |
| 资源 | 三重清理：`OnNavigatedFrom` 清数据、`Destroy` 释放、`App.OnExit` 兜底 | `CanToolViewModel.cs:1728-1750,1756-1826`；`App.xaml.cs:104-140` |
| 日志 | 日志包装方法直写 `ILogService`（全级别无条件输出；历史 `ENABLE_LOG_CANTOOL` 条件编译已移除） | `CanToolViewModel.cs:34-39` |

---

## 2. 设计

### 2.1 MVVM 结构

```
CanToolView.xaml (UserControl, AutoWireViewModel=True :9)
   ├─ 顶部工具区 Border（合并单一灰色区段，内部分隔线分两行）                 (:551-753)
   │    ├─ 工具行 ── 驱动/TOSUN 按钮组/通道/波特率/FD 波特率/Canfd/Brs   (高36)
   │    └─ Bus+统计行 ── Bus 开关按钮 + 速率/负载率                  (高36)
   └─ 主内容 Grid
        ├─ DataGrid（Messages，9 列，虚拟化）                                  (:783-920)
        └─ 右侧 ScrollViewer
             └─ 报文发送面板（CanId/DLC/Channel/Frame Type/Period/Periodic Send/Data；**无单帧发送按钮**，发送唯一入口为 Periodic Send 复选框）；Data 为 8×8 字节矩阵编辑器（`SendDataRows`），按 DLC 启停格子      (:923-1163)
```

ViewModel 继承与契约：`BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime`（`CanToolViewModel.cs:28`）。View 无 code-behind 业务逻辑，输入约束由 Behavior 承担：`CanIdInputBehavior`（`CanToolView.xaml:1015-1017`，上限 `0x1FFFFFFF`）、矩阵单格 `HexByteInputBehavior MaxBytes="1"`（`CanToolView.xaml:1101-1145`）。

### 2.2 状态管理

**可观察属性（工具栏/状态）**

| 属性 | 类型 | 说明 | 行号 |
|---|---|---|---|
| `DriverTypes` | `ObservableCollection<string>` | 驱动枚举名列表 | :164 |
| `SelectedDriverType` | `string` | setter 触发硬件切换 + 刷新 `IsTosunSelected` | :167-182 |
| `CanChannels` | `ObservableCollection<CanChannelInfo>` | Bus 连接通道源 | :184 |
| `SendChannelOptions` | `ObservableCollection<int>` | 发送通道源（去重升序） | :187 |
| `SelectedCanChannel` | `CanChannelInfo?` | setter 触发默认波特率选择 | :193-204 |
| `CanBaudrates` / `SelectedCanBaudrate` | `CanBaudrateInfo` | 标准波特率 | :207-214 |
| `CanfdBaudrates` / `SelectedCanfdBaudrate` | `CanBaudrateInfo` | FD 波特率（与 `CanfdSupported` 双向联动） | :217-235 |
| `IsTosunSelected` | `bool`（只读派生） | `SelectedDriverType == "TOSUN"`（大写不敏感） | :246 |
| `CanfdSupported` / `BrsEnabled` / `IsBrsEnabled` | `bool` | FD 三向联动；BRS 仅在 FD 且未运行时可用 | :248-290 |
| `IsBusOn` / `IsNotBusOn` | `bool` | 总线状态；切换图标、停周期、刷新命令态 | :292-322 |
| `CanBusRunStopIcon` | `Uri` | `play.png` / `pause.png` | :323-327 |
| `IsConnecting` | `bool` | 连接/断开进行中（Bus 按钮灰化） | :389-393 |

**可观察属性（监控/面板/发送）**

| 属性 | 类型 | 说明 | 行号 |
|---|---|---|---|
| `Messages` | `BatchObservableCollection<CanMessageModel>` | DataGrid 数据源 | :334 |
| `MessageRate` / `MessageRateText` | `double`（可写）/ `string { get; }` | 统计栏速率原始值（-1 统计未启动）与显示文本（`--` / `xx.x`） | :340,357 |
| `BusLoad` / `BusLoadText` | `double` / `string` | 统计栏负载率原始值与显示文本（-1 → `--`，单位 % 固定在视图层） | :365,382 |
| `ErrorFrameCount` / `ErrorFrameText` / `ErrorFrameBrush` | `long`（私有 setter）/ `string` / `SolidColorBrush` | RX 错误帧累计数（-1 → `--`）；>0 显示告警红 `#E53935`；与负载率同周期刷新 | :402-424 |
| `IsSendPanelExpanded` | `bool` | 发送面板折叠态 | :396 |
| `SendId` / `SendDlc` / `SendDataMaxBytes` | `string` / `string` / `int` | 默认 `0x400` / `8` / 由 DLC 派生 | :407-441 |
| `SendChannel` / `SendPeriod` | `int?` / `string` | 默认 `0` / `"100"` | :444-466 |
| `IsPeriodicSendChecked` / `SendFrameType` / `SendData` / `CanSendEnabled` | `bool`(可写,TwoWay) / 枚举 / `string` / `bool` | "Periodic Send"（周期发送）复选框 **TwoWay** 绑定（setter 启停周期，不再派生自 `IsPeriodicRunning`）；STD 时 DLC>8 重置为 8；`SendData` setter 在非栅格同步期间触发 `RefreshDataGrid` | :479-526,1324 |
| `SendDataRows` | `ObservableCollection<CanDataRow> { get; }` | Data 8×8 字节矩阵源（8 行 × 8 格 = 64 字节），随 `SendData`/DLC 重建 | :581-640 |
| `FrameTypes` / `DlcOptions` / `PeriodOptions` | 集合 | 选项源；`DlcOptions` 随帧类型整体替换（原 `TriggerModes` 已随触发方式下拉移除） | :529-532 |
| `IsPeriodicRunning` | `bool`（派生） | `_periodicRunner?.IsRunning ?? false` | :542 |

**命令与 CanExecute**

| 命令 | 执行体 | CanExecute | 通知机制 |
|---|---|---|---|
| `ToggleBusCommand` | `ToggleBusAsync` | 驱动非空 && 通道非空 && 波特率非空 && (!FD ‖ FD 波特率非空) && !`IsConnecting` | `NotifyCommandState()` 手动 Raise（`:1320-1321`） |
| ~~`StartPeriodicCommand`/`StopPeriodicCommand`~~ | ~~`StartPeriodicAsync`/`StopPeriodic`~~ | **已移除**：周期启停改由 `IsPeriodicSendChecked`（TwoWay 可写属性）setter 驱动——勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；运行中改 `SendPeriod` 即时重启（新间隔生效）；`CanSendEnabled` 门控发送按钮 | — |
| `ToggleSendPanelCommand` | 取反发送面板状态 | 恒真 | — |
| `OpenTMasterCommand` | `OpenTMasterAsync` | `IsTosunSelected && IsNotBusOn`（体内另有 `IsBusOn` 兜底守卫 + 1s 消抖） | `ObservesProperty(IsTosunSelected)` / `ObservesProperty(IsBusOn)`（`:151-152`） |
| `RefreshTosunMappingsCommand` | `RefreshTosunMappingsAsync` | `IsTosunSelected && IsNotBusOn`（体内另有 `IsBusOn` 兜底守卫） | `ObservesProperty(IsTosunSelected)` / `ObservesProperty(IsBusOn)`（`:157-158`） |

> 三个异步命令体（`ToggleBusCommand`/`OpenTMasterCommand`/`RefreshTosunMappingsCommand`）均经 `AsyncCommandGuard.RunAsync` 包裹（`onFailure` → `OnCommandFailure` `:1334-1338` 记 Error），异常不逃逸 UI 线程（AGENTS §14.3）。

### 2.3 依赖注入

| 依赖 | 注册 | 说明 |
|---|---|---|
| `ILogService` | `containerRegistry.RegisterSingleton<ILogService, LogService>()`（`App.xaml.cs:320`） | 分级日志 |
| `ICanServiceManager` | `RegisterSingleton<ICanServiceManager, CanServiceManager>()`（`App.xaml.cs:367`） | CAN 门面，唯一硬件出口 |
| `ICanServiceFactory` | 工厂委托注册，注册 TOSUN/KVASER（`App.xaml.cs:358-364`） | Manager 内部按需创建 |
| View↔VM | `RegisterForNavigation<CanToolView, CanToolViewModel>()`（`App.xaml.cs:417`） | Prism 自动装配 |

构造函数仅做非空校验、热插拔订阅（`deviceMonitor` 非空时挂 `DeviceChanged`）、命令初始化，**不做硬件操作**（`CanToolViewModel.cs:116-159`），符合 AGENTS §2.4。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 导航进入 | `OnNavigatedTo` | 首次进入按当前选中驱动（默认 KVASER）走 `SafeSwitchHardwareAsync` 完整切换：加载通道 + 波特率；日志（`:1701-1721`） |
| 复用判定 | `IsNavigationTarget` → `true` | `:1723` |
| 持久化 | `KeepAlive => true`（常驻） | `:1726`，符合"运行时持续任务页"约定 |
| 导航离开 | `OnNavigatedFrom` | **仅在 `!IsBusOn` 时**清 `_messageQueue`/`_mergeDict`/`Messages`；总线运行时保留历史（`:1728-1750`） |
| 销毁 | `Destroy()` | 顺序：退订热插拔事件 → `StopStaleCleanupTimer`（停止超时清理）→ 取消并释放切换 CTS → `StopPeriodic` → 异步断开通道（fire-and-forget，避免 UI 线程死锁）→ `DetachMessageObserver` → `StopRateCounter` → 清合并字典 → `Messages.ClearItemsBatch()` |
| 应用退出 | `App.OnExit` 遍历 Region 调 `Destroy` | `App.xaml.cs:104-140` |

### 2.5 关键 OOP 决策

1. **周期任务封装（`PeriodicLoopRunner`）**：`timer/cts/loopTask` 全部内聚私有，循环体只持有局部引用，`Start` 幂等（内部先停旧循环），`Stop` 非阻塞（取消+释放 CTS，火并遗忘续体观察任务完成，不再 `Task.Wait` 以避免 UI 线程死锁），单次 tick 异常经 `onTickFaulted` 回调后循环继续 —— 根除"Stop 置 null 后循环 NRE"与"未观察任务异常"（`PeriodicLoopRunner.cs:19-178`；VM 用法 `:1532-1537`）。
2. **批量集合（`BatchObservableCollection`）**：`AddRange` / `RemoveRangeBatch` 对内静默完成、对外**逐条增量 Add/Remove 通知**（`RemoveRangeBatch` 原为单次 `Reset`，H-1 改为逐条 `Remove`——Reset 会让 DataGrid 丢弃行容器全量重建、重置滚动与选中态；报文饱和后每帧都要裁剪，逐帧 Reset 是卡顿主因）；`ReplaceAll` / `ClearItemsBatch` 保持单次 `Reset`；非 UI 线程操作统一 `BeginInvoke(Background)` 异步封送（不用同步 `Invoke`，规避死锁）（`BatchObservableCollection.cs:111-147,153-165,174-186,230-274`）。
3. **空对象降级**：驱动构造失败时 Manager 以 `NullCanService.Instance` 替代 null，查询路径零判空返回安全默认值，连接路径由 `IsCurrentServiceAvailable` 给精确错误（`CanServiceManager.cs:42,230-233`；`NullCanService.cs:22-77`）。
4. **观察者仅注册到 Manager 层**：硬件层消息经内部转发器 `ManagerForwarder` 汇总到 `MessageSubject`，避免双重通知（`CanServiceManager.cs:533-550`；VM 仅调 `AttachObserver` `:996`）。
5. **线程归属明确化（P1-3）**：后台线程只做"只读合并决策"，`CanMessageModel` 属性写入与集合变更统一回 UI 线程执行，消除非 UI 线程 `PropertyChanged` 与 `DateTime` 撕裂读（`:1064-1162`）。
6. **发送时间戳单调化**：以 `Stopwatch` 相对基准计算微秒时间戳，避免依赖墙钟（`:87-91`）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 关键字段/成员 | 职责 |
|---|---|---|
| 配置区 | `_selectedDriverType`、`_selectedCanChannel`、`_selectedCanBaudrate`、`_selectedCanfdBaudrate`、`_canfdSupported`、`_brsEnabled`（`:44-49`） | 采集连接参数，构建 `CanChannelConfig` |
| 连接控制 | `_isBusOn`、`_isConnecting`、`_switchHardwareCts`（`:50,53,76`） | 总线开关、硬件切换竞态控制 |
| 接收管道 | `_observer`、`_receiveCts`、`_messageQueue`、`_mergeDict`、`_mergeLock`、`_isFlushing`、`_batchTimer`（`:70-100`） | 观察者接入、入队、合并去重、批量刷新 |
| 淘汰/清理 | `MaxQueueSize=10000`、`MaxMessages=10000`、`StaleTimeoutMs=900000`（15 分钟）、`_staleCleanupTimer`、`_droppedCount`（`:79,101,105,112,80`） | 队列软上限、列表溢出批量移除、超时清除（15 分钟未更新则移除） |
| 速率统计 | `_rateTimer`、`_totalMessageCount`、`_lastTickCount`、`_lastMessageCount`、`_busLoad`、`_errorFrameCount`（`:52,93-96`） | 2 秒窗口计算 msg/s；同周期经 `QueryBusLoadAsync` 轮询总线负载率、经 `QueryErrorFrameCountAsync` 轮询 RX 错误帧数 |
| 发送区 | `_sendId`、`_sendDlc`、`_sendChannel`、`_sendPeriod`、`_sendFrameType`、`_sendData`、`PresetDefaultData`、`_isSyncingData`、`_periodicRunner`（`:61-78,74`） | 周期发送参数与执行器；`SendData` 与 8×8 栅格 `SendDataRows` 双向同步（`CanDataCell`/`CanDataRow`） |
| TOSUN 专属 | `IsTosunSelected`、`_lastOpenGuiClickMs`（`:246,99`） | GUI 打开消抖、映射刷新可用性 |

### 3.2 关键方法流程（步骤级）

**A. 开启总线 `ToggleBusAsync`（连接分支，`:698-761`）**
1. `ParseHardwareType(SelectedDriverType)`，为 null → `LogWarn` 并返回（`:701-706`）。
2. `IsConnecting = true` 并 `RaiseCanExecuteChanged()`（Bus 按钮灰化，`:708-709`）。
3. `BuildChannelConfig()` 收集 9 个参数（`:712,960-978`）。
4. `await _canManager.SwitchHardwareAsync(driverType)` 确保底层驱动一致（`:716`）。
5. TOSUN 专用校验：`IsTosunSelected && !IsTosunMappingLoaded()` → Warn + `DetachMessageObserver()` + 返回（`:720-725`）。驱动层 `ConnectHardwareAsync` 另有 fail-fast 兜底：server 缓存中查不到目标通道映射时直接抛 `CanServiceException`（不再用 config 合成 deviceName/deviceType 等理论值硬连，避免误连虚拟设备/code=81），连接参数唯一权威来源为 TSCAN server 真实映射。
6. `AttachMessageObserver()`：创建观察者、注册到 Manager、启动 100ms 批量定时器（`:728,985-1005`）。注：10s 超时清除定时器由 `OnNavigatedTo` 启动（页面生命周期），不在此启动。
7. `await ConnectChannelDetailedAsync(config)`；失败 → Error（含 `ErrorCode`/堆栈）+ `DetachMessageObserver()` + 返回（`:730-739`）。
8. 成功 → `IsBusOn = true`（切图标、刷新发送按钮态）→ `StartRateCounter()`（`:742-743`）。
9. `catch CanServiceException` / `catch Exception` → Error + 卸载观察者；`finally` 恢复 `IsConnecting=false` 并 Raise（`:746-760`）。

**B. 关闭总线 `ToggleBusAsync`（断开分支）+ `DisconnectBusAsync`（`:674-697,764-781`）**
1. `IsConnecting = true`。
2. `DisconnectBusAsync()`：`GetConnectedChannel()`，`ch >= 0` 时 `DisconnectChannelAsync(ch)`；异常仅 Warn。断开分支另设 catch 兜底（`DisconnectBusAsync` 释放段异常记录为 Error，不再外逸，§14.3）。
3. `finally`：`DetachMessageObserver()`（停 `_batchTimer`、Detach、取消并释放 `_receiveCts`；**不停超时清除定时器**——其属页面生命周期，断开后仍清理残留报文）+ `StopRateCounter()`（`MessageRate=-1`、`BusLoad=-1`，统计栏显示 `--`）。
4. `IsBusOn = false`（setter 内置 `IsPeriodicSendChecked = false`：TwoWay 回写 → setter 调 `StopPeriodic` 停循环 + UI 自动取消勾选；已为未勾选时 `SetProperty` 短路不重复停，`:307-308`）；`finally` 恢复 `IsConnecting=false`。

**C. 单帧发送 `SendMessageAsync(bool allowTimeoutRetry = true)`（`:1575-1668`）**
1. `!IsBusOn` → Warn 返回 `false`。
2. 组帧缓存：以 `TxFrameKey`（通道/CanId/DLC/Data/帧类型/BRS/FD 支持）为键缓存 `PreparedTxFrame`（已解析 ID、已按 DLC 归一化的数据、帧类型/FD/BRS），配置未变时直接复用（避免 10ms 周期每拍重复 Hex 解析与数组分配）；键或重试设置变化才重建，非法配置缓存为 null 并由 `BuildTxFrame` 输出一次告警（不按拍频重复）。
3. `BuildTxFrame`：`ParseHexId` / `ParseHexData` → `NormalizeDataLength(data, dlc, out truncatedBytes)`（不足补 `0x00`、超出截断并记录截断字节数）；`data.Length == 0` → Warn 返回 null；`!CanfdSupported && (FD 帧)` → Warn 返回 null；`isCanFd = data.Length > 8 || FrameType == FD`。
4. `WarnTruncationOnce`：截断提示按「源长度>目标长度」签名只记一次，配置恢复正常后清空签名（避免周期发送刷屏）。
5. 构造 `CanMessage(CurrentTimestampUs(), frame.Channel, frame.Id, frame.Data, Tx, frame.FrameType, frame.IsCanFd, frame.BitRateSwitch, allowTimeoutRetry)`。
6. `await _canManager.SendAsync(message)`：`true` → 将 TX 报文 `MapToViewModel` + `MergeKey` + `EnqueueMessage`（列表显示 TX）并返回 true，**不逐拍打 Info**（10ms 周期会刷屏，周期侧由 `RunPeriodicTickAsync` 汇总日志提供可见性）；`false` → Warn 并返回 false。
7. `CanServiceException` / `Exception` → Error（不抛出），返回 false。

**D. 批量刷新与合并去重 `FlushMessages`（`:1064-1162`，UI 线程 100ms 触发）**
1. 队列空或 `Interlocked.Exchange(ref _isFlushing, 1) != 0` → 跳过本轮（防重入）。
2. UI 线程快速 `TryDequeue` 全量到 `batch`（μs 级）。
3. `Task.Run` 后台：按 `MergeKey` 在 `lock (_mergeLock)` 内决策 —— 命中→加入 `updates`；未命中→`Count=1`、`LastUpdated=Now`、写入 `_mergeDict`、加入 `toAdd`。**取消语义**：`Task.Run` 不传令牌，保证操作体必然执行；操作体入口检查 `_receiveCts` 是否已取消（已取消直接返回、不调度 UI 写入），`finally` 必然复位 `_isFlushing`（修复原先把令牌交给 `Task.Run`、令牌在调度前已取消导致 `finally` 不执行、`_isFlushing` 永久卡 1 的问题）；任务自带 catch 观察点（无未观察任务异常，§4.1）。
4. `UiDispatcher.TryBeginInvoke(Background)`：先对 `updates` 执行 `Count++` 与 `RawData/Timestamp/Length/FrameTypeDisplay/FrameType/BrsDisplay/LastUpdated` 写入（属性通知归 UI 线程）。
5. `toAdd.Count > 0` → `Messages.AddRange(toAdd)`（逐条 Add 通知）。
6. 溢出处理：`overflow = Messages.Count - MaxMessages > 0` → 锁内移除前 `overflow` 项的 `MergeKey` → `Messages.RemoveRangeBatch(overflow)`（逐条增量 Remove 通知，H-1：不再 Reset）。
7. 无筛选：统计栏展示 `MessageRateText`（速率）与 `BusLoadText`（负载率）——两者均为 VM 计算属性，-1 时显示 `--` 占位（统计未启动/不支持/未连接）。
8. `finally` 复位 `_isFlushing = 0`。

**E. 周期发送（`IsPeriodicSendChecked` setter → `StartPeriodicAsync`/`StopPeriodic`，`:479-501,1867-1940`）**
> **入口**：用户勾/取消"Periodic Send"复选框（TwoWay）→ 进 `IsPeriodicSendChecked` setter（UI→VM）；VM 程序化置值（如 `IsBusOn` 断开置 false、启动失败回滚置 false）也进 setter，但 WPF TwoWay 绑定下 VM 改值仅推送 UI、**不回触发本 setter**，故无事件回环（Checked/Unchecked 命令已移除）。

`StartPeriodicAsync`（`:1867-1912`）：
1. `!IsBusOn` → Warn 返回 `Task.CompletedTask`（启动失败，setter 回滚置 `IsPeriodicSendChecked=false`）。
2. `IsPeriodicRunning` → 幂等短路返回 `Task.CompletedTask`（已在运行，防重复启动）。
3. `int.TryParse(SendPeriod)` 失败或 `< MinPeriodicIntervalMs`（10ms）→ Warn，重置为 10ms 且回写 `SendPeriod`（10/20ms 预设直接生效，不再改写为 100ms）。
4. 清零本轮统计（失败计数/首失败时刻/熔断标记/积压跳过计数与起点/成功计数），并 `Interlocked.Increment(ref _periodicRunId)` 生成本轮 `runId`（tick 与熔断回调均携带，供轮次校验，避免停止/重启过渡期误发或误停新一轮）。
5. 新建 `PeriodicLoopRunner(tick: _ => RunPeriodicTickAsync(runId), interval: periodMs, onTickFaulted: Warn, onLoopFaulted: Error)` 并 `Start()`。
6. `RaisePropertyChanged(nameof(IsPeriodicRunning))` + `IsSendConfigEditable` → 派生态刷新（UI 入口为 "Periodic Send" 复选框，`CanToolView.xaml:1076-1079`；当前 XAML 无按钮文案切换，`IsPeriodicRunning` 无绑定）。

`RunPeriodicTickAsync(runId)`（`:1683-1840`，后台循环线程）：
1. 轮次守卫：`_periodicRunId != runId` → 直接返回（丢弃上一轮遗留 tick）。
2. 积压保护：`_canManager.PendingSendCount > 200` → 跳过本拍（不发送、不计失败）；首次跳过记录起点，持续积压 ≥5000ms 判定发送停滞 → Error + `StopPeriodicOnUiThread`（避免"UI 显示运行中、实际一帧未发"）；跳出积压时清零起点与跳过计数。跳过提示仅在首次与每 100 次输出 Warn。
3. `await SendMessageAsync(allowTimeoutRetry: false)`：周期帧超时不重试（超时可能"帧已入硬件队列、仅等待确认超时"，重试会在同一周期发出两帧；下一拍自然重发）。
4. 成功：连续失败计数清零（从失败恢复时补 Info「周期发送已恢复」），成功计数自增，仅在首拍与每 100 拍输出一条汇总 Info（避免 10ms 拍频刷屏）。
5. 失败：连续失败计数自增；连续失败 ≥5 次**且**持续 ≥200ms 才熔断（`_periodicBreakerTripped` 保证同一轮只报一次 Error、只投递一次停止请求），`StopPeriodicOnUiThread(runId)` 切回 UI 线程置 `IsPeriodicSendChecked=false`（走 setter → `StopPeriodic`，勾选与实际运行状态一致）；应用关闭/无 Dispatcher 时就地 `runner.Stop()`，不触碰绑定属性。

`StopPeriodic`（`:1922-1940`）：
1. `_periodicRunner == null` → 幂等短路返回。
2. `_periodicRunner?.Stop()`（**非阻塞**：取消+释放 CTS，火并遗忘续体观察任务完成，不再 `Task.Wait`，避免 UI 线程死锁）→ 置 null → `Interlocked.Increment(ref _periodicRunId)` 使在途 tick 立即失效 → `RaisePropertyChanged(nameof(IsPeriodicRunning))` + `IsSendConfigEditable` → Info。

**F. 硬件切换 `SelectedDriverType` → `SafeSwitchHardwareAsync` → `SwitchHardwareAsync`（`:167-182,559-599,605-626`）**
1. setter 变更成功 → `ParseHardwareType` → 非空即 `_ = SafeSwitchHardwareAsync(...)`（fire-and-forget）→ `NotifyCommandState()` → Raise `IsTosunSelected`。
2. `SafeSwitchHardwareAsync`：取消并释放旧 `_switchHardwareCts`，新建 CTS（快速切换时上一次被取消）。
3. `SwitchHardwareAsync`：`ct.ThrowIfCancellationRequested()` → 若 `IsBusOn` 先 `DisconnectBusAsync()` 并置 `IsBusOn=false`。
4. `await _canManager.SwitchHardwareAsync(hardwareType)`（Manager 内 `AsyncExecutionGate` 与连接/断开互斥，`CanServiceManager.cs:147`）。
5. `await RefreshChannelsAsync(ct)`（后台 `GetAvailableChannels`）。
6. `Task.Run` 并行查询标准/FD 波特率 → 清空并重填 `CanBaudrates` / `CanfdBaudrates`（UI 线程续体）。
7. `TrySelectDefaultBaudrates()` 补默认选中（500K / 2M）→ Info 记录通道数。
8. `OperationCanceledException` 向上传播由 `SafeSwitchHardwareAsync` 记 Info"已取消"；其他异常记 Error（不抛给 UI）。


**H. TOSUN 映射刷新 `RefreshTosunMappingsAsync`（`:1467-1505`）**
1. `!IsTosunSelected` → Warn 返回。
2. `IsBusOn` → Warn"总线运行中无法刷新通道映射"返回（兜底守卫；命令 `CanExecute` 已禁用按钮，此处覆盖程序化调用）。连接态 server 映射视图滞后且抖动，重扫会覆盖 `_cachedChannels` 并经 `RefreshChannelsAsync` 重建列表，使显示通道/波特率/发送通道与硬件实际连接脱钩（同 `RescanChannelsOnDeviceChangeAsync` 的连接态跳过约定）。
3. `await Task.Run(() => _canManager.RefreshTosunMappings(), ct)`（后台 server 通信，`ct` 为命令级取消令牌，§3.4）。
4. `Success` → Info（映射条数）+ `await RefreshChannelsAsync(ct)`；`NotTosunDriver` → Warn；`Failed` → Error（**不级联刷新**）。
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
| `_batchTimer.Tick` → `FlushMessages` 出队 | UI 线程（`DispatcherPriority.Background`） | `:999-1004` |
| 合并去重决策 | 线程池（`Task.Run`） | 只读决策，不写已绑定模型（`:1090-1108`） |
| 模型属性写入 + 集合变更 | UI 线程（`UiDispatcher.TryBeginInvoke`，Background） | `:1111-1149` |
| `_staleCleanupTimer.Tick` → `CleanupStaleMessages` | UI 线程 | 逐条 `RemoveAt`，锁内清 `MergeKey`（`:1607-1634`） |
| `_rateTimer` 回调 | `System.Threading.Timer` 线程池 | 计算后 `TryBeginInvoke` 更新 `MessageRate`；同周期触发 `QueryBusLoadAsync` 与 `QueryErrorFrameCountAsync`（fire-and-forget，内部 `TryBeginInvoke` 更新 `BusLoad` / `ErrorFrameCount`）（`:1382-1470`） |
| 观察者回调 `OnMessageReceived` | `CanMessageSubject` 派发消费者线程 | VM 内 try/catch 隔离；仅入队，不触碰 UI（`:1026-1045`） |
| 观察者回调 `OnChannelStatusChanged` | 同上 → 立即 `TryBeginInvoke` 转 UI | `:1164-1206` |
| 硬件枚举/波特率/映射刷新 | 线程池（`Task.Run`） | `:578,795,1486` |
| 周期发送 tick | `PeriodicLoopRunner` 内部循环任务 | 调 `RunPeriodicTickAsync(runId)` → `SendMessageAsync`（`:1683-1840,1867-1912`）；熔断停止经 `Application.Current.Dispatcher.BeginInvoke` 回 UI 线程改绑定属性 |
| Manager 实际发送 | Manager 后台消费循环（并发上限 10） | `CanServiceManager.cs:572-600,36` |
| `Destroy` 中的硬件断开 | 线程池（fire-and-forget） | 避免 UI 线程同步等待死锁（`:1788-1796`） |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 说明 |
|---|---|---|
| 构造 | `CanToolViewModel(ILogService log, ICanServiceManager canManager, IHardwareDeviceMonitor? deviceMonitor = null)` | `log`/`canManager` 非空校验抛 `ArgumentNullException`（`:119-120`）；`deviceMonitor` 为可选参数（DI 注入热插拔监视器单例），非空时订阅 `DeviceChanged`（`:126-127`），`Destroy` 退订（`:1764`） |
| `DriverTypes` | `ObservableCollection<string> { get; }` | `Enum.GetNames<CanHardwareType>()` = `["KVASER","TOSUN"]` |
| `SelectedDriverType` | `string { get; set; }` | 设值触发硬件切换（异步、不阻塞 setter） |
| `CanChannels` | `ObservableCollection<CanChannelInfo> { get; }` | 显示 `ChannelName` |
| `SendChannelOptions` | `ObservableCollection<int> { get; }` | 发送通道共用 |
| `PeriodOptions` | `ObservableCollection<string> { get; }` | `10/20/100/1000`（值保持纯数字，`SendPeriod` 不含单位；下拉项与选中区经 `ItemStringFormat` 显示 `N ms`）；原 `1` 已移除（低于下限 10ms 无总线意义）；更小/非法输入由 `StartPeriodicAsync` 纠正为 10 |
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
| `ErrorFrameCount` / `ErrorFrameText` / `ErrorFrameBrush` | `long`（私有 setter）/ `string { get; }` / `SolidColorBrush { get; }` | RX 错误帧累计数：-1 未连接/不支持 → `--`；>0 红色告警（冻结画刷），否则正常蓝；由 `_rateTimer` 2 秒周期经 `QueryErrorFrameCountAsync` 刷新 |
| `SendDataRows` | `ObservableCollection<CanDataRow> { get; }` | Data 8×8 字节矩阵（每行 8 个 `CanDataCell`，`IsActive` 由 DLC 决定） |
| `IsSendPanelExpanded` | `bool` | 折叠态 |
| `SendId` / `SendDlc` / `SendData` / `SendPeriod` | `string` | 默认 `0x400` / `8` / `00 40 3F 00 00 00 00 00` / `100` |
| `SendChannel` | `int?` | 默认 `0`；无通道时置 null |
| `SendDataMaxBytes` | `int { get; }` | 由 DLC 派生，绑定 8×8 栅格的格子启用范围 |
| `IsPeriodicSendChecked` | `bool`（可写,TwoWay） | "Periodic Send"（周期发送）复选框绑定；setter 内启停周期（勾选→`StartPeriodicAsync`，取消→`StopPeriodic`；启动失败回滚未勾选） |
| `SendFrameType` / `CanSendEnabled` | `CanFrameType`/`bool` | `STD|FD`、发送可用条件 |
| `FrameTypes` / `DirectionOptions` | 枚举集合 | 下拉源 |
| `DlcOptions` | `ObservableCollection<string> { get; private set; }` | STD 9 项 / FD 16 项 |
| `IsPeriodicRunning` | `bool { get; }` | 派生自 `_periodicRunner?.IsRunning`；无 XAML 绑定，用于 Start/Stop 幂等判定与状态通知（`:542`） |
| `IsSendConfigEditable` | `bool { get; }` | `!IsPeriodicRunning`（`:828`）；发送配置（CanId/DLC/帧类型）`IsEnabled` 绑定（`CanToolView.xaml:1031,1044,1072`）——周期发送运行中锁定配置，停止后方可修改；发送数据（`SendData`）保持可编辑（运行中实时改数据是合理用法） |
| `ToggleBusCommand` / `ToggleSendPanelCommand` / `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | `ICommand { get; }` | 见 2.2（周期启停已无独立命令，由 `IsPeriodicSendChecked` setter 驱动） |
| `OnNavigatedTo` / `IsNavigationTarget` / `OnNavigatedFrom` | `INavigationAware` | 见 2.4 |
| `KeepAlive` | `bool { get; }` → `true` | `IRegionMemberLifetime` |
| `Destroy()` | `void` | `IDestructible` |

> 事件：ViewModel **不对外暴露自定义事件**，对外通知全部经 `INotifyPropertyChanged`（`BindableBase`）与集合 `CollectionChanged`。

### 4.2 依赖服务调用表（`ICanServiceManager`）

| 方法 | VM 调用点 | 用途 |
|---|---|---|
| `SwitchHardwareAsync(type, ct)` | `:572`（VM `SwitchHardwareAsync` 内，切换流程与"打开 GUI 前补切"共用）、`:716`（连接前确保） | 切换底层驱动；激活新驱动后强制其重枚举设备通道（`Task.Run` 后台调 `RefreshAvailableChannels()`），覆盖跨类型热插拔。**打开 TSMaster GUI 前的补切不再直调本方法**，改走 VM 守卫版 `SwitchHardwareAsync`（`:1440`）——直调只换服务引用并断开通道，会让 `IsBusOn` 与实际连接状态脱钩 |
| `GetAvailableChannels()` | `:795`（`Task.Run` 内） | 枚举通道（缓存读取），填充 `CanChannels`/`SendChannelOptions` |
| `RefreshAvailableChannels()` | `:894`（热插拔 `Task.Run` 内） | 强制重扫描通道：Manager 多态分派到 `ICanDeviceScanner.RescanChannels()`（Kvaser 重初始化 CANlib、TOSUN 重读 server 映射），不支持则降级普通枚举；保证不抛异常 |
| `IHardwareDeviceMonitor.DeviceChanged` | 构造函数订阅、`Destroy` 退订（`:127`/`:1764`） | WM_DEVICECHANGE 设备插拔事件 → `RescanChannelsOnDeviceChangeAsync` 重扫描；连发事件经 `_channelsRescanning` Interlocked 去重 |
| `GetBaudrates(bool isCanFd)` | `:578`（`Task.Run` 内，两次） | 填充标准/FD 波特率列表 |
| `ConnectChannelDetailedAsync(config)` | `:730` | 连接 + 启动接收（结构化结果） |
| `GetConnectedChannel()` | `:768`（断开）、`:1785`（Destroy） | 取当前通道号 |
| `DisconnectChannelAsync(ch)` | `:770`、`:1186`（Faulted 后）、`:1793`（Destroy） | 断开通道 |
| `SendAsync(message)` | `:1626` | 入队发送（返回 true 仅表示入队/队列完成信号，非硬件确认）；周期发送传 `AllowTimeoutRetry=false` |
| `PendingSendCount` | `RunPeriodicTickAsync`（`:1694`） | 发送队列积压帧数（>200 时跳过本拍周期发送，持续 ≥5s 判停滞并停止） |
| `AttachObserver(observer)` | `:996` | 注册报文/状态观察者（仅 Manager 层） |
| `DetachObserver(observer)` | `:1018` | 注销观察者 |
| `IsTosunMappingLoaded()` | `:720` | TOSUN 连接前校验 |
| `OpenTosunGuiAsync()` | `:1443` | 打开 TSMaster GUI |
| `RefreshTosunMappings()` | `:1486`（`Task.Run` 内） | 读回 server 真实映射（结构化结果） |
| `CurrentHardwareType` | `:1435` | 判断是否需要先切换硬件 |
| `GetBusLoadAsync` / `GetErrorFrameCountAsync` | `QueryBusLoadAsync` / `QueryErrorFrameCountAsync`（`_rateTimer` 2 秒周期，`:1382-1470`） | 总线负载率与 RX 错误帧计数（-1 表示不支持/未连接） |
| `GetConnectionSnapshot` / `ConnectChannelAsync` / `IsAvailable` | **未调用** | 本页未使用（UDS 页使用快照） |

### 4.3 消息与数据契约

**`CanMessage`（服务层不可变模型，`CanMessage.cs:9-64`）**

| 字段 | 类型 | 约束/说明 |
|---|---|---|
| `TimestampUs` | `long` | 微秒；VM 发送侧用 `Stopwatch` 相对基准（`:87-91`） |
| `Channel` | `int` | 构造校验 `0..31`，越界抛 `ArgumentOutOfRangeException`（`:40-41`） |
| `Id` | `uint` | 校验 `<= 0x1FFFFFFF`（`:44-45`） |
| `Data` | `byte[]` | 校验非空且 `1..64` 字节，构造内 `Clone()`（`:42-43,50`） |
| `Direction` / `FrameType` / `IsCanFd` / `BitRateSwitch` | 枚举/bool | `BitRateSwitch = isCanFd && bitRateSwitch`（`:54`） |

**`CanMessageModel`（展示模型，`CanMessageModel.cs:9-39`）**

| 属性 | DataGrid 列 | 来源（`MapToViewModel` `:1216-1244`） |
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

**`ChannelStatusInfo` 事件契约（`ChannelStatusInfo.cs:9-48`，VM 处理 `:1164-1206`）**

| 字段 | 说明 | VM 反应 |
|---|---|---|
| `ChannelNumber` | 通道号 | 日志上下文；`Faulted` 时用于断开 |
| `State` | `Disconnected/Connecting/Connected/Faulted` | `Faulted` → Error + `IsBusOn=false` + Detach + `StopRateCounter` + 后台 `DisconnectChannelAsync`；`Disconnected` 且 `IsBusOn` → `IsBusOn=false` + Detach |
| `ErrorMessage` | 故障描述 | 写入 Error 日志 |
| `Timestamp` | `DateTime.UtcNow` | 仅记录 |

---

## 5. 文件交互格式

### 5.1 无配置文件

CanToolView / CanToolViewModel **不读写任何配置或数据文件**：驱动类型、通道、波特率、FD/BRS、发送参数全部为运行时内存状态，进程退出即丢弃（`Destroy` 只清理资源，不持久化，`:1756-1826`）。因此本页无 JSON/XLSX/CSV 输入输出契约，也无导入导出用例。若后续新增持久化，须遵循 AGENTS §1.2：UTF-8 无 BOM 且显式指定 `Encoding.UTF8`。

### 5.2 页面外部状态来源

| 来源 | 载体 | 说明 |
|---|---|---|
| TOSUN 通道映射 | TSCAN/TSMaster **server 侧内存**（非本项目文件） | 用户在 TSMaster 的 Channel Mapping 窗口修改并保存后，点刷新按钮由 `TosunCanService.RefreshChannelMappingsFromServer()` 读回（`TosunCanService.cs:901`）；未加载时 `GetAvailableChannels()` 返回空列表（`:936`，`IsMappingLoaded` `:105`），下拉框保持空白且连接被拒（`CanToolViewModel.cs:720-725`） |
| 波特率列表 | **代码常量**（非文件） | Kvaser：标准 `100K/125K/250K/500K`，FD `1M/2M/4M`（`KvaserCanService.cs:818-836`）；TOSUN：标准 `100000/125000/250000/500000`，FD `1M/2M/4M`（`TosunCanService.cs:1823-1844`） |
| 通道列表 | 硬件枚举 | Kvaser 经 `canGetNumberOfChannels`+`canGetChannelData`（`KvaserCanService.cs:638-699`），库未加载返回空集合（`:640-641`）；**虚拟通道（`Virtual #0` 等驱动内置软件通道）按 `canCHANNEL_CAP_VIRTUAL` 能力位剔除**，详见 F-02 |
| 图标资源 | `pack://application:,,,/Assets/play.png`、`pause.png` | `CanToolViewModel.cs:323-327` |
| 日志文件 | `ILogService`（NLog） | 页面所有级别日志输出目的地；日志包装方法直写 `ILogService`，全级别无条件输出（历史 `ENABLE_LOG_CANTOOL` 条件编译已移除） |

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
| AC-21 | 构造成功 | 读默认 `SendData` / `SendDataRows` | `SendData == "00 40 3F 00 00 00 00 00"`（默认模板）；`SendDataRows.Count == 8`，每行 8 格，前 8 格 `IsActive == true`、其余置灰 |
| AC-22 | `SendFrameType=FD` | `SendDlc = "15"` | `SendData` 分割后 64 段（`:289-299`）；`SendDataMaxBytes == 64`；`SendDataRows` 全部 64 格 `IsActive == true` |
| AC-23 | `SendDlc="9"`，`SendFrameType=FD` | 读 `SendDataMaxBytes` | `12`（DLC 编码映射） |
| AC-24 | `IsBusOn=false` | 读 `CanSendEnabled` | `false` |
| AC-25 | `IsBusOn=true`、`SendChannel=0`、`SendDlc="8"` | 读 `CanExecute` | `true`；置 `SendDlc="0"` 后为 `false` |
| AC-27 | `IsBusOn=false` | 执行 `SendMessageAsync()` | 不调用 `SendAsync`，记录 Warn |
| AC-28 | `IsBusOn=true`、`CanfdSupported=false`、`SendFrameType=FD` | `SendMessageAsync()` | 不调用 `SendAsync`（拒发 FD 帧），记录 Warn |
| AC-29 | `IsBusOn=true`、`SendData="ZZ"`（非法） | `SendMessageAsync()` | `ParseHexData` 返回空 → 不调用 `SendAsync` |
| AC-30 | `IsBusOn=true`、`SendDlc="8"`、`SendData="11 22"` | `SendMessageAsync()` | 发送数据被补齐为 8 字节（后 6 字节 `0x00`） |
| AC-31 | `IsBusOn=true`、`SendPeriod="1"` | 勾选"Periodic Send"复选框（`IsPeriodicSendChecked` setter→`StartPeriodicAsync()`） | `SendPeriod == "100"` 且 `IsPeriodicRunning == true`（`:479-501,1507-1542`） |
| AC-32 | 承 AC-31 | `StopPeriodic()` | `IsPeriodicRunning == false`，可重复调用不抛异常 |
| AC-33 | `IsBusOn=true`、Cycle、慢速 `SendAsync`（30ms） | 连续 10 次 `StartPeriodicAsync()`+`StopPeriodic()` | 不抛异常，最终 `IsPeriodicRunning == false`（`:524-547`） |
| AC-34 | Cycle 已启动 | 再次 `StartPeriodicAsync()` | 不抛异常，`IsPeriodicRunning == true`（幂等短路，`:572-593`） |
| AC-35 | 周期发送正在运行 | 取消勾选"Periodic Send"复选框（`IsPeriodicSendChecked` setter→`StopPeriodic`） | `IsPeriodicRunning == false`（`:473-495`） |
| AC-36 | Cycle 正在运行 | `IsBusOn = false` | `IsPeriodicRunning == false`（`IsBusOn` setter 置 `IsPeriodicSendChecked=false`→setter 调 `StopPeriodic`，`:301-302`） |
| AC-37 | `IsBusOn=true`、`IsPeriodicRunning=true`、`SendPeriod="100"` | 运行中设 `SendPeriod="200"`（触发 `SendPeriod` setter→`RestartPeriodic`：`StopPeriodic`→`StartPeriodicAsync`） | 不抛异常；`IsPeriodicRunning == true`、`IsPeriodicSendChecked == true` 持续；后续 tick 按 200ms 新间隔发送（新间隔即时生效，无需取消重勾，`:455-466` `RestartPeriodic`） |
| AC-42 | 构造成功 | 反射入队同 `MergeKey` 两条 + 不同键一条后 `FlushMessages()` | `Messages.Count == 2`，同键条目 `Count == 2`，另一条 `Count == 1`（`:408-431`） |
| AC-43 | mock `GetAvailableChannels` 返回 CH0/CH1 | 在 UI 线程启动 `RefreshChannelsAsync()` | 硬件枚举线程 ID ≠ UI 线程 ID；`CanChannels.Count==2`；`SendChannelOptions` 含 `0,1`；`SelectedCanChannel != null`（`:632-658`） |
| AC-44 | TOSUN 已选，mock `RefreshTosunMappings` → `Success(2)` | `RefreshTosunMappingsAsync()` | 映射调用在后台线程；级联 `GetAvailableChannels` 至少一次；`CanChannels.Count==1`（`:661-692`） |
| AC-45 | TOSUN 已选，mock → `Failed("server 无响应")` | `RefreshTosunMappingsAsync()` | `GetAvailableChannels` 调用次数为 0（不级联）（`:695-716`） |
| AC-46 | 非 TOSUN（KVASER） | 读 `RefreshTosunMappingsCommand.CanExecute(null)` | `false`；切到 TOSUN 后变 `true`（`ObservesProperty`） |
| AC-47 | TOSUN 已选，mock `OpenTosunGuiAsync` → true | 连续两次执行 `OpenTMasterCommand`（间隔 <1s） | `OpenTosunGuiAsync` 仅调用一次（1s 消抖，`:1422-1430`） |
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
| AC-66 | 构造成功（默认 `SendData = "00 40 3F 00 00 00 00 00"`） | 读 `SendDataRows` | 8 行 × 8 格；第 0 行格子值依序 `00 40 3F 00 00 00 00 00`；`Index` 为 `row*8+col` |
| AC-67 | 构造成功 | 修改第 2 格 `Value = "AA"` | `SendData == "00 40 AA 00 00 00 00 00"`；栅格行数不变（增量回写不走全量重建） |
| AC-68 | `SendFrameType=FD`、`SendDlc="8"`、`SendData="11 22 33 44 55 66 77 88"` | `SendDlc = "15"` | 前 8 字节保留 `11 22 ... 88`，第 9~16 字节按模板补 `00 00 00 00 00 00 00 00`，其余补 `00`；总长 64 |
| AC-69 | 承 AC-68 | `SendDlc = "8"`（或 STD） | `SendData` 仅保留前 8 字节 `11 22 33 44 55 66 77 88` |
| AC-70 | 构造成功；mock `GetErrorFrameCountAsync(0)` → `5` | 反射触发 `QueryErrorFrameCountAsync(0)` | `ErrorFrameCount == 5`、`ErrorFrameText == "5"`、`ErrorFrameBrush` 为告警红 `#E53935` |
| AC-71 | mock `GetErrorFrameCountAsync` 抛异常 | 触发 `QueryErrorFrameCountAsync` | `ErrorFrameCount == -1`、`ErrorFrameText == "--"`，记录 Warn，不抛异常 |
| AC-72 | 承 AC-70 | `StopRateCounter()` | `ErrorFrameCount == -1`（统计栏回归 `--`） |

### 6.2 边界与异常场景

| 场景 | 触发方式 | 期望行为 | 依据 |
|---|---|---|---|
| 驱动不可用（DLL 缺失） | mock `ConnectChannelDetailedAsync` → `Fail("当前硬件服务不可用（驱动加载失败）...")` | 记录 Error（含 ErrorCode/堆栈）、卸载观察者、`IsBusOn` 保持 false，不抛异常到 UI | `:731-740`；`CanServiceManager.cs:230-235` |
| 通道枚举失败/抛异常 | mock `GetAvailableChannels` 抛异常 | `RefreshChannelsAsync` 捕获记 Warn，不崩溃，集合保持原值 | `:835-838` |
| Kvaser 虚拟通道（`Virtual #0`） | 外接双通道 Kvaser 设备，`canGetNumberOfChannels` 返回 4（2 物理 + 2 虚拟） | 按 `canCHANNEL_CAP_VIRTUAL` 能力位剔除 2 条虚拟通道，下拉仅剩 2 条物理通道；记 Info"已过滤"。**无法自动化**（依赖原生 API），仅可人工验证 | `KvaserCanService.cs:668-680` |
| Kvaser 能力位图查询失败 | 旧驱动不支持 `canCHANNELDATA_CHANNEL_CAP`（返回非 canOK） | **保守保留**该通道（判定为"能力未知"），不因无法判定而误杀真实通道 | `KvaserCanService.cs:673-676` |
| 硬件切换竞态 | 快速连续设置 `SelectedDriverType`（TOSUN→KVASER→TOSUN） | 上一次操作被 CTS 取消并记 Info"已取消"，最终列表与最后一次选择一致 | `:605-626` |
| 切换期间总线在运行 | `IsBusOn=true` 时改驱动 | 先 `DisconnectBusAsync()` 再切换，`IsBusOn` 置 false | `:565-570` |
| 总线运行中触发 TOSUN 工具 | `IsBusOn=true` 时点"TSMaster GUI"/"刷新映射"（或程序化调用命令） | 按钮经 `CanExecute` 禁用；命令体内 `IsBusOn` 守卫再拦一次（记 Warn 并返回），不打开映射窗口、不重读 server 映射 | `:1416-1420,1478-1482` |
| 报文队列超软上限 | 入队 >10000 条后再入队 | 丢弃最旧（`TryDequeue`）并累加 `_droppedCount`，不抛异常 | `:1055-1058` |
| UI 列表超上限 | `Messages.Count > 10000` | 批量移除溢出量（一次 Reset），同步清理 `_mergeDict` 键 | `:1134-1146` |
| Flush 重入 | 上轮后台合并未完成时定时器再触发 | `_isFlushing` 门控跳过本轮，不重复处理 | `:1066-1067` |
| 周期过短 | `SendPeriod = "1"/"0"/"abc"` | 统一纠正为 10ms 并回写属性，记 Warn | `:1885-1890` |
| 周期发送单次失败 | mock `SendAsync` 抛异常 / 返回 false | 连续失败计数自增；未达熔断条件时循环继续，`IsPeriodicRunning` 仍为 true | `:1815-1840`；`PeriodicLoopRunner.cs:165-169` |
| 周期发送持续失败 | 连续失败 ≥5 次且持续 ≥200ms（如设备拔出） | 熔断：Error 一次 + 回 UI 线程取消「Periodic Send」勾选 → setter 停循环；同一轮不重复报错 | `:1810-1840`、`StopPeriodicOnUiThread` `:1842-1866` |
| 发送队列持续积压 | `PendingSendCount > 200` 且持续 ≥5s（驱动卡死） | 判定发送停滞：Error + 自动停止；短时积压仅跳过本拍（首次及每 100 次 Warn），不计失败 | `:1690-1730` |
| 熔断时应用正在关闭 | `Application.Current == null` 或 Dispatcher 已关闭 | 就地 `runner.Stop()`，不修改绑定属性（避免关闭阶段跨线程异常） | `:1842-1866` |
| 周期循环故障退出 | tick 内不可恢复故障 | `onLoopFaulted` 记 Error（无未观察任务异常） | `:1536`；`PeriodicLoopRunner.cs:96-101` |
| 通道 Faulted | 观察者回调 `Faulted` | Error + `IsBusOn=false` + Detach + `StopRateCounter` + 后台断开硬件通道 | `:1170-1196` |
| 发送队列满（Manager 层） | 高频 `SendAsync` 超 1000 条 | 丢弃最旧并完成其信号（Warn），调用方不挂起 | `CanSendQueue.cs:24,100-116` |
| 观察者派发队列满 | 观察者消费过慢 | 丢弃新帧并 Warn，不阻塞硬件线程 | `CanMessageSubject.cs:156-162` |
| 观察者回调抛异常 | 让 `OnMessageReceived` 处理失败 | VM 内 try/catch 记 Error；Subject 侧逐条隔离，其他观察者不受影响 | `:1026-1045`；`CanMessageSubject.cs:180-195` |
| 超时清除并发 | 清除定时器与 Flush 同时运行 | 二者均在 UI 线程执行且 `_mergeDict` 操作在 `_mergeLock` 内，无撕裂 | `:1134-1146,1617-1631` |
| 无 Dispatcher（关闭中） | `Application.Current == null` | `StartStaleCleanupTimer` 直接返回；`_rateTimer` 回调跳过本轮；`UiDispatcher.TryBeginInvoke` 安全失败 | `:1580-1581,1260-1261` |
| CAN ID 越界输入 | 输入 > `0x1FFFFFFF` | `CanIdInputBehavior` 拦截并标红（`MaxValue=0x1FFFFFFF`）；VM 侧 `ParseHexId` 失败返回 0 | `CanIdInputBehavior.cs:20`；`CanMessageFormatter.cs:106-114` |
| 数据超 DLC 字节数 | 8×8 栅格中仅前 `SendDataMaxBytes` 格可编辑（其余 `IsEnabled=false`），单格 `HexByteInputBehavior MaxBytes="1"` 限制 2 个字符；DLC 缩小时超出字节被截断；发送前再 `NormalizeDataLength` 兜底 | `CanToolView.xaml:1101-1145`；`CanToolViewModel.cs:1817-1842`；`:1350-1351` |
| 错误帧计数查询失败 | 硬件不支持（`-1`）或 `GetErrorFrameCountAsync` 抛异常 | 显示 `--`，记 Warn，统计栏其余指标不受影响 | `CanToolViewModel.cs:1453-1470` |
| 批量刷新取消 | `DetachMessageObserver` 取消 `_receiveCts` 时仍有批次待调度 | 操作体入口检测到取消后直接返回（不调度 UI 写入），`finally` 仍复位 `_isFlushing`，后续批次可正常处理 | `CanToolViewModel.cs:1196-1298` |

### 6.3 可测性说明

**Mock 点（构造函数注入，2 个）**
- `ILogService`：`Mock<ILogService>(MockBehavior.Loose)`，仅需存在（VM 内所有日志调用无返回值依赖）。
- `ICanServiceManager`：`Mock<ICanServiceManager>(MockBehavior.Strict)`，需预设 `CurrentHardwareType`、`GetAvailableChannels`、`GetBaudrates(false/true)`、`SwitchHardwareAsync`、`IsTosunMappingLoaded`、`GetConnectedChannel`、`AttachObserver`、`DetachObserver`、`SendAsync`、`ConnectChannelDetailedAsync`、`RefreshTosunMappings`、`OpenTosunGuiAsync`、`GetBusLoadAsync`、`GetErrorFrameCountAsync`（既有基线见 `CanToolViewModelTests.cs:39-69`）。

**UI 线程要求**
- 必须使用 `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync` 在 UI 线程构造 VM 与操作 `Messages`（`BatchObservableCollection` 的跨线程调度取自 `Application.Current.Dispatcher`）（`CanToolViewModelTests.cs:29,39-69`）。
- 异步链（`SafeSwitchHardwareAsync`、`FlushMessages` 后台段、`Task.Run` 枚举）需轮询等待或 `await` 反射返回的 `Task`，参考 `:121-124,137-141,585-586`。

**私有成员反射入口（既有基线已用）**
`EnqueueMessage`、`FlushMessages`、`StartRateCounter`、`QueryErrorFrameCountAsync`、`RefreshDataGrid`、`AttachMessageObserver`、`StartPeriodicAsync`、`StopPeriodic`、`RefreshChannelsAsync`、`RefreshTosunMappingsAsync`，字段 `_rateTimer`、`_observer`（`CanToolViewModelTests.cs:410-413,453-466,595-629`）。注意：`RefreshChannelsAsync`/`RefreshTosunMappingsAsync` 现含可选 `CancellationToken` 参数，反射 `Invoke` 需显式传 `default(CancellationToken)`。新增用例可复用同一模式访问 `_periodicRunner`、`_messageQueue`、`_mergeDict` 等做白盒断言。

**纯函数直测（无需 mock）**
`CanMessageFormatter` 的 `FormatRawData`/`FormatTimestamp`/`FormatIdentifier`/`FormatFrameTypeDisplay`/`DlcToByteLength`/`NormalizeDataLength`/`ParseHexId`/`ParseHexData`/`GenerateDefaultData` 全部静态无副作用，可直接覆盖 AC-21~AC-23、AC-29、AC-30 的等价类（`CanMessageFormatter.cs:12-155`）。
Kvaser 侧的 `KvaserCanService.TryGetChannelCapability`（私有静态，装箱值→能力位图）同为纯函数，经反射覆盖 int/uint/未知类型与虚拟标志位判定组合（`KvaserCanServiceTests.cs:102-167`）——这是 `ProbeAvailableChannels` 虚拟通道过滤唯一可自动化的环节（原生 `canGetChannelData` 无法 mock）。

**既有测试文件**
`Allinone.Tests/ViewModels/CanToolViewModelTests.cs`（约 900 行）已覆盖：构造校验、驱动切换、默认波特率、命令可用性、DLC/帧类型联动、8×8 字节栅格（结构/单格回写/扩长补位/截短）、`OnNavigatedFrom` 双分支、`KeepAlive`/导航、`Destroy`、合并去重线程归属（P1-3）、Faulted 停计时器（P1-1）、错误帧计数查询与复位、周期发送三项（P0-2/P2-7）、硬件 IO 后台化三项（P1-15）。**未覆盖且建议补齐**：AC-13/14、AC-15~AC-17（FD/BRS 联动）、AC-27~AC-30（发送路径）、AC-47~AC-52（GUI 消抖与连接/断开全流程）、AC-54、AC-61、AC-62。
