# CanToolView 规格文档（CAN 工具页）

> 本文以代码为唯一依据，只描述实际存在的类型、属性与调用关系。凡代码中未确认的行为，均显式标注"未确认"，不做设计推测。
>
> 核对基线：`Allinone/Views/CanToolView.xaml`（1608 行）、`Allinone/ViewModels/CanToolViewModel.cs`、`Allinone/Services/Can/**`（含 `Dbc/`、`Trace/`）、`Allinone/App.xaml.cs`。
> 最后核对日期：2026-11-30（驱动连接、接收时间轴与 BusOff 恢复）。

---

## 1. 需求规格

### 1.1 视图职责

CanToolView 是 CAN 总线调试页，提供一条完整链路：选择硬件驱动与通道 → 打开总线 → 观察收发报文 →（可选）加载 DBC 解码信号 / 录制或回放 Trace → 单次或周期发送 → 查看总线统计。页面本身不持久化总线配置，DBC、录制与回放状态随页面生命周期存在。

### 1.2 用户场景

| 场景 | 操作路径 | 可观察结果 |
|---|---|---|
| 连接并观察 | 选驱动 → 选通道 → 选波特率 →（可选）CAN FD / BRS / 扩展帧 → 点 Bus 开关 | 按钮切运行态、统计行出现配置文本、配置控件锁定；DataGrid 持续追加报文并自动贴底 |
| 单次发送 | 展开右侧面板 → 填 CanId / DLC / 通道 / 帧格式 → 在 8×8 矩阵填数据 → 发送 | 报文列表出现一条 Tx 记录 |
| 周期发送 | 勾选 Periodic Send 并设定周期 | 按周期重复发送；期间 CanId、DLC、帧格式锁定，数据矩阵仍可编辑 |
| 切换硬件 / 热插拔 | 总线关闭后改驱动类型；或直接插拔 USB-CAN 设备 | 旧服务断开并注销、新服务创建、通道强制重枚举；热插拔触发重扫描并回 UI 更新通道列表 |
| TOSUN 映射维护 | 选中 TOSUN 且总线未运行时，点 Channel Mapping / 刷新按钮 | 打开 TSMaster 界面或刷新真实通道映射 |
| 加载 DBC 解码 | 报文表格右键 → Load DBC → 选择 `.dbc` 文件 | 状态显示文件名与帧数；解码值与值表文本写入 Trace/CSV 的 Signals 列（报文表格不再单列显示） |
| 录制 Trace | 报文表格右键 → Trace: Record → 选择 `.csv` / `.asc` / `.blf` / `.log`；再次点击停止 | 状态每 2 秒刷新录制帧数；停止后文件落盘，CSV 含解码列，`.log` 为 candump 兼容格式，`.asc` / `.blf` 为 Vector 兼容格式 |
| 回放 Trace（在线） | 报文表格右键 → Load Trace → 选文件 → 设置通道/ID 过滤 → 右键 Replay（可调倍速 / Loop / Pause） | 需总线已打开；按原始时间轴经 `ICanServiceManager.SendAsync` 重发；过滤在启动时生效，进度条与文本显示当前循环进度，停止或完成后显示已发送/失败帧数 |
| 离线预览 Trace | 报文表格右键 → Preview Trace（未加载时先选文件）；Stop Preview 停止并保留行，Exit Preview 恢复实时表格 | 不要求总线、绝不发送报文；按同一时间轴/倍速/循环/暂停/过滤把帧渲染到预览表格，工具栏显示「离线预览」标识；退出后实时表格数据不丢失 |
| 观察 J1939 重组 | 总线运行后被动接收 TP.CM/TP.DT；工具栏底部统计行 | 实时显示 `J1939 TP: 完成 N \| 中止 N \| 会话 N`；完成的多帧消息以 `PGN 0xXXXX` 行追加到报文表格；每条总线会话开始/结束时统计归零 |

### 1.3 功能清单

TOSUN 只有在请求的波特率与工作模式配置成功、接收回调就绪后才报告连接成功，不静默降级为经典 CAN。
Kvaser 使用 `kvSetNotifyCallback` 唤醒接收，注册不可用时回退轮询；普通帧与错误事件均将驱动默认的毫秒计数换算为进程相对微秒。
BusOff 退避只针对触发恢复的那次连接，用户断开、切换驱动或重新连接后，旧任务不会重新打开或重启通道。
报文表刷新在后台按合并键汇总，返回 UI 线程后再次核对接收令牌；已取消批次不写入行或索引，也不阻止下一批刷新。关闭切换门闩会拒绝排队者；即使同步等待超时，由门闩保护的资源仍待持有者实际退出后释放。
正常关闭主窗口时，先询问是否退出，默认取消。取消不解绑页面，也不停止当前收发。确认后解绑页面，Manager 停止接单、等待在途收发和恢复任务、逐个关闭通道，最后由应用释放驱动工厂。某通道断开失败不妨碍关闭其它通道；重试只处理未完成的步骤及通道，不会重放先前的 CTS 或硬件操作。Kvaser 只在 `canClose` 成功或返回无效句柄时释放该通道；其它错误保留原句柄和回调。强制结束进程不具有正常退出保证。
点击关闭总线或正常关闭窗口时，界面对 CAN 收尾每次最多等待 3 秒。超时显示“关闭未确认”，不会中断原生调用。再次点击检查仍在执行的同一任务；在途读取退出且句柄确认关闭后才释放资源。总线页自动更新完成状态；退出过程则可再次关窗完成退出，尚不支持撤销退出并恢复已销毁页面。
非 UI 调用方可用 `ICanServiceManager.CloseChannelAsync(channel, wait, ct)` 提交或加入显式关闭；`TimeSpan.Zero` 立即取样，`GetCloseStatus(channel)` 只查询、不启动或重试。快照含驱动、通道、连接代次、耗时和阶段；`Closed` 才是成功，`Failed` 保留异常，可再次提交重试。其余阶段表示未结束：等生命周期门闩、排空写入、驱动断开，以及 Kvaser 的原生租约排空、RX 退出和 `canClose`。取消观察不撤销已提交的关闭。退出执行逐通道物理断开时也可查询；切换硬件或开始一次新连接会使旧快照失效。
Kvaser 显式断开在全局门闩内撤销该通道发送会话，再按通道等待写入、RX 和句柄关闭。Ch0 慢关闭不阻止已运行的 Ch1 收发或独立断开；Ch0 关闭未确认时拒绝同号重连和切换驱动，退出则等待原关闭事务。仍在等待生命周期门闩、尚未开始的关闭不阻止切换，由切换前的断开流程收尾；被切换取代的关闭按已完成处理，不向调用方报告失败。TOSUN 等未声明独立关闭能力的驱动仍串行关闭。此隔离不保证厂商 DLL 内部或 USB 设备本身挂起时其它硬件调用能返回。
每个通道独立采样、退避和计算剩余尝试次数；回退重连失败后不能用 `Unknown` 判定已恢复。耗尽后 Manager 清理该通道，切换硬件前确认旧驱动已无剩余连接。
设备故障由驱动自行清理，不依赖页面在线；报文积压时允许丢监控帧，但不会因报文限额丢通道状态。Kvaser 停止接收只结束本轮 RX，TX 仍可用，可在不重连的情况下再次启动 RX。

驱动释放时先排空连接事务与在途原生调用。同步等待超时后调用方可返回，但最后一个租约退出前不会关闭句柄或卸载运行库。
TOSUN 首次取得库引用须依次完成初始化、添加应用和选择当前应用。初始化返回失败不调用 `finalize`；后两步普通失败会回滚一次，成功回滚后才允许新实例重试。若回滚抛出异常，库状态未确认，本进程不再重新初始化，需要重启应用。
TOSUN 库引用可由多个实例共享，但全局物理连接同一时刻只归一个实例；其它实例不能改写连接配置，释放空闲实例也不会断开所有者的总线。所有者可使用多个逻辑通道，最后一次物理断开未确认前不能交接。Kvaser 打开后配置失败且回滚关闭也失败时，连接结果保留原错误码，异常链同时保留连接和关闭错误，原句柄可重试关闭。
Kvaser 打开/关闭（含排队等待门闩的关闭）期间的热插拔扫描仅枚举，不重建库；断开会等待该句柄已接纳的读写结束。
TOSUN 的 USB 注销失败时保留原委托并忽略其事件；重连前重试注销，仍失败则拒绝连接。运行库发生致命异常后需重启应用，不在回调可能仍在运行时原地卸库重载。

手动/诊断发送按入队时的连接投递。断开、切换驱动或同号重连不会继承旧帧；已提交的写入返回驱动结果后才能关闭硬件。调用方取消排队中的帧会阻止提交，已提交的帧不承诺撤回。
已打开通道只接受相同配置的重复连接；改变只听模式、波特率等须先断开。TOSUN 最后一个通道断开失败时保留清理上下文并禁止新连接，不报告“总线已关闭”，可再次点击断开。

| 编号 | 功能 | 实现位置 | 说明 |
|---|---|---|---|
| F1 | 驱动类型选择 | View 工具行 ComboBox → `DriverTypes` / `SelectedDriverType` | 取值 `CanHardwareType`：`KVASER`、`TOSUN` |
| F2 | TOSUN 专属操作组 | View L678-L699 | 仅 `IsTosunSelected` 为真时可见 |
| F3 | 通道 / 波特率 / FD 波特率选择 | View L715-L745 | 数据源来自 `CanChannels`、`CanBaudrates`、`CanfdBaudrates`；`IsEnabled=IsChannelConfigEditable`（总线未运行且有通道），未检测到设备时与 Bus On 复用同一禁用样式 |
| F4 | CAN FD / BRS 开关 | View L734-L766 | 两个 `LabeledCheckBox`，可编辑性受 `IsBrsEnabled` 控制；ExtFrame 已移至发送面板（Period 下方，与右侧 Send Mode 下方的“周期运行”同行），可编辑性受 `IsExtFrameEditable` 控制 |
| F5 | 总线开关 | View L797-L857 | `ToggleBusCommand`，按钮模板按 `IsBusOn` 切换图标、前景色与文字 |
| F6 | 总线统计展示 | View L913-L949 | 单 TextBlock 六个 Run：`BusConfigText`、`BusLoadText`、`ErrorFrameText`、`BusStateText`、`ErrorCountersText`、`LastBusErrorText` |
| F7 | 报文列表 | View L986-L1134 | `Messages` + 9 个文本列 + 1 个模板列 `RawData` |
| F8 | 报文自动滚动 | `DataGridAutoScrollBehavior` | 100 ms 节流，距底部 48 px 内视为贴底 |
| F9 | 发送面板折叠 | View L1060-L1122 | `IsSendPanelExpanded`，Header 点击经 `ToggleSendPanelCommand` 切换 |
| F10 | 发送参数编辑 | View L1122-L1199 | CanId（`CanIdInputBehavior`）、DLC、通道、帧格式、周期 |
| F11 | 数据矩阵 | View L1213-L1256 | 外层按行、内层 `UniformGrid Columns=8`，单元格 `HexByteInputBehavior`（`MaxBytes=1`） |
| F12 | 发送模式与周期运行 | View 发送面板 Send Mode 行 | `SendMode` 下拉（`Single` / `Period`，枚举值显示，默认 `Period`）；周期模式下勾选“周期运行”启停，运行中仅禁用 `Single` 项 |
| F13 | 通道热插拔响应 | `IHardwareDeviceMonitor.DeviceChanged` | 触发重扫描，结果经 `UiDispatcher` 回 UI |
| F14 | TOSUN 通道映射 | `OpenTMasterCommand` / `RefreshTosunMappingsCommand` | 两个命令都要求 TOSUN 驱动且总线未运行 |
| F15 | DBC 加载 / 清除 / 解码 | 报文表格右键菜单 View L1056-L1247；`IDbcService` + `Dbc/` | 支持 `BO_`/`SG_`/`VAL_`/`SIG_VALTYPE_`，Intel/Motorola、有符号、多路复用、扩展帧 |
| F16 | Trace 录制 | 报文表格右键菜单 View L1056-L1247；`ICanTraceRecorder` + `Trace/` | 录制收发报文到 CSV / candump / Vector ASC / Vector BLF；后台单写者，帧数/丢弃数可见 |
| F17 | Trace 在线回放 | 报文表格右键菜单；回放过滤/进度行；`ICanTraceReplayService` + `Trace/BusReplayOutput` | 加载 ASC/BLF/CSV/candump 后，按时间轴倍速/循环/暂停/停止把帧经 `ICanServiceManager.SendAsync` 重发；支持按记录通道与 CAN ID 过滤，进度条展示当前循环进度 |
| F20 | Trace 离线预览 | 报文表格右键菜单；`ICanTraceReplayService` + `Trace/PreviewReplayOutput`；VM `PreviewMessages` | 与在线回放共享时间轴/倍速/循环/暂停/过滤内核，仅输出端不同：帧渲染到预览表格、不发送总线、不要求总线打开；表格切换为 `DisplayedMessages`，退出后恢复实时数据 |
| F18 | J1939 多帧解析 | `IJ1939TransportReassembler` + `J1939/`；接收链路 | 被动观察 TP.CM/TP.DT，按 BAM 或 RTS/CTS 会话重组最长 1785 字节消息；完成后以 `PGN 0xXXXX` 行追加到报文表格；普通单帧在 `DecodedSignals` 追加 `J1939 PGN=… SA=… DA=…` |
| F19 | J1939 重组状态 | View L994-L1003；`J1939StatusText` | 工具栏底部统计行展示完成 / 中止 / 进行中会话数；随批量刷新定时器（100 ms）从重组器读取，未注入重组器时显示「未启用」 |

### 1.4 非功能需求

| 维度 | 实际约束 |
|---|---|
| 报文吞吐 | 接收侧先入 `ConcurrentQueue`，再由 `DispatcherTimer` 批量刷入 `Messages`，避免逐帧触发 UI 更新 |
| UI 响应 | 命令统一经 `AsyncCommandGuard.RunAsync(..., OnCommandFailure)` 执行，异常不逃逸到 UI 线程 |
| 内存 | 同 ID 报文经 `ConcurrentDictionary` 合并计数；过期条目由 `CleanupStaleMessages` 清理 |
| 降级 | `CanServiceManager` 构造失败时降级为 `NullCanService` 单例；统计查询失败、未连接或硬件不支持时 `BusLoad` / `ErrorFrameCount` 为 `-1`，界面统一显示 `--` |
| 背压 | 发送队列有界 1000，观察者派发队列有界 4096，录制队列有界 16384；满时显式丢弃并记 Warn/计数 |
| DBC 解码 | 仅在已加载 DBC 且报文 ID 匹配时执行；数据长度不足的信号跳过，不抛异常中断接收 |
| 录制落盘 | 后台单写者格式化 + 每 256 行刷盘；CSV 使用 UTF-8（无 BOM），candump 使用 `(秒.微秒) canN id#data`；ASC/BLF 时间戳相对录制开始时刻，通道号写为 1 基 |
| 回放节流 | 在线回放与离线预览共用同一后台循环：按帧间时间差（相对首帧）`Task.Delay`，倍速缩放；暂停用 `ManualResetEventSlim` 阻塞；输出端由 `ICanTraceReplayOutput` 决定（发送总线 / 回调 UI），单帧输出失败仅计数不中断 |
| 预览内存 | 预览帧经 `ConcurrentQueue` 缓冲、100 ms 批量落入 `PreviewMessages`；不做合并，超过 10000 行裁掉最旧行 |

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
| 运行态 | `IsBusOn`、`IsNotBusOn`、`IsChannelConfigEditable`、`IsBrsEnabled`、`IsExtFrameEditable`、`IsSendConfigEditable`、`CanSendEnabled` | 派生属性，驱动 XAML 的 `IsEnabled` / `Visibility`；`IsChannelConfigEditable = !IsBusOn && CanChannels.Count > 0` |
| 统计 | `BusConfigText`、`BusLoadText`、`ErrorFrameText` | 只读；`-1` 统一显示 `--` |
| 报文 | `Messages`、`ConcurrentQueue` 待刷缓冲、`ConcurrentDictionary` 合并表 | 展示集合与内部缓冲分离 |
| 发送配置 | `SendId`、`SendDlc`、`SendChannel`、`SendFrameFormat`、`SendPeriod`、`IsPeriodicSendChecked`、`SendDataRows` | `SendDataRows` 为二维结构：行首 `Header`，单元格含 `Value` / `IsActive` |
| 面板 | `IsSendPanelExpanded` | 折叠动画与内容可见性共用 |
| DBC / Trace | `DbcStatusText`、`IsRecording`、`RecordButtonText`、`TraceStatusText` | 页面级瞬时状态；DBC 数据库由 `IDbcService` 持有，录制文件由 `ICanTraceRecorder` 持有 |
| Trace 回放 | `IsReplayPlaying`、`IsReplayPaused`、`ReplayButtonText`、`PauseReplayButtonText`、`CanPauseReplay`、`SelectedReplaySpeed`、`IsReplayLoop`、`TraceReplayStatusText`、`ReplayChannelFilterOptions`、`SelectedReplayChannelFilter`、`ReplayIdFilterText`、`CanEditReplayFilter`、`ReplayProgress`、`ReplayProgressText` | 回放文件、过滤后帧数、进度与失败数由 `ICanTraceReplayService` 持有；倍速文本在 VM 内解析为 double，ID 过滤文本解析为 `HashSet<uint>` |
| J1939 重组统计 | `J1939CompletedCount`、`J1939AbortedCount`、`J1939ActiveSessionCount`、`J1939StatusText` | 只读私设属性；每次批量刷新节拍从 `IJ1939TransportReassembler` 读取计数；总线会话开始（`AttachMessageObserver`）与结束（`DetachMessageObserver`）时 `Reset` 并刷新文本 |

### 2.3 依赖注入

`App.xaml.cs` 中 CAN 相关注册的实际顺序：

1. `TosunCanService`、`KvaserCanService` 注册为具体实现（单例）
2. `ICanServiceFactory` → `CanServiceFactory(containerProvider)`，随后 `Register<T>` 声明 `TOSUN` / `KVASER` 映射
3. `ICanServiceManager` → `CanServiceManager`
4. `IHardwareDeviceMonitor` → `WpfDeviceChangeMonitor`
5. `IDbcService` → `DbcService`（瞬时，每个页面一份）
6. `ICanTraceRecorder` → `CanTraceRecorder`（瞬时，每个页面一份）
7. `ICanTraceReplayService` → 工厂注册：构造 `CanTraceReplayService`，发送委托桥接 `ICanServiceManager.SendAsync`（瞬时，每个页面一份）
8. `IJ1939TransportReassembler` → `J1939TransportReassembler`（瞬时，每个页面一份；总线重新打开时 `Reset`）

`CanServiceManager` 默认硬件类型为 `KVASER`；构造失败时降级为 `NullCanService`（`Instance` 单例），页面仍可打开但不能收发。这是构造期降级：运行期断开连接或设备消失不会替换服务实例，只体现为 `IsAvailable` 与连接状态变化。

### 2.4 生命周期

`CanToolViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime`。

`Destroy` 的清理顺序（按代码实际顺序）：

1. 退订 `IHardwareDeviceMonitor.DeviceChanged`
2. 停止清理用 `DispatcherTimer`
3. 取消并释放硬件切换 `CancellationTokenSource`
4. 请求停止驱动层周期发送
5. 复位页面总线状态；不从页面另起断开任务，物理断开由 Manager 统一执行
6. 注销消息观察者
7. 停止 Trace 录制并刷盘（`ICanTraceRecorder.Dispose`）
8. 退订回放状态事件并停止 Trace 回放（`ICanTraceReplayService.Dispose`）
9. 停止统计定时器
10. 清空合并字典与消息列表

清理过程中多处 `try/catch` 记录日志；`ConcurrentDictionary.Clear` 的致命异常不吞掉，其余清理异常仅日志化。

### 2.5 关键设计取舍（均为代码中已存在的实现）

| 取舍 | 体现 |
|---|---|
| 门面 + 工厂 | 页面只认 `ICanServiceManager`，硬件类型切换在 Manager 内部完成，VM 不感知具体 SDK |
| 策略模式 | `NormalCanStrategy`（≤8 字节）与 `CanFdStrategy`（≤64 字节、支持 BRS）由 `HardwareServiceBase` 按 `IsCanFd` 选择 |
| 观察者模式 | 硬件 → Manager 唯一转发器 `ManagerForwarder` → Manager 层 `CanMessageSubject` → 页面；切换硬件时先 Detach 旧服务再挂新服务，避免重复通知 |
| 空对象模式 | `NullCanService.Instance`，查询返回安全默认值（`GetConnectedChannel` = -1），使无硬件环境可运行 |
| 有界队列 + TCS | `CanSendQueue` 默认策略 `DropOldest`（构造参数可改 `RejectNew`），每条入队必被完成：发送成功、被淘汰、取消、队列已释放四条路径都回填结果，杜绝调用方永久挂起 |
| DBC 容错解析 | 单行语法不合法仅跳过，不中断整个文件；只有「没有任何 BO_ 帧」才抛 `DbcFormatException` |
| 录制单写者 | `Enqueue` 只做数据复制与入队，格式化/写盘全部在后台；有界 16384，满时丢弃并计数，避免拖慢接收线程 |
| 回放发送委托注入 | `CanTraceReplayService` 不直接依赖 `ICanServiceManager`，构造函数接收发送委托，生产环境由 DI 桥接、测试可直接替换 |

---

## 3. 详细设计

### 3.1 模块清单

#### 3.1.1 视图区域

| 区域 | x:Name | 关键控件 | 行号 |
|---|---|---|---|
| 资源与样式 | 无 | 27 个画刷、2 个渐变、12 个 Style | L13-L610 |
| 顶部工具区 | 无 | 内层 5 行 Grid（44 / 1 / 44 / 1 / 36） | L621-L1065 |
| ├ 工具行 | 无 | 14 列：驱动下拉、TOSUN 按钮组、通道、波特率、FD 波特率、3 个复选 | L639-L763 |
| ├ Bus 行 | 无 | Bus 开关按钮（含 32×32 图标模板）+ DBC/Trace 录制/回放工具组 + 统计 TextBlock | L768-L1004 |
| └ 回放过滤/进度行 | 无 | 通道过滤 ComboBox + ID 过滤 TextBox + 进度 ProgressBar + 进度文本 | L1006-L1063 |
| 主内容区 | 无 | 2 列（`*` / 280） | L1012-L1018 |
| ├ 报文表格 | 无 | DataGrid，圆角裁剪 6,0,0,6，不含 DBC 信号列（解码仅用于 Trace/CSV） | L1020-L1188 |
| └ 右侧面板 | 无 | ScrollViewer + 发送面板，裁剪 0,6,6,0 | L1191-L1412 |

整页无 `x:Name`；命名控件仅出现在 `ControlTemplate` 内部（`BtnBorder`、`AccentLine`、`MainToggleButton`、`Arrow`、`ThumbBorder` 等）。

#### 3.1.2 ViewModel 职责分组

| 分组 | 方法 |
|---|---|
| 连接管理 | `ToggleBusAsync`、`DisconnectBusAsync`、`SwitchHardwareAsync`、`SafeSwitchHardwareAsync`、`BuildChannelConfig` |
| 通道/设备 | `RefreshChannelsAsync`、`RescanChannelsOnDeviceChangeAsync`、`ApplyScannedChannels`、`OnHardwareDeviceChanged` |
| 发送 | `SendMessageAsync`、`StartPeriodicAsync`、`StopPeriodic`、`RestartPeriodic`、`RunPeriodicTickAsync`、`BuildTxFrame` |
| 接收/显示 | `AttachMessageObserver`、`OnMessageReceived`、`EnqueueMessage`、`FlushMessages`、`MapToViewModel` |
| 统计/清理 | `StartStatisticsTimer`、`QueryBusLoadAsync`、`QueryErrorFrameCountAsync`、`CleanupStaleMessages` |
| DBC / Trace | `LoadDbcAsync`、`ClearDbc`、`ToggleRecordingAsync`、`DecodeSignals`、`UpdateTraceStatus` |
| Trace 回放 | `LoadTraceAsync`、`ToggleReplayAsync`、`TogglePauseReplay`、`ParseReplaySpeed`、`OnReplayStopped` |
| 离线预览 | `TogglePreviewAsync`、`StopPreviewAsync`、`ExitPreviewAsync`、`EnqueuePreviewFrame`、`FlushPreviewMessages`、`StartPreviewTimer`、`StopPreviewTimer` |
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
| `IDbcService` | Abstractions | DBC 加载/清除/解码契约 |
| `ICanTraceRecorder` | Abstractions | Trace 录制契约（Start/Enqueue/StopAsync） |
| `ICanTraceReplayService` | Abstractions | Trace 回放契约（Load/Start/Pause/Resume/StopAsync；`Start(options, output)` 支持输出端分叉） |
| `ICanTraceReplayOutput` | Abstractions | 回放输出端契约：逐帧 `EmitAsync(frame, channelOverride, ct)` |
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
| `DbcParser` / `DbcDatabase` / `DbcFrame` / `DbcSignal` / `DecodedSignal` | Dbc | DBC 文本解析、帧查找与信号解码（纯内存、无 UI 依赖） |
| `DbcService` | Dbc | `IDbcService` 默认实现：文件读取、数据库替换、单帧解码 |
| `CanTraceRecorder` | Trace | 有界 Channel + 后台单写者，CSV/candump/ASC/BLF 格式化与刷盘 |
| `CanTraceFrame` | Trace | 录制与回放共用的帧模型（Unix 微秒 + 通道/ID/方向/数据） |
| `CanTraceFormatDetector` / `CanTraceStatistics` / `CanTraceReplayOptions` | Trace | 扩展名推断格式、录制统计快照、回放参数 |
| `AscTraceWriter` / `AscTraceReader` | Trace | Vector ASC 文本写入与容错读取 |
| `BlfTraceWriter` / `BlfTraceReader` | Trace | Vector BLF 二进制写入（zlib 容器）与读取 |
| `CanTraceFileReader` | Trace | 统一 Trace 读取入口（按扩展名 + BLF 魔数分派） |
| `CanTraceReplayService` | Trace | 按帧间时间差后台回放，支持倍速/循环/暂停/停止；具体去向交给注入的输出端 |
| `BusReplayOutput` | Trace | 在线回放输出：帧映射为 `CanMessage` 后发送总线 |
| `PreviewReplayOutput` | Trace | 离线预览输出：不发送，只把帧回调给 VM 渲染 |
| `CanTraceFrameMapper` | Trace | Trace 帧 → `CanMessage` 的唯一映射入口（通道钳制 0..31） |
| `J1939Identifier` | J1939 | 29 位 ID → 优先级/PF/PS/SA、PGN、目标地址、TP.CM/TP.DT 识别 |
| `J1939Message` | J1939 | 重组完成的多帧消息（PGN/SA/DA/BAM/完整负载） |
| `J1939TransportReassembler` | J1939 | BAM 与 RTS/CTS 会话重组，序号连续性、2.5 秒超时与中止处理 |
| `J1939TransportSession` | J1939 | 单个 TP 会话的接收状态（内部类型） |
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

硬件回调 → `ManagerForwarder` → `CanMessageSubject.NotifyMessageReceived`（有界 4096，每批 64 条）→ VM `OnMessageReceived` → `DecodeSignals`（未加载 DBC 时零分配返回空串）→ `ICanTraceRecorder.Enqueue`（未录制时为空操作）→ `EnqueueMessage` 入 `ConcurrentQueue` 并按 ID 更新 `ConcurrentDictionary` 计数 → `DispatcherTimer` 触发 `FlushMessages` → `MapToViewModel` → 写入 `Messages`。DataGrid 的 `DataGridAutoScrollBehavior` 负责贴底。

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

**H. DBC 加载与解码**

`LoadDbcCommand` → `LoadDbcAsync`：`OpenFileDialog` 选文件 → `Task.Run(IDbcService.Load)`（严格 UTF-8 → GB18030 → Latin-1 回退）→ 成功后 `DbcStatusText = "DBC: 文件名 (N 帧)"`；格式错误抛 `DbcFormatException`，状态置「格式无效」，不影响其余功能。接收路径 `DecodeSignals` 仅当 `Database != null` 时执行 `DbcService.Decode`，把 `DecodedSignal.ToDisplayString()` 以 `; ` 拼接写入 `CanMessageModel.DecodedSignals`。

**I. Trace 录制**

`ToggleRecordingCommand` → `ToggleRecordingAsync`：未录制时弹出 `SaveFileDialog`，按扩展名 `CanTraceFormatDetector.FromPath` 选 CSV / ASC / BLF / candump → `ICanTraceRecorder.Start` → `IsRecording=true`；再次触发时 `StopAsync` 等待后台写者排空并刷盘，状态显示保存帧数/写入异常。`OnMessageReceived` 在合并进 UI 前调用 `Enqueue`（复制数据段，非阻塞）；队列满计入 `DroppedCount`。

`Destroy` 调用 `ICanTraceRecorder.Dispose`，内部 `StopAsync().GetAwaiter().GetResult()` 尽力刷盘。

**J. Trace 回放**

`LoadTraceCommand` → `LoadTraceAsync`：`OpenFileDialog` 选 `.blf/.asc/.csv/.log` → `Task.Run(ICanTraceReplayService.Load)` → `CanTraceFileReader.Read`（BLF 魔数嗅探优先，其次扩展名；CSV/candump/ASC 文本解析）→ 状态显示文件名与帧数。

`ToggleReplayCommand` → `ToggleReplayAsync`：未加载则先走加载流程；总线未打开时状态提示「请先打开总线」；已加载且总线运行则 `ICanTraceReplayService.Start(CanTraceReplayOptions)`，倍速取 `SelectedReplaySpeed`（`0.5x/1x/2x/5x` 解析为 double），循环取 `IsReplayLoop`，通道覆盖取 `GetConnectedChannel()`，通道过滤取 `SelectedReplayChannelFilter`（「全部」= null），ID 过滤取 `ReplayIdFilterText` 解析后的 `HashSet<uint>`（十六进制、逗号/空格分隔，空=不过滤）。过滤在 `Start` 时应用：`TotalFrames` 变为过滤后帧数，过滤后无帧则抛 `InvalidOperationException` 并提示不启动。后台循环按帧间时间差 `Task.Delay` 后经注入的发送委托（生产环境 `ICanServiceManager.SendAsync`）重发；再次触发时 `StopAsync` 取消并等待循环退出。`TogglePauseReplayCommand` 调 `Pause/Resume`。回放线程收尾触发 `PlaybackStopped`，VM 经 `UiDispatcher.TryBeginInvoke` 刷新 `IsReplayPlaying/IsReplayPaused/TraceReplayStatusText`。进度条与文本由 `ReplayProgress` / `ReplayProgressText` 展示，取 `CurrentLoopPlayedFrames / TotalFrames`，循环回放时每轮从 0 重新计数；回放期间 `CanEditReplayFilter` 为 false，避免修改与后台快照不一致。

**J2. Trace 离线预览（Preview Trace）**

`TogglePreviewCommand` → `TogglePreviewAsync`：不要求总线打开，也不做 `GetConnectedChannel`；未加载时先走同一加载流程。启动前清空 `PreviewMessages`，以 `PreviewReplayOutput(EnqueuePreviewFrame)` 作为输出端调用 `ICanTraceReplayService.Start(options, output)`，其余参数（倍速/循环/通道过滤/ID 过滤）与在线回放完全一致，通道覆盖固定为 null（预览保留记录通道）。`EnqueuePreviewFrame` 在回放后台线程把帧转为 `CanMessageModel`（T+ 相对时间、保留 Tx/Rx 方向、`Count=1` 不合并）并入 `_previewQueue`；`FlushPreviewMessages` 由 100 ms `DispatcherTimer` 在 UI 线程批量写入 `PreviewMessages`，超过 10000 行裁掉最旧行。预览不写 Trace、不进 `OnMessageReceived`、不做 J1939 重组，也绝不调用 `SendAsync`。`IsPreviewMode` 使 `DisplayedMessages` 指向 `PreviewMessages`；`StopPreviewAsync` 停止并保留已渲染行，`ExitPreviewAsync` 切回实时 `Messages` 且实时数据不丢失。在线回放与预览互斥：预览模式下 `ToggleReplayAsync` 直接提示「请先退出离线预览」，在线回放进行中拒绝启动预览。

**K. J1939 多帧重组**

`OnMessageReceived` 对每帧调用 `IJ1939TransportReassembler.TryProcess`（仅 29 位扩展帧、PF=0xEC/0xEB 进入锁内处理）：

- TP.CM（0xEC）：控制字节 `0x20` BAM 或 `0x10` RTS 建立会话，记录声明长度、包数、被传输 PGN；`0x11/0x13` 刷新会话活跃时间；`0xFF` 中止。
- TP.DT（0xEB）：按（通道、源地址、目标地址）找会话，校验序号连续后把最多 7 字节写入缓冲区；序号跳变直接丢弃整条消息。
- 达到声明长度后生成 `J1939Message`（PGN/SA/DA/BAM 标志/完整负载）；会话 2.5 秒无新帧即超时丢弃。
- VM 把完成消息映射为表格行：`Identifier = "PGN 0xXXXX"`、`FrameFormatDisplay = "J1939"`、`Length = 负载字节数`、`RawData = 完整十六进制`、`DecodedSignals = "SA=… DA=… BAM/RTS-CTS"`，`MergeKey` 按 PGN/SA/DA/方向合并。原始 TP 帧仍照常显示与录制。
- 普通 J1939 单帧（非 TP.CM/TP.DT）经 `J1939FrameAnnotator.AppendAnnotation` 在 `DecodedSignals` 追加 `J1939 PGN=0xXXXX SA=0xXX DA=0xXX`；已有 DBC 解码文本时以 `" | "` 连接，该文本同时写入 Trace 的 Signals 列。
- 重组统计（`CompletedCount` / `AbortedCount` / `ActiveSessionCount`）由批量刷新定时器每 100 ms 调用 `RefreshJ1939Statistics` 读取并格式化为 `J1939 TP: 完成 N | 中止 N | 会话 N`，队列为空时也刷新以反映会话超时；`AttachMessageObserver` 与 `DetachMessageObserver` 均调用 `Reset`，因此统计按总线会话独立。

**L. DBC / Trace 操作入口（右键菜单）**

DBC 与 Trace 按钮已从工具行移除，统一收进报文表格 `DataGrid.ContextMenu`：

- ContextMenu 不在可视树内，经 `DataContext="{Binding PlacementTarget.DataContext, RelativeSource={RelativeSource Self}}"` 桥接 VM。
- 视觉复用 `Styles/ContextMenuStyles.xaml`：`DataContextMenuStyle`（白底圆角浮层 + 投影）、`DataContextMenuItemStyle`（左侧 26px 图标底片 + 文案）、`DataContextMenuSeparatorStyle`。
- 图标使用 Segoe MDL2 字形，随状态切换：录制中 Record→Stop、回放中 Play→Stop、暂停中 Pause→Play、Loop 勾选 Repeat→CheckMark。
- 菜单项：Load/Clear DBC、`Trace: Record/Stop Record`、Load Trace、Replay/Stop Replay、Pause/Resume（`IsEnabled=CanPauseReplay`）、`Replay Speed: {当前倍速}` 只读行与其下四档 `0.5x/1x/2x/5x`（`SelectReplaySpeedCommand`）、Loop Replay 复选。
- 离线预览三项：`Preview Trace`（`CanStartPreview`）、`Stop Preview`（`CanStopPreview`）、`Exit Preview`（`CanExitPreview`），分别用 View/Eye、Stop、Cancel 字形。
- 倍速采用扁平四档而非子菜单：自绘菜单项模板不含 Popup，避免为单个子菜单引入未验证的模板逻辑。
- 工具行保留 DBC / Trace / 播放状态三个 TextBlock（播放状态用 `PlaybackStatusText` 按模式显示 Replay 或 Preview），预览模式下追加「离线预览」标识；回放过滤（通道/ID）与进度条仍在独立回放行。

### 3.3 线程模型

| 线程/机制 | 用途 |
|---|---|
| UI 线程 | 视图绑定、`Messages` 集合写入（经 `FlushMessages`）、命令 Execute |
| Manager 后台消费循环 | `RunSendLoopAsync` + `ReadAllAsync` 取队列条目 |
| `SemaphoreSlim(10,10)` | 限制并发发送数 |
| 硬件接收线程 | Kvaser 每通道 `canReadWait` 轮询；TOSUN 默认原生回调（字段防 GC） |
| `CanMessageSubject` 派发任务 | 单消费者有界 Channel（4096），逐条 try-catch 隔离观察者异常 |
| `DispatcherTimer` | 报文批量刷新、预览批量刷新、过期清理、统计轮询 |
| Trace 后台写者 | 单消费者有界 Channel（16384），线格式化 + 每 256 行刷盘 |
| Trace 回放循环 | `Task.Run` 后台任务；帧间 `Task.Delay`，暂停用 `ManualResetEventSlim` 阻塞；输出端为总线发送或 UI 预览回调 |
| J1939 重组 | 在报文派发线程内同步执行；仅 TP 帧进入字典锁，完成消息经 `_messageQueue` 由批量刷新写入 UI |
| `PeriodicLoopRunner` | 周期发送的 timer/CTS/task 封装 |

线程切换点（按代码实际顺序）：

1. 硬件回调线程：只把报文交给 `ManagerForwarder`，不碰 UI。
2. 派发任务：`CanMessageSubject` 用单消费者有界 Channel 异步派发，回调（VM 的 `OnMessageReceived`）运行在派发任务线程，此处只写线程安全的 `ConcurrentQueue` 与 `ConcurrentDictionary`。
3. UI 线程（`DispatcherTimer`）：`FlushMessages` 把缓冲批量写入 `Messages`，这是报文进入 DataGrid 的唯一 UI 线程写入点。
4. UI 线程（`UiDispatcher.TryBeginInvoke`，`DispatcherPriority.Background`）：统计值（`BusLoad`、`ErrorFrameCount`）、Trace 录制帧数与热插拔后的通道列表（`ApplyScannedChannels`）通过它回写属性。
5. Trace 后台写者：只消费 Channel 并写文件，不接触 UI；`StopAsync` 在调用线程（UI）等待其完成。
6. Trace 回放循环：后台线程按时间轴发送；状态经 `PlaybackStopped` 事件 + `UiDispatcher` 回 UI，发送本身不占用 UI 线程。

### 3.4 错误处理与降级

| 场景 | 处理 |
|---|---|
| 命令执行异常 | `AsyncCommandGuard.RunAsync(..., OnCommandFailure)` 统一捕获；`OnCommandFailure` 只记 Error 日志，不弹窗、不改变状态 |
| 连接失败 | 捕获 `CanServiceException`，按 `ErrorCode` 记日志；`IsBusOn` 保持 false，统计行回落为 `--`。页面未使用 `MessageBox` 或 `IDialogService`，用户可见反馈仅限状态与日志 |
| 统计查询失败 | 记 Warn，`BusLoad` / `ErrorFrameCount` 置 `-1`，显示 `--` |
| 无硬件 | Manager 降级 `NullCanService`，连接返回 false、`GetConnectedChannel` 返回 -1 |
| 发送队列满 | `DropOldest` 弹出最旧条目并 `TrySetResult(false)` + Warn；`RejectNew` 直接拒绝 |
| 派发队列满 | 丢弃新帧并 Warn（背压显式化） |
| DBC 格式错误 | `DbcFormatException` 被 `LoadDbcAsync` 捕获，状态置「格式无效」，仅记日志，不清空已有数据库 |
| DBC 单帧解码异常 | `DecodeSignals` 捕获并记 Warn，返回空串；不影响报文接收与录制 |
| 录制队列满 | `CanTraceRecorder` 丢弃新帧并累加 `DroppedCount`；状态文本显示「（丢弃 N）」 |
| 录制写入异常 | 后台写者记录 `_lastError`，`StopAsync` 返回 `HasError=true`，VM 显示「已停止（写入异常）」并记 Error |
| Trace 加载失败 | `LoadTraceAsync` 捕获并记 Error，状态置「加载失败」；不改变已有录制/回放状态 |
| 回放单帧发送失败 | `CanTraceReplayService` 累计 `FailedFrames` 并继续后续帧；状态完成后显示「（失败 N）」 |
| 回放未开总线 | `ToggleReplayAsync` 直接提示「请先打开总线」，不启动回放 |
| 离线预览未开总线 | 预览不校验 `IsBusOn`，直接以 `PreviewReplayOutput` 启动；全程不调用 `SendAsync` |
| 在线/离线互斥 | 预览模式下启动在线回放提示「请先退出离线预览」；在线回放中启动预览提示「请先停止在线回放」 |
| 预览帧积压 | `_previewQueue` 与 `PreviewMessages` 均以 10000 为软上限，超出丢弃最旧帧/行，避免内存无限增长 |
| 回放加载进行中重播 | `ICanTraceReplayService.Load` 在回放中抛 `InvalidOperationException`，由命令守卫记录日志 |
| J1939 序号跳变/超时 | 重组器丢弃整条消息并计入 `AbortedCount`，不写入 UI；后续新会话正常建立 |
| J1939 非法声明 | 长度 ≤0、>1785 或 BAM 目标非 0xFF 时消费该帧但不建会话，避免异常内存分配 |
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
| `IsNotBusOn` | 驱动类型、Canfd 复选的 IsEnabled | 工具行 |
| `IsChannelConfigEditable` | 通道、CAN 波特率、FD 波特率的 IsEnabled（总线未运行且已枚举到通道） | 工具行 |
| `IsTosunSelected` | TOSUN 按钮组 Visibility | 工具行 |
| `CanChannels` / `SelectedCanChannel` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanBaudrates` / `SelectedCanBaudrate` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanfdBaudrates` / `SelectedCanfdBaudrate` | ComboBox.ItemsSource / SelectedItem | 工具行 |
| `CanfdSupported` | LabeledCheckBox.IsChecked | 工具行 |
| `BrsEnabled` / `IsBrsEnabled` | IsChecked / IsEnabled | 工具行 |
| `SendIsExtended` / `IsExtFrameEditable` | IsChecked / IsEnabled | 发送面板（Period 下方） |
| `IsBusOn` | 图标 Fill（MultiBinding）、状态文字（Converter）、前景色（MultiBinding） | Bus 行 |
| `CanBusRunStopIcon` | Image.Source、ImageBrush.ImageSource | Bus 行 |
| `BusConfigText` / `BusLoadText` / `ErrorFrameText` | Run.Text（OneWay） | Bus 行 |
| `DisplayedMessages` | DataGrid.ItemsSource（按 `IsPreviewMode` 指向 `Messages` 或 `PreviewMessages`） | 报文表格 |
| `PreviewMessages` | VM 预览集合（`DisplayedMessages` 的预览分支） | 报文表格 |
| `IsPreviewMode` | 工具栏「离线预览」标识 Visibility DataTrigger + `DisplayedMessages` 切换 | Bus 行 / 报文表格 |
| `PlaybackStatusText` | TextBlock.Text（OneWay，按模式显示 Replay/Preview 状态） | Bus 行 |
| `Timestamp`、`Count`、`Identifier`、`Channel`、`Direction`、`FrameFormatDisplay`、`IdFormat`、`Length`、`BrsDisplay` | 各 DataGridTextColumn.Binding | 报文表格 |
| `RawData` | 模板列 TextBlock.Text + SortMemberPath | 报文表格 |
| `DecodedSignals` | DataGridTextColumn.Binding（Header「DBC」） | 报文表格 |
| `DbcStatusText` | TextBlock.Text（OneWay） | Bus 行 |
| `RecordButtonText` | 右键菜单 MenuItem.Header（`Trace: {0}`） | 报文表格右键菜单 |
| `TraceStatusText` | TextBlock.Text（OneWay） | Bus 行 |
| `ReplayButtonText` | 右键菜单 MenuItem.Header | 报文表格右键菜单 |
| `PreviewButtonText` | 预览菜单项 Header（VM 提供，供复用） | 报文表格右键菜单 |
| `CanStartPreview` / `CanStopPreview` / `CanExitPreview` | 预览/停止/退出菜单项 IsEnabled | 报文表格右键菜单 |
| `PauseReplayButtonText` / `CanPauseReplay` | 右键菜单 MenuItem.Header / IsEnabled | 报文表格右键菜单 |
| `SelectedReplaySpeed` | 右键菜单「Replay Speed: {0}」只读行 Header | 报文表格右键菜单 |
| `ReplaySpeedOptions` | VM 内校验倍速参数（菜单固定四档 0.5x/1x/2x/5x） | 报文表格右键菜单 |
| `ReplayChannelFilterOptions` / `SelectedReplayChannelFilter` | ComboBox.ItemsSource / SelectedItem | 回放过滤行 |
| `ReplayIdFilterText` | TextBox.Text | 回放过滤行 |
| `CanEditReplayFilter` | ComboBox/TextBox.IsEnabled | 回放过滤行 |
| `ReplayProgress` | ProgressBar.Value | 回放过滤行 |
| `ReplayProgressText` | TextBlock.Text（OneWay） | 回放过滤行 |
| `IsReplayLoop` | 右键菜单 MenuItem.IsChecked（图标随勾选在 Repeat/CheckMark 间切换） | 报文表格右键菜单 |
| `TraceReplayStatusText` | VM 在线回放状态（工具栏经 `PlaybackStatusText` 间接展示） | Bus 行 |
| `J1939StatusText` | TextBlock.Text（OneWay） | J1939 统计行 |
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
| `LoadDbcCommand` | 报文表格右键菜单 Load DBC… | 始终可执行（服务未注册时记 Warn） | 异步选择并解析 DBC，更新 `DbcStatusText` |
| `ClearDbcCommand` | 报文表格右键菜单 Clear DBC | 始终可执行 | 同步清除数据库，状态置「未加载」 |
| `ToggleRecordingCommand` | 报文表格右键菜单 Trace: Record / Stop Record | 始终可执行（服务未注册时记 Warn） | 未录制时选文件并启动；录制中停止并刷盘 |
| `LoadTraceCommand` | 报文表格右键菜单 Load Trace… | 始终可执行（服务未注册时记 Warn） | 异步选择并加载 ASC/BLF/CSV/candump |
| `ToggleReplayCommand` | 报文表格右键菜单 Replay / Stop Replay | 始终可执行（服务未注册时记 Warn） | 未回放时校验总线、解析过滤条件并启动；回放中停止 |
| `TogglePauseReplayCommand` | 报文表格右键菜单 Pause / Resume | `CanPauseReplay`（回放中） | 同步暂停/继续回放 |
| `SelectReplaySpeedCommand` | 报文表格右键菜单倍速子项 | 始终可执行 | 参数为 `0.5x`/`1x`/`2x`/`5x`，合法值写入 `SelectedReplaySpeed` |
| `TogglePreviewCommand` | 报文表格右键菜单 Preview Trace | `CanStartPreview`（非在线回放、非预览播放） | 未加载先选文件；以 `PreviewReplayOutput` 启动预览，切换表格到 `PreviewMessages` |
| `StopPreviewCommand` | 报文表格右键菜单 Stop Preview | `CanStopPreview`（预览播放中） | 停止预览并保留已渲染行 |
| `ExitPreviewCommand` | 报文表格右键菜单 Exit Preview | `CanExitPreview`（预览模式） | 播放中先停止，再切回实时 `Messages` |

页面内仅 `SelectReplaySpeedCommand` 使用 `CommandParameter`（倍速字符串），其余命令无参数。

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

- 页面自身不读写任何配置文件；运行期仅按用户显式操作读取 `.dbc`、写入/读取 Trace 文件（`.csv` / `.log` / `.asc` / `.blf`），路径由文件对话框决定，不做持久化。
- Trace 录制格式：
  - CSV：首行表头 `Timestamp,Channel,Id,Extended,Format,BRS,Direction,Dlc,Data,Signals`，时间戳 UTC `yyyy-MM-dd HH:mm:ss.ffffff`。
  - candump：`(秒.微秒) canN id#data`；FD 为 `id##<flags><data>`（flags bit0=BRS）。
  - ASC：Vector 文本头 + `时间 [CANFD] 通道 方向 ID [BRS] d/r DLC 数据`；通道 1 基，时间相对录制开始。
  - BLF：144 字节 `LOGG` 文件头 + `LOG_CONTAINER`（zlib）对象；对象时间戳 10µs、相对文件头起始时刻。`CAN_FD_MESSAGE` 使用 Vector `sCanFdMessage` 84 字节布局（20 字节头含 5 字节填充 + 64 字节数据，数据区偏移 20，与 python-can `CAN_FD_MSG_STRUCT` 一致）；对象 `objectSize` 不含对齐填充，填充字节数 = `objectSize % 4`，与 python-can 写入器一致；读取时容忍对象间不固定的填充/尾部扩展，通过向后搜索 `LOBJ` 重新同步。
- 互操作验证：读取端已用 4 个 TSMaster 自带 BLF（经典 `CAN_MESSAGE2` 与 FD）交叉核对帧数与 FD 数据；写入端已用 TSMaster 自带 Python + python-can 3.3.4 和 TSMaster TSLib `tslog_blf_read_*` 回读，5 帧样本（经典/扩展/FD 12B/FD 64B/远程）的通道、ID、方向、EDL/BRS、数据与 0/10/20/30/40ms 时间戳全部一致。
- 回放读取：优先嗅探 BLF `LOGG` 魔数，其余按扩展名（`.asc` / `.csv` / `.log|.txt|.candump`）分派；读取后统一转为 `CanTraceFrame`。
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
| A18 | 未检测到设备的下拉框样式 | `CanChannels` 为空时通道/波特率/FD 波特率下拉框 `IsEnabled=false`，呈现与 Bus On 后相同的灰底/灰边/灰箭头；插回设备重扫后恢复蓝色可编辑态 |
| A2 | Bus On 后配置控件全部禁用 | 驱动/通道/波特率/FD 波特率/Canfd 复选 `IsEnabled=false` |
| A3 | Bus On 且通道已连接后统计行显示配置文本 | `BusConfigText` 非空；负载与错误帧非 `--`。未连接、库不可用或查询失败时为 `--` |
| A4 | 单次发送后列表出现 Tx 记录 | `Messages` 新增一条 `Direction=Tx` |
| A5 | 周期发送期间 DLC / 帧格式被锁定 | `IsSendConfigEditable=false` |
| A6 | 无硬件时页面可打开且不抛异常 | Bus 开关可点，连接失败有提示，`BusLoadText` 为 `--` |
| A7 | 发送队列满时不挂起 | 被淘汰（`DropOldest`）或拒绝（`RejectNew`）的条目 TCS 立即完成 false，调用方不会永久等待；日志出现 Warn |
| A8 | 切换驱动后无重复报文 | 同一帧只出现一次（转发观察者已切换） |
| A9 | 关闭页面后无残留订阅 | `Destroy` 后设备事件与消息观察者均已注销 |
| A10 | TOSUN 命令可见性 | 非 TOSUN 驱动时按钮组不可见；总线运行时两个命令不可用 |
| A11 | 加载 DBC 后 DBC 列有值 | `DbcStatusText` 含帧数；匹配 ID 的行 `DecodedSignals` 非空，且值表文本优先于数值 |
| A12 | 录制停止后文件完整 | CSV 首行为表头、帧数等于 `RecordedCount`；candump 行匹配 `(秒.微秒) canN id#data`；ASC/BLF 可被 `CanTraceFileReader` 读回相同帧数与 ID |
| A13 | DBC 格式错误可恢复 | 加载非法文件后状态为「格式无效」，总线收发与录制不受影响 |
| A14 | Trace 回放按时间轴发送 | 加载文件后启动回放，`PlayedFrames` 递增至 `TotalFrames`，发送顺序与文件一致；发送失败仅累计 `FailedFrames` |
| A17 | 回放过滤与进度 | 设置通道/ID 过滤后启动，`TotalFrames` 为过滤后数量且只发送匹配帧；进度条与文本随 `CurrentLoopPlayedFrames` 推进，循环时归零；过滤后无帧时提示且不启动 |
| A15 | J1939 多帧重组正确 | BAM/RTS-CTS 多包消息完成后出现 `PGN 0xXXXX` 行，负载长度与声明一致；序号跳变或超时不产生该行；底部统计行「完成」递增、「中止」在异常时递增 |
| A16 | J1939 重组状态刷新 | 总线开启后 `J1939StatusText` 显示「完成 0 \| 中止 0 \| 会话 0」；收到未完成 TP.CM 后「会话」递增；总线停止后统计归零；未注入重组器时显示「J1939 TP: 未启用」 |
| A17 | DBC / Trace 右键菜单 | 报文表格右键出现白底圆角菜单：Load/Clear DBC、Trace 录制、Load Trace、Replay/Pause、倍速只读行与四档、Loop、Preview/Stop Preview/Exit Preview 均带图标；工具行不再显示这些按钮；点击倍速档位后 `SelectedReplaySpeed` 与只读行 Header 同步；录制/回放/暂停/Loop 图标随状态切换 |
| A19 | 离线预览无需总线 | 总线未打开时点击 Preview Trace，`IsPreviewMode=true` 且帧持续渲染，不出现「请先打开总线」提示 |
| A20 | 离线预览不发送总线 | 预览全程 `ICanServiceManager.SendAsync` 调用次数为 0，`FailedFrames` 为 0 |
| A21 | 预览顺序与方向 | `PreviewMessages` 顺序与文件一致，`Identifier/Channel/Direction/Timestamp(T+)` 保留记录值，`Count` 恒为 1 |
| A22 | 预览倍速/循环/暂停 | 切换倍速、Loop、Pause/Resume 后预览节奏随之变化，暂停时不再新增行，进度条按 `CurrentLoopPlayedFrames` 推进 |
| A23 | 预览过滤 | 设置通道/ID 过滤后启动，`TotalFrames` 为过滤后数量，表格只出现匹配帧 |
| A24 | 在线/离线互斥 | 预览模式下启动在线回放提示「请先退出离线预览」；在线回放中启动预览提示「请先停止在线回放」 |
| A25 | 停止/退出预览 | Stop Preview 保留已渲染行并停留预览视图；Exit Preview 恢复实时 `Messages`，预览期间实时数据不丢失，工具栏标识消失 |
| A26 | 预览超限裁剪 | 预览帧超过 10000 时只保留最新 10000 行（裁掉最旧行），无异常与卡顿 |
| A16 | J1939 单帧 PGN 标注 | 普通 29 位 J1939 报文在 DBC 列显示 `J1939 PGN=… SA=… DA=…`；TP.CM/TP.DT 不追加该标注；非 J1939 帧不受影响 |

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
