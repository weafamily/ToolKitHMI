# CanToolViewModel 集成指南

本文档说明如何将新的 CAN 服务架构集成到 `CanToolViewModel` 中，
将页面交互参数（驱动类型、通道、波特率等）映射到架构组件。

---

## 一、依赖注入

### 1.1 注册服务

在 Prism 的容器（如 App.xaml.cs 或 Module 初始化）中注册：

```csharp
// App.xaml.cs 或 Module 初始化
protected override void RegisterTypes(IContainerRegistry containerRegistry)
{
    // 单例——整个应用共享一个工厂和管理器
    containerRegistry.RegisterSingleton<CanServiceFactory>();
    containerRegistry.RegisterSingleton<CanServiceManager>();

    // ViewModel 页面实例——非持久化，每次进入重新创建
    containerRegistry.Register<CanToolViewModel>();
}
```

### 1.2 ViewModel 构造函数注入

> **注意**：实际实现仅注入 `ILogService` 与 `ICanServiceManager`，**不依赖 `CanServiceFactory`**。
> `CanServiceManager` 内部已持有工厂实例并封装了硬件切换逻辑，ViewModel 无需直接访问工厂。

```csharp
public class CanToolViewModel : BindableBase, INavigationAware, IDestructible
{
    private readonly ILogService _log;
    private readonly ICanServiceManager _canManager;

    public CanToolViewModel(
        ILogService log,
        ICanServiceManager canManager)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
        // ...
    }
}
```

> **DI 注册**：`CanServiceFactory` 已由 `CanServiceManager` 内部持有，仅需注册 `CanServiceManager`（Singleton）。
> ViewModel 注册为非持久化实例（每次导航重新创建）。

---

## 二、驱动类型 → 硬件枚举映射

将 UI 的字符串选择映射到 `CanHardwareType`：

```csharp
private CanHardwareType? ParseHardwareType(string? typeName)
{
    return typeName?.ToUpperInvariant() switch
    {
        "KVASER" => CanHardwareType.KVASER,
        "TOSUN"  => CanHardwareType.TOSUN,
        "PCAN"   => null,  // 待扩展
        "ZLG"    => null,  // 待扩展
        "Vector" => null,  // 待扩展
        _        => null
    };
}
```

在 `SelectedDriverType` setter 中触发硬件切换：

```csharp
private string _selectedDriverType;
public string SelectedDriverType
{
    get => _selectedDriverType;
    set
    {
        if (SetProperty(ref _selectedDriverType, value))
            _ = SwitchHardwareAsync(value);
    }
}

private async Task SwitchHardwareAsync(string driverType)
{
    var hwType = ParseHardwareType(driverType);
    if (hwType == null)
    {
        _log.Warn($"[CAN] 不支持的驱动类型: {driverType}");
        return;
    }
    try
    {
        await _canManager.SwitchHardwareAsync(hwType.Value);

        // 切换后刷新波特率选项
        CanBaudrates.Clear();
        foreach (var rate in _canManager.GetBaudrates(false))
            CanBaudrates.Add(rate.DisplayName);

        CanfdBaudrates.Clear();
        foreach (var rate in _canManager.GetBaudrates(true))
            CanfdBaudrates.Add(rate.DisplayName);

        _log.Info($"[CAN] 硬件切换成功: {driverType}");
    }
    catch (Exception ex)
    {
        _log.Error($"[CAN] 硬件切换失败: {ex.Message}");
    }
}
```

---

## 三、通道/波特率 → CanChannelConfig（原型模式）

`CanChannelConfig` 支持 `ICloneable` 原型复制和链式 `WithXxx` 方法：

```csharp
private CanChannelConfig BuildChannelConfig()
{
    // 从 UI 字符串解析
    int channel = int.TryParse(SelectedCanChannel?.Replace("Channel ", ""), out var ch) ? ch : 0;
    int baud = ParseBaudrate(SelectedCanBaudrate);   // "500K" → 500000 (bps)
    int fdbaud = ParseBaudrate(SelectedCanfdBaudrate); // "2M" → 2000000 (bps)

    // 使用原型创建：从默认模板克隆并修改
    var defaultConfig = new CanChannelConfig(
        channelNumber: 0,
        baudrate: 500000,
        fdBaudrate: 2000000,
        isCanFdEnabled: CanfdSupported,
        enableBitRateSwitch: BrsEnabled);

    // WithXxx 返回新实例（原型模式）
    return defaultConfig
        .WithChannel(channel)
        .WithBaudrate(baud);
}

private static int ParseBaudrate(string? display)
{
    if (string.IsNullOrEmpty(display)) return 500000;
    display = display.ToUpperInvariant()
        .Replace("K", "000")
        .Replace("M", "000000")
        .Replace("_", "")
        .Replace("P60", "");  // "2M_60P" → 2000000
    return int.TryParse(display, out var v) && v > 0 ? v : 500000;
}
```

---

## 四、总线开关 → Connect/Disconnect

`ToggleBusCommand` 从占位实现改为真实连接：

```csharp
private async void ToggleBus()
{
    if (IsBusOn)
    {
        // 关闭总线
        try
        {
            var ch = _canManager.GetConnectedChannel();
            if (ch >= 0)
                await _canManager.DisconnectChannelAsync(ch);
            IsBusOn = false;
            _log.Info("[CAN] 总线已关闭");
        }
        catch (Exception ex)
        {
            _log.Error($"[CAN] 关闭总线失败: {ex.Message}");
        }
    }
    else
    {
        // 开启总线
        try
        {
            var config = BuildChannelConfig();

            // 注册观察者（接收报文）
            AttachMessageObserver();
            await _canManager.ConnectChannelAsync(config);

            IsBusOn = true;

            // 启动速率统计
            StartRateCounter();

            _log.Info($"[CAN] 总线已开启 | {config}");
        }
        catch (CanServiceException ex)
        {
            _log.Error($"[CAN] 开启总线失败 (错误码={ex.ErrorCode}): {ex.Message}");
        }
        catch (Exception ex)
        {
            _log.Error($"[CAN] 开启总线失败: {ex.Message}");
        }
    }
}
```

---

## 五、报文接收 → 观察者模式 + 批量刷新

> **重要**：观察者回调在硬件接收线程触发，**绝对不要**在回调中直接 `Dispatcher.Invoke` 逐条添加到 UI 集合——
> 高频报文（5000+ 帧/秒）会导致 UI 严重卡顿。正确做法是采用**生产者-消费者 + 批量刷新**模式：
> 接收线程仅入队 `ConcurrentQueue`，UI 线程的 `DispatcherTimer` 每 50ms 批量出队合并后一次性添加。

```csharp
private ICanMessageObserver? _observer;
private readonly ConcurrentQueue<CanMessageModel> _messageQueue = new();
private readonly ConcurrentDictionary<string, CanMessageModel> _mergeDict = new();
private readonly object _mergeLock = new();
private DispatcherTimer? _batchTimer;
private const int BatchIntervalMs = 50;
private const int MaxMessages = 10000;
private int _isFlushing;  // 0=空闲, 1=刷新中

private void AttachMessageObserver()
{
    if (_observer != null) return;

    _observer = ObserverExtensions.CreateMessageObserver(
        id: $"CanTool_{GetHashCode():X8}",
        onMessageReceived: OnMessageReceived,
        onChannelStatus: OnChannelStatusChanged);

    _canManager.AttachObserver(_observer);

    // 启动批量刷新定时器（UI 线程，Background 优先级）
    _batchTimer = new DispatcherTimer(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(BatchIntervalMs)
    };
    _batchTimer.Tick += (_, _) => FlushMessages();
    _batchTimer.Start();
}

/// <summary>观察者回调（接收线程）— 仅入队，不做任何 UI 操作</summary>
private void OnMessageReceived(object sender, CanMessage message)
{
    try
    {
        var model = MapToViewModel(message);
        model.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}";
        _messageQueue.Enqueue(model);
        Interlocked.Increment(ref _totalMessageCount);
    }
    catch (Exception ex)
    {
        // 单条消息处理失败不应中断整个观察者链
        Debug.WriteLine($"[CAN] OnMessageReceived 处理失败: {ex.Message}");
    }
}

/// <summary>批量刷新到 UI（UI 线程，每 50ms 触发一次）</summary>
private void FlushMessages()
{
    if (_messageQueue.IsEmpty || Interlocked.Exchange(ref _isFlushing, 1) != 0)
        return;

    // 1. 快速出队所有待处理消息（UI 线程，μs 级）
    var batch = new List<CanMessageModel>(_messageQueue.Count);
    while (_messageQueue.TryDequeue(out var model))
        batch.Add(model);

    // 2. 合并去重在后台线程执行，UI 线程不阻塞
    Task.Run(() =>
    {
        try
        {
            var toAdd = new List<CanMessageModel>();

            foreach (var model in batch)
            {
                lock (_mergeLock)
                {
                    // 已存在相同 MergeKey → 更新计数与最新数据
                    if (_mergeDict.TryGetValue(model.MergeKey, out var existing))
                    {
                        existing.Count++;
                        existing.RawData = model.RawData;
                        existing.Timestamp = model.Timestamp;
                        existing.Length = model.Length;
                        existing.LastUpdated = DateTime.Now;
                    }
                    // 新 MergeKey → 加入字典并标记为待添加
                    else
                    {
                        model.Count = 1;
                        model.LastUpdated = DateTime.Now;
                        _mergeDict[model.MergeKey] = model;
                        toAdd.Add(model);
                    }
                }
            }

            // 3. 仅最后的 AddRange 操作调度到 UI 线程（低优先级）
            if (toAdd.Count > 0 && Application.Current != null
                && !Application.Current.Dispatcher.HasShutdownStarted)
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    // 批量添加，仅触发一次 CollectionChanged 通知
                    Messages.AddRange(toAdd);

                    // 维护上限（同步移除字典中的对应项，避免内存泄漏）
                    while (Messages.Count > MaxMessages)
                    {
                        lock (_mergeLock)
                        {
                            if (Messages[0].MergeKey != null)
                                _mergeDict.TryRemove(Messages[0].MergeKey, out _);
                        }
                        Messages.RemoveAt(0);
                    }
                }, DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CAN] FlushMessages 合并失败: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isFlushing, 0);
        }
    });
}
```

**关键设计点**：

| 设计点 | 说明 |
|---|---|
| `ConcurrentQueue` 入队 | 无锁、纳秒级，接收线程零阻塞 |
| `DispatcherTimer` 50ms 批量 | 20 FPS 刷新，平衡流畅度与 CPU 占用 |
| `Interlocked.Exchange` 防重入 | 避免上一轮未完成时重复执行 |
| `AddRange` 批量添加 | 仅触发一次 `CollectionChanged`，避免 N 次通知 |
| 合并去重 | 相同 `MergeKey`（通道+ID+方向）只保留一条，计数累加 |
| `try/catch` 隔离 | 单条消息异常不影响观察者链 |

**反模式（禁止使用）**：

```csharp
// ❌ 禁止：逐条 Dispatcher.Invoke — 高频报文会卡死 UI
onMessageReceived: (sender, msg) =>
{
    Application.Current.Dispatcher.Invoke(() => Messages.Add(model));
};

// ❌ 禁止：回调中直接操作 ObservableCollection — 跨线程异常
onMessageReceived: (sender, msg) => Messages.Add(model);
```

---

## 六、发送报文 → 策略模式自动选择

`SendMessageCommand` 利用工厂模式 + 策略模式：

```csharp
private async void SendMessage()
{
    try
    {
        var channel = int.TryParse(SendChannel, out var ch) ? ch : 0;
        var id = ParseHexId(SendId);
        var data = ParseHexData(SendData);
        // 协议格式来自发送面板（CanFrameFormat.CAN / CANFD）；标准/扩展 ID 由 SendIsExtended 单独表达
        var isCanFd = SendFrameFormat == CanFrameFormat.CANFD || data.Length > 8;
        var frameFormat = SendFrameFormat;

        var message = new CanMessage(
            timestampUs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000,
            channel: channel,
            id: (uint)id,
            data: data,
            direction: CanDirection.Tx,
            frameFormat: frameFormat,
            isCanFd: isCanFd,
            bitRateSwitch: isCanFd && BrsEnabled);

        // 发送 — 策略自动选择（标准 CAN / CAN FD）
        var success = await _canManager.SendAsync(message);

        if (success)
            _log.Info($"[CAN] 发送成功 | ID=0x{message.Id:X} DLC={message.Dlc}");
        else
            _log.Warn($"[CAN] 发送失败");
    }
    catch (CanServiceException ex)
    {
        _log.Error($"[CAN] 发送异常: {ex.Message} (错误码={ex.ErrorCode})");
    }
}

private static int ParseHexId(string? hex)
{
    if (string.IsNullOrEmpty(hex)) return 0;
    hex = hex.Trim();
    if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        hex = hex[2..];
    return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var id) ? id : 0;
}

private static byte[] ParseHexData(string? text)
{
    if (string.IsNullOrEmpty(text)) return Array.Empty<byte>();
    var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return parts.Select(p => Convert.ToByte(p, 16)).ToArray();
}
```

---

## 六之一、周期发送（10/20ms 高频节拍）

周期发送由 `PeriodicLoopRunner`（后台 `PeriodicTimer`）驱动，不占 UI 线程，因此下限取 **10ms**（0x320 等实车周期帧为 10/20ms；UI 批量刷新仍为 100ms）。要点：

| 机制 | 行为 | 常量 |
|---|---|---|
| 组帧缓存 | 发送配置（通道/CanId/DLC/Data/帧类型/BRS/FD）不变时复用已解析帧，避免每拍重复 Hex 解析与数组分配 | `TxFrameKey` / `PreparedTxFrame` |
| 超时不重试 | 周期帧传 `AllowTimeoutRetry=false`：驱动 `canERR_TIMEOUT` 直接计失败，避免同一周期发两帧 | `CanMessage.AllowTimeoutRetry` |
| 失败熔断 | 连续失败 ≥5 次**且**持续 ≥200ms 才自动停止并取消勾选（10ms 节拍下短暂抖动不误停）；同一轮只报一次 Error | `PeriodicFailBreaker=5`、`PeriodicFailBreakerWindowMs=200` |
| 积压保护 | 发送队列积压 >200 帧跳过本拍；持续积压 ≥5s 判定发送停滞并停止（防"假运行"） | `PeriodicMaxQueueBacklog=200`、`PeriodicBacklogStallMs=5000` |
| 日志降频 | 成功日志首拍 + 每 100 拍一条汇总；截断/DLC 告警按签名只记一次 | `PeriodicSuccessLogEvery=100` |
| 轮次守卫 | `_periodicRunId` 随启停自增，在途 tick 与熔断回调校验轮次，避免停止/重启过渡期误发或误停新一轮 | `runId` |
| 运行中编辑 | 仅锁定发送配置（CanId/DLC/帧类型，`IsSendConfigEditable`）；数据（`SendData`）仍可实时修改 | — |

---

## 六之二、Trace 回放与离线预览（输出端分叉）

在线回放（Replay to Bus）与离线预览（Preview Trace）是两个独立入口、独立状态，但共用同一调度内核
`CanTraceReplayService`：时间轴、倍速、循环、暂停、通道/ID 过滤完全一致，只有"帧去哪"由
`ICanTraceReplayOutput` 决定。

```csharp
// 在线回放：保持原语义，必须 Bus On，帧经 SendAsync 发总线
replayService.Start(options);                       // 内部等价于 BusReplayOutput

// 离线预览：不要求总线，帧只回调给 UI 渲染
replayService.Start(options, new PreviewReplayOutput(frame => EnqueuePreviewFrame(frame)));
```

| 关注点 | 在线回放 | 离线预览 |
|---|---|---|
| 入口 | 右键 `Replay` / `Stop Replay` | 右键 `Preview Trace` / `Stop Preview` / `Exit Preview` |
| 总线 | 必须 `IsBusOn`，否则提示「请先打开总线」 | 不校验总线，绝不调用 `SendAsync` |
| 输出端 | `BusReplayOutput` → `CanTraceFrameMapper` → `ICanServiceManager.SendAsync` | `PreviewReplayOutput` → VM 回调 |
| 表格数据源 | `Messages` | `PreviewMessages`（`DisplayedMessages` 切换） |
| 副作用 | 发送总线；失败计 `FailedFrames` | 不发送、不写 Trace、不做 J1939 重组 |
| 停止行为 | 显示已停止/完成与失败数 | 保留已渲染行；`Exit Preview` 才切回实时表格 |

实现要点：

- 帧→消息模型只在服务层由 `CanTraceFrameMapper` 完成（在线）；预览在 VM 内构造 `CanMessageModel`，
  时间列使用相对本次预览首帧的 `T+` 时间，保留记录中的 Tx/Rx 方向，`Count` 恒为 1（不合并）。
- 回放后台线程只把预览模型写入 `ConcurrentQueue`；`DispatcherTimer`（100ms）批量落入
  `PreviewMessages`，超过 10000 行裁掉最旧行，避免高频预览阻塞 UI。
- 在线/离线互斥：`IsPreviewMode` 为真时拒绝启动在线回放；在线回放进行中拒绝启动预览。
- `Exit Preview` 只切换表格数据源，不清空实时 `Messages`；停止预览也不会删除已渲染的预览行。
- 过滤条件（通道/ID）、倍速、循环在两种模式下共用同一组属性，切换模式不需要重复配置。

---

## 七、页面生命周期（资源清理）

> **重要**：`Destroy` 由 Prism 在 UI 线程同步调用。`DisconnectChannelAsync` 是异步方法，
> **绝对不要**直接 `.GetAwaiter().GetResult()` 同步等待——当异步方法内部需要切换回 UI 线程时会**死锁**。
> 正确做法是用 `Task.Run` 卸载到线程池后再同步等待。

```csharp
public void Destroy()
{
    _log.Warn($"[{nameof(CanToolViewModel)}] Destroy — ViewModel 被销毁");

    try
    {
        // 1. 停止周期发送
        StopPeriodic();

        // 2. 关闭总线（用 Task.Run 卸载到线程池，避免 UI 线程 sync-over-async 死锁）
        if (IsBusOn)
        {
            try
            {
                var ch = _canManager.GetConnectedChannel();
                if (ch >= 0)
                    // ✅ 正确：Task.Run 卸载后同步等待
                    Task.Run(async () => await _canManager.DisconnectChannelAsync(ch))
                        .GetAwaiter().GetResult();

                // ❌ 禁止：UI 线程直接同步等待异步方法 — 会死锁
                // _canManager.DisconnectChannelAsync(ch).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _log.Warn($"[CAN] 断开连接异常: {ex.Message}");
            }
            IsBusOn = false;
        }

        // 3. 注销观察者（停止批量刷新定时器 + 注销 CAN 观察者）
        DetachMessageObserver();

        // 4. 停止速率统计
        StopRateCounter();
    }
    catch (Exception ex)
    {
        _log.Error($"[{nameof(CanToolViewModel)}] Destroy 异常: {ex.Message}");
    }

    // 5. 清空报文列表（批量清空，避免逐条通知）
    Messages.ClearItemsBatch();
}
```

**sync-over-async 死锁原理**：

```
UI 线程调用 Destroy()
  → 同步等待 DisconnectChannelAsync()
    → 异步方法内部 await 某操作， continu­ation 需要回到 UI 线程
      → UI 线程正被 Destroy 阻塞，无法执行 continuation
        → 死锁
```

`Task.Run` 将异步方法卸载到线程池执行，continuation 在线程池线程完成，不依赖 UI 线程，从而避免死锁。

---

## 八、注意事项

### 8.1 线程安全
- 所有 `CanServiceManager` 方法都是线程安全的
- 观察者回调来自后台接收线程，**禁止**直接访问 `ObservableCollection`，必须通过批量刷新机制（见 8.4）调度到 UI 线程
- `CanChannelConfig` 是不可变类型，可安全跨线程使用

### 8.2 异常处理
- 所有硬件操作都可能抛出 `CanServiceException`，携带 `ErrorCode` 和 `HardwareType`
- 观察者中的异常被 `CanMessageSubject` 隔离，不影响其他观察者
- 建议在 `ToggleBus` / `SendMessage` 中 catch 并记录日志
- 观察者回调内必须 `try/catch`，单条消息处理失败不应中断观察者链

### 8.3 边界条件
- 切换硬件前自动断开旧连接，且激活新驱动后强制其重枚举设备通道（`CanServiceManager.SwitchHardwareAsync` 内部处理；后者覆盖"非激活驱动期间发生的热插拔"）
- 列表超过 10000 条自动裁剪（防内存溢出）
- 通道号 0-31 边界由 `CanChannelConfig` 构造函数保证
- 数据长度 1-64 字节由 `CanMessage` 构造函数保证

### 8.4 批量刷新机制（高频报文必备）

CAN 总线在高负载下可达 5000+ 帧/秒，若每帧都通过 `Dispatcher.Invoke` 添加到 UI 集合，会导致：

| 问题 | 原因 |
|---|---|
| UI 卡顿 | 每帧一次 `Dispatcher.Invoke` = 5000 次/秒跨线程调度 |
| 输入延迟 | UI 线程被 CollectionChanged 通知淹没，无法响应用户输入 |
| 内存膨胀 | 每条消息一个 `CanMessageModel` 对象，GC 压力大 |

**正确模式**：生产者-消费者 + 批量刷新（三阶段流水线）

```
接收线程              UI 线程（50ms Timer）       后台线程（Task.Run）
   │                       │                          │
   ├─ OnMessageReceived    ├─ FlushMessages           ├─ 合并去重
   │   └─ ConcurrentQueue  │   ├─ 批量出队（μs 级）    │   ├─ _mergeDict 查询
   │      .Enqueue(model)  │   └─ Task.Run 派发 ───→  │   ├─ 已存在 → Count++
   │                       │                          │   └─ 新项 → toAdd.Add
   │                       │   ←── Dispatcher.Invoke ─┤
   │                       │   ├─ Messages.AddRange    │
   │                       │   └─ 维护 MaxMessages     │
   └─ 零阻塞                └─ 20 FPS 刷新              └─ UI 线程不阻塞
```

三阶段流水线让 UI 线程仅负责"出队（μs 级）+ AddRange（一次通知）"，合并去重的重活交给后台线程。

**关键参数**：

| 参数 | 推荐值 | 说明 |
|---|---|---|
| `BatchIntervalMs` | 50ms | 20 FPS 刷新，平衡流畅度与 CPU |
| `MaxMessages` | 10000 | 防内存溢出，超出时移除最旧消息 |
| `StaleTimeoutMs` | 900000 | 15 分钟（900000 ms）未更新的报文标记为过期 |

**合并去重策略**：

相同 `MergeKey`（通道 + CAN ID + 方向）的报文只保留一条，`Count` 字段累加。这样 5000 帧/秒的相同 ID 报文在 UI 上只显示一行，避免列表爆炸。

**反模式汇总**（禁止使用）：

```csharp
// ❌ 逐条 Dispatcher.Invoke — 高频报文卡死 UI
Application.Current.Dispatcher.Invoke(() => Messages.Add(model));

// ❌ 回调中直接操作 ObservableCollection — 跨线程异常
Messages.Add(model);

// ❌ 在 Destroy 中直接 .GetAwaiter().GetResult() — sync-over-async 死锁
_canManager.DisconnectChannelAsync(ch).GetAwaiter().GetResult();
```
