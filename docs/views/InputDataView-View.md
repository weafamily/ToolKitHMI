# InputDataView 规格文档（输入信号监控页）

> 版本 1.0　基线：`Views/InputDataView.xaml`(39 行)、`ViewModels/InputDataViewModel.cs`(433 行)。把 **View + ViewModel 视为独立应用**，作为全功能自动化测试规格依据。除注明文件外，`:N` 均指 `InputDataViewModel.cs` 行号。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

按 `input.json` 描述的位布局，把 ECU 上报的 CAN 输入帧实时解析为若干「数字输入信号卡片」，位=1 点亮、位=0 熄灭，供测试人员一屏观察全部 DI 通道状态。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 前置 | 主流程 | 成功判据 |
|---|---|---|---|---|
| UC-IN-01 | 打开输入监控页 | 应用已启动 | 侧边栏「输入采集输出控制 → INPUT」（`SidebarViewModel.cs:155-162`）→ 导航到 `InputDataView` | 渲染出全部信号卡片，默认灰点 + 浅灰边框 |
| UC-IN-02 | 观察 DI 信号翻转/复位 | 页面激活、通道已连接 | ECU 周期上报 `0x5FF` 帧，某位 0→1，随后 1→0 | 对应卡片状态点与边框绿↔灰（≤1 个派发批次延迟） |
| UC-IN-03 | CAN 不可用时进入 | 驱动不可用 | 导航进入 | 卡片正常渲染但全灭；Warn「CAN 管理器不可用，跳过观察者注册」（`:252`） |
| UC-IN-04 | 通道断链 | 页面激活中 | 通道 Connected → Disconnected | 所有卡片强制熄灭（`:372-379`） |
| UC-IN-05 | 离开页面 | 页面激活中 | 导航到其它视图 | 观察者注销 + 全部卡片熄灭（`:290-302`） |
| UC-IN-06 | 配置缺失/损坏 | 外部与嵌入资源均无有效 `input.json` | 导航进入 | 卡片 0 张，Error/Warn，页面不崩溃（`:110-133,188-193`） |
| UC-IN-07 | 异步加载期间快速离开 | 大配置（加载耗时明显） | `OnNavigatedTo` 未完成即 `OnNavigatedFrom` | 加载续体不注册观察者（`:244`） |

### 1.3 功能清单

| # | 功能 | 触发 | 位置 | 说明 |
|---|---|---|---|---|
| F-01 | 配置加载（外部优先） | `OnNavigatedTo` | `:84-115` | `Files/input.json` → 上溯 ≤4 级 → 嵌入资源 `Files.input.json` |
| F-02 | 信号映射构建 + 卡片生成 | 加载成功后 | `:136-186` | `CanId → List<SignalParseInfo>`，按 `FrameIndex/ByteIdx/BitOffset` 升序生成卡片 |
| F-03 | 卡片展示 + UI 虚拟化 | 数据绑定 / 滚动 | `InputDataView.xaml:17-37` | `ItemsSource={Binding Cards}`，模板 `DataCardTemplate`；`VirtualizingWrapPanel` + `Recycling` + `CanContentScroll=True` |
| F-04 | 观察者注册 | `OnNavigatedTo` 末段 | `:265-270` | `ObserverExtensions.CreateMessageObserver` + `AttachObserver` |
| F-05 | 报文位解析 → 点亮/熄灭 | CAN Rx 报文 | `:330-365` | 仅 `Direction==Rx`；`(Data[ByteIdx] >> BitOffset) & 1` |
| F-06 | 通道状态联动 | 通道状态变更 | `:368-387` | 断开→全灭；连接→记录活跃通道 |
| F-07 | 观察者注销 | `OnNavigatedFrom` / `Destroy` | `:391-404` | 幂等（`_canObserver==null` 直接返回） |
| F-08 | 条件编译日志 | 全流程 | `:53-60` | `ENABLE_LOG_INPUTDATA`（`Allinone.csproj:8` 已开启）；Error 级无条件输出 |

> 本页 **无任何用户可写交互**：无命令、无输入框、卡片不可点击（`InputDataCardStyles.xaml:22-31` 无 `Cursor`/交互触发器）——这是与 OutputDataView 的核心差别。

### 1.4 非功能需求

| 维度 | 要求 | 依据 |
|---|---|---|
| 渲染性能 | 大信号量下仅渲染可视区域 | `InputDataView.xaml:19-21,34-35` |
| 派发吞吐 | 观察者派发有界队列 4096、批量 64 条/批，满则丢新帧 + Warn | `CanMessageSubject.cs:32,35,140-144` |
| 线程模型 | 位运算在派发线程完成，UI 更新经 `Dispatcher.BeginInvoke` | `:339-364` |
| 异常隔离 | 观察者回调异常由 Subject 逐条捕获，不影响其它观察者 | `CanMessageSubject.cs:162-177` |
| 资源回收 | `KeepAlive=false` + `OnNavigatedFrom` + `Destroy` 双重注销 | `:287,296,313` |
| 抗竞态 | 异步加载期间离开不得注册观察者 | `ActivationScope.cs:26-40`、`:238,244` |
| 编码 / 容错 | 配置读取显式 UTF-8（无 BOM）；读取后由 `LogConfigLoaded` 检测 U+FFFD 并对非 UTF-8 内容 Warn 告警，避免中文静默乱码；缺失、字段非法、帧未匹配均降级为空/跳过，不抛到 UI | `:95`、`:110-133,154-159,188-193`、`:422-431` |

---

## 2. 设计

### 2.1 MVVM 结构

```
InputDataView.xaml (UserControl, prism:ViewModelLocator.AutoWireViewModel=True :6)
  └─ ItemsControl ItemsSource={Binding Cards}                             (:17)
       ├─ ControlTemplate: ScrollViewer(CanContentScroll=True) + ItemsPresenter (:22-31)
       ├─ ItemsPanel:      wp:VirtualizingWrapPanel(Horizontal)                (:32-37)
       └─ ItemTemplate:    DataCardTemplate (InputDataCardStyles.xaml:64)
             ├─ Border{CardBorderBrush} ← IsRunning
             ├─ TextBlock{CanInfo / EnumId / Description}
             └─ Ellipse{StatusDotBrush} ← IsRunning
InputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime (:36)
  ├─ ILogService _log (:38)   ├─ ICanServiceManager _canManager (:39)
  ├─ ActivationScope _activationScope (:72)   └─ ICanMessageObserver? _canObserver (:51)
```

- `RegisterForNavigation<InputDataView, InputDataViewModel>()`（`App.xaml.cs:427`）完成 View↔VM 绑定；模板资源 `DataCardTemplate` 由 `App.xaml:14` 全局合并（本页 XAML 未局部合并），Input/Analog 共用。
- 代码隐藏仅 `InitializeComponent()`（`InputDataView.xaml.cs:7-10`），符合 AGENTS 2.1「View 不得直连 Service」。

### 2.2 状态管理

| 类型 | 名称 | 语义 |
|---|---|---|
| 集合属性 | `Cards : ObservableCollection<InputDataCardModel>`（`:69`，public get-only） | 唯一对外可观察状态 |
| 私有 | `_frameConfig : InputFrameConfig?`（`:46`） / `_signalMap : Dictionary<uint,List<SignalParseInfo>>?`（`:66`） | 反序列化结果（仅加载期用）/ 报文解析索引（构建后只读） |
| 私有 | `_canObserver`（`:51`） / `_activationScope`（`:72`） | 订阅句柄（非空即已注册）/ 激活代际守卫 |
| 卡片状态 | `IsRunning`（`InputDataCardModel.cs:45-58`） | setter 主动通知派生属性 `StatusDotBrush`/`CardBorderBrush` |

**本页无 `ICommand`**：未定义任何 `DelegateCommand`，用户不可下发操作。

### 2.3 依赖注入

| 依赖 | 注入方式 | 用途 | 非空校验 |
|---|---|---|---|
| `ILogService` | 构造函数（`:74`） | 分级日志 | `:77` 抛 `ArgumentNullException("log")` |
| `ICanServiceManager` | 构造函数（`:74`） | `IsAvailable`/`AttachObserver`/`DetachObserver`/`GetConnectedChannel` | `:78` 抛 `ArgumentNullException("canManager")` |

构造函数只做字段赋值 + Debug 日志，**不加载配置、不触碰硬件**（`:79-80` 注释明示配置加载延后），符合 AGENTS 2.4。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 创建 | 构造函数（`:74-81`） | 赋值 + 日志 |
| 激活 | `OnNavigatedTo`（`:234-281`，`async void`） | ① `_activationScope.Enter()` → ② `await LoadConfigurationAsync()` → ③ `session.IsCurrent` 校验（失效即静默返回）→ ④ 幂等短路 `_canObserver != null` → ⑤ `IsAvailable` 校验 → ⑥ `_signalMap` 非空校验 → ⑦ 创建并注册观察者 |
| 复用 / 持久化 | `IsNavigationTarget`（`:284`）/ `KeepAlive`（`:287`） | 恒 `true` / **false**（数据采集页，导航离开即从 Region 移除并触发 `Destroy`） |
| 失活 | `OnNavigatedFrom`（`:290-302`） | `Leave()` → `DetachObserver()` → 全部卡片 `IsRunning=false` |
| 销毁 | `Destroy`（`:307-319`，`IDestructible`） | 与失活同构（兜底）；`App.xaml.cs:101-132` 在 `OnExit` 遍历 Region 主动调用 |

### 2.5 关键 OOP 决策

**① ActivationScope 会话守卫（P0-12）**　`OnNavigatedTo` 是 `async void`，`await` 期间用户可能已导航离开；旧实现会把观察者注册到已销毁 VM 且永不注销（常驻泄漏）。`ActivationScope` 把「是否仍属当前激活会话」封装为 *RAII 句柄 + 单一校验点*：`Enter()` 自增代际并返回不可变 `ActivationHandle`（`ActivationScope.cs:26-30`）；`IsCurrent`（`ActivationScope.cs:58`：`_active && 代际未被取代`）是唯一判据（`:244`）；`Leave()` 幂等、自增代际使全部在途句柄失效（`ActivationScope.cs:36-40`），由 `OnNavigatedFrom`/`Destroy` 调用（`:293,310`）。

**② 观察者模式 + 匿名观察者工厂**　VM 不实现 `ICanMessageObserver`，而由 `ObserverExtensions.CreateMessageObserver` 生成内部 `AnonymousObserver`（`ObserverExtensions.cs:15-45`）包装两个回调委托：避免 VM 类型泄漏到服务层、避免被 Subject 强引用；`ObserverId = "InputDataViewModel_{GUID:N}"`（`:266`）唯一可追踪，同一 VM 二次注册不会互相覆盖（`CanMessageSubject.cs:90` 以 Id 为键）；只注册 Manager 层主题，不接触硬件层 Subject（AGENTS 7.3）。

**③ 解析元信息值类型化**　`SignalParseInfo`（`:407-412`）为 `private struct`（三个 `int`），热路径按值读取、零堆分配。

**④ 计算/呈现分离**　派发线程只做位运算并写入本地 `(int,bool)[]`（`:339-352`），UI 线程只做属性赋值（`:355-364`）——跨线程边界压缩为一次 `BeginInvoke`。

**⑤ 派生属性驱动样式**　卡片颜色由 `InputDataCardModel.IsRunning` setter 主动通知 `StatusDotBrush`/`CardBorderBrush`（`InputDataCardModel.cs:50-57,61-68`），XAML 直接绑定、无转换器（AGENTS 9.3）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件（行数） | 职责 | 关键成员 |
|---|---|---|---|
| 视图 + 样式 | `Views/InputDataView.xaml`(39)、`Styles/InputDataCardStyles.xaml`(99) | 虚拟化瀑布流宿主；卡片模板与样式 | `ItemsControl`(:17)、`DataCardTemplate`(:64)、`DataCardBorderStyle`(:22) |
| 视图模型 | `ViewModels/InputDataViewModel.cs`(433) | 配置加载 / 映射构建 / 订阅 / 解析 | 见 3.2 |
| 卡片模型 | `Models/InputDataCardModel.cs`(81) | 单卡片可观察状态 | `IsRunning`、`StatusDotBrush`、`CardBorderBrush`、`AccentBrush`(保留未用 :71) |
| 配置模型 | `Models/InputSignalConfigModel.cs`(84) | `input.json` POCO | `InputFrameConfig`/`InputFrameInfo`/`InputSignalConfig` |
| 会话守卫 | `Globals/ActivationScope.cs`(61) | 激活代际状态机 | `Enter`/`Leave`/`ActivationHandle.IsCurrent` |
| 观察者 | `Services/Can/Observer/ObserverExtensions.cs`(47)、`CanMessageSubject.cs`(207) | 匿名观察者；有界队列 + 单消费者批量派发 + 异常隔离 | `CreateMessageObserver`、`Attach`/`Detach`/`NotifyMessageReceived` |
| CAN 门面 + 报文 | `Services/Can/Abstractions/ICanServiceManager.cs`(104)、`Common/CanMessage.cs`(65) | 服务契约；不可变报文 + 构造校验 | `IsAvailable`/`AttachObserver`/`DetachObserver`、`CanMessage.cs:40-45` |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs`(70) | 嵌入资源文本读取（UTF-8） | `ReadResourceAsString`(:10-31) |

### 3.2 关键方法流程

#### 3.2.1 `LoadConfigurationAsync()` → 信号映射构建（`:84-194`）

```
1. FindConfigPath() (:92→:197-229)：① {BaseDirectory}/Files/input.json (:203)
   ② BaseDirectory 起上溯 ≤4 级的 input.json (:214-221，路径异常静默忽略 :223-226) ③ 均无 → null
2. 命中 → await File.ReadAllTextAsync(path, Encoding.UTF8)                       (:95)
   未命中 → EmbeddedResourceHelper.ReadResourceAsString("Files.input.json")      (:100)
   2.1 LogConfigLoaded(来源, json)：Info 记录来源；文本含 U+FFFD 则 Warn 提示
       「配置文件不是有效的 UTF-8 编码，中文将显示为乱码」                        (:422-431)
   读取异常 → LogError + return（_frameConfig 保持 null）                        (:104-108)
3. json 为空 → LogError（含已搜索路径）+ return                                  (:110-115)
4. Deserialize<InputFrameConfig>(json, _jsonOptions)（大小写不敏感 :40-44）        (:119)
5. Signals 空 → Warn + _frameConfig=null + return                                (:121-126)
   Frames  空 → Warn + _frameConfig=null + return                                (:128-133)
6. frameByIndex = Frames.ToDictionary(f => f.FrameIndex)                          (:136)
   ※ FrameIndex 重复将抛 ArgumentException，被 :188 兜底捕获 → 映射整体置 null
7. sorted = Signals.OrderBy(FrameIndex).ThenBy(ByteIdx).ThenBy(BitOffset)         (:142-146)
8. 遍历 sorted，cardIndex 独立自增（跳过无效信号仍与 Cards 对齐）                 (:149-182)
   8.1 FrameIndex 未在 Frames 中 → Warn + continue（不占 cardIndex）              (:154-159)
   8.2 canId = (uint)frame.CanId；_signalMap[canId] += {CardIndex, ByteIdx, BitOffset} (:161-172)
   8.3 Cards.Add(InputDataCardModel{ EnumId, Description, IsRunning=false,
         CanInfo = $"0x{CanId:X} Byte{ByteIdx}.{BitOffset}" })                     (:174-180)
9. LogInfo 汇总：卡片数、CAN ID 个数与列表                                        (:184-186)
10. 任何异常 → LogError + _frameConfig=null + _signalMap=null                     (:188-193)
```

关键不变式：`Cards[i]` 与所有 `SignalParseInfo.CardIndex == i` 一一对应；`_signalMap` 构建完成后为**只读**（热路径仅 `TryGetValue`）。

> **事实提示（可测边界）**：`LoadConfigurationAsync` **不清空 `Cards`**（`:174` 前无 `Cards.Clear()`），`cardIndex` 每次从 0 重新计数（`:149`）。同实例重复 `OnNavigatedTo` 会使卡片累加、且新映射的 `CardIndex` 指向旧卡片区段。生产路径因 `KeepAlive=false` 通常每次新建实例而不暴露；测试若复用实例二次进入，必须预期 `Cards.Count` 翻倍（`DataPageActivationTests.cs:154-162`）。

#### 3.2.2 `HandleMessageReceived()` 位解析 → UI 更新（`:330-365`）

```
入口线程：CanMessageSubject 派发线程（单消费者循环 CanMessageSubject.cs:150-179）
1. message.Direction != Rx → return                       (:332)  屏蔽自发 Tx 回显
2. map = _signalMap（本地快照）；null → return              (:334-335)
3. map.TryGetValue(message.Id) 未命中 → return              (:336)
4. 分配 (cardIndex, isHigh)[signals.Count]                  (:339)
5. 逐信号：DataLength > ByteIdx → bit = (Data[ByteIdx] >> BitOffset) & 0x01,
   isHigh = (bit==1)；否则（帧长不足）→ isHigh = false       (:343-351)
6. Application.Current?.Dispatcher.BeginInvoke → 逐项 idx < Cards.Count 守卫后
   Cards[idx].IsRunning = high                              (:355-364)
```

- 步骤 2 的本地快照使「加载期重建 `_signalMap`」与「派发线程读取」无撕裂风险（引用赋值原子）。
- 步骤 6 的 `idx < Cards.Count` 是索引越界防线，覆盖「映射已更新但 Cards 尚未补齐」的瞬时窗口；`Application.Current?` 使无 Application 时（单测/关机期）静默跳过。

#### 3.2.3 `HandleChannelStatusChanged()`（`:368-387`）与 `DetachObserver()`（`:391-404`）

断开：LogWarn（含 `ChannelNumber`，`:372`）+ `BeginInvoke` 全部卡片 `IsRunning=false`（`:373-379`）。连接：`connected = _canManager.GetConnectedChannel()`（`:383`，**未包 try-catch**）+ LogInfo 记录活跃通道。
`DetachObserver`：`_canObserver==null` 直接返回（幂等）→ `DetachObserver` → 置 null → LogInfo；异常记 Error 但 **不重置 `_canObserver`**（`:400-403`）。

> **事实提示**：`:383` 若在硬件切换/释放窗口抛 `ObjectDisposedException`/`InvalidOperationException`，异常在派发线程抛出，由 `CanMessageSubject.cs:171-176` 捕获记 Error——不会崩溃，但与 `OutputDataViewModel.cs:317-325` 的显式降级风格不一致，属可观测差异点（TC-IN-13）。

### 3.3 模块依赖图

```
InputDataView.xaml ──DataBinding──> InputDataViewModel.Cards ──> InputDataCardModel
      │ StaticResource                     │
      ▼                                    ├── ILogService                      (DI)
Styles/InputDataCardStyles.xaml            ├── ICanServiceManager               (DI)
  （App.xaml:14 全局合并）                  │      └── CanMessageSubject.Attach/Detach
                                           ├── ActivationScope（Globals, new）
                                           ├── ObserverExtensions / EmbeddedResourceHelper（static）
                                           └── InputFrameConfig / InputSignalConfig（Models）

依赖方向：View → ViewModel → Service 接口 → 实现；无反向依赖；VM 不引用任何硬件 DLL（AGENTS 2.1）
```

### 3.4 线程模型

| 执行体 | 线程 | 说明 |
|---|---|---|
| 构造函数 / `OnNavigatedTo` 前半段 | UI（Prism 解析 VM、导航） | 仅赋值；`Enter()` 后立即 `await` |
| `File.ReadAllTextAsync` | 线程池 IO | `:95` |
| `await` 续体（反序列化 + 映射构建 + `Cards.Add`） | **UI 线程**（捕获 `DispatcherSynchronizationContext`） | `JsonSerializer.Deserialize`(:119) 与 `Cards.Add`(:174) 均在 UI 线程；信号量极大时出现可观测 UI 停顿 |
| `HandleMessageReceived` / `HandleChannelStatusChanged` | Subject 单消费者派发线程 | `CanMessageSubject.cs:65,150-179` |
| 卡片属性写入 | UI 线程（`BeginInvoke`） | `:355,373` |
| `OnNavigatedFrom` / `Destroy` | UI 线程（Prism 导航 / Region 移除 / `App.OnExit`） | `:290,307` |

同步原语：**本页不使用任何锁**。安全性来自三条约束：① `_signalMap` 构建完成后不再修改，热路径经本地快照读取；② 所有卡片属性写入串行化到 UI 线程；③ `ActivationScope` 的 `_generation/_active` 仅在 UI 线程读写（`Enter`/`Leave`/`IsCurrent` 全部由 UI 线程发起），故其非 `volatile` 字段（`ActivationScope.cs:16-17`）在本页使用模式下无可见性问题。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 语义 | 行号 |
|---|---|---|---|
| `Cards` | `ObservableCollection<InputDataCardModel> { get; }` | 卡片集合（唯一绑定源） | `:69` |
| `IsNavigationTarget` / `KeepAlive` | `bool` → `true` / `bool => false` | 恒可作为导航目标 / 非持久化 | `:284,287` |
| `OnNavigatedTo` | `async void OnNavigatedTo(NavigationContext)` | 加载配置 + 注册观察者 | `:234` |
| `OnNavigatedFrom` / `Destroy` | `void` | 注销 + 全灭（后者为 `IDestructible` 兜底） | `:290,307` |
| 构造函数 | `InputDataViewModel(ILogService, ICanServiceManager)` | 依赖注入 | `:74` |

私有成员（仅可行为间接验证）：`LoadConfigurationAsync`、`FindConfigPath`、`LogConfigLoaded`、`HandleMessageReceived`、`HandleChannelStatusChanged`、`DetachObserver`、`SignalParseInfo`。

### 4.2 依赖服务调用表

| 服务成员 | 调用点 | 期望 | 失败处理 |
|---|---|---|---|
| `ICanServiceManager.IsAvailable` | `:250` | 为 false 时跳过注册 | Warn（`:252`） |
| `ICanServiceManager.AttachObserver(ICanMessageObserver)` | `:270` | 注册成功 | try-catch → Error + `_canObserver=null`（`:276-280`）；Subject 已释放时抛 `ObjectDisposedException`（`CanMessageSubject.cs:88-89`） |
| `ICanServiceManager.DetachObserver(ICanMessageObserver)` | `:396` | 注销成功 | try-catch → Error（`:400-403`），`_canObserver` 不复位 |
| `ICanServiceManager.GetConnectedChannel()` | `:383` | 返回活跃通道号，`<0` 表示无 | **未捕获**（依赖 Subject 异常隔离） |
| `ILogService.Debug/Info/Warn` / `Error(...)` | `:54,56,58` / `:59-60` | —— | 前者受 `ENABLE_LOG_INPUTDATA` 条件编译（`Allinone.csproj:8`）；后者始终输出 |
| `ObserverExtensions.CreateMessageObserver(id, onMessageReceived, onChannelStatus)` | `:265-268` | 返回 `ICanMessageObserver` | `id` 空或回调 null 抛 `ArgumentNullException`（`ObserverExtensions.cs:20-21`） |

### 4.3 消息契约

**`CanMessage`（`Services/Can/Common/CanMessage.cs`，不可变类）**：本页使用 `Id`（映射键，与 `frame.CanId` 匹配，`:16`）、`Data`（位解析源，构造时防御性 Clone，`:18,50`）、`DataLength`（`=> Data.Length`，越界守卫依据，`:20`）、`Direction`（**必须 Rx** 才处理，`:22`）；`TimestampUs`/`Channel`/`FrameType`/`IsCanFd`/`BitRateSwitch` 未使用。
构造约束（自动化测试可直接利用，`CanMessage.cs:40-45`）：`channel ∉ [0,31]` → `ArgumentOutOfRangeException`；`data` 为 null/空/>64 → `ArgumentException`；`id > 0x1FFFFFFF` → `ArgumentException`。

**`ChannelStatusInfo`（`Services/Can/Common/ChannelStatusInfo.cs`）**：`IsConnected`（`=> State == Connected`，`:33`）为**分支判据**（`:370`）；`ChannelNumber` 仅用于日志（`:372,384`）；`State` 枚举 `Disconnected/Connecting/Connected/Faulted`（`:6-12`）；`ErrorMessage`/`Timestamp` 未使用。

**卡片状态字段（`InputDataCardModel`）**

| 字段 | 类型 | 来源 | 绑定位置 |
|---|---|---|---|
| `EnumId` | string | `sig.EnumId`（`:176`） | `InputDataCardStyles.xaml:88` |
| `CanInfo` | string | `$"0x{CanId:X} Byte{ByteIdx}.{BitOffset}"`（`:177`） | `InputDataCardStyles.xaml:79` |
| `Description` | string（默认 `"--"`，`InputDataCardModel.cs:20`） | `sig.Description` | `InputDataCardStyles.xaml:95` |
| `IsRunning` | bool | 位解析结果 | 派生绑定（下两行） |
| `StatusDotBrush` / `CardBorderBrush` | `Brush`（派生，每次 get 新建） | 绿 `#00A86B` / 灰 `#9AA0A6`；绿 `#00A86B` / 浅灰 `#E6E8EC` | `InputDataCardStyles.xaml:58` / `:24` |
| `AccentBrush` | `Brush?` | 保留未用（`InputDataCardModel.cs:71`） | 无 |

---

## 5. 文件交互格式

### 5.1 读写行为总览

| 项 | 内容 |
|---|---|
| 文件 | `input.json`（**只读**，本页从不写文件） |
| 外部路径优先级 | ① `{BaseDirectory}\Files\input.json`（`:203`）② `BaseDirectory` 起上溯 ≤4 级目录下的 `input.json`（`:214-221`） |
| 兜底 | 嵌入式资源，逻辑名 `Files.input.json`（`Allinone.csproj:47-49`）；查 `Allinone.Files.input.json` 后回退无前缀名（`EmbeddedResourceHelper.cs:15-28`） |
| 编码 | **强制 UTF-8（无 BOM）**：外部显式 `Encoding.UTF8`（`:95`），嵌入资源 `StreamReader(stream, Encoding.UTF8)`（`EmbeddedResourceHelper.cs:19`）。读取后 `LogConfigLoaded` 检查 U+FFFD，命中即 Warn 提示另存为 UTF-8（`:422-431`）——GBK/ANSI 保存的 `input.json` 中文描述会解码为 `□`，此告警使乱码不再静默 |
| 反序列化 | `System.Text.Json`，`PropertyNameCaseInsensitive=true`、`PropertyNamingPolicy=null`（`:40-44`）→ 字段名大小写不敏感，仍以 `[JsonPropertyName]` 声明名为准 |
| 大小上限 | 无显式限制（全文一次性读入内存） |

### 5.2 结构字段表

**根对象 `InputFrameConfig`（`Models/InputSignalConfigModel.cs:9-25`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `GeneratedAt` / `SourceFiles` | string / string[] | 否 | 生成时间戳与来源 C 文件名，仅供人阅读（`:11-15`） |
| `Frames` | `InputFrameInfo[]` | **是** | 空/缺失 → Warn 并整体放弃加载（`:128-133`） |
| `SignalCount` | int | 否 | 声明值，程序**不做一致性校验**（实际以 `Signals.Count` 为准） |
| `Signals` | `InputSignalConfig[]` | **是** | 空/缺失 → Warn 并整体放弃加载（`:121-126`） |

**`InputFrameInfo`（`:31-56`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 信号引用键；**必须唯一**（`ToDictionary` `:136` 重复即抛 → 加载失败） |
| `CanId` | int | **是** | 十进制 CAN ID（不含 FD_FLAG），`(uint)` 转换后与 `CanMessage.Id` 比较（`:161`） |
| `CanIdHex` / `ArrayName` | string | 否 | 仅供人阅读/追溯（如 `s_au8_inputData0`） |
| `IsCanFd` / `DataLength` | bool / int | 否 | 本页**均不使用**（仅监听不发送；帧长以 `CanMessage.DataLength` 为准，`:343`） |

**`InputSignalConfig`（`:62-83`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 未在 `Frames` 中命中 → Warn + 跳过该信号（`:154-159`） |
| `ByteIdx` | int | **是** | 0-based 字节索引；运行时以 `DataLength > ByteIdx` 守卫（`:343`），越界视为熄灭；**负值在 `Data[ByteIdx]` 处抛 `IndexOutOfRangeException`**（由 Subject 异常隔离吞掉并记 Error） |
| `BitOffset` | int | **是** | 0=LSB，7=MSB；**加载/运行期均无范围校验**，`>7` 移位恒为 0（常灭），负值为未定义行为 |
| `EnumId` | string | **是** | 卡片主标识，来自 `hwa_inputs_cfg.h` 枚举名 |
| `Description` | string | 否 | 中文描述；空串时描述行显示空（模型默认 `"--"` 仅在未赋值时生效） |

### 5.3 示例片段（截自 `Allinone/Files/input.json`）

```json
{
  "GeneratedAt": "2026-08-02 15:44:53",
  "SourceFiles": [ "Hwa_Io_Gen.c" ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 1535, "CanIdHex": "0x5FF",
      "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_inputData0" }
  ],
  "SignalCount": 63,
  "Signals": [
    { "FrameIndex": 0, "ByteIdx": 0, "BitOffset": 0,
      "EnumId": "SI_DOWN_TRUNK_RESET_1_IN", "Description": "" },
    { "FrameIndex": 0, "ByteIdx": 7, "BitOffset": 6,
      "EnumId": "SI_SUSPENSION_DOWN_IN",    "Description": "" }
  ]
}
```

现网基线：1 个监控帧（`0x5FF`，CAN FD，64 字节）、63 个信号，`ByteIdx` 0..7、`BitOffset` 0..7 → 卡片按 `Byte.Bit` 升序排列，`CanInfo` 形如 `0x5FF Byte0.0`。

### 5.4 校验规则汇总

| 编号 | 规则 | 违反后果 |
|---|---|---|
| V-IN-01 | 文件必须是合法 JSON | `JsonException` → Error + `_frameConfig`/`_signalMap` 置 null（`:188-193`），卡片 0 张 |
| V-IN-02/03 | `Frames` / `Signals` 非空 | Warn「没有有效的帧配置」（`:130`）/「没有有效信号配置」（`:123`）+ 放弃加载 |
| V-IN-04 | `Frames[].FrameIndex` 唯一 | `ToDictionary` 抛 `ArgumentException` → `:188` 兜底，全部卡片丢失 |
| V-IN-05 | `Signals[].FrameIndex` 存在于 `Frames` | Warn + 跳过该信号（其它信号仍正常，`:154-159`） |
| V-IN-06/07 | `ByteIdx < 帧长`；`BitOffset ∈ [0,7]` | 前者运行时视为常灭（不报错，`:343`）；后者无校验，`>7` 恒灭 |
| V-IN-08 | 编码 UTF-8 无 BOM | BOM 由 `System.Text.Json`/`StreamReader` 容忍；GBK/ANSI 中文描述按 UTF-8 解码产生 U+FFFD（界面显示 `□`），由 `LogConfigLoaded` 记 Warn 提示另存为 UTF-8（`:422-431`），不再静默 |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-IN-01 | `log=null` / `canManager=null` | 构造 VM | 分别抛 `ArgumentNullException("log")`（`:77`）/`("canManager")`（`:78`） |
| TC-IN-02 | 构造完成，未导航 | 断言 `Cards` 与 Mock 交互 | `Cards.Count==0`；`AttachObserver` 0 次（构造不注册，`:80`） |
| TC-IN-03 | `Files/input.json` 含 1 帧 + N 有效信号；`IsAvailable=true` | UI 线程 `OnNavigatedTo(ctx)`，轮询等待 | `Cards.Count==N`；`AttachObserver` 恰好 1 次；`ObserverId` 以 `InputDataViewModel_` 开头 |
| TC-IN-04 | 同 TC-IN-03 | 检查首张卡片 | `EnumId` 为按 `(FrameIndex,ByteIdx,BitOffset)` 升序的首个信号；`CanInfo=="0x5FF Byte0.0"`；`IsRunning==false` |
| TC-IN-05 | 配置含 2 信号：`FrameIndex=0` 有效、`FrameIndex=9` 无效 | `OnNavigatedTo` | `Cards.Count==1`；Warn 含「在 Frames 中未找到」；有效信号 `CardIndex==0`（跳过项不占位，`:149,158`） |
| TC-IN-06 | 已注册观察者，信号 `Byte0.0` | 以 `Rx, Id=0x5FF, Data[0]=0x01` 触发回调并泵送 Dispatcher；随后发 `Data[0]=0x00` | `Cards[0].IsRunning` 依次 `true`→`false`；`StatusDotBrush`/`CardBorderBrush` 在 `#00A86B` 与 `#9AA0A6`/`#E6E8EC` 间切换 |
| TC-IN-07 | 已注册观察者 | 发 `Direction=Tx, Id=0x5FF, Data[0]=0x01`；再发未配置的 `Id=0x123` | 所有卡片 `IsRunning` 保持 false（`:332` 过滤 Tx；`:336` 未命中直接返回） |
| TC-IN-08 | 信号 `ByteIdx=7`，收到 `DataLength=4` 的 Rx 帧 | 触发回调 | 该卡片 `IsRunning==false`（帧长不足视为熄灭，`:348-351`），不抛异常 |
| TC-IN-09 | 多信号同帧（`Byte0.0` 与 `Byte0.1`），`Data[0]=0x02` | 触发一次回调 | `Byte0.0` 卡片 false、`Byte0.1` 卡片 true（同批一次 `BeginInvoke` 内完成） |
| TC-IN-10 | 卡片已点亮 | 触发 `OnChannelStatusChanged(state=Disconnected)` 并泵送 | 全部卡片 `IsRunning==false`；Warn 含「CAN 通道已断开」（`:372`） |
| TC-IN-11 | `IsAvailable=false` | `OnNavigatedTo` | `Cards` 正常填充；`AttachObserver` 0 次；Warn 含「CAN 管理器不可用」（`:252`） |
| TC-IN-12 | 配置 `Signals` 为空数组 | `OnNavigatedTo` | `Cards.Count==0`；`AttachObserver` 0 次（`:256-260` 映射空短路）；Warn 含「没有有效信号配置」 |
| TC-IN-13 | `GetConnectedChannel()` 设为抛 `InvalidOperationException` | 触发 `OnChannelStatusChanged(state=Connected)` | 异常从回调抛出（`:383` 无 try-catch），经 `CanMessageSubject.cs:171-176` 隔离并记 Error，进程不崩溃 |
| TC-IN-14 | 无外部文件、嵌入资源存在 | 删除 `{BaseDir}/Files/input.json` 后 `OnNavigatedTo` | 走嵌入资源分支，Info 含「使用配置文件: 内嵌资源 Files.input.json」（`:101`），`Cards.Count==63` |
| TC-IN-15 | 外部文件内容为 `"{ 非法 JSON"` | `OnNavigatedTo` | `Cards.Count==0`；Error 含「加载 input.json 失败」；不抛到调用方（`:188-193`） |
| TC-IN-16 | 已注册观察者 | `OnNavigatedFrom(ctx)`，随后 `Destroy()` | `DetachObserver` 累计 1 次（幂等，`:393`）；全部卡片 `IsRunning==false`（`:296-301,313-318`）；不抛异常 |
| TC-IN-17 | 已注册观察者，未离开 | 直接 `Destroy()` | `DetachObserver` 1 次；卡片全灭 |
| TC-IN-18 | 大配置（10000 信号）拉长加载窗口 | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom`，等待加载完成 | `AttachObserver` 0 次（`ActivationScope` 守卫，`:244`）——现有用例 `DataPageActivationTests.cs:140-163` |
| TC-IN-19 | 承接 TC-IN-18 | 再次 `OnNavigatedTo` 并等待 | `AttachObserver` 恰好 1 次（新会话有效） |
| TC-IN-20 | 已注册观察者（`_canObserver != null`） | 再次 `OnNavigatedTo` 并等待加载完成 | `AttachObserver` 不再增加（`:248` 幂等短路）；但 `Cards.Count` 翻倍（`:174` 无前置 Clear）——**须按此实际行为断言** |
| TC-IN-21 | 生命周期契约 | 读 `KeepAlive`、`IsNavigationTarget(ctx)` | 分别为 `false`（`:287`）与 `true`（`:284`） |
| TC-IN-22 | `DetachObserver` 设为抛异常 | `OnNavigatedFrom` | 不向外抛；Error 含「注销 CAN 观察者失败」；`_canObserver` 未置空（后续 `Destroy` 会再次尝试，`:400-403`） |
| TC-IN-23 | 视图渲染（UI 冒烟） | 加载 `InputDataView` 并绑定含 N 卡片的 VM | 内容宿主为 `VirtualizingWrapPanel`；可视区外容器未实例化（虚拟化生效，`InputDataView.xaml:20-21,34`） |
| TC-IN-24 | `Files/input.json` 以 GBK/ANSI 写入（如含中文描述的字节 `C3 BB CC F9 C6 AC`） | `OnNavigatedTo` | `Cards` 仍按解析结果生成（乱码内容不阻断加载）；Warn 含「配置文件不是有效的 UTF-8 编码」（`:426-430`）；`Cards[].Description` 含 U+FFFD——**回归守卫：乱码必须伴随告警，不得静默** |

### 6.2 边界与异常场景

| 场景 | 构造方式 | 期望行为 | 依据 |
|---|---|---|---|
| **无信号 / 无帧** | `Signals=[]` / `Frames=[]` | 空页面 + Warn + 不注册观察者 | `:121-133,256-260` |
| **FrameIndex 重复** | `Frames` 两项同 `FrameIndex` | 加载整体失败（Error），卡片 0 张 | `:136,188-193` |
| **信号引用悬空** | `Signals[].FrameIndex` 无对应帧 | 跳过该信号，其余正常，`CardIndex` 连续 | `:154-159` |
| **`BitOffset > 7`** | `BitOffset=8` | 卡片常灭（移位为 0），无异常、无告警 | `:345` |
| **`ByteIdx` 为负 / 帧长不足** | `ByteIdx=-1`；帧 4 字节 + `ByteIdx=7` | 前者 `Data[-1]` 抛 `IndexOutOfRangeException` 被 Subject 隔离记 Error、该卡片不更新；后者视为熄灭 | `:343-351`、`CanMessageSubject.cs:171` |
| **配置文件非 UTF-8** | `Files/input.json` 以 GBK/ANSI 保存 | 中文描述解码为 U+FFFD（界面 `□`）但加载继续；Warn 提示另存为 UTF-8 | `:422-431` |
| **通道断开 / 恢复期竞态** | `state=Disconnected`；`GetConnectedChannel()` 抛异常 | 前者全部熄灭 + Warn；后者回调抛出 → Subject 隔离，无全局弹窗 | `:370-383` |
| **导航竞态（进入→离开 / 离开→再进入）** | 大配置 + 同动作 To/From；连续 From/To | 前者不注册观察者（无泄漏）；后者新代际生效可正常注册 | `ActivationScope.cs:26-40,58` |
| **重复进入同实例** | 连续两次 `OnNavigatedTo` | 观察者不重复注册；卡片累加、映射索引重排（已知行为，按实测断言） | `:149,174,248` |
| **无 `Application.Current`** | 纯单测无 WPF Application | `BeginInvoke` 被空条件跳过，卡片状态不更新，不抛异常 | `:355,373` |
| **派发队列饱和** | 高频报文压测（>4096 待派发） | 丢弃新帧 + Warn「派发队列已满」，UI 不冻结 | `CanMessageSubject.cs:32,140-144` |
| **`AttachObserver` 抛异常 / Subject 已释放** | Mock 抛出；`Dispose` 后 `Attach` | `_canObserver` 置回 null（`:279`），页面可用但无数据；Error 日志 | `:276-280`、`CanMessageSubject.cs:88-89` |

### 6.3 可测性说明

**Mock 注入点**：`ILogService`（`MockBehavior.Loose`，可 `Verify` Warn/Error 文案定位分支）；`ICanServiceManager` —— `SetupGet(m => m.IsAvailable)`、`Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>())).Callback(...)` 捕获观察者实例后直接调用其 `OnMessageReceived`/`OnChannelStatusChanged`，**无需真实硬件即可驱动全部解析逻辑**（参照 `DataPageActivationTests.cs:127-135`）。

**测试基础设施（现有基线）**：`[Collection("WpfDispatcher")]` 提供 UI 线程与 Dispatcher 泵（`DataPageActivationTests.cs:97`）；`DispatcherHelper.InvokeAsync(...)` 在 UI 线程执行 `OnNavigatedTo/From`（`…:148-152`）；`DataPageConfigFixture` 在 `{BaseDir}/Files/` 生成 10000 信号的大 `input.json` 拉长加载窗口、命中 `FindConfigPath` 首选候选（`…:35-56`）——即**配置注入靠文件而非接口**；异步完成断言用带超时轮询 `WaitUntilAsync` 而非固定 `Task.Delay`（`…:115-124`）。

**限制与建议**
1. `OnNavigatedTo` 为 `async void`，测试无法 `await`，必须以「可观察副作用 + 超时轮询」收敛（`Cards.Count` 或 `AttachObserver` 计数）。
2. `_signalMap`、`_canObserver` 私有且无诊断属性，只能通过 `AttachObserver` 回调捕获的观察者对象间接验证解析行为。
3. 配置来源不可通过 DI 替换（`FindConfigPath` 为 `private static`，硬编码 `AppDomain.CurrentDomain.BaseDirectory`），数据驱动测试须操作测试输出目录下的真实文件；并行测试共享该文件，需 Collection 串行化避免互相污染。
4. 卡片颜色断言应比较 `SolidColorBrush.Color` 而非引用：`StatusDotBrush`/`CardBorderBrush` 每次 get 都新建 `SolidColorBrush`（`InputDataCardModel.cs:61-68`）。
5. 页面无命令、无可写属性，UI 自动化（FlaUI 等）只能做**只读断言**：卡片数量、文本内容、状态点颜色、滚动虚拟化行为。
