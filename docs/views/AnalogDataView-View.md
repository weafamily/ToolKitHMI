# AnalogDataView 规格文档（模拟量监控页）

> 视图：`Allinone/Views/AnalogDataView.xaml`（180 行）+ `AnalogDataView.xaml.cs`（12 行，仅 `InitializeComponent`）
> ViewModel：`Allinone/ViewModels/AnalogDataViewModel.cs`（550 行）
> 配置：`Allinone/Files/analog.json`（963 行，嵌入资源 `Files.analog.json`）
> 导航注册：`App.xaml.cs:429` → `RegisterForNavigation<AnalogDataView, AnalogDataViewModel>()`，宿主区域 `ContentRegion`
> 本文档把 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

按 `analog.json` 的 ADC 信号配置监听指定 CAN 帧，把报文中每个字节解析为 0–255 的 AD 原始值并以只读表格实时展示，同时用"状态圆环动画 + 活跃指示点"表达数值变化与信号活跃度。

### 1.2 用户场景（Use Case）

| UC | 场景 | 前置 | 主流程 | 结果 |
|---|---|---|---|---|
| UC-AN-01 | 打开模拟量监控 | 应用已启动 | 侧边栏点击「ANALOG」→ 导航到本页 | 表格列出全部信号行，AD 值均为 `--`，状态点灰色 |
| UC-AN-02 | 观察实时 AD 值 | CAN 通道已连接且 ECU 周期发送 0x7FF/0x7FE | 停留在本页 | 对应行 AD 值持续刷新，状态点变绿 |
| UC-AN-03 | 观察数值跳变 | 同 UC-AN-02 | AD 值发生百/十/个位变化 | 触发一次 600 ms 圆环动画（红/橙/绿） |
| UC-AN-04 | 按 EnumId 检索信号 | 已加载配置 | 搜索框输入关键字（如 `MUX_1`） | 表格实时过滤，仅显示匹配行 |
| UC-AN-05 | 总线断开感知 | 正在监控 | 拔线/断开通道 | 所有行 AD 值回落 `--`、状态点转灰、圆环清零 |
| UC-AN-06 | 离开页面 | 正在监控 | 导航到其他页 | 取消 CAN 观察者、熄灭全部行；页面不缓存（`KeepAlive=false`） |
| UC-AN-07 | 无硬件/无配置降级 | CAN 不可用或配置缺失 | 进入本页 | 表格为空或全 `--`，仅记录 Warn 日志，不弹窗、不崩溃 |

### 1.3 功能清单

| # | 功能 | 触发 | 实现位置 | 说明 |
|---|---|---|---|---|
| F-01 | 异步加载 ADC 配置 | `OnNavigatedTo` | `AnalogDataViewModel.cs:262` → `LoadConfigurationAsync`（101） | 外部文件优先，回退嵌入资源 |
| F-02 | 建立 CanId→信号映射表 | 配置加载中 | `AnalogDataViewModel.cs:151-197` | `Dictionary<uint, List<AnalogParseInfo>>` |
| F-03 | 生成表格行（卡片） | 配置加载中 | `AnalogDataViewModel.cs:187-196` | 按 `FrameIndex`→`ByteIdx` 排序 |
| F-04 | 注册 CAN 报文观察者 | 配置加载完成且会话有效 | `AnalogDataViewModel.cs:285-290` | `ObserverExtensions.CreateMessageObserver` + `AttachObserver` |
| F-05 | 解析 Rx 报文为 AD 值 | 收到报文 | `AnalogDataViewModel.cs:349-392` | `AdValue = message.Data[ByteIdx]` |
| F-06 | 活跃指示（绿点/灰点） | 收到报文 / 离开 / 断开 | `AnalogDataCardModel.cs:89-91` | `IsRunning` → `StatusDotBrush` |
| F-07 | 位变化圆环动画 | AD 值百/十/个位变化 | `AnalogDataViewModel.cs:453-527` | 30 帧 / 600 ms，颜色按变化位 |
| F-08 | EnumId 模糊搜索 | 搜索框输入 | `AnalogDataViewModel.cs:77-87, 535-541` | `ICollectionView.Filter`，忽略大小写；水印「输入 EnumId 关键字…」固定右端显示（`AnalogDataView.xaml:51-59`，与 HwaCodeGenerationView 搜索框一致） |
| F-09 | 记录总数显示 | 配置加载后 | `AnalogDataView.xaml:84-87` | 绑定 `Cards.Count`（**总数，非过滤后条数**） |
| F-10 | 通道状态响应 | 通道连接/断开 | `AnalogDataViewModel.cs:395-417` | 断开时整表复位 |
| F-11 | 离开/销毁清理 | `OnNavigatedFrom` / `Destroy` | `AnalogDataViewModel.cs:310-338` | 双重清理（AGENTS 4.2） |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能 | 表格开启行/列虚拟化 + Recycling，支撑百级至万级行 | `Styles/DataGridStyles.xaml:199-205` |
| 性能 | 配置读文件不得阻塞 UI 线程 | `AnalogDataViewModel.cs:110` `File.ReadAllTextAsync` |
| 并发 | 报文回调在派发线程解析、UI 更新经 Dispatcher 封送 | `AnalogDataViewModel.cs:358-374` |
| 并发 | 异步初始化期间导航离开不得注册观察者 | `ActivationScope` + `AnalogDataViewModel.cs:259, 265` |
| 异常 | 配置读取/反序列化异常降级为空配置 + Error 日志，不抛出 | `AnalogDataViewModel.cs:119-123, 207-212` |
| 异常 | 动画任务异常必须自吞，避免 `UnobservedTaskException` | `AnalogDataViewModel.cs:520-526` |
| 资源 | 观察者注册必须有对应注销（离开 + 销毁 + `App.OnExit`） | `AnalogDataViewModel.cs:316, 332`；`App.xaml.cs:101-133` |
| 生命周期 | 非持久化页：离开即从 Region 移除 | `AnalogDataViewModel.cs:307` `KeepAlive => false` |
| 日志 | Debug/Info/Warn 受 `ENABLE_LOG_ANALOGDATA` 条件编译控制；Error 始终输出 | `AnalogDataViewModel.cs:52-59`；`Allinone.csproj:8` |
| 编码 | 配置读取显式 UTF-8 | `AnalogDataViewModel.cs:110`；`EmbeddedResourceHelper.cs:19` |

---

## 2. 设计

### 2.1 MVVM 结构

```
AnalogDataView.xaml (只读 DataGrid + 搜索栏)
    │ prism:ViewModelLocator.AutoWireViewModel=True   (AnalogDataView.xaml:5)
    ▼
AnalogDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime  (:37)
    ├── ILogService            —— 分级日志（条件编译包装）
    └── ICanServiceManager     —— CAN 门面：IsAvailable / AttachObserver / DetachObserver / GetConnectedChannel
            ▲
            └── CanMessageSubject 单消费者派发循环（Observer/CanMessageSubject.cs:150-191）
```

View 不引用任何 Service；ViewModel 不引用任何硬件 DLL，全部经 `ICanServiceManager` 门面（符合 AGENTS 2.1）。

### 2.2 状态管理

| 状态 | 类型 | 可见性 | 变更来源 | 备注 |
|---|---|---|---|---|
| `Cards` | `ObservableCollection<AnalogDataCardModel>` | 公共只读属性（:68） | 配置加载时逐行 `Add` | UI 直接绑定 `Cards.Count` |
| `CardsView` | `ICollectionView`（:71） | 公共 | 懒加载 `??=`；加载完成后再赋值同一默认视图（:204） | `DataGrid.ItemsSource` |
| `SearchText` | `string`（:77-87） | 公共读写 | 搜索框 `UpdateSourceTrigger=PropertyChanged` | 变更即 `Refresh()` |
| `_signalMap` | `Dictionary<uint,List<AnalogParseInfo>>?`（:65） | 私有 | 配置加载 | 报文热路径只读访问 |
| `_frameConfig` | `AnalogFrameConfig?`（:47） | 私有 | 配置加载 | 校验失败置 null |
| `_canObserver` | `ICanMessageObserver?`（:50） | 私有 | 注册/注销 | 非空即视为已注册（幂等门闩 :269） |
| `_activationScope` | `ActivationScope`（:251） | 私有 | `Enter/Leave` | 异步初始化竞态防护 |
| 行状态 | `AdValue` / `IsRunning` / `RingColor` / `RingOpacity` / `RingDashOffset` | 行模型公共 | 报文回调（UI 线程） | `AnalogDataCardModel.cs:39-128` |
| 行内部状态 | `PreviousAdValue`（-1 = 未收数据）、`IsRingAnimating` | `internal` | 动画判定 | `AnalogDataCardModel.cs:131-134` |

**本页无命令（无 `ICommand`）**：所有交互为绑定输入（搜索框）与被动数据刷新，这是与 OutputDataView 的根本差异，也决定了自动化测试以"属性驱动 + 观察者注入"为主。

### 2.3 依赖注入

| 依赖 | 注册位置 | 生命周期 | 用途 |
|---|---|---|---|
| `ILogService` | `App.xaml.cs:360` | Singleton | 日志 |
| `ICanServiceManager` | `App.xaml.cs:399` | Singleton | 观察者注册、可用性查询、已连通道查询 |
| `AnalogDataView`/`AnalogDataViewModel` | `App.xaml.cs:429` | 导航注册（每次导航新建 VM，因 `KeepAlive=false`） | Prism 导航 |

构造函数仅做非空校验与字段赋值，**不做配置加载、不做硬件操作**（`AnalogDataViewModel.cs:89-96`，注释 :95 明确说明加载延后到 `OnNavigatedTo`），符合 AGENTS 2.4。

### 2.4 生命周期（非持久化页）

```
导航进入 → OnNavigatedTo(async void)
             ├─ _activationScope.Enter()                        (:259)
             ├─ await LoadConfigurationAsync()                  (:262)  ← 唯一 await 点
             ├─ if (!session.IsCurrent) return                  (:265)  ← 竞态门闩
             ├─ if (_canObserver != null) return                (:269)  ← 重复注册门闩
             ├─ if (!_canManager.IsAvailable) return + Warn     (:271)
             ├─ if (_signalMap 为空) return + Warn              (:277)
             └─ CreateMessageObserver → AttachObserver          (:285-290)

导航离开 → OnNavigatedFrom：Leave() → DetachObserver() → 全部 IsRunning=false  (:310-322)
对象销毁 → Destroy()：Leave() → DetachObserver() → 全部 IsRunning=false        (:326-338)
应用退出 → App.OnExit 遍历 Region 视图调用 IDestructible.Destroy                (App.xaml.cs:101-133)
```

对比 SidebarView（`KeepAlive => true`，常驻）：本页 `KeepAlive => false`（:307），离开即被 Region 移除，下次进入是**全新实例**，因此 `Cards` 不会跨导航累积；但同一实例被重复 `OnNavigatedTo` 时会追加行（测试需覆盖，见 6.2 EX-05）。

### 2.5 关键 OOP 决策

1. **ActivationScope（代际句柄状态机）**：`Enter()` 返回不可变句柄并自增代际，`Leave()` 再自增使所有在途句柄失效，`IsCurrent` 是唯一校验点（`Globals/ActivationScope.cs:26-58`）。解决"await 期间导航离开 → 观察者注册到已销毁 VM 且永不注销"的泄漏（回归测试 `Allinone.Tests/ViewModels/DataPageActivationTests.cs:168-193`）。
2. **匿名观察者工厂**：`ObserverExtensions.CreateMessageObserver(id, onMessage, onStatus)` 用私有 `AnonymousObserver` 封装两个委托（`Observer/ObserverExtensions.cs:15-45`），ViewModel 无需为一次订阅定义类型；`id` 用 `$"AnalogDataViewModel_{Guid.NewGuid():N}"`（:286）保证唯一，避免 `CanMessageSubject` 按 `ObserverId` 覆盖注册（`CanMessageSubject.cs:90`）。
3. **信号解析元信息值类型**：私有 `struct AnalogParseInfo { CardIndex, ByteIdx }`（:544-548）——热路径按索引直取，避免高频回调中构造对象（AGENTS 9.1）。
4. **索引对齐的独立计数器**：`cardIndex` 与循环变量 `i` 分离（:163、:196），跳过 `FrameIndex` 未匹配的信号后仍保证 `映射表.CardIndex ≡ Cards 下标`。
5. **动画状态下沉到行模型**：`RingColor/RingOpacity/RingDashOffset` 由行模型暴露，XAML 用 `StrokeDashArray="62.83 62.83"` + `StrokeDashOffset` 绑定实现"从空到满"绘制（`AnalogDataView.xaml:160-171`），周长常量与模型一致（`AnalogDataCardModel.cs:21-24`），避免在 `ItemTemplate` 中写 Storyboard 或复杂转换器（AGENTS 9.3）。
6. **属性设值带 epsilon 去抖**：`RingOpacity` 阈值 0.001、`RingDashOffset` 阈值 0.01（`AnalogDataCardModel.cs:108, 122`），30 帧动画下减少无效 `PropertyChanged`。
7. **视图过滤而非重建集合**：搜索用 `ICollectionView.Filter`（:205、:535-541），不重建 `ObservableCollection`，保留行对象与其动画状态。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图层 | `Views/AnalogDataView.xaml` | 搜索栏 + 6 列只读 DataGrid + 状态列模板 | 列定义 :98-179，状态列 :146-178 |
| 视图代码 | `Views/AnalogDataView.xaml.cs` | 仅 `InitializeComponent` | :7-10 |
| ViewModel | `ViewModels/AnalogDataViewModel.cs` | 配置加载、映射、订阅、解析、动画、过滤 | 见 3.2 |
| 行模型 | `Models/AnalogDataCardModel.cs` | 表格行状态 + 动画属性（手写 `INotifyPropertyChanged`） | `RingCircumference` :24 |
| 配置模型 | `Models/AnalogSignalConfigModel.cs` | `AnalogFrameConfig` / `AnalogSignalConfig` | :10-57 |
| 帧模型（复用） | `Models/InputSignalConfigModel.cs` | `InputFrameInfo`（CanId/IsCanFd/DataLength/ArrayName） | :31-56 |
| 激活会话 | `Globals/ActivationScope.cs` | 代际句柄状态机 | :26-58 |
| 观察者工厂 | `Services/Can/Observer/ObserverExtensions.cs` | 匿名观察者 | :15-24 |
| 派发主题 | `Services/Can/Observer/CanMessageSubject.cs` | 有界队列 4096、批量 64、异常隔离 | :32-35, :150-191 |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs` | 嵌入资源按 UTF-8 读取 | :10-31 |
| 样式 | `Styles/DataGridStyles.xaml` | Material 表格样式 + 虚拟化 | :172-209 |

### 3.2 关键方法流程

**A. `LoadConfigurationAsync()`（:101-213）**

1. `FindConfigPath()`（:216-248）：候选 1 = `BaseDirectory\Files\analog.json`；否则从 `BaseDirectory` 向上最多 4 级查找 `analog.json`；路径遍历异常被忽略（:242-245）。
2. 命中外部文件 → `File.ReadAllTextAsync(path, Encoding.UTF8)`（:110）+ Info 日志；否则 → `EmbeddedResourceHelper.ReadResourceAsString("Files.analog.json")`（:115）。
3. 读取异常 → Error 日志并 `return`（:119-123）；`json` 为空 → Error 日志（含已搜索路径）并 `return`（:125-130）。
4. `JsonSerializer.Deserialize<AnalogFrameConfig>`（:134），选项 `PropertyNameCaseInsensitive=true`（:43）。
5. 校验：`Signals` 为空 → Warn + `_frameConfig=null` + 返回（:136-141）；`Frames` 为空 → Warn + 返回（:143-148）。
6. `Frames.ToDictionary(f => f.FrameIndex)`（:151）——**FrameIndex 重复时抛异常**，由 :207 捕获，`_frameConfig`/`_signalMap` 置 null（整表不可用）。
7. `Signals.OrderBy(FrameIndex).ThenBy(ByteIdx)`（:157-160）→ 顺序遍历：`FrameIndex` 未匹配 → Warn 跳过（:168-173）；否则把 `(CardIndex, ByteIdx)` 加入 `_signalMap[(uint)frame.CanId]`（:175-185），并追加行 `Title=EnumId, AdcType, CanInfo=$"0x{CanId:X} Byte{ByteIdx}", Description, AdValue="--", IsRunning=false`（:187-195）。
8. Info 汇总"卡片数 + 监听 CAN ID 列表"（:199-201）。
9. 绑定过滤器：`_cardsView = CollectionViewSource.GetDefaultView(Cards); _cardsView.Filter = FilterBySearchText;`（:204-205）。

**B. `HandleMessageReceived(sender, message)`（:349-392）——热路径**

1. 非 `CanDirectionType.Rx` 直接返回（:351）。
2. 本地快照 `var map = _signalMap`（:353）避免加载与回调交错的读撕裂；null 返回。
3. `map.TryGetValue(message.Id, ...)` 未命中返回（:355）——**匹配裸 CAN ID，不含 FD 标志位**。
4. 在派发线程构造定长数组 `(cardIndex, rawValue, adValue)[signals.Count]`（:358）：`DataLength > ByteIdx` → `raw = Data[ByteIdx]`；否则 `(-1, "--")`（:362-370）。
5. `Application.Current?.Dispatcher.BeginInvoke(...)`（:374）在 UI 线程：`idx < Cards.Count` 守卫（:378）→ 写 `AdValue`、`IsRunning=true`（:381-382）→ `rawVal >= 0` 时 `TriggerRingAnimationIfNeeded`（:385-388）。

**C. `TriggerRingAnimationIfNeeded(card, newAdValue)`（:453-479）**

`IsRingAnimating` → 跳过（:455）；读 `PreviousAdValue` 后立即写入新值（:457-458）；`old < 0`（首帧）→ 不动画（:461）；相等 → 返回（:464）；拆分百/十/个位（:467-468）；优先级 百(红 #E53935) > 十(橙 #FB8C00) > 个(绿 #43A047)（:442-447, :471-473）；设 `RingColor` 后 fire-and-forget `AnimateRingAsync`（:477-478）。

**D. `AnimateRingAsync(card)`（:487-527）**

`IsRingAnimating=true` → `RingOpacity=1.0`、`RingDashOffset=周长`（空环）→ 30 步、每步 20 ms（600/30）：`RingDashOffset = 周长 × (1-progress)`，`progress > 0.5` 后 `RingOpacity = 1-(progress-0.5)×2` 线性淡出 → 结束 `RingOpacity=0`、`IsRingAnimating=false`；`catch OperationCanceledException / ObjectDisposedException / Exception` 全部静默，`finally` 再次复位 `IsRingAnimating`（:520-526）。因该方法由 UI 线程的 Dispatcher 回调启动，`await Task.Delay` 续体回到 UI 线程，属性变更满足 AGENTS 3.3。

**E. `HandleChannelStatusChanged(sender, status)`（:395-417）**

`IsConnected == false` → Warn + Dispatcher 内整表复位（`AdValue="--"`、`IsRunning=false`、`PreviousAdValue=-1`、`RingOpacity=0`，:400-409，其中 `PreviousAdValue=-1` 确保重连后首帧不误触发动画）；已连接 → 查询 `GetConnectedChannel()` 记 Info（:413-415）。

**F. `DetachObserver()`（:421-434）**：`_canObserver == null` 返回（幂等）；`DetachObserver` + 置 null + Info；异常 → Error 日志不外抛。

**G. `FilterBySearchText(item)`（:535-541）**：`SearchText` 空/空白 → 全部通过；非 `AnalogDataCardModel` → false；`Title.Contains(SearchText, OrdinalIgnoreCase)`。

### 3.3 模块依赖图

```
AnalogDataView.xaml ──绑定──> AnalogDataViewModel ──> ILogService
      │                              │
      │                              ├──> ICanServiceManager ──> CanServiceManager ──> CanMessageSubject
      │                              │                                  │
      │                              │                          （派发线程回调）
      │                              ├──> ObserverExtensions.CreateMessageObserver
      │                              ├──> ActivationScope
      │                              ├──> EmbeddedResourceHelper ──> Files.analog.json（嵌入资源）
      │                              └──> AnalogFrameConfig / AnalogSignalConfig / InputFrameInfo
      └──样式──> Styles/DataGridStyles.xaml
行数据：AnalogDataViewModel.Cards ──> AnalogDataCardModel ──> CardsView(ICollectionView) ──> DataGrid
```

### 3.4 线程模型

| 阶段 | 线程 | 依据 |
|---|---|---|
| 构造 | UI 线程（Prism 解析视图） | `App.xaml.cs:429` |
| `OnNavigatedTo` 同步段 | UI 线程 | Prism 导航同步调用 |
| `File.ReadAllTextAsync` | IO 完成线程；续体回 UI（捕获 `DispatcherSynchronizationContext`） | :110 |
| JSON 反序列化 + `Cards.Add` | UI 线程（await 续体） | :132-206 |
| `HandleMessageReceived` 前段 | `CanMessageSubject` 单消费者派发线程 | `CanMessageSubject.cs:150-179` |
| 行属性写入 | UI 线程（`Dispatcher.BeginInvoke`） | :374 |
| 圆环动画 30 帧 | UI 线程（`Task.Delay` 续体） | :502-514 |
| `OnNavigatedFrom` / `Destroy` | UI 线程 | Prism / `App.OnExit` |

**无锁设计**：ViewModel 不使用任何锁；跨线程共享只有 `_signalMap`（加载后只读 + 本地快照读取）与行模型属性（写仅在 UI 线程）。背压由 `CanMessageSubject` 有界队列（4096，满则丢新帧 + Warn）承担（`CanMessageSubject.cs:60-64, 140-143`）。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 方向 | 说明 |
|---|---|---|---|
| `Cards` | `ObservableCollection<AnalogDataCardModel> { get; }` | 只读 | 全部信号行；`Cards.Count` 绑定到"共 N 条记录" |
| `CardsView` | `ICollectionView { get; }` | 只读 | `DataGrid.ItemsSource`；过滤视图 |
| `SearchText` | `string { get; set; }` | 读写 | 设值触发 `_cardsView?.Refresh()` |
| `OnNavigatedTo` | `async void OnNavigatedTo(NavigationContext)` | 输入 | `async void`：测试需轮询等待副作用 |
| `IsNavigationTarget` | `bool (NavigationContext) => true` | 输出 | 恒真 |
| `OnNavigatedFrom` | `void (NavigationContext)` | 输入 | 注销 + 熄灭 |
| `KeepAlive` | `bool => false` | 输出 | 非持久化 |
| `Destroy` | `void ()` | 输入 | 兜底清理，幂等 |

`AnalogDataCardModel` 公共成员：`Title` / `AdcType` / `CanInfo` / `Description` / `AdValue` / `IsRunning` / `StatusDotBrush` / `RingColor` / `RingOpacity` / `RingDashOffset`；常量 `RingRadius=10.0`、`RingCircumference≈62.83`；`internal PreviousAdValue`、`internal IsRingAnimating`。

### 4.2 依赖服务调用

| 服务 | 调用点 | 时机 | 失败处理 |
|---|---|---|---|
| `ICanServiceManager.IsAvailable` | :271 | 注册前 | false → Warn + 不注册 |
| `ICanServiceManager.AttachObserver` | :290 | 会话有效且映射非空 | 异常 → Error + `_canObserver=null` |
| `ICanServiceManager.DetachObserver` | :426 | 离开 / 销毁 | 异常 → Error（不外抛） |
| `ICanServiceManager.GetConnectedChannel` | :413 | 通道连接事件 | 仅日志 |
| `ILogService.Debug/Info/Warn` | :52-57 | 全流程 | 受 `ENABLE_LOG_ANALOGDATA` 控制 |
| `ILogService.Error(...)` | :58-59 | 异常路径 | 始终输出 |

**本页只订阅、不发送**：无 `SendAsync`、无 `ConnectChannelAsync`、无 `SwitchHardwareAsync` 调用，是纯只读监控页。

### 4.3 消息契约

`CanMessage`（`Services/Can/Common/CanMessage.cs`，不可变）：

| 字段 | 类型 | 本页用途 |
|---|---|---|
| `Id` | `uint` | 与 `_signalMap` 键（`(uint)frame.CanId`）精确匹配 |
| `Data` | `byte[]`（构造时克隆，1–64 字节） | `Data[ByteIdx]` = AD 原始值 |
| `DataLength` | `int`（`Data.Length`） | `DataLength > ByteIdx` 越界守卫 |
| `Direction` | `CanDirectionType` | 仅处理 `Rx` |
| `Channel` / `TimestampUs` / `IsCanFd` / `FrameType` | — | 本页不使用 |

`ChannelStatusInfo`（同目录）：`ChannelNumber`、`State`、`IsConnected`（`State == Connected`）、`ErrorMessage`、`Timestamp`；本页仅用 `IsConnected` 与 `ChannelNumber`。

---

## 5. 文件交互格式

### 5.1 读取路径与优先级

| 顺序 | 位置 | 依据 |
|---|---|---|
| 1 | `{BaseDirectory}\Files\analog.json` | :222 |
| 2 | 从 `BaseDirectory` 起向上最多 4 级目录下的 `analog.json` | :233-240 |
| 3 | 嵌入资源 `Files.analog.json`（`Allinone.Files.analog.json` 或裸逻辑名） | :115；`csproj:44-46`；`EmbeddedResourceHelper.cs:15-27` |

写入：**本页不写任何文件**（analog.json 由 HwaJsonGenerationView 生成）。编码：读取显式 UTF-8，仓库内配置为 UTF-8 无 BOM。

### 5.2 analog.json 结构

根对象（`AnalogFrameConfig`，`Models/AnalogSignalConfigModel.cs:10-26`）：

| 字段 | 类型 | 必需 | 本页使用 | 说明 |
|---|---|---|---|---|
| `GeneratedAt` | string | 否 | 否 | 生成时间戳（当前值 `2026-08-02 15:44:53`） |
| `SourceFiles` | string[] | 否 | 否 | 来源 C 文件（当前 `["Hwa_Io_Gen.c"]`） |
| `Frames` | `InputFrameInfo[]` | **是** | 是 | 为空 → Warn 并放弃加载（:143-148） |
| `SignalCount` | int | 否 | 否 | 冗余计数，代码不校验（当前 117，与 `Signals.Length` 一致） |
| `Signals` | `AnalogSignalConfig[]` | **是** | 是 | 为空 → Warn 并放弃加载（:136-141） |

`Frames[i]`（`InputFrameInfo`，`Models/InputSignalConfigModel.cs:31-56`）：

| 字段 | 类型 | 本页使用 | 说明 |
|---|---|---|---|
| `FrameIndex` | int | 是（信号外键 + 字典键） | **必须唯一**，重复导致 `ToDictionary` 抛异常 → 整表不可用 |
| `CanId` | int（十进制） | 是 | `(uint)CanId` 作为监听键；`CanInfo` 显示为 `0x{CanId:X}` |
| `CanIdHex` | string | 否（仅人读） | 如 `0x7FF` |
| `IsCanFd` | bool | 否 | 当前两帧均 true |
| `DataLength` | int | 否（运行期以实际 `message.DataLength` 为准） | 当前均 64 |
| `ArrayName` | string | 否 | C 侧数组名（`s_au8_AdcData0` / `s_au8_AdcData1`） |

`Signals[i]`（`AnalogSignalConfig`，`Models/AnalogSignalConfigModel.cs:32-57`）：

| 字段 | 类型 | 必需 | 用途 |
|---|---|---|---|
| `EnumId` | string | 是 | 行 `Title`；搜索匹配字段（MUX 形如 `AN_MUX_1,MUX_CH0`，含逗号） |
| `AdcType` | string | 是 | 行 `AdcType` 列（当前取值 `MCU` / `MUX`） |
| `FrameIndex` | int | 是 | 关联 `Frames`；未匹配 → Warn 跳过该信号 |
| `ByteIdx` | int（0-based） | 是 | `Data[ByteIdx]`；同时决定排序与 `CanInfo` |
| `BitOffset` | int | 是（字段存在） | ADC 占整字节，恒 0，代码不使用 |
| `Description` | string | 是（可空串） | 行"备注"列；当前数据全为空串 |

**当前实际数据画像**（用于测试基线）：2 帧（`0x7FF` / `0x7FE`）、117 个信号；`FrameIndex=0` 有 64 个（`ByteIdx` 0–63），`FrameIndex=1` 有 53 个（`ByteIdx` 0–52）；`AdcType`：`MCU` 29 个、`MUX` 88 个；文件 963 行、约 20 KB。

### 5.3 示例（结构完整、信号截断）

```json
{
  "GeneratedAt": "2026-08-02 15:44:53",
  "SourceFiles": [ "Hwa_Io_Gen.c" ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 2047, "CanIdHex": "0x7FF", "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_AdcData0" },
    { "FrameIndex": 1, "CanId": 2046, "CanIdHex": "0x7FE", "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_AdcData1" }
  ],
  "SignalCount": 117,
  "Signals": [
    { "EnumId": "AIN_R_WIPER_LOW_SPEED_OUT_DIAG_AN", "AdcType": "MCU", "FrameIndex": 0, "ByteIdx": 0, "BitOffset": 0, "Description": "" },
    { "EnumId": "AIN_VBAT_B_AN", "AdcType": "MCU", "FrameIndex": 0, "ByteIdx": 2, "BitOffset": 0, "Description": "" },
    { "EnumId": "AN_MUX_1,MUX_CH0", "AdcType": "MUX", "FrameIndex": 0, "ByteIdx": 29, "BitOffset": 0, "Description": "" },
    { "EnumId": "AN_MUX_14,MUX_CH7", "AdcType": "MUX", "FrameIndex": 1, "ByteIdx": 52, "BitOffset": 0, "Description": "" }
  ]
}
```

### 5.4 导航区域与注册名

| 项 | 值 | 依据 |
|---|---|---|
| 宿主 Region | `ContentRegion` | `Constants/RegionNames.cs:10`；`Views/MainWindow.xaml` 右侧 `ContentControl` |
| 导航目标名 | `"AnalogDataView"` | `SidebarViewModel.cs:178`（`TargetView`）↔ `App.xaml.cs:429` 注册名 |
| 嵌入资源逻辑名 | `Files.analog.json` | `Allinone.csproj:44-46` |
| 条件编译符号 | `ENABLE_LOG_ANALOGDATA` | `Allinone.csproj:8` |

### 5.5 校验规则（自动化数据驱动用）

| 规则 | 违反后行为 | 依据 |
|---|---|---|
| 文件必须为合法 JSON | Error 日志，`_frameConfig`/`_signalMap` 置 null，表格为空 | :207-212 |
| `Frames` 非空 | Warn，放弃加载 | :143-148 |
| `Signals` 非空 | Warn，放弃加载 | :136-141 |
| `FrameIndex` 在 `Frames` 内唯一 | 异常 → 整表不可用（**当前无友好提示**） | :151, :207 |
| 信号 `FrameIndex` 必须存在于 `Frames` | 该信号 Warn 跳过，其余正常 | :168-173 |
| `ByteIdx` 应 < 运行期报文 `DataLength` | 该行显示 `--`（不抛异常） | :362-370 |
| 字段名大小写不敏感 | 可解析 | :43 |
| 编码 UTF-8（无 BOM） | 非 UTF-8 中文描述将乱码 | :110 |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-AN-01 | Mock `ILogService`；Mock `ICanServiceManager.IsAvailable=true`；输出目录存在 `Files\analog.json`（2 帧 / N 信号） | 构造 VM，UI 线程调用 `OnNavigatedTo`，轮询等待 | `Cards.Count == N`；`AttachObserver` 调用 1 次 |
| AC-AN-02 | 同上加载完成 | 检查首行 | `Title==EnumId`、`AdcType` 一致、`CanInfo=="0x7FF Byte0"`、`AdValue=="--"`、`IsRunning==false` |
| AC-AN-03 | 同 AC-AN-01 | 检查行顺序 | 按 `FrameIndex` 升序、同帧内 `ByteIdx` 升序 |
| AC-AN-04 | 配置含 `FrameIndex=9`（Frames 无此项）的 1 个信号 | 加载完成 | 该信号不生成行；其余行数 = 有效信号数；产生 Warn 日志 |
| AC-AN-05 | 已注册观察者，捕获 `AttachObserver` 传入的 observer | 调用 `observer.OnMessageReceived(this, Rx 报文 Id=0x7FF, Data[0]=0x7B)` 并泵 Dispatcher | `Cards[0].AdValue=="123"`、`IsRunning==true`、`StatusDotBrush` 为绿（#00A86B） |
| AC-AN-06 | 同上 | 注入 `Direction=Tx` 的报文 | 所有行保持 `--` / `IsRunning==false`（Tx 被过滤，:351） |
| AC-AN-07 | 同 AC-AN-05 | 注入 `Id=0x123`（未配置） | 无任何行变化 |
| AC-AN-08 | 首帧已收（`AdValue="10"`） | 再注入同一行 `Data[i]=20`（十位变化） | 触发动画：`RingColor` 为橙 #FB8C00；`RingOpacity` 由 1 渐降；≤1 s 后 `RingOpacity==0` |
| AC-AN-09 | 首帧已收（`AdValue="10"`） | 注入 `Data[i]=110`（百位变化） | `RingColor` 为红 #E53935 |
| AC-AN-10 | 首帧已收（`AdValue="10"`） | 注入 `Data[i]=11`（个位变化） | `RingColor` 为绿 #43A047 |
| AC-AN-11 | 尚未收到任何报文（`PreviousAdValue==-1`） | 注入第一帧 | 仅刷新 `AdValue`，**不触发动画**（`RingOpacity` 保持 0，:461） |
| AC-AN-12 | 已收 `AdValue="55"` | 注入相同值 55 | 不触发动画（:464） |
| AC-AN-13 | 某行动画进行中（`IsRingAnimating==true`） | 连续注入多次变化 | 不叠加新动画；`PreviousAdValue` 不被中途更新（:455） |
| AC-AN-14 | 正在监控，多行为绿 | 注入 `ChannelStatusInfo(ch, Disconnected)` 并泵 Dispatcher | 全部行 `AdValue=="--"`、`IsRunning==false`、`RingOpacity==0`；Warn 日志 |
| AC-AN-15 | 断开后重连 | 注入 `Connected` 状态，再注入报文 | `GetConnectedChannel()` 被调用；重连首帧不触发动画（`PreviousAdValue` 已复位为 -1） |
| AC-AN-16 | 已注册观察者 | 调用 `OnNavigatedFrom` | `DetachObserver` 调用 1 次；全部行 `IsRunning==false` |
| AC-AN-17 | 已 `OnNavigatedFrom` | 再调用 `Destroy` | 不重复 `DetachObserver`（`_canObserver` 已置 null，:423）；无异常 |
| AC-AN-18 | 加载完成 3 行（Title 含 `AN_MUX_1,MUX_CH0` 等） | 设置 `SearchText="mux_1"` | `CardsView` 过滤后仅含匹配行；`Cards.Count` 不变（记录数显示为总数） |
| AC-AN-19 | 已过滤 | 设置 `SearchText=""` / 空白串 | 全部行恢复可见（:537） |
| AC-AN-20 | `IsAvailable=false` | `OnNavigatedTo` 并等待加载完成 | `Cards` 正常生成；`AttachObserver` 调用 0 次；Warn 日志 |
| AC-AN-21 | 配置文件缺失且嵌入资源可用 | `OnNavigatedTo` | 使用嵌入资源加载出 117 行（真实 analog.json 基线） |
| AC-AN-22 | 观察者已注册 | 检查 `observer.ObserverId` | 以 `AnalogDataViewModel_` 前缀 + 32 位十六进制 Guid；两个实例互不相同（:286） |
| AC-AN-23 | 页面属性 | 读取 `KeepAlive` / `IsNavigationTarget(ctx)` | `false` / `true`（:304, :307） |
| AC-AN-24 | View 已加载 | 检查 `DataGrid` | 6 列（EnumId/AdcType/数据来源/AD 值/备注/状态）；`IsReadOnly==true`、行虚拟化开启（`DataGridStyles.xaml:179, 199`） |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-01 | 异步加载期间导航离开 | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom`，然后等待加载完成 | `AttachObserver` 调用 0 次（`ActivationScope` 生效）；再次 `OnNavigatedTo` 后恰好 1 次（参照 `DataPageActivationTests.cs:168-193`） |
| EX-02 | JSON 语法错误 | 写入 `{ "Frames": [` | Error 日志；`Cards` 为空；不抛出到调用方 |
| EX-03 | `Frames` / `Signals` 为空数组 | 两种配置各一份 | Warn 日志；`Cards` 为空；不注册观察者（:277-281） |
| EX-04 | `FrameIndex` 重复 | 两个 `FrameIndex=0` 的帧 | `ToDictionary` 异常被 :207 捕获；`Cards` 可能已部分为空；无观察者注册 |
| EX-05 | 同一实例重复进入 | 连续两次 `OnNavigatedTo`（同实例） | 行数翻倍（无 `Cards.Clear()`）——**已知行为**，生产由 `KeepAlive=false` 规避；测试须显式覆盖以防回归 |
| EX-06 | 报文长度不足 | `Id=0x7FF`，`Data` 仅 3 字节 | `ByteIdx>=3` 的行显示 `--`（`rawValue=-1`，不触发动画）；`IsRunning` 仍置 true |
| EX-07 | AD 值边界 | 注入 0 与 255 | `AdValue=="0"` / `"255"`；0→255 判定为百位变化（红环） |
| EX-08 | 高频报文压力 | 以 1 kHz 注入 0x7FF | UI 不冻结；无异常；队列过载时 `CanMessageSubject` 输出"派发队列已满"Warn（`CanMessageSubject.cs:142`） |
| EX-09 | 动画期间销毁 | 动画进行中调用 `Destroy` | 无 `UnobservedTaskException`；`IsRingAnimating` 最终为 false（:523-526） |
| EX-10 | `Application.Current` 为 null | 无 WPF 应用上下文注入报文 | `?.` 短路，不抛 `NullReferenceException`（:374, :400） |
| EX-11 | 构造参数为 null | `new AnalogDataViewModel(null, canMgr)` / `(log, null)` | 抛 `ArgumentNullException`（:92-93） |
| EX-12 | `AttachObserver` 抛异常 | Mock 设置抛出 | Error 日志；`_canObserver` 置 null；后续 `Destroy` 不再 `DetachObserver`（:296-300） |
| EX-13 | 搜索非常规字符 | `SearchText=","`（MUX 名含逗号） | 匹配所有 `AN_MUX_*` 行，不抛异常 |
| EX-14 | 万级信号配置 | 10 000 信号配置（参照测试夹具） | 加载完成后行数一致；建议在第二次加载前置 `CardsView.Filter=null` 以避免过滤器导致的二次方开销（`DataPageActivationTests.cs:184-189`） |

### 6.3 可测性说明（mock 点）

| Mock 点 | 类型 | 用法 |
|---|---|---|
| `ILogService` | 接口（`Services/Logging/Abstractions/ILogService.cs:10`） | `Mock<ILogService>(MockBehavior.Loose)`；可断言 Warn/Error 调用 |
| `ICanServiceManager` | 接口（`Services/Can/Abstractions/ICanServiceManager.cs`） | `SetupGet(IsAvailable)`；`Setup(AttachObserver).Callback(...)` **捕获 observer 实例作为报文注入入口** |
| 报文注入 | `ICanMessageObserver.OnMessageReceived(sender, CanMessage)` | 直接在测试线程调用，无需真实硬件；`CanMessage` 为公共可构造不可变类型 |
| 状态注入 | `ICanMessageObserver.OnChannelStatusChanged(sender, ChannelStatusInfo)` | `new ChannelStatusInfo(ch, ChannelConnectionState.Disconnected)` |
| 配置注入 | 文件系统 | 在 `AppDomain.CurrentDomain.BaseDirectory\Files\analog.json` 写入用例配置（优先级最高，:222） |
| UI 线程 | `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync` | `Tests/TestInfrastructure/DispatcherHelper.cs`、`WpfApplicationFixture.cs` |
| 异步等待 | 条件轮询 + 超时 | `OnNavigatedTo` 是 `async void`，禁止用固定 `Task.Delay` 断言，须轮询 `Cards.Count` / 调用计数 |
| 私有方法 | 反射工具 | `Tests/TestInfrastructure/PrivateMethodInvoker.cs` 可直连 `TriggerRingAnimationIfNeeded` / `FilterBySearchText` 做单元级验证 |
| 内部状态 | `internal` 成员 | `PreviousAdValue` / `IsRingAnimating` 需测试程序集具备 `InternalsVisibleTo` 或经反射访问 |

**不可测/需真机的部分**：真实硬件驱动路径（TOSUN/Kvaser）与 `CanMessageSubject` 背压丢帧仅在集成测试中验证；圆环视觉效果（`StrokeDashOffset` 渲染）建议以属性值序列断言替代像素比对。
