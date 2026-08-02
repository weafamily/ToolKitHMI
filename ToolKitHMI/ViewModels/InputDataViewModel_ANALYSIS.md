# InputDataViewModel 架构分析

> 生成日期：2026-08-02
> 分析对象：`ToolKitHMI/ViewModels/InputDataViewModel.cs`
> 配套视图：`ToolKitHMI/Views/InputDataView.xaml`、`ToolKitHMI/Styles/InputDataCardStyles.xaml`
> 依赖服务：`ILogService`、`ICanServiceManager`

---

## 一、功能总览

`InputDataViewModel` 是实时输入数据页面的 ViewModel，负责监听 ECU 上行的 CAN Rx 报文，按 `input.json` 中配置的 `FrameIndex / ByteIdx / BitOffset` 解析每一个数字量信号位，并以瀑布流卡片形式实时点亮/熄灭对应信号状态。该 ViewModel 为 Transient（`KeepAlive=false`），每次导航进入创建新实例，离开时销毁，不在 Region 中缓存。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **配置加载** | 从 `input.json`（外部文件优先，回退嵌入式资源）加载信号/帧配置 | `LoadConfiguration`、`FindConfigPath`、`_frameConfig` |
| **映射表构建** | 按 `FrameIndex → ByteIdx → BitOffset` 排序建立 `CanId → 信号解析信息` 映射 | `_signalMap`、`SignalParseInfo` |
| **卡片集合** | 瀑布流卡片数据源（与 `_signalMap` 索引一一对应） | `Cards: ObservableCollection<InputDataCardModel>` |
| **CAN 观察者** | 注册匿名观察者监听匹配 `CanId` 的 Rx 报文 | `_canObserver`、`OnNavigatedTo`、`DetachObserver` |
| **位状态解析** | 在接收线程按 `ByteIdx/BitOffset` 提取 bit， Dispatcher 切回 UI 更新 `IsRunning` | `HandleMessageReceived` |
| **通道状态响应** | 通道断开时熄灭所有卡片 | `HandleChannelStatusChanged` |

### 1.2 依赖注入关系

```
InputDataViewModel
├── ILogService              ← 日志服务（条件编译 ENABLE_LOG_INPUTDATA 控制 Debug/Info/Warn）
└── ICanServiceManager       ← CAN 服务管理器（门面）
    ├── IsAvailable          ← 注册观察者前置检查
    ├── AttachObserver       ← 注册匿名观察者
    ├── DetachObserver       ← 注销观察者
    └── GetConnectedChannel  ← 通道状态查询
```

---

## 二、生命周期与资源管理

### 2.1 持久化策略

- **KeepAlive**: `false`（`IRegionMemberLifetime.KeepAlive => false`）
- **生命周期**: 导航期间（离开 Region 即销毁实例）
- **清理机制**: `OnNavigatedFrom` 取消观察者订阅 + 熄灭所有卡片；`Destroy` 兜底重复清理
- **IsNavigationTarget**: 始终返回 `true`，允许重复导航到同类型页面

### 2.2 资源释放

按 AGENTS.md §4.1 顺序，`Destroy` 执行如下清理（与 `OnNavigatedFrom` 共用 `DetachObserver`）：

| 步骤 | 操作 | 说明 |
|------|------|------|
| 1 | `DetachObserver()` | 注销 CAN 观察者，置 `_canObserver = null` |
| 2 | 遍历 `Cards` 置 `IsRunning = false` | 熄灭所有信号卡片，UI 回到初始状态 |

**说明**：本 ViewModel 不持有 CTS / Timer / 后台 Task，构造函数仅做字段赋值 + `LoadConfiguration`（同步读 JSON，属于一次性初始化），无额外异步资源需要释放。`Destroy` 与 `OnNavigatedFrom` 形成双重清理保障，`DetachObserver` 内部对 `_canObserver == null` 做幂等检查。

---

## 三、核心命令与属性

### 3.1 命令列表

| 命令 | 功能 | CanExecute 条件 |
|------|------|----------------|
| — | 该 ViewModel 为纯监听型，无用户命令 | — |

> 所有卡片状态变更均由 CAN 接收回调驱动，无 `DelegateCommand` 暴露给 View。

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `Cards` | `ObservableCollection<InputDataCardModel>` | 瀑布流卡片集合，绑定到 `ItemsControl.ItemsSource` |
| `KeepAlive` | `bool` (只读) | `IRegionMemberLifetime` 实现，固定 `false` |
| `_frameConfig` | `InputFrameConfig?` | 反序列化后的整体配置（Frames + Signals） |
| `_signalMap` | `Dictionary<uint, List<SignalParseInfo>>?` | `CanId → 信号解析信息` 映射表，热路径查找 |
| `_canObserver` | `ICanMessageObserver?` | 匿名观察者引用，用于注销 |
| `_jsonOptions` | `static JsonSerializerOptions` | JSON 反序列化选项（大小写不敏感），全局共享避免重复分配 |

### 3.3 卡片模型绑定（`InputDataCardModel`）

| 绑定属性 | XAML 目标 | 说明 |
|----------|-----------|------|
| `CanInfo` | SubTitle TextBlock | 显示 `0x{CanId} Byte{X}.{Y}` |
| `EnumId` | 小号 TextBlock | 信号枚举名 |
| `Description` | 主 TextBlock | 中文描述 |
| `StatusDotBrush` | Ellipse Fill | 右上角状态点（绿/灰），由 `IsRunning` 派生 |
| `CardBorderBrush` | Border BorderBrush | 卡片边框（绿/灰），由 `IsRunning` 派生 |

---

## 四、工作流详解

### 4.1 配置加载与映射表构建

```
构造函数
    │
    ▼
LoadConfiguration()
    │
    ├── FindConfigPath()
    │   ├── 候选 1: {BaseDirectory}/Files/input.json
    │   └── 上溯 4 级目录查找 input.json（支持 bin/Debug/netX 结构）
    │
    ├── 优先使用外部文件 → 否则回退嵌入式资源 Files.input.json
    │
    ├── JsonSerializer.Deserialize<InputFrameConfig>
    │   ├── 校验 Signals 非空
    │   └── 校验 Frames 非空
    │
    ├── frameByIndex = Frames.ToDictionary(FrameIndex)   ← 快速查找
    │
    ├── Signals.OrderBy(FrameIndex).ThenBy(ByteIdx).ThenBy(BitOffset)
    │
    └── 遍历 sorted 信号
        ├── 跳过 FrameIndex 未匹配的信号（Warn 日志）
        ├── _signalMap[canId].Add(SignalParseInfo { CardIndex, ByteIdx, BitOffset })
        └── Cards.Add(new InputDataCardModel { EnumId, CanInfo, Description, IsRunning=false })
            └── cardIndex++ （独立计数器，跳过无效信号后仍与 Cards 索引对齐）
```

**设计亮点**：
- **独立 `cardIndex` 计数器**：跳过无效信号后仍保持 `_signalMap` 中的 `CardIndex` 与 `Cards` 集合索引严格对齐，接收回调可直接 `Cards[idx].IsRunning = high` 寻址。
- **外部文件优先 + 嵌入式资源回退**：便于现场调试修改配置，无需重新编译。
- **静态 `_jsonOptions`**：避免每实例重复分配 `JsonSerializerOptions`。

### 4.2 页面激活与观察者注册

```
OnNavigatedTo(navigationContext)
    │
    ├── 幂等检查：_canObserver != null → 直接返回
    │
    ├── 前置检查
    │   ├── !_canManager.IsAvailable → Warn 跳过
    │   └── _signalMap 为空 → Warn 跳过
    │
    └── try
        ├── ObserverExtensions.CreateMessageObserver(
        │       id: "InputDataViewModel_{Guid:N}",
        │       onMessageReceived: HandleMessageReceived,
        │       onChannelStatus: HandleChannelStatusChanged)
        ├── _canManager.AttachObserver(_canObserver)
        └── Info 日志：监听的 CAN ID 列表
        catch → LogError + _canObserver = null
```

**设计亮点**：观察者 ID 使用 `Guid` 后缀保证唯一性，便于在 Manager 层追踪；注册失败时立即置空，避免后续 `DetachObserver` 操作空引用。

### 4.3 CAN 报文接收与位状态解析

```
硬件接收线程（ThreadPool）
    │
    ▼
HandleMessageReceived(sender, CanMessage)
    │
    ├── 过滤非 Rx 报文（Direction != Rx → return）
    │
    ├── map = _signalMap （局部变量缓存，避免多次空检查）
    ├── map == null → return
    ├── !map.TryGetValue(message.Id, out signals) → return
    │
    ├── 在接收线程完成位运算（不触碰 UI）
    │   └── for each signal in signals:
    │       ├── DataLength > ByteIdx → bit = (Data[ByteIdx] >> BitOffset) & 0x01
    │       └── 越界 → signalStates[i] = (CardIndex, false)
    │
    └── Application.Current?.Dispatcher.BeginInvoke(...)
        └── for each (idx, high) in signalStates:
            └── idx < Cards.Count → Cards[idx].IsRunning = high
```

**设计亮点**：
- **接收线程只做位运算**：将 `IsRunning` 状态收集到栈数组 `signalStates`，不直接访问 `ObservableCollection`，避免跨线程访问 UI 集合。
- **单次 Dispatcher 调度**：一帧报文只触发一次 `BeginInvoke`，批量更新所有匹配卡片，减少 UI 线程上下文切换。
- **越界保护**：`DataLength > ByteIdx` 检查避免 `IndexOutOfRange`。
- **局部变量缓存 `_signalMap`**：避免回调期间被 `LoadConfiguration` 重新赋值导致空引用。

### 4.4 通道状态变更处理

```
HandleChannelStatusChanged(sender, ChannelStatusInfo)
    │
    ├── !status.IsConnected
    │   ├── Warn 日志：通道号
    │   └── Dispatcher.BeginInvoke → 遍历 Cards 置 IsRunning=false（熄灭所有）
    │
    └── status.IsConnected
        └── GetConnectedChannel() → Info 日志当前活跃通道
```

**设计亮点**：通道断开时立即熄灭所有信号，避免 UI 显示陈旧状态误导用户。

### 4.5 页面失活与销毁

```
OnNavigatedFrom / Destroy
    │
    ├── DetachObserver()
    │   ├── _canObserver == null → return（幂等）
    │   ├── try: _canManager.DetachObserver(_canObserver); _canObserver = null
    │   └── catch: LogError
    └── 遍历 Cards 置 IsRunning = false（熄灭所有卡片）
```

**双重清理保障**：`OnNavigatedFrom` + `Destroy` 两次调用 `DetachObserver`，`DetachObserver` 内部幂等检查保证安全。

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| **CAN 接收回调** | 接收线程 → Dispatcher.BeginInvoke | 回调在硬件接收线程触发，UI 更新封送到 UI 线程 |
| **`_signalMap` 访问** | 局部变量缓存 `var map = _signalMap` | 避免回调期间引用被替换；构造后只读，无需锁 |
| **`_canObserver` 注册/注销** | 幂等 null 检查 | `OnNavigatedTo` 入口检查避免重复注册；`DetachObserver` 检查避免重复注销 |
| **卡片状态批量更新** | 栈数组 `signalStates` 中转 | 接收线程不直接修改 `ObservableCollection`，避免跨线程异常 |
| **通道断开熄灭** | Dispatcher.BeginInvoke | 状态变更回调可能来自非 UI 线程 |

**未使用锁的原因**：本 ViewModel 为只读监听型，`_signalMap` 在构造完成后不再变更（无重新加载配置的入口），`Cards` 集合仅在构造时 `Add`、在 UI 线程上修改元素属性，不存在写竞争。`HandleMessageReceived` 通过局部变量缓存 + 栈数组中转，规避了跨线程访问 UI 集合的问题。

**CTS / Timer**：无。本 ViewModel 不持有取消令牌或定时器，所有更新由 CAN 接收事件驱动。

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `ICanServiceManager` | `AttachObserver` / `DetachObserver` | 通过 Manager 层注册匿名观察者（不直接接触硬件 Service） |
| `ICanServiceManager` | `IsAvailable` 属性 | 注册前检查 CAN 可用性 |
| `ICanServiceManager` | `GetConnectedChannel()` | 通道连接时记录活跃通道号 |
| `ObserverExtensions.CreateMessageObserver` | 工厂方法 | 创建带唯一 ID 的匿名观察者，绑定 `onMessageReceived` + `onChannelStatus` 回调 |
| `InputDataCardModel` | 数据绑定 | `Cards` 集合元素，`IsRunning` 变更触发 `StatusDotBrush` / `CardBorderBrush` 派生属性刷新 |
| `InputFrameConfig` / `InputFrameInfo` / `InputSignalInfo` | JSON 反序列化 | `input.json` 配置模型 |
| `EmbeddedResourceHelper` | 静态调用 | 回退读取嵌入式资源 `Files.input.json` |
| `Application.Current.Dispatcher` | UI 封送 | 接收线程 → UI 线程 |
| View `InputDataView.xaml` | `ItemsControl` + `VirtualizingWrapPanel` | 瀑布流布局，启用虚拟化 + 容器复用，绑定 `Cards` 与 `DataCardTemplate` |

### 6.1 观察者订阅/注销对称性

| 注册位置 | 注销位置 | 状态 |
|----------|----------|------|
| `OnNavigatedTo` → `AttachObserver` | `OnNavigatedFrom` → `DetachObserver` | ✅ 对称 |
| `OnNavigatedTo` → `AttachObserver` | `Destroy` → `DetachObserver`（兜底） | ✅ 双重保障 |

符合 AGENTS.md §4.2「三重清理保障」要求（本 ViewModel 无定时器/后台 Task，故无 `OnExit` 额外清理需求）。
