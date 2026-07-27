# CanToolViewModel 功能分析报告

> 生成日期：2026-07-21  
> 分析对象：`ToolKitHMI/ViewModels/CanToolViewModel.cs`  
> 配套视图：`ToolKitHMI/Views/CanToolView.xaml`  
> 依赖服务：`ICanServiceManager`、`ILogService`

---

## 一、功能总览

`CanToolViewModel` 是 CAN 工具页面的 ViewModel，依托 CAN 通信驱动服务（`ICanServiceManager`），实现了一个完整的 CAN 报文监控与发送工具。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **硬件管理** | 驱动类型切换、通道选择、波特率配置 | `DriverTypes`、`CanChannels`、`CanBaudrates`、`SwitchHardwareAsync` |
| **总线控制** | 总线开启/关闭、连接状态管理 | `ToggleBusCommand`、`IsBusOn`、`IsConnecting` |
| **报文接收** | 实时监听、合并去重、批量刷新、速率统计 | `Messages`、`MessageRate`、`FilterCount`、`AttachMessageObserver` |
| **报文发送** | 单次发送、周期发送、CAN FD 支持 | `ToggleSendCommand`、`SendId`、`SendData`、`SendPeriod`、`IsPeriodicRunning` |
| **报文筛选** | ID 范围筛选、通道筛选、方向筛选 | `ApplyFilterCommand`、`FilterIdStart`、`FilterIdEnd`、`FilterChannel`、`FilterDirection` |
| **TOSUN 专属** | 打开 TSMaster GUI、刷新通道映射 | `OpenTMasterCommand`、`RefreshTosunMappingsCommand`、`IsTosunSelected` |

### 1.2 依赖注入关系

```
CanToolViewModel
├── ILogService              ← 日志服务
└── ICanServiceManager       ← CAN 服务管理器（门面）
    ├── 硬件切换（Kvaser / TOSUN）
    ├── 通道连接/断开
    ├── 报文发送（队列+流控）
    └── 观察者模式（报文接收/状态变更）
```

---

## 二、工作流详解

### 2.1 页面初始化流程

```
用户导航到 CanToolView
    │
    ▼
CanToolViewModel 构造函数
    ├── 初始化所有命令（DelegateCommand）
    ├── 初始化 ObservableCollection（DriverTypes、Messages...）
    ├── 初始化 DataGrid 筛选视图（CollectionView）
    └── 等待用户操作（未连接状态）
```

**关键点**：构造函数不主动连接硬件，仅初始化 UI 状态和命令。首次进入页面时总线处于关闭状态。

### 2.2 硬件切换流程

```
用户选择驱动类型（KVASER / TOSUN）
    │
    ▼
SelectedDriverType 属性变更
    │
    ├── 解析硬件类型枚举
    ├── 调用 SafeSwitchHardwareAsync(hardwareType)
    │   ├── 取消上一次未完成的切换（竞态保护）
    │   ├── SwitchHardwareAsync
    │   │   ├── 若总线已开启 → 先断开
    │   │   ├── _canManager.SwitchHardwareAsync() 切换底层服务
    │   │   ├── 刷新通道列表（GetAvailableChannels）
    │   │   ├── 刷新波特率列表（GetBaudrates）
    │   │   └── 自动选中默认波特率（500K / 2M）
    │   └── 异常被记录到日志，不影响 UI
    │
    ├── 通知命令状态更新（RaiseCanExecuteChanged）
    └── 通知 IsTosunSelected 变更（控制 TSMaster 按钮可见性）
```

**设计亮点**：使用 `_switchHardwareCts` 实现快速切换时的竞态保护，取消上一次未完成的操作。

### 2.3 总线开启流程

```
用户点击 BUS 按钮
    │
    ▼
ToggleBusAsync()
    │
    ├── 参数校验（驱动类型、通道、波特率是否已选）
    │
    ├── 切换硬件（确保底层服务是当前选中类型）
    │
    ├── 注册报文观察者（AttachMessageObserver）
    │   ├── 创建 _observer（匿名观察者）
    │   ├── 注册到 _canManager
    │   ├── 启动批量刷新定时器（50ms）
    │   └── 启动超时清除定时器（每10秒扫描，移除1分钟未更新报文）
    │
    ├── 连接通道（ConnectChannelAsync）
    │   └── 失败 → 注销观察者 + 日志报错
    │
    ├── 启动速率计数器（StartRateCounter）
    │   └── 每秒计算一次报文速率（msg/s）
    │
    └── 设置 IsBusOn = true
        ├── 切换运行/停止图标
        ├── 停止周期发送（如果正在运行）
        └── 更新发送按钮可用状态
```

### 2.4 报文接收与显示流程

```
硬件接收线程（ThreadPool）
    │
    ▼
OnMessageReceived(sender, message)
    │
    ├── try/catch 隔离（单条消息失败不中断观察者链）
    │
    ├── 筛选检查（PassFilter）
    │   └── 不符合 → 直接丢弃，不进入队列
    │
    ├── 映射为 CanMessageModel
    │   ├── 时间戳格式化
    │   ├── 数据十六进制格式化
    │   ├── 帧类型判断（STD/EXT/FD）
    │   └── 生成 MergeKey（通道+ID+方向）
    │
    ├── 入队 _messageQueue（ConcurrentQueue）
    │   └── 软上限检查：超过 MaxQueueSize(10000) 时丢弃最旧消息
    │
    └── Interlocked.Increment 总报文计数
         │
         ▼
DispatcherTimer（50ms 批量刷新）
    │
    ▼
FlushMessages()
    │
    ├── 快速出队所有待处理消息
    │
    ├── Task.Run 后台线程合并去重
    │   ├── lock (_mergeLock)
    │   ├── _mergeDict.TryGetValue → 存在则更新计数/数据/时间戳
    │   └── 不存在 → 加入 toAdd 列表 + 写入字典
    │
    └── Dispatcher.Invoke UI 线程
        ├── Messages.AddRange(toAdd) 批量添加
        ├── 维护上限（MaxMessages=10000，超出移除最早）
        └── 更新 FilterCount
```

**设计亮点**：
- **生产者-消费者分离**：接收线程只入队，不阻塞
- **批量刷新**：50ms 间隔批量处理，减少 UI 线程压力
- **合并去重**：相同 CAN ID 的报文只保留最新一条 + 计数，避免列表膨胀
- **队列软上限**：防止高负载时内存溢出
- **虚拟化**：DataGrid 启用行/列虚拟化 + 回收模式

### 2.5 报文发送流程

#### 单次发送模式

```
用户点击"单次发送"
    │
    ▼
SendMessageAsync()
    │
    ├── 总线状态检查（未开启则警告）
    │
    ├── 参数解析
    │   ├── ParseHexId(SendId) → uint
    │   ├── ParseHexData(SendData) → byte[]
    │   ├── DLC 归一化（不足补0，超出截断）
    │   └── 帧类型判断（STD/FD）
    │
    ├── FD 校验（未开启 FD 则阻止发送 FD 帧）
    │
    ├── 构建 CanMessage
    │
    ├── _canManager.SendAsync(message) → 入队发送
    │
    ├── 成功 → 将 TX 报文也加入显示队列
    │
    └── 失败 → 日志警告
```

#### 周期发送模式

```
用户点击"开始周期"
    │
    ▼
StartPeriodicAsync()
    │
    ├── 周期校验（<10ms 则重置为 100ms）
    │
    ├── 创建 PeriodicTimer（.NET 6+）
    │   └── 串行化重入：上一 tick 未完成则不触发下一 tick
    │
    ├── RunPeriodicAsync(ct) 后台循环
    │   └── while (WaitForNextTickAsync(ct))
    │       └── await SendMessageAsync()
    │           └── 单次失败 → Warn 日志，不终止循环
    │
    └── 通知 IsPeriodicRunning 变更
```

**设计亮点**：使用 `PeriodicTimer` 替代 `System.Threading.Timer`，避免回调重入导致硬件缓冲区溢出。

### 2.6 报文筛选流程

```
用户设置筛选条件 → 点击"应用筛选"
    │
    ▼
ApplyFilter()
    │
    ├── 解析筛选参数（ID范围、通道、方向）
    │
    ├── 判断是否为默认值（全通道、全ID、双向）
    │   │
    │   ├── 是默认值 → 清除筛选
    │   │   ├── _messageView.Filter = null
    │   │   ├── _filteredChannel = -1
    │   │   └── FilterCount = Messages.Count
    │   │
    │   └── 非默认值 → 应用筛选
    │       ├── 快照筛选条件到 _filteredXXX 字段
    │       ├── 设置 _messageView.Filter = PassFilterModel
    │       ├── 刷新视图
    │       └── 计算 FilterCount
    │
    └── 记录筛选日志
```

**关键点**：筛选使用"快照"模式，点击"应用筛选"时才生效，避免输入过程中实时筛选导致卡顿。

### 2.7 页面销毁流程

```
用户导航离开 / ViewModel 销毁
    │
    ▼
Destroy()
    │
    ├── 取消并释放硬件切换 CTS
    │
    ├── 停止周期发送（StopPeriodic）
    │
    ├── 断开总线（fire-and-forget 异步，避免 UI 死锁）
    │   └── 本地状态同步清理（不等待硬件断开完成）
    │
    ├── 注销观察者（DetachMessageObserver）
    │   ├── 停止批量刷新定时器
    │   ├── 停止超时清除定时器
    │   ├── _canManager.DetachObserver
    │   └── 释放 _receiveCts
    │
    ├── 停止速率统计（StopRateCounter）
    │
    └── 清空报文列表（ClearItemsBatch）
```

**设计亮点**：使用 `Task.Run` + fire-and-forget 模式断开总线，避免 UI 线程死锁。

---

## 三、视图样式分析（CanToolView.xaml）

### 3.1 样式设计评估

| 样式名称 | 用途 | 评估 |
|----------|------|------|
| `ToolbarLabelStyle` | 工具栏标签文本 | ✅ 简洁实用 |
| `ToolbarToggleButtonStyle` | CAN FD/BRS 开关 | ✅ 现代开关样式，动画流畅 |
| `ToolbarActionButtonStyle` | 主操作按钮 | ✅ 完整的交互状态（Normal/Hover/Pressed/Disabled） |
| `ToolbarIconButtonStyle` | 图标按钮 | ✅ 描边风格，与主按钮视觉协调 |
| `ToolbarButtonGroupLeftStyle` | TSMaster 按钮组左 | ✅ 基于 ToolbarActionButtonStyle，圆角正确 |
| `ToolbarButtonGroupRightStyle` | TSMaster 按钮组右 | ✅ 基于 ToolbarIconButtonStyle，圆角正确 |
| `PanelHeaderStyle` | 面板头部 | ✅ 简洁统一 |
| `PanelTextBoxStyle` | 面板输入框 | ✅ 底部线条风格，交互反馈完整 |
| `PanelComboBoxStyle` | 面板下拉框 | ✅ 完整的 Popup 和 ItemContainerStyle |
| `PanelSmallButtonStyle` | +/- 微调按钮 | ✅ 简洁实用 |
| `PanelButtonBaseStyle` | 面板按钮基类 | ✅ 统一模板，透明度反馈 |
| `PanelPrimaryButtonStyle` | 主按钮（绿色） | ✅ 基于基类，颜色统一 |
| `PanelSecondaryButtonStyle` | 次要按钮（浅绿） | ✅ 基于基类，视觉区分明显 |
| `CanBusButtonStyle` | Bus 开关按钮 | ✅ 完整的交互状态，AccentLine 反馈 |

### 3.2 样式冗余分析

**[低] ToolbarButtonGroupLeftStyle / ToolbarButtonGroupRightStyle 重复模板**

两个样式虽然基于不同的基础样式，但 ControlTemplate 结构高度相似：
- 都包含 `BtnBorder` + `AccentLine` + `ContentPresenter`
- 都有相同的 IsMouseOver/IsPressed/IsEnabled 触发器

**优化建议**：提取公共模板，通过 Style 属性差异（圆角、边框等）区分左右按钮。

### 3.3 属性绑定完整性

**所有绑定均在 ViewModel 中完整实现**：

| 绑定属性 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `DriverTypes` | `DriverTypes` | ✅ |
| `SelectedDriverType` | `SelectedDriverType` | ✅ |
| `CanChannels` | `CanChannels` | ✅ |
| `SelectedCanChannel` | `SelectedCanChannel` | ✅ |
| `CanBaudrates` | `CanBaudrates` | ✅ |
| `SelectedCanBaudrate` | `SelectedCanBaudrate` | ✅ |
| `CanfdBaudrates` | `CanfdBaudrates` | ✅ |
| `SelectedCanfdBaudrate` | `SelectedCanfdBaudrate` | ✅ |
| `CanfdSupported` | `CanfdSupported` | ✅ |
| `BrsEnabled` | `BrsEnabled` | ✅ |
| `IsTosunSelected` | `IsTosunSelected` | ✅ |
| `ToggleBusCommand` | `ToggleBusCommand` | ✅ |
| `OpenTMasterCommand` | `OpenTMasterCommand` | ✅ |
| `RefreshTosunMappingsCommand` | `RefreshTosunMappingsCommand` | ✅ |
| `CanBusRunStopIcon` | `CanBusRunStopIcon` | ✅ |
| `IsBusOn` | `IsBusOn` | ✅ |
| `Messages` | `Messages` | ✅ |
| `FilterCount` | `FilterCount` | ✅ |
| `MessageRate` | `MessageRate` | ✅ |
| `IsSendPanelExpanded` | `IsSendPanelExpanded` | ✅ |
| `IsFilterPanelExpanded` | `IsFilterPanelExpanded` | ✅ |
| `ToggleSendPanelCommand` | `ToggleSendPanelCommand` | ✅ |
| `ToggleFilterPanelCommand` | `ToggleFilterPanelCommand` | ✅ |
| `SendId` | `SendId` | ✅ |
| `SendDlc` | `SendDlc` | ✅ |
| `SendChannel` | `SendChannel` | ✅ |
| `SendPeriod` | `SendPeriod` | ✅ |
| `SendTriggerMode` | `SendTriggerMode` | ✅ |
| `SendFrameType` | `SendFrameType` | ✅ |
| `SendData` | `SendData` | ✅ |
| `TriggerModes` | `TriggerModes` | ✅ |
| `FrameTypes` | `FrameTypes` | ✅ |
| `DlcOptions` | `DlcOptions` | ✅ |
| `IncreaseChannelCommand` | `IncreaseChannelCommand` | ✅ |
| `DecreaseChannelCommand` | `DecreaseChannelCommand` | ✅ |
| `IncreasePeriodCommand` | `IncreasePeriodCommand` | ✅ |
| `DecreasePeriodCommand` | `DecreasePeriodCommand` | ✅ |
| `ToggleSendCommand` | `ToggleSendCommand` | ✅ |
| `IsPeriodicRunning` | `IsPeriodicRunning` | ✅ |
| `FilterIdStart` | `FilterIdStart` | ✅ |
| `FilterIdEnd` | `FilterIdEnd` | ✅ |
| `FilterChannel` | `FilterChannel` | ✅ |
| `FilterDirection` | `FilterDirection` | ✅ |
| `DirectionOptions` | `DirectionOptions` | ✅ |
| `IncreaseFilterChannelCommand` | `IncreaseFilterChannelCommand` | ✅ |
| `DecreaseFilterChannelCommand` | `DecreaseFilterChannelCommand` | ✅ |
| `ApplyFilterCommand` | `ApplyFilterCommand` | ✅ |

**结论**：XAML 中的所有属性绑定和命令绑定在 ViewModel 中均有完整实现，无缺失。

---

## 四、功能缺陷分析

### 4.1 [中] MergeKey 使用字符串拼接，GC 压力较大

**位置**：[CanToolViewModel.cs:772](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L772)

```csharp
model.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}";
```

**问题**：每条报文都生成一个字符串作为字典键，高频场景下（如 1000 msg/s）会产生大量临时字符串，增加 GC 压力。

**修复建议**：使用值类型 `(int channel, uint id, CanDirectionType dir)` 作为键，或自定义 `struct` 实现 `IEquatable`。

### 4.2 [低] CleanupStaleMessages 两次遍历 Messages 集合

**位置**：[CanToolViewModel.cs:1388-1405](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L1388-L1405)

```csharp
var staleMessages = Messages.Where(m => m.LastUpdated < threshold).ToList();  // 第一次遍历
// ...
for (int i = Messages.Count - 1; i >= 0; i--)  // 第二次遍历
{
    if (Messages[i].LastUpdated < threshold)
        Messages.RemoveAt(i);
}
```

**问题**：先 `Where().ToList()` 收集超时报文，再倒序遍历移除，对同一集合遍历了两次。

**修复建议**：直接倒序遍历一次，边判断边移除边清理字典。

### 4.3 [低] 速率统计 Timer 回调中 Dispatcher.Invoke 是同步阻塞

**位置**：[CanToolViewModel.cs:1032](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L1032)

```csharp
Application.Current.Dispatcher.Invoke(() => { MessageRate = Math.Round(rate, 1); });
```

**问题**：`Timer` 回调在线程池，调用 `Dispatcher.Invoke`（同步）会阻塞线程池线程。虽然只更新一个属性，影响极小，但不符合最佳实践。

**修复建议**：使用 `Dispatcher.InvokeAsync` 异步调度。

### 4.4 [低] 筛选逻辑重复（PassFilter / PassFilterModel）

**位置**：[CanToolViewModel.cs:925-954](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L925-L954)

两个方法逻辑几乎相同，但参数类型不同：
- `PassFilter(CanMessage)` — 接收时过滤
- `PassFilterModel(CanMessageModel)` — CollectionView 过滤

**修复建议**：提取公共过滤方法：

```csharp
private bool PassFilterCore(int channel, uint id, CanDirectionType direction)
{
    if (_filteredChannel >= 0 && _filteredChannel != channel) return false;
    if (id < _filteredIdStart || id > _filteredIdEnd) return false;
    if (_filteredDirection == CanDirectionType.Rx && direction != CanDirectionType.Rx) return false;
    if (_filteredDirection == CanDirectionType.Tx && direction != CanDirectionType.Tx) return false;
    return true;
}
```

---

## 五、边界处理与异常分析

### 5.1 边界处理完整性

| 边界场景 | 处理方式 | 状态 |
|----------|----------|------|
| **队列溢出** | MaxQueueSize=10000，丢弃最旧消息 | ✅ |
| **报文数量上限** | MaxMessages=10000，超出移除最早 | ✅ |
| **周期发送下限** | <10ms 自动重置为 100ms | ✅ |
| **DLC 归一化** | 不足补0x00，超出截断 | ✅ |
| **CAN FD DLC 编码** | DlcToByteLength 映射 9-15 → 12-64 字节 | ✅ |
| **FD 帧发送校验** | 未开启 FD 时阻止发送 FD 帧 | ✅ |
| **快速硬件切换** | CTS 取消上一次未完成操作 | ✅ |
| **发送数据为空** | 日志警告，跳过发送 | ✅ |

### 5.2 异常处理完整性

| 场景 | 处理方式 | 状态 |
|------|----------|------|
| **OnMessageReceived** | try/catch 隔离，记录日志，不中断观察者链 | ✅ |
| **总线连接失败** | catch CanServiceException，记录错误码 | ✅ |
| **总线断开异常** | catch 记录警告，finally 确保清理 | ✅ |
| **周期发送单次失败** | catch 记录警告，继续循环 | ✅ |
| **硬件切换失败** | catch 记录日志，不影响 UI | ✅ |
| **Destroy 异常** | try/catch 包裹整个流程 | ✅ |

### 5.3 资源释放完整性

| 资源类型 | 释放位置 | 状态 |
|----------|----------|------|
| **硬件切换 CTS** | Destroy() | ✅ |
| **周期发送 Timer** | StopPeriodic() | ✅ |
| **周期发送 CTS** | StopPeriodic() | ✅ |
| **报文观察者** | DetachMessageObserver() | ✅ |
| **批量刷新定时器** | DetachMessageObserver() | ✅ |
| **超时清除定时器** | DetachMessageObserver() | ✅ |
| **接收 CTS** | DetachMessageObserver() | ✅ |
| **速率统计 Timer** | StopRateCounter() | ✅ |
| **报文列表** | Destroy() → ClearItemsBatch() | ✅ |

---

## 六、优化方向

### 6.1 [中] 报文模型优化：使用值类型键减少 GC

**现状**：`MergeKey` 是字符串，每条新报文都分配一个字符串对象。

**优化方案**：

```csharp
private readonly struct MessageKey : IEquatable<MessageKey>
{
    public int Channel { get; }
    public uint Id { get; }
    public CanDirectionType Direction { get; }
    
    public bool Equals(MessageKey other) => 
        Channel == other.Channel && Id == other.Id && Direction == other.Direction;
    
    public override int GetHashCode() => 
        HashCode.Combine(Channel, Id, Direction);
}

private readonly ConcurrentDictionary<MessageKey, CanMessageModel> _mergeDict = new();
```

**收益**：高频场景下减少 GC 压力，提升性能。

### 6.2 [低] 引入 Rx (Reactive Extensions) 简化事件流

**现状**：报文接收使用 `ConcurrentQueue` + `DispatcherTimer` + `Task.Run` 的组合，逻辑分散在多个方法中。

**优化方案**：使用 `IObservable<CanMessage>` + `System.Reactive` 操作符：

```csharp
_messageSubscription = _canManager.Messages
    .Where(msg => PassFilter(msg))
    .Buffer(TimeSpan.FromMilliseconds(50))
    .ObserveOn(DispatcherScheduler.Current)
    .Subscribe(batch => FlushBatch(batch));
```

**收益**：声明式代码，更易读易维护；内置背压、节流、窗口等操作符；减少手动队列和定时器管理。

### 6.3 [低] 筛选逻辑统一

**现状**：`PassFilter` 和 `PassFilterModel` 逻辑重复。

**优化方案**：提取公共核心方法（见 4.4）。

### 6.4 [低] 可观测性增强

**现状**：只暴露了 `MessageRate` 和 `FilterCount`。

**优化建议**：新增以下指标：
- `TotalMessageCount` — 总接收报文数
- `DroppedMessageCount` — 队列满丢弃数
- `BusLoad` — 总线负载率

---

## 七、代码质量评价

### 7.1 优点

| 维度 | 评价 | 说明 |
|------|------|------|
| **架构分层** | ✅ 优秀 | ViewModel 只依赖 `ICanServiceManager` 接口，完全解耦硬件实现 |
| **线程安全** | ✅ 优秀 | 使用 `ConcurrentQueue`、`Interlocked`、`lock` 正确处理并发 |
| **性能优化** | ✅ 优秀 | 批量刷新、合并去重、虚拟化、限流机制都考虑到了 |
| **异常处理** | ✅ 良好 | 主要流程有 try/catch，边缘场景也有覆盖 |
| **资源管理** | ✅ 优秀 | Destroy 中正确释放所有资源，无明显泄漏 |
| **可维护性** | ✅ 良好 | 方法职责单一，命名清晰，注释充分 |
| **视图绑定** | ✅ 完整 | XAML 中所有绑定在 ViewModel 中均有实现 |

### 7.2 技术栈亮点

1. **PeriodicTimer** — 替代传统 Timer，避免回调重入
2. **ConcurrentQueue + DispatcherTimer** — 经典生产者-消费者批量刷新模式
3. **合并去重字典** — 相同 ID 报文只保留最新，减少 UI 压力
4. **CollectionView 筛选快照** — 避免输入过程中实时筛选卡顿
5. **竞态保护（CTS）** — 快速切换硬件时取消上一次操作
6. **fire-and-forget 销毁** — 避免 UI 线程死锁
7. **Prism 导航生命周期** — `INavigationAware` + `IDestructible` + `IRegionMemberLifetime` 完整支持

---

## 八、修正策略优先级

| 优先级 | 问题 | 修复工作量 | 预期收益 |
|--------|------|-----------|---------|
| 🟡 中 | MergeKey 字符串 GC 压力 | 中 | 极端场景性能 |
| 🟢 低 | CleanupStaleMessages 两次遍历 | 小 | 微优化 |
| 🟢 低 | 速率统计用同步 Invoke | 极小 | 代码规范 |
| 🟢 低 | 筛选逻辑重复 | 小 | 代码可维护性 |
| 🟢 低 | ToolbarButtonGroupLeft/RightStyle 重复模板 | 小 | 代码可维护性 |