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

```csharp
public class CanToolViewModel : BindableBase, INavigationAware, IDestructible
{
    private readonly ILogService _log;
    private readonly CanServiceManager _canManager;
    private readonly CanServiceFactory _factory;
    private IDisposable? _periodicTimer;
    private CancellationTokenSource? _receiveCts;

    public CanToolViewModel(
        ILogService log,
        CanServiceManager canManager,
        CanServiceFactory factory)
    {
        _log = log;
        _canManager = canManager;
        _factory = factory;
        // ...
    }
}
```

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
    int baud = ParseBaudrate(SelectedCanBaudrate);   // "500K" → 500000
    int fdbaud = ParseBaudrate(SelectedCanfdBaudrate); // "2M" → 2000000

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

## 五、报文接收 → 观察者模式

实现 `ICanMessageObserver` 接收硬件消息推送：

```csharp
private ICanMessageObserver? _observer;

private void AttachMessageObserver()
{
    // 复用已注册的观察者
    if (_observer != null) return;

    _observer = ObserverExtensions.CreateMessageObserver(
        id: $"CanTool_{GetHashCode()}",
        onMessageReceived: (sender, msg) =>
        {
            // 回调在接收线程，需调度到 UI 线程
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                // 转换为 UI 模型
                var model = new CanMessageModel
                {
                    // 映射字段...
                };
                Messages.Add(model);

                // 维护列表上限（防内存溢出）
                while (Messages.Count > 10000)
                    Messages.RemoveAt(0);
            });
        },
        onChannelStatus: (sender, status) =>
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (status.State == ChannelConnectionState.Faulted)
                {
                    _log.Error($"[CAN] 通道 {status.ChannelNumber} 故障: {status.ErrorMessage}");
                    IsBusOn = false;
                }
            });
        });

    _canManager.AttachObserver(_observer);
}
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
        var isCanFd = data.Length > 8;
        var frameType = SendFrameType == "Extended"
            ? CanFrameType.Extended
            : CanFrameType.Standard;

        var message = new CanMessage(
            timestampUs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000,
            channel: channel,
            id: (uint)id,
            data: data,
            direction: CanDirection.Tx,
            frameType: frameType,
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

## 七、页面生命周期（资源清理）

```csharp
public void Destroy()
{
    // 1. 关闭总线
    if (IsBusOn)
    {
        var ch = _canManager.GetConnectedChannel();
        if (ch >= 0)
            _canManager.DisconnectChannelAsync(ch).GetAwaiter().GetResult();
        IsBusOn = false;
    }

    // 2. 停止周期定时器
    _periodicTimer?.Dispose();

    // 3. 注销观察者
    if (_observer != null)
    {
        _canManager.DetachObserver(_observer);
        _observer = null;
    }

    // 4. 清空列表
    Messages.Clear();
    _log.Warn($"[{nameof(CanToolViewModel)}] Destroy — 资源已释放");
}
```

---

## 八、注意事项

### 8.1 线程安全
- 所有 `CanServiceManager` 方法都是线程安全的
- 观察者回调可能来自后台线程，**必须** `Dispatcher.Invoke` 访问 UI 集合
- `CanChannelConfig` 是不可变类型，可安全跨线程使用

### 8.2 异常处理
- 所有硬件操作都可能抛出 `CanServiceException`，携带 `ErrorCode` 和 `HardwareType`
- 观察者中的异常被 `CanMessageSubject` 隔离，不影响其他观察者
- 建议在 `ToggleBus` / `SendMessage` 中 catch 并记录日志

### 8.3 边界条件
- 切换硬件前自动断开旧连接
- 列表超过 10000 条自动裁剪（防内存溢出）
- 通道号 0-31 边界由 `CanChannelConfig` 构造函数保证
- 数据长度 1-64 字节由 `CanMessage` 构造函数保证
