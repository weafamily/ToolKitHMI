# AnalogDataViewModel 架构分析

> 生成日期：2026-08-02  
> 分析对象：`ToolKitHMI/ViewModels/AnalogDataViewModel.cs`  
> 配套视图：`ToolKitHMI/Views/AnalogDataView.xaml`  
> 依赖服务：`ILogService`、`ICanServiceManager`

---

## 一、功能总览

`AnalogDataViewModel` 是实时模拟量数据页面的 ViewModel，负责从 `analog.json` 加载 ADC 信号配置、按 `FrameIndex` 建立 `CanId → 信号解析` 映射表，并通过 CAN 观察者模式接收报文、解析每路 ADC 字节值、以圆环动画反馈 AD 值的位变化。每次导航到该页面时创建新实例（Transient），离开时销毁，不持久化缓存。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **配置加载** | 从 `analog.json` 读取帧/信号定义，构建 `CanId → 信号解析映射表` | `LoadConfiguration`、`_frameConfig`、`_signalMap` |
| **报文订阅** | 导航到页面时创建匿名观察者并注册到 CAN 管理器 | `OnNavigatedTo`、`_canObserver`、`AttachObserver` |
| **AD 值解析** | 收到匹配 CanId 的 Rx 报文后按 `ByteIdx` 读取原始字节值 | `HandleMessageReceived`、`AnalogParseInfo` |
| **圆环动画** | 检测 AD 值百/十/个位变化触发对应颜色圆环动画 | `TriggerRingAnimationIfNeeded`、`AnimateRingAsync` |
| **状态指示** | 收到报文点亮运行图标，通道断开熄灭所有卡片 | `IsRunning`、`StatusDotBrush`、`HandleChannelStatusChanged` |
| **搜索过滤** | 按 `EnumId`（Title）模糊匹配过滤 DataGrid 视图 | `SearchText`、`CardsView`、`FilterBySearchText` |

### 1.2 依赖注入关系

```
AnalogDataViewModel
├── ILogService              ← 日志服务（条件编译 ENABLE_LOG_ANALOGDATA 控制 Debug/Info/Warn）
└── ICanServiceManager       ← CAN 服务管理器（门面）
    ├── IsAvailable 可用性检查
    ├── AttachObserver / DetachObserver 观察者注册
    └── GetConnectedChannel 通道状态查询
```

---

## 二、生命周期与资源管理

### 2.1 持久化策略
- KeepAlive: `false`（`IRegionMemberLifetime.KeepAlive => false`）
- 生命周期: 导航期间（Transient，每次进入创建新实例）
- 清理机制: `OnNavigatedFrom` 取消观察者订阅 + 熄灭所有信号卡片；`Destroy` 兜底重复清理

### 2.2 资源释放

`Destroy()` 方法按 AGENTS.md §4.1 顺序执行兜底清理（该 ViewModel 无 CTS / Timer / 后台 Task，仅持有观察者引用）：

| 资源 | 释放位置 | 说明 |
|------|----------|------|
| CAN 观察者 | `DetachObserver()` → `_canManager.DetachObserver(_canObserver)` | try/catch 隔离，失败仅记录日志 |
| 卡片运行状态 | `card.IsRunning = false` | 熄灭所有信号卡片图标 |
| `_canObserver` 引用 | 置为 `null` | 防止重复注销 |

**三重清理保障**：
- `OnNavigatedFrom()` — 导航离开时主动取消订阅 + 熄灭卡片
- `Destroy()` — 对象销毁时兜底重复执行（幂等，`DetachObserver` 内部判空）
- 应用级 `App.OnExit()` — 由 Prism Region 遍历调用 Destroy（依赖框架）

---

## 三、核心命令与属性

### 3.1 命令列表

该 ViewModel **无 DelegateCommand**，所有用户交互通过属性绑定 + DataTemplate 触发器实现。

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `Cards` | `ObservableCollection<AnalogDataCardModel>` | 模拟量信号数据集合（内部列表，不直接绑定 UI） |
| `CardsView` | `ICollectionView` | DataGrid 绑定的过滤视图（懒加载 + 搜索过滤） |
| `SearchText` | `string` | 搜索框文本，setter 中调用 `_cardsView.Refresh()` 触发过滤 |
| `KeepAlive` | `bool` | `IRegionMemberLifetime` 实现，固定返回 `false` |

### 3.3 私有字段

| 字段 | 类型 | 用途 |
|------|------|------|
| `_frameConfig` | `AnalogFrameConfig?` | 反序列化的帧/信号配置 |
| `_canObserver` | `ICanMessageObserver?` | CAN 驱动匿名观察者 |
| `_signalMap` | `Dictionary<uint, List<AnalogParseInfo>>?` | `CanId → (卡片索引, 字节偏移)` 映射表 |
| `_cardsView` | `ICollectionView?` | CardsView 懒加载缓存 |
| `_jsonOptions` | `static JsonSerializerOptions` | JSON 反序列化选项（不区分大小写） |

---

## 四、工作流详解

### 4.1 配置加载流程（构造函数）

```
AnalogDataViewModel 构造函数
    │
    ├── 字段赋值（_log, _canManager）
    │
    └── LoadConfiguration()
        │
        ├── FindConfigPath() 查找 analog.json
        │   ├── 候选路径: {BaseDirectory}/Files/analog.json
        │   └── 上溯 4 级目录查找 analog.json
        │
        ├── 找到外部文件 → File.ReadAllText
        │   未找到 → EmbeddedResourceHelper.ReadResourceAsString("Files.analog.json")
        │   都没有 → LogError + return
        │
        ├── JsonSerializer.Deserialize<AnalogFrameConfig>
        │   └── 异常 → LogError + 置空 _frameConfig/_signalMap
        │
        ├── 校验 Signals / Frames 非空
        │
        ├── frameByIndex = Frames.ToDictionary(f => f.FrameIndex)
        │
        ├── 按 FrameIndex → ByteIdx 排序信号
        │
        └── 遍历排序后信号构建映射表
            ├── 跳过 FrameIndex 在 Frames 中未找到的信号（LogWarn）
            ├── _signalMap[canId].Add(AnalogParseInfo { CardIndex, ByteIdx })
            ├── Cards.Add(new AnalogDataCardModel { Title, AdcType, CanInfo, Description, ... })
            └── cardIndex++ （独立计数器，保证与 Cards 索引对齐）
        
        最终: _cardsView.Filter = FilterBySearchText
```

**设计亮点**：
- **配置优先级**：外部文件 > 嵌入式资源，便于现场调参无需重新编译
- **索引对齐**：使用独立 `cardIndex` 计数器跳过无效信号，保证 `_signalMap` 中的 `CardIndex` 与 `Cards` 集合索引严格一致
- **排序保证**：按 `FrameIndex → ByteIdx` 排序，多帧场景下卡片按帧分组显示

### 4.2 页面激活与报文订阅流程

```
用户导航到 AnalogDataView
    │
    ▼
OnNavigatedTo(navigationContext)
    │
    ├── 判空保护: _canObserver != null → return（防止重复注册）
    │
    ├── 可用性检查
    │   ├── !_canManager.IsAvailable → LogWarn + return
    │   └── _signalMap 为空 → LogWarn + return
    │
    ├── 创建匿名观察者
    │   _canObserver = ObserverExtensions.CreateMessageObserver(
    │       id: $"{nameof(AnalogDataViewModel)}_{Guid.NewGuid():N}",  // 唯一 ID
    │       onMessageReceived: HandleMessageReceived,
    │       onChannelStatus: HandleChannelStatusChanged);
    │
    ├── _canManager.AttachObserver(_canObserver)
    │
    └── 异常 → LogError + _canObserver = null
```

**设计亮点**：观察者 ID 使用 `Guid` 后缀保证唯一性，便于追踪与排查重复注册问题。

### 4.3 报文接收与解析流程

```
硬件接收线程（CAN 驱动回调）
    │
    ▼
HandleMessageReceived(sender, CanMessage message)
    │
    ├── 过滤非 Rx 报文（message.Direction != Rx → return）
    │
    ├── _signalMap.TryGetValue(message.Id, out signals)
    │   └── 未命中 → return（不在监听范围）
    │
    ├── 在接收线程上收集 AD 值（避免多次 Dispatcher 调用）
    │   for each signal in signals:
    │       ├── DataLength > ByteIdx → raw = message.Data[ByteIdx]
    │       └── 否则 → raw = -1, adValue = "--"
    │
    └── Application.Current?.Dispatcher.BeginInvoke(() =>
            遍历 adUpdates 更新 Cards[idx]:
                ├── card.AdValue = adVal
                ├── card.IsRunning = true
                └── rawVal >= 0 → TriggerRingAnimationIfNeeded(card, rawVal)
        )
```

**设计亮点**：
- **接收线程零 UI 操作**：在硬件回调线程上完成数据提取，仅最后一次性 `BeginInvoke` 切回 UI 线程批量更新
- **越界保护**：`message.DataLength > info.ByteIdx` 检查避免读取越界字节
- **索引保护**：`idx < Cards.Count` 检查避免配置变更导致索引越界

### 4.4 通道状态变更流程

```
HandleChannelStatusChanged(sender, ChannelStatusInfo status)
    │
    ├── !status.IsConnected (通道断开)
    │   ├── LogWarn 记录通道号
    │   └── Dispatcher.BeginInvoke:
    │       遍历所有卡片:
    │           ├── card.AdValue = "--"
    │           ├── card.IsRunning = false
    │           ├── card.PreviousAdValue = -1  (重置，避免下次误触发动画)
    │           └── card.RingOpacity = 0
    │
    └── status.IsConnected (通道连接)
        └── LogInfo 记录当前活跃通道（_canManager.GetConnectedChannel()）
```

### 4.5 圆环动画流程

```
TriggerRingAnimationIfNeeded(card, newAdValue)
    │
    ├── card.IsRingAnimating → return（动画进行中跳过，防止重入）
    │
    ├── 保存 oldAdValue = card.PreviousAdValue
    ├── card.PreviousAdValue = newAdValue
    │
    ├── oldAdValue < 0 → return（首次收到数据不触发）
    ├── oldAdValue == newAdValue → return（值未变化）
    │
    ├── 拆分百/十/个位数字
    │   oldH, oldT, oldU  /  newH, newT, newU
    │
    ├── 按优先级选择颜色
    │   ├── newH != oldH → colorIndex=0 (红 #E53935)
    │   ├── newT != oldT → colorIndex=1 (橙 #FB8C00)
    │   ├── newU != oldU → colorIndex=2 (绿 #43A047)
    │   └── 都相同 → return
    │
    ├── card.RingColor = new SolidColorBrush(color)
    │
    └── _ = AnimateRingAsync(card)  // fire-and-forget
        │
        ├── card.IsRingAnimating = true
        ├── 初始: RingOpacity=1.0, RingDashOffset=circumference(空环)
        │
        ├── 循环 30 帧（每帧 20ms，总 600ms）
        │   progress = i / 30
        │   ├── RingDashOffset = circumference * (1 - progress)  (从空到满)
        │   └── progress > 0.5 → RingOpacity = 1 - (progress-0.5)*2  (后半段淡出)
        │   await Task.Delay(20)
        │
        ├── 结束: RingOpacity=0, IsRingAnimating=false
        │
        └── 异常防护（M-3 修复）:
            ├── OperationCanceledException → 静默（应用退出/页面失活）
            ├── ObjectDisposedException → 静默（card 已清理）
            ├── 其他 Exception → 静默（避免 UnobservedTaskException）
            └── finally: try { IsRingAnimating=false } catch {}
```

**设计亮点**：
- **位变化优先级**：百位 > 十位 > 个位，高优先级变化决定圆环颜色，直观反映数值变化幅度
- **重入保护**：`IsRingAnimating` 标志位防止动画叠加
- **M-3 异常防护**：fire-and-forget Task 通过多层 catch 防止 ObjectDisposedException 成为 UnobservedTaskException

### 4.6 搜索过滤流程

```
用户输入搜索文本
    │
    ▼
SearchText setter
    │
    ├── SetProperty(ref _searchText, value)
    │
    └── _cardsView?.Refresh()  → 触发 FilterBySearchText
        │
        ├── SearchText 为空 → return true（显示全部）
        ├── item 非 AnalogDataCardModel → return false
        └── card.Title.Contains(SearchText, OrdinalIgnoreCase)
```

### 4.7 页面销毁流程

```
用户导航离开 / ViewModel 销毁
    │
    ▼
OnNavigatedFrom() / Destroy()
    │
    ├── DetachObserver()
    │   ├── _canObserver == null → return（幂等）
    │   ├── _canManager.DetachObserver(_canObserver)
    │   ├── _canObserver = null
    │   └── 异常 → LogError
    │
    └── 遍历 Cards: card.IsRunning = false
```

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| **CAN 报文回调** | 接收线程提取数据 + `Dispatcher.BeginInvoke` 批量更新 UI | 避免在硬件线程操作 UI 属性 |
| **通道状态回调** | `Dispatcher.BeginInvoke` 封送至 UI 线程 | 卡片状态批量重置 |
| **圆环动画重入** | `IsRingAnimating` 布尔标志位 | 防止动画叠加（非锁，依赖 UI 线程单线程模型） |
| **观察者注册/注销** | `_canObserver` 判空保护 + try/catch 隔离 | 防止重复注册/注销异常 |
| **fire-and-forget 动画 Task** | 多层 catch（OperationCanceled / ObjectDisposed / Exception） | 防止 UnobservedTaskException |

**线程模型说明**：
- 该 ViewModel **无显式锁**（无 `SemaphoreSlim` / `lock`），依赖以下两点保证线程安全：
  1. `_signalMap` 在构造函数中一次性构建后只读，回调线程仅 `TryGetValue` 不修改
  2. 所有 UI 属性变更通过 `Dispatcher.BeginInvoke` 串行化到 UI 线程
- `AnalogDataCardModel` 的属性（`AdValue`、`IsRunning`、`RingOpacity` 等）均在 UI 线程修改，通过 `INotifyPropertyChanged` 通知绑定系统

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `ICanServiceManager` | 观察者模式 | `AttachObserver` 注册，`DetachObserver` 注销，`GetConnectedChannel` 查询状态 |
| `ICanMessageObserver` | 匿名观察者（`ObserverExtensions.CreateMessageObserver`） | 唯一 ID：`{ViewModelName}_{Guid:N}` |
| `ILogService` | 条件编译日志 | `ENABLE_LOG_ANALOGDATA` 控制 Debug/Info/Warn；Error 级别无条件记录 |
| `AnalogDataCardModel` | 数据绑定 | 每张卡片对应一个信号，UI 通过 DataGrid 绑定 `CardsView` |
| `AnalogFrameConfig` / `AnalogSignal` / `InputFrameInfo` | JSON 反序列化 | 配置模型，定义帧/信号结构 |
| `EmbeddedResourceHelper` | 静态调用 | 读取嵌入式资源 `Files.analog.json` 作为配置回退 |
| `Application.Current.Dispatcher` | UI 封送 | 后台线程→UI 线程的属性更新 |

### 6.1 与 View 的绑定关系

| XAML 绑定 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `SearchText` (TextBox) | `SearchText` | ✅ |
| `Cards.Count` (Run) | `Cards.Count` | ✅ |
| `CardsView` (DataGrid ItemsSource) | `CardsView` | ✅ |
| DataGrid 列绑定（Title/AdcType/CanInfo/AdValue/Description） | `AnalogDataCardModel` 属性 | ✅ |
| 圆环动画绑定（RingColor/RingOpacity/RingDashOffset） | `AnalogDataCardModel` 属性 | ✅ |
| `StatusDotBrush` (Ellipse Fill) | `AnalogDataCardModel` 属性 | ✅ |

**结论**：XAML 中所有绑定在 ViewModel / Model 中均有完整实现，无缺失。DataGrid 引用 `MaterialDataGridStyle` 等样式（来自 `DataGridStyles.xaml`），卡片圆环样式直接内联在 `AnalogDataView.xaml` 的 `DataTemplate` 中（无独立 `AnalogDataCardStyles.xaml` 文件）。

---

## 七、代码质量评价

### 7.1 优点

| 维度 | 评价 | 说明 |
|------|------|------|
| **架构分层** | ✅ 优秀 | ViewModel 仅依赖 `ICanServiceManager` 接口，完全解耦硬件实现 |
| **生命周期** | ✅ 优秀 | 完整实现 `INavigationAware` + `IDestructible` + `IRegionMemberLifetime`，KeepAlive=false 符合数据采集页定位 |
| **配置灵活性** | ✅ 优秀 | 外部文件优先 + 嵌入式资源回退，支持现场调参 |
| **线程安全** | ✅ 良好 | 依赖不可变映射表 + Dispatcher 封送，无锁设计简洁 |
| **异常处理** | ✅ 良好 | 观察者注册/注销 try/catch 隔离，动画 Task 多层 catch 防 Unobserved |
| **资源管理** | ✅ 优秀 | `OnNavigatedFrom` + `Destroy` 双重清理，`DetachObserver` 幂等 |
| **可维护性** | ✅ 良好 | 方法职责单一，注释充分（含 M-3 修复说明） |

### 7.2 技术亮点

1. **CanId → 信号映射表** — O(1) 查找，避免在回调中遍历所有信号
2. **接收线程数据提取 + 一次性 Dispatcher 调用** — 减少 UI 线程上下文切换
3. **位变化优先级圆环动画** — 百/十/个位变化对应红/橙/绿，直观反馈数值变化幅度
4. **fire-and-forget 动画 + 多层 catch** — 防止 ObjectDisposedException 成为 UnobservedTaskException
5. **独立 cardIndex 计数器** — 跳过无效信号后保持与 Cards 集合索引严格对齐
6. **条件编译日志** — `ENABLE_LOG_ANALOGDATA` 控制 Debug/Info/Warn，避免生产环境字符串拼接开销
7. **CollectionView 懒加载 + 模糊搜索** — 不区分大小写的 `Contains` 过滤

### 7.3 潜在改进点

| 优先级 | 问题 | 建议 |
|--------|------|------|
| 🟢 低 | `HandleMessageReceived` 中 `adUpdates` 数组每次回调都分配 | 可考虑对象池或预分配缓冲区，但当前信号数量有限影响极小 |
| 🟢 低 | `FindConfigPath` 上溯查找逻辑与 `CanToolViewModel` 等可能重复 | 可提取公共配置查找工具类（跨模块优化，非本 VM 独有问题） |
