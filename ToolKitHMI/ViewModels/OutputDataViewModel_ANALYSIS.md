# OutputDataViewModel 架构分析

> 生成日期：2026-08-02
> 分析对象：`ToolKitHMI/ViewModels/OutputDataViewModel.cs`
> 配套视图：`ToolKitHMI/Views/OutputDataView.xaml`、`ToolKitHMI/Styles/OutputDataCardStyles.xaml`
> 依赖服务：`ILogService`、`ICanServiceManager`

---

## 一、功能总览

`OutputDataViewModel` 是实时输出数据页面的 ViewModel，承担双向职责：一方面监听 ECU 上行的**监控帧**（Rx），按 `MonitorByteIdx/MonitorBitOffset` 解析各位状态并以卡片绿色边框反馈；另一方面响应用户点击卡片，构造**测试帧**（Tx）下发到 ECU，支持 DIG（按位置 1/清 0）与 PWM（按字节随机占空比/0x00）两种控制模式。`KeepAlive=false`，每次导航进入时先 `ClearAllOutputs` 清空所有输出状态并发送全 0 清空报文，确保默认不输出。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **配置加载** | 从 `output.json` 加载信号/监控帧/测试帧配置 | `LoadConfiguration`、`FindConfigPath`、`_frameConfig` |
| **双映射表构建** | `_signalMap`（监控帧 Rx 解析）+ `_testFrameMap`（测试帧 Tx 元信息） | `_signalMap`、`_testFrameMap` |
| **卡片集合** | 瀑布流卡片数据源，每张卡片携带测试帧发送信息 | `Cards: ObservableCollection<OutputDataCardModel>` |
| **CAN 观察者** | 注册匿名观察者监听监控帧 CanId | `_canObserver`、`OnNavigatedTo`、`DetachObserver` |
| **卡片点击命令** | 切换 `IsSelected` → 修改缓存位 → 发送测试帧 | `CardClickCommand: DelegateCommand<OutputDataCardModel>` |
| **测试帧数据缓存** | 按 `TestCanId` 缓存当前数据，避免同 CanId 多卡片相互覆盖 | `_testFrameDataMap: Dictionary<uint, byte[]>` |
| **输出清空** | 导航进入时重置 UI + 清空缓存 + 发送全 0 报文 | `ClearAllOutputs`、`SendClearFramesAsync` |
| **发送失败回滚** | 异步发送失败时回滚 UI 状态 + 缓存位，保持一致性 | `RollbackCardState` |

### 1.2 依赖注入关系

```
OutputDataViewModel
├── ILogService              ← 日志服务（条件编译 ENABLE_LOG_OUTPUTDATA 控制 Debug/Info/Warn）
└── ICanServiceManager       ← CAN 服务管理器（门面）
    ├── IsAvailable          ← 发送/清空前置检查
    ├── GetConnectedChannel  ← 获取已连接通道号
    ├── AttachObserver       ← 注册匿名观察者（监听监控帧）
    ├── DetachObserver       ← 注销观察者
    └── SendAsync            ← 发送测试帧 / 清空帧（经队列+流控）
```

---

## 二、生命周期与资源管理

### 2.1 持久化策略

- **KeepAlive**: `false`（`IRegionMemberLifetime.KeepAlive => false`）
- **生命周期**: 导航期间（离开 Region 即销毁实例）
- **清理机制**: `OnNavigatedFrom` 取消观察者订阅 + 熄灭所有卡片；`Destroy` 兜底重复清理
- **IsNavigationTarget**: 始终返回 `true`，允许重复导航到同类型页面

> ⚠️ **注**：类头 XML 注释写明"持久化页面：切换视图时不销毁，保持数据采集持续运行"，但 `KeepAlive => false` 实际为非持久化。注释与代码存在不一致，以代码为准：每次离开页面后 ViewModel 实例会被销毁，下次进入时重新构造并执行 `ClearAllOutputs`。

### 2.2 资源释放

按 AGENTS.md §4.1 顺序，`Destroy` 执行如下清理（与 `OnNavigatedFrom` 共用 `DetachObserver`）：

| 步骤 | 操作 | 说明 |
|------|------|------|
| 1 | `DetachObserver()` | 注销 CAN 观察者，置 `_canObserver = null` |
| 2 | 遍历 `Cards` 置 `IsRunning = false` | 熄灭所有信号卡片（监控反馈状态） |

**说明**：本 ViewModel 不持有 CTS / Timer / 后台 Task。`_testFrameDataMap` 为托管对象，无需显式释放。`SendTestFrameAsync` / `SendClearFramesAsync` 采用 fire-and-forget 模式（`_ = SendTestFrameAsync(...)`），不保存 Task 引用，依赖 ViewModel 存活期间完成；若导航离开时仍有未完成发送，`ICanServiceManager.SendAsync` 内部队列会处理后续。`Destroy` 与 `OnNavigatedFrom` 形成双重清理保障，`DetachObserver` 内部幂等。

---

## 三、核心命令与属性

### 3.1 命令列表

| 命令 | 功能 | CanExecute 条件 |
|------|------|----------------|
| `CardClickCommand` | 卡片点击：切换 ON/OFF → 修改缓存位 → 异步发送测试帧 | 无显式 `CanExecute`，方法内部检查 `IsAvailable` + `GetConnectedChannel() >= 0`，不满足则 Warn 并直接返回（不切换状态） |

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `Cards` | `ObservableCollection<OutputDataCardModel>` | 瀑布流卡片集合，绑定到 `ItemsControl.ItemsSource` |
| `CardClickCommand` | `DelegateCommand<OutputDataCardModel>` | 卡片点击命令，参数为被点击的卡片模型 |
| `KeepAlive` | `bool` (只读) | `IRegionMemberLifetime` 实现，固定 `false` |
| `_frameConfig` | `OutputFrameConfig?` | 反序列化后的整体配置（Frames + TestFrames + Signals） |
| `_signalMap` | `Dictionary<uint, List<SignalParseInfo>>?` | 监控帧 `CanId → 信号解析信息` 映射（用 `MonitorByteIdx/MonitorBitOffset`） |
| `_testFrameMap` | `Dictionary<int, (uint CanId, bool IsCanFd, int DataLength)>?` | `TestFrameIndex → 测试帧元信息` 查找表 |
| `_testFrameDataMap` | `Dictionary<uint, byte[]>` | `TestCanId → 当前数据缓存`，同 CanId 多卡片共享一帧 |
| `_canObserver` | `ICanMessageObserver?` | 匿名观察者引用，用于注销 |
| `_jsonOptions` | `static JsonSerializerOptions` | JSON 反序列化选项，全局共享避免重复分配 |

### 3.3 卡片模型绑定（`OutputDataCardModel`）

| 绑定属性 | XAML 目标 | 说明 |
|----------|-----------|------|
| `CanInfo` | SubTitle TextBlock | 显示测试帧位置 `0x{CanId} Byte{X}.{Y}`（DIG）或 `0x{CanId} Byte{X}`（PWM） |
| `EnumId` | 小号 TextBlock | 信号枚举名 |
| `Description` | 主 TextBlock | 中文描述 |
| `StatusDotBrush` | Ellipse Fill | 右上角状态点：`IsSelected`=ON 绿色 / OFF 灰色 |
| `CardBorderBrush` | Border BorderBrush | 卡片边框：`IsRunning`（监控反馈）ON 绿色 / 浅灰 |
| `PwmDutyText` | 右下角 TextBlock | PWM 占空比文本（如 `50%`），仅 `IsPwm=true` 可见 |
| `CardClickCommand` | `b:InvokeCommandAction`（EventTrigger MouseLeftButtonUp） | 通过 `RelativeSource AncestorType=ItemsControl` 绑定到父级 DataContext 的命令，`CommandParameter={Binding}` 传递当前卡片 |

---

## 四、工作流详解

### 4.1 配置加载与双映射表构建

```
构造函数
    │
    ▼
LoadConfiguration()
    │
    ├── FindConfigPath()
    │   ├── 候选 1: {BaseDirectory}/Files/output.json
    │   └── 上溯 4 级目录查找 output.json
    │
    ├── 优先外部文件 → 否则回退嵌入式资源 Files.output.json
    │
    ├── JsonSerializer.Deserialize<OutputFrameConfig>
    │   ├── 校验 Signals 非空
    │   └── 校验 Frames 非空
    │
    ├── frameByIndex = Frames.ToDictionary(FrameIndex)        ← 监控帧查找
    │
    ├── 构建 _testFrameMap: TestFrameIndex → (CanId, IsCanFd, DataLength)
    │
    ├── Signals.OrderBy(FrameIndex).ThenBy(MonitorByteIdx).ThenBy(MonitorBitOffset)
    │
    └── 遍历 sorted 信号
        ├── 跳过 FrameIndex 未匹配的信号（Warn）
        ├── _signalMap[canId].Add(SignalParseInfo { CardIndex, MonitorByteIdx, MonitorBitOffset })
        ├── 查找 _testFrameMap 获取测试帧元信息（默认 DataLen=64）
        ├── 生成 CanInfo 字符串
        │   ├── DIG: "0x{testCanId:X} Byte{TestByteIdx}.{TestBitOffset}"
        │   └── PWM: "0x{testCanId:X} Byte{TestByteIdx}"  ← 不显示 bit
        └── Cards.Add(new OutputDataCardModel { ... TestCanId, TestByteIdx, TestBitOffset, IsPwm, TestDataLen, IsCanFdFrame })
            └── cardIndex++ （独立计数器，保持与 Cards 索引对齐）
```

**设计亮点**：
- **监控帧与测试帧分离**：`_signalMap` 用 `MonitorByteIdx/MonitorBitOffset` 解析 Rx 反馈，`_testFrameMap` + 卡片字段用 `TestByteIdx/TestBitOffset` 构造 Tx，两套位置信息互不干扰。
- **CanInfo 显示测试帧位置**：让用户直观看到点击会修改哪一帧的哪一位。
- **PWM 与 DIG 分支显示**：PWM 按字节控制不显示 bit，DIG 按位控制显示 `ByteX.Y`。

### 4.2 页面激活：清空输出 + 注册观察者

```
OnNavigatedTo(navigationContext)
    │
    ├── ClearAllOutputs()                    ← 每次进入都执行（确保默认不输出）
    │   ├── 1. 遍历 Cards 重置 IsSelected=false, PwmDutyCycle=0
    │   ├── 2. _testFrameDataMap.Clear()
    │   └── 3. 若 CAN 可用 + 有通道 + 有测试帧配置
    │       └── _ = SendClearFramesAsync(channel)   ← fire-and-forget
    │
    └── 注册观察者（仅首次，幂等）
        ├── _canObserver == null && IsAvailable && _signalMap 非空
        ├── CreateMessageObserver(id, onMessageReceived, onChannelStatus)
        ├── AttachObserver(_canObserver)
        └── catch → LogError + _canObserver = null
```

### 4.3 清空输出帧发送

```
SendClearFramesAsync(channel)
    │
    ├── snapshot = _testFrameMap?.ToList() ?? new()   ← M-8/M-23 修复：快照防并发修改
    │   └── catch: LogError + return
    │
    └── foreach kv in snapshot:
        ├── dataLen <= 0 → 默认 64
        ├── data = new byte[dataLen]                  ← 全 0
        ├── new CanMessage(STD, isCanFd, bitRateSwitch=isCanFd)
        ├── await _canManager.SendAsync(message)
        │   ├── success → Info 日志
        │   └── fail → Warn 日志
        └── catch → LogError（单帧失败不影响后续帧）
```

**设计亮点**：对 `_testFrameMap` 做快照（`ToList()`），防止迭代过程中配置重新加载导致集合被修改异常。

### 4.4 卡片点击：切换状态 + 发送测试帧

```
ExecuteCardClick(card)
    │
    ├── card == null → return
    ├── !_canManager.IsAvailable → Warn + return（不切换状态）
    ├── channel = GetConnectedChannel(); channel < 0 → Warn + return
    │
    ├── card.IsSelected = !card.IsSelected
    ├── turnOn = card.IsSelected
    │
    ├── 获取/初始化 _testFrameDataMap[card.TestCanId] 缓存
    │   ├── dataLen 上限保护：>64 → 64
    │   └── cached.Length != dataLen → new byte[dataLen]
    │
    ├── data = (byte[])cached.Clone()                  ← 克隆避免直接修改缓存
    │
    ├── 修改当前卡片绑定的 Byte/Bit（不影响其它位）
    │   ├── turnOn && IsPwm  → data[ByteIdx] = Random(1,101); PwmDutyCycle=duty
    │   ├── turnOn && DIG    → data[ByteIdx] |= (1 << BitOffset)
    │   ├── !turnOn && IsPwm → data[ByteIdx] = 0x00; PwmDutyCycle=0
    │   └── !turnOn && DIG   → data[ByteIdx] &= ~(1 << BitOffset)
    │
    ├── _testFrameDataMap[card.TestCanId] = data       ← 更新缓存为最新发送数据
    │
    ├── new CanMessage(timestampUs=Stopwatch.GetTimestamp()/10, channel, id, data,
    │                  Tx, STD, isCanFd, bitRateSwitch=isCanFd)
    │   └── catch → LogError + return（状态已切换但未发送，需手动回滚？注：此处未回滚）
    │
    └── _ = SendTestFrameAsync(message, card, turnOn)  ← fire-and-forget
```

**设计亮点**：
- **同 CanId 数据共享缓存**：多个卡片绑定同一 `TestCanId` 的不同位时，`_testFrameDataMap` 保留其它卡片已设置的位状态，避免相互覆盖。
- **Clone 后修改**：从缓存克隆一份再修改，发送失败回滚时不破坏缓存原始状态。
- **CAN 可用性前置检查**：不可用则不切换 `IsSelected`，避免 UI 与实际发送状态不一致。
- **PWM 随机占空比**：`Random.Shared.Next(1, 101)` 生成 (0,100] 随机值，模拟真实 PWM 输出。

### 4.5 异步发送与失败回滚

```
SendTestFrameAsync(message, card, turnOn)
    │
    ├── try
    │   ├── success = await _canManager.SendAsync(message)
    │   ├── success
    │   │   └── Info 日志（ID/Ch/类型/位置/信号/Data 十六进制）
    │   └── !success
    │       ├── Warn 日志
    │       └── RollbackCardState(card, turnOn)
    │
    └── catch (Exception ex)
        ├── LogError
        └── RollbackCardState(card, turnOn)

RollbackCardState(card, turnOn)
    │
    └── Dispatcher.BeginInvoke(...)
        ├── card.IsSelected = !turnOn                  ← 回滚 UI 状态
        └── 回滚 _testFrameDataMap 中该卡片的 Byte/Bit + PWM 占空比
            ├── turnOn → 回滚为 OFF（PWM: 0x00/PwmDutyCycle=0；DIG: 清位）
            └── !turnOn → 回滚为 ON（PWM: 随机值；DIG: 置位）
```

**设计亮点**：发送失败时回滚 UI `IsSelected` + 缓存位状态 + PWM 占空比显示，保持三者一致性。回滚在 UI 线程执行，避免与卡片点击的 UI 修改竞争。

### 4.6 监控帧接收与位状态解析

```
硬件接收线程（ThreadPool）
    │
    ▼
HandleMessageReceived(sender, CanMessage)
    │
    ├── 过滤非 Rx 报文
    ├── map = _signalMap 局部缓存
    ├── !map.TryGetValue(message.Id, out signals) → return
    │
    ├── 在接收线程完成位运算（用 MonitorByteIdx/MonitorBitOffset）
    │   └── signalStates[i] = (CardIndex, bit == 1)
    │
    └── Dispatcher.BeginInvoke → Cards[idx].IsRunning = high
```

### 4.7 页面失活与销毁

```
OnNavigatedFrom / Destroy
    │
    ├── DetachObserver()                  ← 幂等
    └── 遍历 Cards 置 IsRunning = false   ← 熄灭监控反馈状态
```

**注**：失活/销毁时**不**重置 `IsSelected`，也不清空 `_testFrameDataMap`，因为 `KeepAlive=false` 时实例即被销毁，下次进入会重新构造并执行 `ClearAllOutputs`。

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| **CAN 接收回调** | 接收线程 → Dispatcher.BeginInvoke | 回调在硬件接收线程触发，UI 更新封送到 UI 线程 |
| **`_signalMap` 访问** | 局部变量缓存 `var map = _signalMap` | 避免回调期间引用被替换；构造后只读 |
| **`_testFrameDataMap` 访问** | UI 线程独占 | `ExecuteCardClick` 在 UI 线程执行；`RollbackCardState` 通过 `Dispatcher.BeginInvoke` 切回 UI 线程 |
| **`_testFrameMap` 迭代** | `ToList()` 快照 | `SendClearFramesAsync` 防止迭代中配置重载导致集合修改异常 |
| **`_canObserver` 注册/注销** | 幂等 null 检查 | `OnNavigatedTo` 仅首次注册；`DetachObserver` 幂等 |
| **发送失败回滚** | Dispatcher.BeginInvoke | 与卡片点击的 UI 修改串行化到同一线程，避免竞争 |
| **fire-and-forget 发送** | `_ = SendTestFrameAsync(...)` | 不 await，不阻塞 UI 线程；失败由内部 `RollbackCardState` 处理 |

**CTS / Timer**：无。本 ViewModel 不持有取消令牌或定时器，所有 Tx 由用户点击驱动，所有 Rx 更新由 CAN 接收事件驱动。

**潜在并发风险**：`_testFrameDataMap` 在 `ExecuteCardClick`（UI 线程）和 `RollbackCardState`（Dispatcher.BeginInvoke，同为 UI 线程）中访问，两者都通过 Dispatcher 串行化，无锁安全。但若未来引入后台线程访问该字典，需加锁保护。

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `ICanServiceManager` | `AttachObserver` / `DetachObserver` | 注册匿名观察者监听监控帧 |
| `ICanServiceManager` | `SendAsync(CanMessage)` | 发送测试帧（用户点击）+ 清空帧（导航进入） |
| `ICanServiceManager` | `IsAvailable` / `GetConnectedChannel()` | 发送前检查 CAN 可用性与通道号 |
| `ObserverExtensions.CreateMessageObserver` | 工厂方法 | 创建带唯一 ID 的匿名观察者 |
| `OutputDataCardModel` | 数据绑定 | `Cards` 元素，`IsRunning`/`IsSelected`/`PwmDutyCycle` 变更触发派生属性刷新 |
| `OutputFrameConfig` / `OutputFrameInfo` / `OutputTestFrameInfo` / `OutputSignalInfo` | JSON 反序列化 | `output.json` 配置模型 |
| `EmbeddedResourceHelper` | 静态调用 | 回退读取嵌入式资源 `Files.output.json` |
| `Application.Current.Dispatcher` | UI 封送 | 接收线程 / 回滚线程 → UI 线程 |
| `CanMessage` / `CanDirectionType` / `CanFrameType` | 构造 Tx 报文 | 测试帧与清空帧的报文模型 |
| `Random.Shared` | PWM 占空比生成 | 线程安全的 (0,100] 随机数 |
| `Stopwatch.GetTimestamp()` | 时间戳 | 构造 `CanMessage.timestampUs`，比 `DateTime.Now` 性能更优 |
| View `OutputDataView.xaml` | `ItemsControl` + `VirtualizingWrapPanel` | 瀑布流布局，启用虚拟化 + 容器复用 |
| Style `OutputDataCardStyles.xaml` | `b:Interaction.Triggers` | `MouseLeftButtonUp` 事件 → `CardClickCommand`，通过 `RelativeSource AncestorType=ItemsControl` 绑定 |

### 6.1 观察者订阅/注销对称性

| 注册位置 | 注销位置 | 状态 |
|----------|----------|------|
| `OnNavigatedTo` → `AttachObserver` | `OnNavigatedFrom` → `DetachObserver` | ✅ 对称 |
| `OnNavigatedTo` → `AttachObserver` | `Destroy` → `DetachObserver`（兜底） | ✅ 双重保障 |

### 6.2 发送/回滚对称性

| 状态变更位置 | 回滚位置 | 状态 |
|-------------|----------|------|
| `ExecuteCardClick` → `card.IsSelected = !IsSelected` | `RollbackCardState`（`SendAsync` 返回 false 或异常） | ✅ 对称 |
| `ExecuteCardClick` → 修改 `_testFrameDataMap` 缓存位 | `RollbackCardState` 回滚缓存位 | ✅ 对称 |
| `ExecuteCardClick` → `card.PwmDutyCycle = duty` | `RollbackCardState` 回滚 `PwmDutyCycle` | ✅ 对称 |

### 6.3 发现的注释与代码不一致

- **类头注释**：`OutputDataViewModel` 类头 XML 注释声称"持久化页面：切换视图时不销毁，保持数据采集持续运行"，但实际 `KeepAlive => false` 为非持久化。若需真正持久化，应改为 `KeepAlive => true` 并调整 `ClearAllOutputs` 调用时机（避免每次导航进入都清空输出）。
