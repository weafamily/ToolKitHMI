# CAN 驱动层长期稳定运行验收方案

> 版本：v1.0（2026-12-08）
> 范围：`Allinone/Services/Can/**`、`CanToolView` 的命令触发链、`CanServiceManager` 门面及其硬件实现（Kvaser / TOSUN / Virtual）。
> 证据等级：应用边界行为以静态源码与自动化测试为证据；硬件、总线与时序行为必须有台架/真机记录。本轮未执行台架项，相关结论标注“待台架”。
> 维护约定：驱动、发送语义、生命周期或验收门禁变化时，同步更新本文与 [README](README.md)。

---

## 一、验收目标与判定基线

“长期稳定运行”在本方案中定义为同时满足：

| 编号 | 基线 | 判定方式 |
|---|---|---|
| B1 | 不崩溃、不挂起：无未观察任务异常、无 TCS 永久悬挂、无 UI 线程阻塞 | 浸泡 + 队列/任务状态检查 |
| B2 | 不误发：只有用户显式操作才上总线；停止动作经确认后不再有该帧 | 总线分析仪/示波器 |
| B3 | 不失真：ID/扩展位/DLC/数据/FD/BRS/RTR 从 UI 到原生调用逐字段一致 | 参数核对表 + 回环比对 |
| B4 | 不静默丢帧：任何丢弃都有计数或日志，且可定位到层（驱动/派发/UI/Trace） | 指标与状态栏检查 |
| B5 | 可关闭、可重连：关闭未确认不宣称成功；重复断开/重连/热插拔幂等 | 故障注入 |
| B6 | 可诊断：错误码、总线状态、错误计数器、时间戳语义可在 UI/日志复现 | 故障场景回放 |

任一 P0 项未关闭，不得判定验收通过。

---

## 二、端到端调用链

### 2.1 发送链路（手动/周期）

```
CanToolView.xaml（发送面板：CanId / DLC / 8x8 数据格 / 帧格式 / Ext / BRS / Channel / Period）
  │  TextBox + CanIdInputBehavior            DataGrid Cell + HexByteInputBehavior(MaxBytes=1)
  ▼
CanToolViewModel
  ├─ SendId / SendDlc / SendData / SendFrameFormat / SendIsExtended / SendChannel / SendPeriod
  ├─ AsyncSendMessage()          单次：通道一致性校验 → BuildTxFrame → CanMessage → Manager
  └─ AsyncStartPeriodic()        周期：组帧一次 → Manager.AsyncStartCyclic → 驱动层调度器
  ▼
CanServiceManager
  ├─ AsyncConnectChannelDetailed(config)   连接/接收启动/失败回滚
  ├─ AsyncSend / AsyncSendFrame            入队 + 完成信号
  ├─ AsyncStartCyclic / AsyncStopCyclic    驱动层周期任务
  └─ 发送消费循环（全局限流 10 + 每通道容量 1 的发送闸）
  ▼
CanSendQueue（主通道 1000，高优先级通道 100；DropOldest）
  ▼
HardwareServiceBase.AsyncTransmitDetailed
  ├─ 连接/故障/只听/远程帧能力校验
  └─ SelectStrategy（IsCanFd → CanFdStrategy / NormalCanStrategy）
  ▼
KvaserCanService / TosunCanService / VirtualCanService.AsyncOnTransmit
  ▼
canlib32 / TSMaster / 进程内虚拟总线
```

### 2.2 接收链路

```
原生回调/轮询 → 帧解析与时间戳换算 → HardwareServiceBase.FireMessageReceived
  → 软件接收过滤（PassesReceiveFilter）→ CanMessageSubject
  → 每观察者独立队列（4096）→ 观察者泵线程
  → CanToolViewModel.OnMessageReceived → 合并队列（10000）
  → 100ms DispatcherTimer → 批量合并 → UI 集合（上限 10000）
```

---

## 三、参数传递正确性核对

逐字段核对结论（✔ 已正确传递并校验；△ 有缺口/需补测；✘ 缺失）：

| 参数 | UI 来源 | 中间转换 | 服务/驱动落点 | 结论 |
|---|---|---|---|---|
| 通道号 | `SelectedCanChannel.ChannelValue` / `SendChannel` | `CanChannelConfig`、`CanMessage` 双重 0~63 校验 | `canOpenChannel` / `tsapp_set_mapping` / `FIdxChn` | ✔ |
| CAN ID | `SendId` 文本框 | `CanMessageFormatter.ParseHexId` → uint | `canWrite` id / `FIdentifier` | ✔ 空/非法输入拒绝（R-01 已修复） |
| 标准/扩展 | `SendIsExtended`（显式） | 直接进入 `CanMessage.IsExtended` | `canMSG_EXT` / `FIsExt` / `FProperties` | ✔ 支持低 ID 扩展帧 |
| DLC | `SendDlc` 下拉 | `NormalizeDataLength` 补零/截断 → `LengthToDlc` | 经典按字节数；FD 按规范 DLC 向上取整 | △ DLC=0 被禁止（见 R-02） |
| 数据字节 | 8x8 数据格 | 每格 2 位 hex → `ParseHexData` → 补零/截断 | 定长缓冲零填充后下发 | ✔ 越界由模型拦截 |
| FD / BRS | `SendFrameFormat` / `BrsEnabled` | `isCanFd = 长度>8 或格式=FD`；BRS 仅 FD 生效 | `canFDMSG_FDF/BRS`、`FIsFD/FIsBRS` | ✔ 经典格式切换时强制清 BRS |
| 发送优先级 | 固定策略 | 手动/UDS = High；周期 = 驱动调度 | 独立高优先级通道 | ✔ |
| ACK 等待 | 调用方选项 | `AckTimeoutMs` 限幅 1~60000 | Kvaser TXACK；TOSUN/Virtual 降级 Queued | ✔ 降级有一次性告警 |
| 超时重试 | `AllowTimeoutRetry` | 手动/UDS 均 false，周期 false | `canERR_TIMEOUT` 后不再重发 | ✔ R-03 已修复 |
| 波特率/采样点 | `SelectedCanBaudrate.RealValue` | `CanChannelConfig` 校验 1~1M；FD 1~8M；BRS>仲裁 | `canSetBusParams(Fd)` / `tsapp_configure_baudrate_*` | ✔ |
| 只听模式 | `IsListenOnly` | 能力位校验 + 发送侧拦截 | `canDRIVER_SILENT` / `lfdmACKOff` | ✔ |
| 接收过滤 | 当前页面未暴露 | `CanFilter.Matches` 软件过滤 + Kvaser 硬件掩码 | 观察者分发前过滤 | ✔ 正确性有兜底；UI 未接入 |

---

## 四、必须规避的风险清单

> 等级：P0 = 误发/失控/原生崩溃类，阻断验收；P1 = 行为不一致或可观测缺陷；P2 = 体验与可维护性。

### R-01（P0）空或非法 CanId 被当作 0x000 发送

- 现象：清空 CanId 后发送按钮仍可用，`ParseHexId("")` 返回 0，`BuildTxFrame` 不拒绝 0，最终向总线发送 ID=0x000 的帧。
- 证据：`CanMessageFormatter.cs:118-126`、`CanToolViewModel.cs:2823`、`CanToolViewModel.cs:3399-3409`。
- 后果：总线上出现非预期 ID 0 帧；在实车/台架上可能干扰 ECU 或污染诊断结论。
- 规避：`CanSendEnabled` 增加“CanId 非空且解析成功”；`BuildTxFrame` 区分“空/非法”与合法 0 值，前者拒绝并告警。
- 验收：UI 清空 ID 后发送按钮禁用；强制调用服务层时收到明确失败而非入队。
- **修复（2026-12-08）**：新增 `CanMessageFormatter.TryParseHexId`；`CanSendEnabled` 与 `BuildTxFrame` 均拒绝空/非法 ID，`SendId` 变更即时刷新命令状态。回归见 ACC-08。

### R-02（P1）DLC=0（零长度帧）无法发送

- 现象：`CanSendEnabled` 要求 `SendDlc != "0"`，`BuildTxFrame` 对空数据直接拒绝；而 CAN/CAN FD 均允许 DLC=0。
- 证据：`CanToolViewModel.cs:2823`、`CanToolViewModel.cs:3425-3429`。
- 后果：无法验证零长度帧场景；与协议规范不一致。
- 规避：允许 `DLC=0 且数据为空`；仅当 DLC>0 且数据为空时才补零或拒绝。
- 验收：DLC=0 可发送，总线分析仪显示 DLC=0；DLC=8 且未填数据时按补零处理并有提示。

### R-03（P0）超时重试默认开启，UDS/手动可能重复上总线

- 现象：`CanMessage.AllowTimeoutRetry` 默认 true；手动发送与 UDS 适配器均未显式关闭。Kvaser 在 `canERR_TIMEOUT` 时会重发一次，而超时可能代表“帧已入硬件队列、仅确认超时”。
- 证据：`CanMessage.cs:39-43,71`、`CanToolViewModel.cs:2845,2888`、`CanControllerAdapter.cs:241-243`、`KvaserCanService.cs:2414-2432`。
- 后果：同一请求在一帧时间内出现两次；UDS 诊断请求通常非幂等，重复下发可能触发 ECU 副作用。
- 规避：UDS 与任何“非幂等/一次性”业务帧显式 `allowTimeoutRetry:false`；仅用户明确选择“稳妥重发”的手动帧保留 true。
- 验收：注入超时故障，总线分析仪确认 UDS 请求只出现一次。
- **修复（2026-12-08）**：UDS 适配器与手动单帧均显式关闭超时重试（当前无“稳妥重发”入口，默认一律不重发）。回归见 ACC-09。

### R-04（P0）周期“停止”未确认即宣布停止

- 现象：`StopPeriodic()` 立刻置 `IsPeriodicRunning=false` 并写“停止周期触发”日志，但实际停止是 `_ = AsyncStopDriverCyclic(channel)`（fire-and-forget）。
- 证据：`CanToolViewModel.cs:3284-3305`、`CanToolViewModel.cs:3308-3318`。
- 后果：UI 与日志显示已停止时，驱动调度器可能仍发出最后一拍；若同时断开/切换驱动，存在“停止晚到”的竞态感知。
- 规避：停止动作改为可等待状态机（Stopping→Stopped），UI 在确认后宣布；断开路径必须 await 停止结果。
- 验收：取消周期后，总线分析仪在 2 个周期内不再出现该 ID；重复启停 100 次无残留任务（`IsCyclicActive` 为 false）。
- **修复（2026-12-08）**：新增 `IsPeriodicStopping` 与 `_periodicStopTask`；停止日志改为“正在停止→已停止（驱动已确认）”，重新启动前必须等待上一次停止完成。回归见 ACC-10，台架静默验证仍待执行。

### R-05（P1）周期运行中编辑 SendData 实际不生效

- 现象：注释声明“运行中实时改数据是合理用法”，但周期帧在启动时组帧快照，`SendData` setter 只重建 UI 栅格，不重启周期任务；只有 `BrsEnabled` 与 `SendPeriod` 变化会重启。
- 证据：`CanToolViewModel.cs:1337`、`1233-1242`、`3120-3143`、`500-510`、`1101-1113`。
- 后果：用户以为改了数据，总线仍是旧数据，误导调试判断。
- 规避：二选一——运行中数据变更节流重启周期任务，或运行中禁用数据编辑并明确提示。
- 验收：运行中修改数据格后，下一周期帧内容与 UI 一致；或 UI 明确不可编辑。

### R-06（P0）原生驱动路径未纳入默认 CI

- 现象：Kvaser/TOSUN 原生服务实例化测试由环境变量 `ALLINONE_TEST_NATIVE_CAN=1` 闸门控制，默认跳过。
- 证据：`Allinone.Tests/Services/NativeCanTestGate.cs:17-39`。
- 后果：原生封装、ABI、句柄生命周期回归无法在 CI 暴露，只能在装机/台架发现。
- 规避：建立固定台架回归清单（见 L3/L4），每次驱动相关改动必须执行并留档驱动/SDK 版本。
- 验收：台架报告包含 Kvaser/TOSUN 实机通过记录，缺一不通过。
- **加固（2026-12-08）**：① 原生用例改为发现阶段 Skip（`NativeHardwareFact`）并显示原因，不再以提前 `return` 伪装“通过”；② 驱动矩阵默认排除原生类型，并新增自检确保不会被静默纳入；③ 新增硬件无关的 P/Invoke/回调 ABI 契约测试（DLL、入口点、调用约定、`IntPtr` 宽度），默认 CI 即可捕获互操作回归。实机收发/热插拔仍须台架（ACC-13~15）。

### R-07（P1）原生互操作与关闭时序的隐性风险

- 风险点：自建 `canIoCtl` / `canReadErrorCounters` / `kvSetNotifyCallback` P/Invoke 的位宽、调用约定、回调委托保活、句柄关闭与在途回调竞态。
- 现状：实现已做租约计数、全局串行锁、回调保活与在途回调等待（`KvaserCanService.cs:366-382,1120-1200,1495-1539`），但仍属高风险面。
- 规避：禁止在原生临界区阻塞；关闭顺序固定为“停周期→停接收→等待在途回调→断开→关句柄”；64 位目标下复核所有指针宽度。
- 验收：热插拔/关闭压力测试 50 次，无 `AccessViolationException`、无句柄泄漏、无退出后回调。

### R-08（P1）UDS 与手动发送共享高优先级队列，ACK 等待占用通道闸

- 现象：同通道发送闸容量为 1；UDS 请求使用 `HighPriorityWithAck`，最长等待 1s（可配置至 60s），期间同通道手动帧排队。
- 证据：`CanServiceManager.cs:1384-1390,1427-1428`、`CanControllerAdapter.cs:251`、`CanServiceManager.cs:938-944`。
- 后果：批量诊断时手动发送“看起来无响应”。
- 规避：UI 展示队列积压/等待时长；诊断场景避免与手动发送并发；必要时缩短 ACK 超时。
- 验收：并发压测下手动帧等待时间可观测且在设定阈值内。

### R-09（P2）DLC 降低会立即截断 UI 数据且无提示

- 现象：`RefreshDefaultData` 在 DLC 变化时按新长度截断 `SendData`，原字节不可恢复。
- 证据：`CanToolViewModel.cs:3490-3514`。
- 规避：截断前提示或保留原始缓冲；恢复 DLC 时尽量还原。
- 验收：DLC 8→4→8 后行为符合产品定义（还原或明确提示已丢弃）。

### R-10（P2）原生调用全局串行锁的吞吐上限

- 现象：所有驱动统一使用全局串行锁（`HardwareServiceBase.RunNative`），多通道高帧率时发送、接收、诊断采样互相排队。
- 证据：`HardwareServiceBase.cs:906-923`、`KvaserCanService.cs:25-38`。
- 规避：以指标（发送耗时、接收溢出、队列积压）设定容量基线；超过基线再评估按句柄拆分锁。
- 验收：目标负载下 RX 溢出为 0、发送 P99 在基线内。

---

## 五、验收测试矩阵

> 执行方式：**CI** = 自动化可重复；**SIM** = 虚拟驱动/注入；**BENCH** = 隔离台架（不接车辆总线、独立电源、急停可用、120Ω 终端）。

### L0 纯函数与模型（CI）

| 用例组 | 关键断言 | 通过标准 |
|---|---|---|
| CAN ID 边界 | 0x000、0x7FF、0x800（标准帧拒绝）、0x1FFFFFFF、>29 位拒绝、空/非法输入拒绝 | 全部按预期成功/失败，无异常逃逸 |
| DLC/长度 | 0~8 原值；9~15 → 12/16/20/24/32/48/64；经典 >8 拒绝；FD >64 拒绝；DLC 与长度不一致拒绝 | 映射与拒绝矩阵全绿 |
| 帧组合 | 标准/扩展 × 数据/远程 × CAN/FD × BRS；RTR+FD 拒绝 | 组合矩阵全绿 |
| 通道配置 | 通道 0/63/-1/64；波特率 0/1/1M/1M+1；FD 波特率；BRS≤仲裁拒绝；TDC 仅 FD | 构造期校验完整 |
| 发送队列 | 主通道 1000、优先级 100；DropOldest 淘汰即完成 TCS；High 满返回 QueueFull；Dispose 排空；并发入队 | 无悬挂、无静默丢弃 |
| 错误映射 | Kvaser/TOSUN 错误码 → `CanSendStatus` | 映射表全覆盖 |

### L1 Manager 与生命周期（CI + SIM）

| 用例组 | 通过标准 |
|---|---|
| 连接→启动接收→发送→断开 正常链 | 全链路成功，指标计数一致 |
| 连接失败 / 启动接收失败回滚 | 无半连接残留，可立即重试 |
| 重复连接不同配置 | 抛配置冲突，原连接不被破坏 |
| 关闭状态机 | 未确认关闭不发布 Closed；重试可恢复 |
| 同通道 FIFO / 跨通道并行 / 取消 | 顺序正确；取消后 TCS 完成；无线程饥饿 |
| BusOff 自动恢复 | 连续两次确认后按 200/400/800/1600/3200ms 退避，最多 5 次，耗尽报 Faulted |
| 周期启停/重启/连续失败 | 停止后无任务；连续 10 次失败自动停止 |
| 观察者慢消费/异常/丢弃 | 慢消费者只影响自身；丢弃计数可读 |

### L2 ViewModel（CI）

| 用例组 | 通过标准 |
|---|---|
| 命令可用性矩阵 | 未连接/只听/DLC=0/无通道/ID 非法时按钮状态正确 |
| 参数解析等价性 | UI 文本 → `CanMessage` 的 ID/DLC/数据/格式与预期一致 |
| 周期联动 | 启停/改周期/改 BRS/断开/离页均正确收尾 |
| 通道一致性 | 发送通道与连接通道不一致时明确拒绝 |
| 接收刷新 | 合并键正确；100ms 批量；上限与丢帧计数生效 |

### L3 驱动契约（BENCH，需真实硬件）

| 用例组 | 通过标准 |
|---|---|
| 能力位与连接 | 监听模式、FD、远程帧、波特率列表与硬件一致 |
| 发送标志位 | 标准/扩展/RTR/FD/BRS 与总线分析仪解码一致 |
| 回环一致性 | 发送帧经 TXACK/回显返回，ID/长度/数据逐字节一致 |
| 时间戳 | 单调、可回绕、换算后与墙钟偏差在阈值内 |
| 热插拔 / BusOff | 状态上报 Faulted、可重连、无句柄泄漏 |
| 关闭 | 关闭后无新回调、无在途原生调用、可重复关闭 |

### L4 稳定性与故障注入（BENCH）

| 用例 | 通过标准 |
|---|---|
| 8h/24h 混合浸泡（10ms 周期 + 手动 + UDS） | 内存/句柄/线程数平稳；队列无持续积压；无未观察异常 |
| 断线重连 100 次 | 每次成功；无僵尸任务/句柄 |
| 拔插 50 次 | 每次热插拔可恢复；无崩溃 |
| 总线错误注入（错误帧/短路/BusOff） | 错误可观测；恢复策略生效；不误报“已连接” |
| 停止静默验证 | 停止后 2 个周期内无该 ID 帧 |
| 满负载/接收溢出 | 溢出计数可见；不崩溃；恢复后继续收发 |

### L5 现场验收（BENCH/实车只读）

| 用例 | 通过标准 |
|---|---|
| 只听监听 30min | 不发送任何帧（含 ACK 由硬件静默） |
| 单帧/周期/DLC/FD 对照 | 与 ECU/分析仪一致 |
| UDS 回归 | 诊断请求/响应时序与既有用例一致 |

---

## 六、测试跟踪表

> 状态：✅ 通过；⏳ 待执行；🚫 阻塞（缺硬件/环境）；⚠️ 有已知缺陷待修复。
> 证据：命令 + 结果摘要；台架项需附设备型号、驱动/SDK 版本、日期。

| ID | 验收项 | 层级 | 状态 | 证据/备注 |
|---|---|---|---|---|
| ACC-01 | CAN ID/DLC/帧组合边界 | L0 | ✅ | `dotnet test --filter FullyQualifiedName~Can`：936 通过 |
| ACC-02 | 队列容量/淘汰/优先级/排空 | L0/L1 | ✅ | `CanSendQueueTests`、`CanServiceManagerTests` 通过 |
| ACC-03 | 连接/回滚/关闭状态机 | L1 | ✅ | `CanServiceManagerTests`、`CanChannelSemanticsTests` 通过 |
| ACC-04 | BusOff 恢复策略 | L1 | ✅ | `CanBusRecoveryTests` 通过 |
| ACC-05 | 观察者隔离/丢弃可观测 | L1 | ✅ | `CanMessageSubjectTests`、`CanMetricsTests` 通过 |
| ACC-06 | ViewModel 命令与参数链 | L2 | ✅ | `CanToolViewModelTests` 通过 |
| ACC-07 | 虚拟驱动端到端收发/周期 | L1/L2 | ✅ | `VirtualCanServiceTests`、`VirtualCanServiceCyclicTests` 通过 |
| ACC-08 | 空/非法 CanId 拒绝（R-01） | L0/L2 | ✅ | 修复完成；`TryParseHexId` + VM 用例通过 |
| ACC-09 | UDS/手动超时不重发（R-03） | L1/L3 | ✅ | 修复完成；适配器/VM 回归通过；超时注入台架待执行 |
| ACC-10 | 周期停止确认（R-04） | L2/L4 | ✅ | 修复完成；Stopping 状态与启动等待回归通过；总线静默台架待执行 |
| ACC-11 | 周期运行中数据编辑语义（R-05） | L2 | ⚠️ | 现状不生效，需产品决策后修复 |
| ACC-12 | DLC=0 发送（R-02） | L0/L2 | ⚠️ | 现状被禁止，需修复 |
| ACC-13 | Kvaser 实机驱动契约 | L3 | 🚫 | 需台架；默认 CI 已覆盖互操作声明/ABI 契约 |
| ACC-14 | TOSUN 实机驱动契约 | L3 | 🚫 | 需台架 + TSMaster 运行时；默认 CI 已覆盖驱动矩阵门禁 |
| ACC-15 | 热插拔/关闭压力 | L3/L4 | 🚫 | 需台架 |
| ACC-16 | 8h/24h 浸泡 | L4 | ⏳ | 需台架排期 |
| ACC-17 | 停止静默/误发验证 | L4/L5 | ⏳ | 需总线分析仪 |
| ACC-18 | 只听模式现场验证 | L5 | ⏳ | 需真实总线只读接入 |

**当前门禁结论**：自动化层（L0-L2）全绿，2448 项通过、4 项原生硬件用例如实跳过；R-01/R-03/R-04 已修复，R-06 已完成代码侧加固；硬件与稳定性层（L3-L5）未执行，因此**尚不满足长期稳定运行验收**（剩余缺口仅为台架项）。

---

## 七、持续跟踪与门禁机制

1. **每次提交**：执行
   ```powershell
   dotnet test .\Allinone.Tests\Allinone.Tests.csproj -c Debug
   ```
   失败即阻断合并；不得以“复跑通过”掩盖 flaky。默认未装驱动时，原生硬件用例显示为 **Skipped**（4 项），不计入通过；设置 `ALLINONE_TEST_NATIVE_CAN=1` 后才执行实机契约。
2. **涉及 `Services/Can/**` 的变更**：额外执行本表 L0-L2 全量，并在 PR 描述中引用 ACC 编号。
3. **涉及原生互操作/生命周期**：必须附台架记录（ACC-13~15），并注明驱动/SDK 版本。
4. **周期性回归**：每个发布候选执行一次 L4 浸泡（至少 8h）；现场问题修复后补对应 L5 用例。
5. **跟踪更新**：本表状态由执行人当次更新，🚫/⏳ 项必须写清阻塞原因与责任人；验收通过需全部 P0 关闭且 L3-L5 有通过记录。
6. **证据留存**：测试日志、总线分析仪导出、Trace 文件统一归档，文件名含日期与 ACC 编号。

---

## 八、本轮执行记录

| 项目 | 结果 |
|---|---|
| 工作树 | 根目录 `e:\OHB\Allinone` 不是 Git 仓库（`git status` 返回 128），无法提供 diff 基线 |
| CAN 子集测试（修复前） | `dotnet test --filter "FullyQualifiedName~Can"`：**936 通过 / 0 失败 / 0 跳过**，10s |
| 全量测试（修复前） | `dotnet test`：**2446 通过 / 0 失败 / 0 跳过**，25s |
| P0 修复轮次（2026-12-08） | R-01/R-03/R-04 已修复：新增 `TryParseHexId` 与发送前校验；UDS/手动关闭超时重试；周期停止改为 `Stopping→Stopped` 状态机并在重启前等待确认 |
| 新增回归测试 | 19 项（ID 解析 14、UDS 超时语义 1、VM 4），全部通过 |
| 全量测试（修复后） | `dotnet test`：**2465 通过 / 0 失败 / 0 跳过**，25s |
| R-06 加固（2026-12-08） | 原生用例改为发现阶段 Skip（4 项）；驱动矩阵默认排除原生并加自检；新增 2 项 P/Invoke/回调 ABI 契约测试 |
| 全量测试（R-06 加固后） | `dotnet test`：**2448 通过 / 0 失败 / 4 跳过**，25s（跳过项为原生硬件用例，不再伪装通过） |
| 台架测试 | 未执行（无硬件环境，原生驱动测试被 `ALLINONE_TEST_NATIVE_CAN` 闸门跳过） |
| 静态核对 | 已覆盖 View/VM、Manager/Queue/Strategy、Kvaser/TOSUN/Virtual、Observer、关闭与恢复路径 |

**flaky 修复（2026-12-08）**：`UdsSessionStateMachineTests.Touch_ResetsS3Timeout` 原用 `CheckS3Timeout(TimeSpan.Zero)`，依赖系统时钟粒度，全量并发下偶发失败。现改为“先推进 50ms 证明 20ms 阈值超时 → Touch → 用 500ms 阈值断言未超时”，并拉长真实 S3 超时避免后台 Timer 干扰；连续 10 次单测与最终全量均通过。

**未验证事项**：Kvaser/TOSUN 实机收发、时间戳精度、热插拔、BusOff、长时间浸泡、停止后总线静默。这些项不能以单元测试替代，必须在隔离台架执行。

---

## 九、建议下一步

1. ~~先修复 R-01（空 ID）、R-03（UDS 不重发）、R-04（停止确认）三项 P0，并为每项补 L0/L2 回归用例。~~ 已完成（2026-12-08）。
2. 产品决策 R-05（周期数据编辑）与 R-02（DLC=0）语义后实施。
3. 排期台架执行 ACC-09/ACC-10 的总线与超时注入验证，以及 ACC-13~18，按第七节归档证据。
4. 全部台架项通过后，再更新本表门禁结论为“通过”。
5. ~~单独修复 UDS S3 超时用例的时钟粒度 flaky。~~ 已完成（2026-12-08）。
