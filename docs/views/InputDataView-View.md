# InputDataView 规格文档（输入信号监控页）

> 版本 1.0　基线：`Views/InputDataView.xaml`(39 行)、`ViewModels/InputDataViewModel.cs`(393 行)。把 **View + ViewModel 视为独立应用**，作为全功能自动化测试规格依据。除注明文件外，`:N` 均指 `InputDataViewModel.cs` 行号。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

按 `input.json` 描述的位布局，把 ECU 上报的 CAN 输入帧实时解析为若干「数字输入信号卡片」，位=1 点亮、位=0 熄灭，供测试人员一屏观察全部 DI 通道状态。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 前置 | 主流程 | 成功判据 |
|---|---|---|---|---|
| UC-IN-01 | 打开输入监控页 | 应用已启动 | 侧边栏「输入采集输出控制 → INPUT」（`SidebarViewModel.cs:155-163`）→ 导航到 `InputDataView` | 渲染出全部信号卡片，默认灰点 + 浅灰边框 |
| UC-IN-02 | 观察 DI 信号翻转/复位 | 页面激活、通道已连接 | ECU 周期上报 `0x5FF` 帧，某位 0→1，随后 1→0 | 对应卡片状态点与边框绿↔灰（≤1 个派发批次延迟） |
| UC-IN-03 | CAN 不可用时进入 | 驱动不可用 | 导航进入 | 卡片正常渲染但全灭；Warn「CAN 管理器不可用，跳过观察者注册」（`:205`） |
| UC-IN-04 | 通道断链 | 页面激活中 | 通道 Connected → Disconnected | 所有卡片强制熄灭（`:325-332`） |
| UC-IN-05 | 离开页面 | 页面激活中 | 导航到其它视图 | 观察者注销 + 全部卡片熄灭（`:243-255`） |
| UC-IN-06 | 配置缺失/损坏 | 外部与嵌入资源均无有效 `input.json` | 导航进入 | 卡片 0 张，Error/Warn，页面不崩溃（`:103,109-121,176-181`） |
| UC-IN-07 | 异步加载期间快速离开 | 大配置（加载耗时明显） | `OnNavigatedTo` 未完成即 `OnNavigatedFrom` | 加载续体不注册观察者（`:197`） |

### 1.3 功能清单

| # | 功能 | 触发 | 位置 | 说明 |
|---|---|---|---|---|
| F-01 | 配置加载（外部优先） | `OnNavigatedTo` | `:92-103` | 运行目录 `Files\input.json` → 内嵌资源 `Files.input.json`（优先级由 `IJsonConfigLoader` 统一处理，见 5.1） |
| F-02 | 信号映射构建 + 卡片生成 | 加载成功后 | `:124-174` | `CanId → List<SignalParseInfo>`，按 `FrameIndex/ByteIdx/BitOffset` 升序生成卡片 |
| F-03 | 卡片展示 + UI 虚拟化 | 数据绑定 / 滚动 | `InputDataView.xaml:17-37` | `ItemsSource={Binding Cards}`，模板 `DataCardTemplate`；`VirtualizingWrapPanel` + `Recycling` + `CanContentScroll=True` |
| F-04 | 观察者注册 | `OnNavigatedTo` 末段 | `:218-223` | `ObserverExtensions.CreateMessageObserver` + `AttachObserver` |
| F-05 | 报文位解析 → 点亮/熄灭 | CAN Rx 报文 | `:283-318` | 仅 `Direction==Rx`；`(Data[ByteIdx] >> BitOffset) & 1` |
| F-06 | 通道状态联动 | 通道状态变更 | `:321-340` | 断开→全灭；连接→记录活跃通道 |
| F-07 | 观察者注销 | `OnNavigatedFrom` / `Destroy` | `:344-357` | 幂等（`_canObserver==null` 直接返回） |
| F-08 | 条件编译日志 | 全流程 | `:54-61` | `ENABLE_LOG_INPUTDATA`（`Allinone.csproj:8` 已开启）；Error 级无条件输出 |

> 本页 **无任何用户可写交互**：无命令、无输入框、卡片不可点击（`InputDataCardStyles.xaml:22-31` 无 `Cursor`/交互触发器）——这是与 OutputDataView 的核心差别。

### 1.4 非功能需求

| 维度 | 要求 | 依据 |
|---|---|---|
| 渲染性能 | 大信号量下仅渲染可视区域 | `InputDataView.xaml:19-21,34-35` |
| 派发吞吐 | 观察者派发有界队列 4096、批量 64 条/批，满则丢新帧 + Warn | `CanMessageSubject.cs:32,35,155-161` |
| 线程模型 | 位运算在派发线程完成，UI 更新经 `UiDispatcher.TryBeginInvoke` | `:292-317` |
| 异常隔离 | 观察者回调异常由 Subject 逐条捕获，不影响其它观察者 | `CanMessageSubject.cs:179-194` |
| 资源回收 | `KeepAlive=false` + `OnNavigatedFrom` + `Destroy` 双重注销 | `:240,249,266` |
| 抗竞态 | 异步加载期间离开不得注册观察者 | `ActivationScope.cs:26-40`、`:191,197` |
| 编码 / 容错 | 配置读取显式 UTF-8（无 BOM）；加载器检出 U+FFFD 并经 `ConfigLoadResult.EncodingWarning` 上报，VM 转记 Warn 告警，避免中文静默乱码；外部文件缺失/不可用时回退内嵌资源；缺失、字段非法、帧未匹配均降级为空/跳过，不抛到 UI | `JsonConfigLoader.cs:74,193-199`、`:100-101,109-121,176-181,372-391` |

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
InputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime (:35)
  ├─ ILogService _log (:37)   ├─ ICanServiceManager _canManager (:38)
  ├─ IJsonConfigLoader _configLoader (:39)
  ├─ ActivationScope _activationScope (:73)   └─ ICanMessageObserver? _canObserver (:52)
```

- `RegisterForNavigation<InputDataView, InputDataViewModel>()`（`App.xaml.cs:415`）完成 View↔VM 绑定；模板资源 `DataCardTemplate` 由 `App.xaml:14` 全局合并（本页 XAML 未局部合并），Input/Analog 共用。
- 代码隐藏仅 `InitializeComponent()`（`InputDataView.xaml.cs:7-10`），符合 AGENTS 2.1「View 不得直连 Service」。

### 2.2 状态管理

| 类型 | 名称 | 语义 |
|---|---|---|
| 集合属性 | `Cards : ObservableCollection<InputDataCardModel>`（`:70`，public get-only） | 唯一对外可观察状态 |
| 私有 | `_frameConfig : InputFrameConfig?`（`:47`） / `_signalMap : Dictionary<uint,List<SignalParseInfo>>?`（`:67`） | 反序列化结果（仅加载期用）/ 报文解析索引（构建后只读） |
| 私有 | `_canObserver`（`:52`） / `_activationScope`（`:73`） | 订阅句柄（非空即已注册）/ 激活代际守卫 |
| 常量 | `EmbeddedConfigResource = "Files.input.json"`（`:42`） / `ExternalConfigFileName = "input.json"`（`:45`） | 内嵌兜底资源逻辑名 / 运行目录外部覆盖文件名（`Files\` 子目录由加载器拼装） |
| 卡片状态 | `IsRunning`（`InputDataCardModel.cs:45-58`） | setter 主动通知派生属性 `StatusDotBrush`/`CardBorderBrush` |

**加载即替换**：`LoadConfigurationAsync` 入口先 `Cards.Clear()` 并把 `_frameConfig`/`_signalMap` 置 null（`:96-98`）——因 `IsNavigationTarget` 恒为 `true`，同一实例可被重复导航复用，此举保证加载语义为「替换」而非「追加」。

**本页无 `ICommand`**：未定义任何 `DelegateCommand`，用户不可下发操作。

### 2.3 依赖注入

| 依赖 | 注入方式 | 用途 | 非空校验 |
|---|---|---|---|
| `ILogService` | 构造函数（`:75`） | 分级日志 | `:78` 抛 `ArgumentNullException("log")` |
| `ICanServiceManager` | 构造函数（`:75`） | `IsAvailable`/`AttachObserver`/`DetachObserver`/`GetConnectedChannel` | `:79` 抛 `ArgumentNullException("canManager")` |
| `IJsonConfigLoader` | 构造函数（`:75`） | 加载 `input.json`（外部 `Files\input.json` 优先 → 内嵌资源兜底） | `:80` 抛 `ArgumentNullException("configLoader")` |

构造函数只做字段赋值 + Debug 日志，**不加载配置、不触碰硬件**（`:81-82` 注释明示配置加载延后），符合 AGENTS 2.4。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 创建 | 构造函数（`:75-83`） | 赋值 + 日志 |
| 激活 | `OnNavigatedTo`（`:187-234`，`async void`） | ① `_activationScope.Enter()` → ② `await LoadConfigurationAsync()` → ③ `session.IsCurrent` 校验（失效即静默返回）→ ④ 幂等短路 `_canObserver != null` → ⑤ `IsAvailable` 校验 → ⑥ `_signalMap` 非空校验 → ⑦ 创建并注册观察者 |
| 复用 / 持久化 | `IsNavigationTarget`（`:237`）/ `KeepAlive`（`:240`） | 恒 `true` / **false**（数据采集页，导航离开即从 Region 移除并触发 `Destroy`） |
| 失活 | `OnNavigatedFrom`（`:243-255`） | `Leave()` → `DetachObserver()` → 全部卡片 `IsRunning=false` |
| 销毁 | `Destroy`（`:260-272`，`IDestructible`） | 与失活同构（兜底）；`App.xaml.cs:101-132` 在 `OnExit` 遍历 Region 主动调用 |

### 2.5 关键 OOP 决策

**① ActivationScope 会话守卫（P0-12）**　`OnNavigatedTo` 是 `async void`，`await` 期间用户可能已导航离开；旧实现会把观察者注册到已销毁 VM 且永不注销（常驻泄漏）。`ActivationScope` 把「是否仍属当前激活会话」封装为 *RAII 句柄 + 单一校验点*：`Enter()` 自增代际并返回不可变 `ActivationHandle`（`ActivationScope.cs:26-30`）；`IsCurrent`（`ActivationScope.cs:58`：`_active && 代际未被取代`）是唯一判据（`:197`）；`Leave()` 幂等、自增代际使全部在途句柄失效（`ActivationScope.cs:36-40`），由 `OnNavigatedFrom`/`Destroy` 调用（`:246,263`）。

**② 观察者模式 + 匿名观察者工厂**　VM 不实现 `ICanMessageObserver`，而由 `ObserverExtensions.CreateMessageObserver` 生成内部 `AnonymousObserver`（`ObserverExtensions.cs:15-45`）包装两个回调委托：避免 VM 类型泄漏到服务层、避免被 Subject 强引用；`ObserverId = "InputDataViewModel_{GUID:N}"`（`:219`）唯一可追踪，同一 VM 二次注册不会互相覆盖（`CanMessageSubject.cs:93` 以 Id 为键）；只注册 Manager 层主题，不接触硬件层 Subject（AGENTS 7.3）。

**③ 解析元信息值类型化**　`SignalParseInfo`（`:360-365`）为 `private struct`（三个 `int`），热路径按值读取、零堆分配。

**④ 计算/呈现分离**　派发线程只做位运算并写入本地 `(int,bool)[]`（`:292-305`），UI 线程只做属性赋值（`:308-317`）——跨线程边界压缩为一次 `UiDispatcher.TryBeginInvoke`。

**⑤ 派生属性驱动样式**　卡片颜色由 `InputDataCardModel.IsRunning` setter 主动通知 `StatusDotBrush`/`CardBorderBrush`（`InputDataCardModel.cs:45-58,61-68`），XAML 直接绑定、无转换器（AGENTS 9.3）。

**⑥ 加载器抽象（外部优先 + 兜底）**　配置来源解析从 VM 私有 `FindConfigPath()` 上升为 `IJsonConfigLoader`（`Globals/`）：VM 只声明「内嵌资源名 + 外部文件名」并消费 `ConfigLoadResult<T>`（`Success`/`Value`/`SourceDisplay`/`EncodingWarning`/`Warning`/`Error`），不关心路径探测与容错细节。收益：① 三页（Input/Analog/Output）共享同一份来源优先级与编码告警逻辑；② 加载器无日志依赖、无状态，测试可注入 `embeddedResourceReader`/`baseDirectory` 替身，无需操作真实文件（AGENTS 10.5 依赖注入优于内部获取）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件（行数） | 职责 | 关键成员 |
|---|---|---|---|
| 视图 + 样式 | `Views/InputDataView.xaml`(39)、`Styles/InputDataCardStyles.xaml`(99) | 虚拟化瀑布流宿主；卡片模板与样式 | `ItemsControl`(:17)、`DataCardTemplate`(:64)、`DataCardBorderStyle`(:22) |
| 视图模型 | `ViewModels/InputDataViewModel.cs`(393) | 配置加载 / 映射构建 / 订阅 / 解析 | 见 3.2 |
| 卡片模型 | `Models/Input/InputDataCardModel.cs`(81) | 单卡片可观察状态 | `IsRunning`、`StatusDotBrush`、`CardBorderBrush`、`AccentBrush`(保留未用 :71) |
| 配置模型 | `Models/Input/InputFrameConfig.cs`(25)、`InputFrameInfo.cs`(34)、`InputSignalConfig.cs`(30) | `input.json` POCO（一类型一文件） | `InputFrameConfig`/`InputFrameInfo`/`InputSignalConfig` |
| 配置加载器 | `Globals/IJsonConfigLoader.cs`、`JsonConfigLoader.cs`(200)、`ConfigLoadResult.cs` | 外部 `Files\{name}` → 内嵌资源的统一加载与容错 | `LoadAsync<T>`、`ResolveExternalPath`、`TryDeserialize`、`BuildEncodingWarning` |
| 会话守卫 | `Globals/ActivationScope.cs`(61) | 激活代际状态机 | `Enter`/`Leave`/`ActivationHandle.IsCurrent` |
| 观察者 | `Services/Can/Observer/ObserverExtensions.cs`(47)、`CanMessageSubject.cs`(230) | 匿名观察者；有界队列 + 单消费者批量派发 + 异常隔离 | `CreateMessageObserver`、`Attach`/`Detach`/`NotifyMessageReceived` |
| CAN 门面 + 报文 | `Services/Can/Abstractions/ICanServiceManager.cs`(104)、`Common/CanMessage.cs`(65) | 服务契约；不可变报文 + 构造校验 | `IsAvailable`/`AttachObserver`/`DetachObserver`、`CanMessage.cs:40-45` |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs`(70) | 嵌入资源文本读取（UTF-8），由 `JsonConfigLoader` 调用 | `ReadResourceAsString`(:10-31) |

### 3.2 关键方法流程

#### 3.2.1 `LoadConfigurationAsync()` → 信号映射构建（`:92-182`）

```
0. 状态重置：Cards.Clear() / _frameConfig=null / _signalMap=null                      (:96-98)
   —— IsNavigationTarget 恒 true 时同一实例可被重复导航复用，按追加语义写入
      会使卡片翻倍、CardIndex 与 Cards 索引错位
1. await _configLoader.LoadAsync<InputFrameConfig>("Files.input.json", "input.json")   (:100)
   来源优先级由加载器统一处理（见 5.1）：运行目录 Files\input.json → 内嵌资源 Files.input.json
2. LogConfigLoadResult(result)（:101 → :372-391）：外部文件被拒并回退 → Warn（:374-377）；
   整体失败 → Error 并 return（:379-383）；成功 → Info「使用配置文件: {SourceDisplay}」（:385）；
   非 UTF-8 内容 → 额外 Warn（:387-390）
3. !result.Success || result.Value == null → return（Cards 保持空，_frameConfig 保持 null）(:103)
4. Signals 空 → Warn「没有有效信号配置」+ _frameConfig=null + return                     (:109-114)
   Frames  空 → Warn「没有有效的帧配置」+ _frameConfig=null + return                     (:116-121)
5. frameByIndex = Frames.ToDictionary(f => f.FrameIndex)                               (:124)
   ※ FrameIndex 重复将抛 ArgumentException，被 :176 兜底捕获 → 映射整体置 null
6. sorted = Signals.OrderBy(FrameIndex).ThenBy(ByteIdx).ThenBy(BitOffset)              (:130-134)
7. 遍历 sorted，cardIndex 独立自增（跳过无效信号仍与 Cards 对齐）                        (:137-170)
   7.1 FrameIndex 未在 Frames 中 → Warn + continue（不占 cardIndex）                     (:142-147)
   7.2 canId = (uint)frame.CanId；_signalMap[canId] += {CardIndex, ByteIdx, BitOffset}    (:149-160)
   7.3 Cards.Add(InputDataCardModel{ EnumId, Description, IsRunning=false,
        CanInfo = $"0x{CanId:X} Byte{ByteIdx}.{BitOffset}" })                             (:162-168)
8. LogInfo 汇总：卡片数、CAN ID 个数与列表                                              (:172-174)
9. 任何异常 → LogError + _frameConfig=null + _signalMap=null                            (:176-181)
```

关键不变式：`Cards[i]` 与所有 `SignalParseInfo.CardIndex == i` 一一对应（每次加载先 `Cards.Clear()`，故重复导航后依然成立）；`_signalMap` 构建完成后为**只读**（热路径仅 `TryGetValue`）。

> **事实提示（可测边界）**：`Cards.Clear()`（`:96`）保证同实例重复 `OnNavigatedTo` **不再累积卡片**——`Cards.Count` 恒等于「本次配置的有效信号数」，`CardIndex` 与 `Cards` 索引始终对齐（旧实现的「卡片翻倍 / 索引错位」已消除）。加载失败路径（`:103` / `:176-181`）同样保持 `Cards` 为空。

#### 3.2.2 `HandleMessageReceived()` 位解析 → UI 更新（`:283-318`）

```
入口线程：CanMessageSubject 派发线程（单消费者循环 CanMessageSubject.cs:167-208）
1. message.Direction != Rx → return                       (:285)  屏蔽自发 Tx 回显
2. map = _signalMap（本地快照）；null → return              (:287-288)
3. map.TryGetValue(message.Id) 未命中 → return              (:289)
4. 分配 (cardIndex, isHigh)[signals.Count]                  (:292)
5. 逐信号：DataLength > ByteIdx → bit = (Data[ByteIdx] >> BitOffset) & 0x01,
   isHigh = (bit==1)；否则（帧长不足）→ isHigh = false       (:296-304)
6. UiDispatcher.TryBeginInvoke（优先级 Normal）→ 逐项 idx < Cards.Count 守卫后
   Cards[idx].IsRunning = high                              (:308-317)
```

- 步骤 2 的本地快照使「加载期重建 `_signalMap`」与「派发线程读取」无撕裂风险（引用赋值原子）。
- 步骤 6 的 `idx < Cards.Count` 是索引越界防线，覆盖「映射已更新但 Cards 尚未补齐」的瞬时窗口；`UiDispatcher.TryBeginInvoke` 在无 Dispatcher 时（单测/关机期）返回 false 并静默丢弃。

#### 3.2.3 `HandleChannelStatusChanged()`（`:321-340`）与 `DetachObserver()`（`:344-357`）

断开：LogWarn（含 `ChannelNumber`，`:325`）+ `UiDispatcher.TryBeginInvoke` 全部卡片 `IsRunning=false`（`:326-332`）。连接：`connected = _canManager.GetConnectedChannel()`（`:336`，**未包 try-catch**）+ LogInfo 记录活跃通道。
`DetachObserver`：`_canObserver==null` 直接返回（幂等）→ `DetachObserver` → 置 null → LogInfo；异常记 Error 但 **不重置 `_canObserver`**（`:353-356`）。

> **事实提示**：`:336` 若在硬件切换/释放窗口抛 `ObjectDisposedException`/`InvalidOperationException`，异常在派发线程抛出，由 `CanMessageSubject.cs:188-193` 捕获记 Error——不会崩溃，但与 `OutputDataViewModel.cs:300-309` 的显式降级风格不一致，属可观测差异点（TC-IN-13）。

### 3.3 模块依赖图

```
InputDataView.xaml ──DataBinding──> InputDataViewModel.Cards ──> InputDataCardModel
      │ StaticResource                     │
      ▼                                    ├── ILogService                      (DI)
Styles/InputDataCardStyles.xaml            ├── ICanServiceManager               (DI)
  （App.xaml:14 全局合并）                  │      └── CanMessageSubject.Attach/Detach
                                           ├── IJsonConfigLoader                (DI)
                                           │      └── EmbeddedResourceHelper（static）
                                           ├── ActivationScope（Globals, new）
                                           ├── ObserverExtensions（static）
                                           └── InputFrameConfig / InputFrameInfo / InputSignalConfig（Models/Input）

依赖方向：View → ViewModel → Service 接口 → 实现；无反向依赖；VM 不引用任何硬件 DLL（AGENTS 2.1）
```

### 3.4 线程模型

| 执行体 | 线程 | 说明 |
|---|---|---|
| 构造函数 / `OnNavigatedTo` 前半段 | UI（Prism 解析 VM、导航） | 仅赋值；`Enter()` 后立即 `await` |
| `File.ReadAllTextAsync` | 线程池 IO | `JsonConfigLoader.cs:74`（`ConfigureAwait(false)`） |
| `await` 续体（映射构建 + `Cards.Add`） | **UI 线程**（捕获 `DispatcherSynchronizationContext`） | `Cards.Clear()`(:96) 与 `Cards.Add`(:162) 均在 UI 线程；信号量极大时出现可观测 UI 停顿 |
| `HandleMessageReceived` / `HandleChannelStatusChanged` | Subject 单消费者派发线程 | `CanMessageSubject.cs:67,167-208` |
| 卡片属性写入 | UI 线程（`TryBeginInvoke`） | `:308,326` |
| `OnNavigatedFrom` / `Destroy` | UI 线程（Prism 导航 / Region 移除 / `App.OnExit`） | `:243,260` |

同步原语：**本页不使用任何锁**。安全性来自三条约束：① `_signalMap` 构建完成后不再修改，热路径经本地快照读取；② 所有卡片属性写入串行化到 UI 线程；③ `ActivationScope` 的 `_generation/_active` 仅在 UI 线程读写（`Enter`/`Leave`/`IsCurrent` 全部由 UI 线程发起），故其非 `volatile` 字段（`ActivationScope.cs:16-17`）在本页使用模式下无可见性问题。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 语义 | 行号 |
|---|---|---|---|
| `Cards` | `ObservableCollection<InputDataCardModel> { get; }` | 卡片集合（唯一绑定源） | `:70` |
| `IsNavigationTarget` / `KeepAlive` | `bool` → `true` / `bool => false` | 恒可作为导航目标 / 非持久化 | `:237,240` |
| `OnNavigatedTo` | `async void OnNavigatedTo(NavigationContext)` | 加载配置 + 注册观察者 | `:187` |
| `OnNavigatedFrom` / `Destroy` | `void` | 注销 + 全灭（后者为 `IDestructible` 兜底） | `:243,260` |
| 构造函数 | `InputDataViewModel(ILogService, ICanServiceManager, IJsonConfigLoader)` | 依赖注入 | `:75` |

私有成员（仅可行为间接验证）：`LoadConfigurationAsync`、`LogConfigLoadResult`、`HandleMessageReceived`、`HandleChannelStatusChanged`、`DetachObserver`、`SignalParseInfo`。

### 4.2 依赖服务调用表

| 服务成员 | 调用点 | 期望 | 失败处理 |
|---|---|---|---|
| `IJsonConfigLoader.LoadAsync<InputFrameConfig>(embeddedResourceName, overrideFileName)` | `:100` | 返回 `ConfigLoadResult<InputFrameConfig>`；外部文件优先、内嵌兜底 | 不抛业务异常（仅传播取消/致命异常）；失败经 `Success=false` + `Error` 上报，VM 记 Error 并跳过注册（`:103,379-383`） |
| `ICanServiceManager.IsAvailable` | `:203` | 为 false 时跳过注册 | Warn（`:205`） |
| `ICanServiceManager.AttachObserver(ICanMessageObserver)` | `:223` | 注册成功 | try-catch → Error + `_canObserver=null`（`:229-233`）；Subject 已释放时抛 `ObjectDisposedException`（`CanMessageSubject.cs:88-92`） |
| `ICanServiceManager.DetachObserver(ICanMessageObserver)` | `:349` | 注销成功 | try-catch → Error（`:353-356`），`_canObserver` 不复位 |
| `ICanServiceManager.GetConnectedChannel()` | `:336` | 返回活跃通道号，`<0` 表示无 | **未捕获**（依赖 Subject 异常隔离） |
| `ILogService.Debug/Info/Warn` / `Error(...)` | `:55,57,59` / `:60-61` | —— | 前者受 `ENABLE_LOG_INPUTDATA` 条件编译（`Allinone.csproj:8`）；后者始终输出 |
| `ObserverExtensions.CreateMessageObserver(id, onMessageReceived, onChannelStatus)` | `:218-221` | 返回 `ICanMessageObserver` | `id` 空或回调 null 抛 `ArgumentNullException`（`ObserverExtensions.cs:20-21`） |

### 4.3 消息契约

**`CanMessage`（`Services/Can/Common/CanMessage.cs`，不可变类）**：本页使用 `Id`（映射键，与 `frame.CanId` 匹配，`:16`）、`Data`（位解析源，构造时防御性 Clone，`:18,50`）、`DataLength`（`=> Data.Length`，越界守卫依据，`:20`）、`Direction`（**必须 Rx** 才处理，`:22`）；`TimestampUs`/`Channel`/`FrameType`/`IsCanFd`/`BitRateSwitch` 未使用。
构造约束（自动化测试可直接利用，`CanMessage.cs:40-45`）：`channel ∉ [0,31]` → `ArgumentOutOfRangeException`；`data` 为 null/空/>64 → `ArgumentException`；`id > 0x1FFFFFFF` → `ArgumentException`。

**`ChannelStatusInfo`（`Services/Can/Common/ChannelStatusInfo.cs`）**：`IsConnected`（`=> State == Connected`，`:33`）为**分支判据**（`:323`）；`ChannelNumber` 仅用于日志（`:325,337`）；`State` 枚举 `Disconnected/Connecting/Connected/Faulted`（`:6-12`）；`ErrorMessage`/`Timestamp` 未使用。

**卡片状态字段（`InputDataCardModel`）**

| 字段 | 类型 | 来源 | 绑定位置 |
|---|---|---|---|
| `EnumId` | string | `sig.EnumId`（`:164`） | `InputDataCardStyles.xaml:88` |
| `CanInfo` | string | `$"0x{CanId:X} Byte{ByteIdx}.{BitOffset}"`（`:165`） | `InputDataCardStyles.xaml:79` |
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
| 来源优先级 | 由 `IJsonConfigLoader` 统一实现：① `{BaseDirectory}\Files\input.json`（`JsonConfigLoader.cs:155`）② 内嵌资源 `Files.input.json`。**仅此两处**——不再上溯父目录查找同名的裸文件（对发布产物属不可预测行为） |
| 外部文件容错 | 外部文件存在但读取失败或 JSON 非法 → **不阻断加载**，记录原因（`ConfigLoadResult.Warning`）后回退内嵌资源（`JsonConfigLoader.cs:89-99`） |
| 兜底 | 嵌入式资源，逻辑名 `Files.input.json`（`Allinone.csproj:48-49`）；查 `Allinone.Files.input.json` 后回退无前缀名（`EmbeddedResourceHelper.cs:15-28`） |
| 编码 | **强制 UTF-8（无 BOM）**：外部文件 `File.ReadAllTextAsync(path, Encoding.UTF8)`（`JsonConfigLoader.cs:74`），嵌入资源 `StreamReader(stream, Encoding.UTF8)`（`EmbeddedResourceHelper.cs:19`）。加载器检出 U+FFFD 后经 `EncodingWarning` 上报（`JsonConfigLoader.cs:193-199`），VM 转记 Warn（`:387-390`）——GBK/ANSI 保存的 `input.json` 中文描述会解码为 `□`，此告警使乱码不再静默 |
| 反序列化 | `System.Text.Json`，`PropertyNameCaseInsensitive=true`、`PropertyNamingPolicy=null`（`JsonConfigLoader.cs:29-33`）→ 字段名大小写不敏感，仍以 `[JsonPropertyName]` 声明名为准 |
| 大小上限 | 无显式限制（全文一次性读入内存） |

### 5.2 结构字段表

**根对象 `InputFrameConfig`（`Models/Input/InputFrameConfig.cs:9-25`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `GeneratedAt` / `SourceFiles` | string / string[] | 否 | 生成时间戳与来源 C 文件名，仅供人阅读（`:11-15`） |
| `Frames` | `List<InputFrameInfo>` | **是** | 空/缺失 → Warn 并整体放弃加载（`:116-121`） |
| `SignalCount` | int | 否 | 声明值，程序**不做一致性校验**（实际以 `Signals.Count` 为准） |
| `Signals` | `List<InputSignalConfig>` | **是** | 空/缺失 → Warn 并整体放弃加载（`:109-114`） |

**`InputFrameInfo`（`Models/Input/InputFrameInfo.cs:9-34`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 信号引用键；**必须唯一**（`ToDictionary` `:124` 重复即抛 → 加载失败） |
| `CanId` | int | **是** | 十进制 CAN ID（不含 FD_FLAG），`(uint)` 转换后与 `CanMessage.Id` 比较（`:149`） |
| `CanIdHex` / `ArrayName` | string | 否 | 仅供人阅读/追溯（如 `s_au8_inputData0`） |
| `IsCanFd` / `DataLength` | bool / int | 否 | 本页**均不使用**（仅监听不发送；帧长以 `CanMessage.DataLength` 为准，`:296`） |

**`InputSignalConfig`（`Models/Input/InputSignalConfig.cs:9-30`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 未在 `Frames` 中命中 → Warn + 跳过该信号（`:142-147`） |
| `ByteIdx` | int | **是** | 0-based 字节索引；运行时以 `DataLength > ByteIdx` 守卫（`:296`），越界视为熄灭；**负值在 `Data[ByteIdx]` 处抛 `IndexOutOfRangeException`**（由 Subject 异常隔离吞掉并记 Error） |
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
| V-IN-01 | 文件必须是合法 JSON | 该来源被判定不可用：外部文件 → Warn 后回退内嵌资源；两来源均不可用 → `ConfigLoadResult.Success=false`，VM 记 Error（`:379-383`）后直接返回，`Cards` 保持空 |
| V-IN-02/03 | `Frames` / `Signals` 非空 | Warn「没有有效的帧配置」（`:118`）/「没有有效信号配置」（`:111`）+ 放弃加载 |
| V-IN-04 | `Frames[].FrameIndex` 唯一 | `ToDictionary` 抛 `ArgumentException` → `:176` 兜底，全部卡片丢失 |
| V-IN-05 | `Signals[].FrameIndex` 存在于 `Frames` | Warn + 跳过该信号（其它信号仍正常，`:142-147`） |
| V-IN-06/07 | `ByteIdx < 帧长`；`BitOffset ∈ [0,7]` | 前者运行时视为常灭（不报错，`:296`）；后者无校验，`>7` 恒灭 |
| V-IN-08 | 编码 UTF-8 无 BOM | BOM 由 `System.Text.Json`/`StreamReader` 容忍；GBK/ANSI 中文描述按 UTF-8 解码产生 U+FFFD（界面显示 `□`），由加载器检出（`JsonConfigLoader.cs:193-199`）并经 VM 记 Warn 提示另存为 UTF-8（`:387-390`），不再静默；**乱码不阻断加载** |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-IN-01 | `log=null` / `canManager=null` / `configLoader=null` | 构造 VM | 分别抛 `ArgumentNullException("log")`（`:78`）/ `("canManager")`（`:79`）/ `("configLoader")`（`:80`） |
| TC-IN-02 | 构造完成，未导航 | 断言 `Cards` 与 Mock 交互 | `Cards.Count==0`；`AttachObserver` 0 次（构造不注册，`:82`） |
| TC-IN-03 | `Files/input.json` 含 1 帧 + N 有效信号；`IsAvailable=true` | UI 线程 `OnNavigatedTo(ctx)`，轮询等待 | `Cards.Count==N`；`AttachObserver` 恰好 1 次；`ObserverId` 以 `InputDataViewModel_` 开头 |
| TC-IN-04 | 同 TC-IN-03 | 检查首张卡片 | `EnumId` 为按 `(FrameIndex,ByteIdx,BitOffset)` 升序的首个信号；`CanInfo=="0x5FF Byte0.0"`；`IsRunning==false` |
| TC-IN-05 | 配置含 2 信号：`FrameIndex=0` 有效、`FrameIndex=9` 无效 | `OnNavigatedTo` | `Cards.Count==1`；Warn 含「在 Frames 中未找到」；有效信号 `CardIndex==0`（跳过项不占位，`:137,146`） |
| TC-IN-06 | 已注册观察者，信号 `Byte0.0` | 以 `Rx, Id=0x5FF, Data[0]=0x01` 触发回调并泵送 Dispatcher；随后发 `Data[0]=0x00` | `Cards[0].IsRunning` 依次 `true`→`false`；`StatusDotBrush`/`CardBorderBrush` 在 `#00A86B` 与 `#9AA0A6`/`#E6E8EC` 间切换 |
| TC-IN-07 | 已注册观察者 | 发 `Direction=Tx, Id=0x5FF, Data[0]=0x01`；再发未配置的 `Id=0x123` | 所有卡片 `IsRunning` 保持 false（`:285` 过滤 Tx；`:289` 未命中直接返回） |
| TC-IN-08 | 信号 `ByteIdx=7`，收到 `DataLength=4` 的 Rx 帧 | 触发回调 | 该卡片 `IsRunning==false`（帧长不足视为熄灭，`:301-304`），不抛异常 |
| TC-IN-09 | 多信号同帧（`Byte0.0` 与 `Byte0.1`），`Data[0]=0x02` | 触发一次回调 | `Byte0.0` 卡片 false、`Byte0.1` 卡片 true（同批一次 `UiDispatcher.TryBeginInvoke` 内完成） |
| TC-IN-10 | 卡片已点亮 | 触发 `OnChannelStatusChanged(state=Disconnected)` 并泵送 | 全部卡片 `IsRunning==false`；Warn 含「CAN 通道已断开」（`:325`） |
| TC-IN-11 | `IsAvailable=false` | `OnNavigatedTo` | `Cards` 正常填充；`AttachObserver` 0 次；Warn 含「CAN 管理器不可用」（`:205`） |
| TC-IN-12 | 配置 `Signals` 为空数组 | `OnNavigatedTo` | `Cards.Count==0`；`AttachObserver` 0 次（`:209-213` 映射空短路）；Warn 含「没有有效信号配置」 |
| TC-IN-13 | `GetConnectedChannel()` 设为抛 `InvalidOperationException` | 触发 `OnChannelStatusChanged(state=Connected)` | 异常从回调抛出（`:336` 无 try-catch），经 `CanMessageSubject.cs:188-193` 隔离并记 Error，进程不崩溃 |
| TC-IN-14 | 无外部文件、嵌入资源存在 | 删除 `{BaseDir}/Files/input.json` 后 `OnNavigatedTo` | 走嵌入资源分支，`SourceDisplay` 为「内嵌资源 Files.input.json」，Info 含「使用配置文件: 内嵌资源 Files.input.json」（`:385`），`Cards.Count==63` |
| TC-IN-15 | 外部文件内容为 `"{ 非法 JSON"`，内嵌资源存在 | `OnNavigatedTo` | **回退内嵌资源继续加载**：Warn 含「外部配置文件不可用，已回退内嵌资源」（`:376`）；Info 含「使用配置文件: 内嵌资源 Files.input.json」（`:385`）；`Cards.Count==63`；无 Error |
| TC-IN-16 | 外部与内嵌资源同时不可用（外部文件非法 + 加载器内嵌读取委托返回 null） | `OnNavigatedTo` | `Cards.Count==0`；Error 含「未找到可用的 input.json 配置」（`:381`）；不抛到调用方 |
| TC-IN-17 | 已注册观察者 | `OnNavigatedFrom(ctx)`，随后 `Destroy()` | `DetachObserver` 累计 1 次（幂等，`:346`）；全部卡片 `IsRunning==false`（`:249-254,266-271`）；不抛异常 |
| TC-IN-18 | 已注册观察者，未离开 | 直接 `Destroy()` | `DetachObserver` 1 次；卡片全灭 |
| TC-IN-19 | 大配置（10000 信号）拉长加载窗口 | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom`，等待加载完成 | `AttachObserver` 0 次（`ActivationScope` 守卫，`:197`）——现有用例 `DataPageActivationTests.cs:144-169` |
| TC-IN-20 | 承接 TC-IN-19 | 再次 `OnNavigatedTo` 并等待 | `AttachObserver` 恰好 1 次（新会话有效） |
| TC-IN-21 | 已注册观察者（`_canObserver != null`），已有 N 张卡片 | 再次 `OnNavigatedTo` 并等待加载完成 | `AttachObserver` 不再增加（`:201` 幂等短路）；`Cards.Count` **仍为 N**（`:96` 先 `Clear()` 再重建，不再累加）——**须按此实际行为断言** |
| TC-IN-22 | 生命周期契约 | 读 `KeepAlive`、`IsNavigationTarget(ctx)` | 分别为 `false`（`:240`）与 `true`（`:237`） |
| TC-IN-23 | `DetachObserver` 设为抛异常 | `OnNavigatedFrom` | 不向外抛；Error 含「注销 CAN 观察者失败」；`_canObserver` 未置空（后续 `Destroy` 会再次尝试，`:353-356`） |
| TC-IN-24 | 视图渲染（UI 冒烟） | 加载 `InputDataView` 并绑定含 N 卡片的 VM | 内容宿主为 `VirtualizingWrapPanel`；可视区外容器未实例化（虚拟化生效，`InputDataView.xaml:20-21,34`） |
| TC-IN-25 | `Files/input.json` 以 GBK/ANSI 写入（如含中文描述的字节 `C3 BB CC F9 C6 AC`） | `OnNavigatedTo` | `Cards` 仍按解析结果生成（乱码内容不阻断加载）；Warn 含「配置文件不是有效的 UTF-8 编码」（`:387-390`）；`Cards[].Description` 含 U+FFFD——**回归守卫：乱码必须伴随告警，不得静默**（现有用例 `DataPageActivationTests.cs:240-270`） |

### 6.2 边界与异常场景

| 场景 | 构造方式 | 期望行为 | 依据 |
|---|---|---|---|
| **无信号 / 无帧** | `Signals=[]` / `Frames=[]` | 空页面 + Warn + 不注册观察者 | `:109-121,209-213` |
| **FrameIndex 重复** | `Frames` 两项同 `FrameIndex` | 加载整体失败（Error），卡片 0 张 | `:124,176-181` |
| **信号引用悬空** | `Signals[].FrameIndex` 无对应帧 | 跳过该信号，其余正常，`CardIndex` 连续 | `:142-147` |
| **`BitOffset > 7`** | `BitOffset=8` | 卡片常灭（移位为 0），无异常、无告警 | `:298` |
| **`ByteIdx` 为负 / 帧长不足** | `ByteIdx=-1`；帧 4 字节 + `ByteIdx=7` | 前者 `Data[-1]` 抛 `IndexOutOfRangeException` 被 Subject 隔离记 Error、该卡片不更新；后者视为熄灭 | `:296-304`、`CanMessageSubject.cs:188` |
| **外部配置非法 JSON** | `Files/input.json` 内容为 `"{ 非法"` | 该来源被判定不可用并 Warn，回退内嵌资源正常加载（卡片按内嵌配置生成） | `JsonConfigLoader.cs:89-99`、`:376,385` |
| **配置文件非 UTF-8** | `Files/input.json` 以 GBK/ANSI 保存 | 中文描述解码为 U+FFFD（界面 `□`）但加载继续；Warn 提示另存为 UTF-8 | `JsonConfigLoader.cs:193-199`、`:387-390` |
| **通道断开 / 恢复期竞态** | `state=Disconnected`；`GetConnectedChannel()` 抛异常 | 前者全部熄灭 + Warn；后者回调抛出 → Subject 隔离，无全局弹窗 | `:323-336` |
| **导航竞态（进入→离开 / 离开→再进入）** | 大配置 + 同动作 To/From；连续 From/To | 前者不注册观察者（无泄漏）；后者新代际生效可正常注册 | `ActivationScope.cs:26-40,58` |
| **重复进入同实例** | 连续两次 `OnNavigatedTo` | 观察者不重复注册；`Cards` 先清空再重建 → 数量稳定不累加、`CardIndex` 与索引始终对齐 | `:96,137,201` |
| **无 WPF Application / Dispatcher** | 纯单测无 WPF Application | `UiDispatcher.TryBeginInvoke` 返回 false 并静默丢弃，卡片状态不更新，不抛异常 | `:308,326` |
| **派发队列饱和** | 高频报文压测（>4096 待派发） | 丢弃新帧 + Warn「派发队列已满」，UI 不冻结 | `CanMessageSubject.cs:32,155-161` |
| **`AttachObserver` 抛异常 / Subject 已释放** | Mock 抛出；`Dispose` 后 `Attach` | `_canObserver` 置回 null（`:232`），页面可用但无数据；Error 日志 | `:229-233`、`CanMessageSubject.cs:88-92` |

### 6.3 可测性说明

**Mock 注入点**：`ILogService`（`MockBehavior.Loose`，可 `Verify` Warn/Error 文案定位分支）；`ICanServiceManager` —— `SetupGet(m => m.IsAvailable)`、`Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>())).Callback(...)` 捕获观察者实例后直接调用其 `OnMessageReceived`/`OnChannelStatusChanged`，**无需真实硬件即可驱动全部解析逻辑**（参照 `DataPageActivationTests.cs:131-140`）；`IJsonConfigLoader` 可注入替身直接控制加载结果，**无需操作真实文件**（加载器本身亦支持 `embeddedResourceReader`/`baseDirectory` 替身构造，见 `JsonConfigLoaderTests.cs`）。

**测试基础设施（现有基线）**：`[Collection("WpfDispatcher")]` 提供 UI 线程与 Dispatcher 泵（`DataPageActivationTests.cs:102`）；`DispatcherHelper.InvokeAsync(...)` 在 UI 线程执行 `OnNavigatedTo/From`（`…:154-158`）；`DataPageConfigFixture` 在 `{BaseDir}/Files/` 生成 10000 信号的大 `input.json` 拉长加载窗口、命中加载器首选候选（`…:40-61`）——即**配置注入默认靠真实文件**（也可换用 `IJsonConfigLoader` 替身）；异步完成断言用带超时轮询 `WaitUntilAsync` 而非固定 `Task.Delay`（`…:119-129`）。

**限制与建议**
1. `OnNavigatedTo` 为 `async void`，测试无法 `await`，必须以「可观察副作用 + 超时轮询」收敛（`Cards.Count` 或 `AttachObserver` 计数）。
2. `_signalMap`、`_canObserver` 私有且无诊断属性，只能通过 `AttachObserver` 回调捕获的观察者对象间接验证解析行为。
3. 走真实文件路径做数据驱动测试时，配置文件位于测试输出目录 `{BaseDir}/Files/`，并行测试共享该文件，需 Collection 串行化避免互相污染；改注入 `IJsonConfigLoader` 替身则可完全隔离。
4. 卡片颜色断言应比较 `SolidColorBrush.Color` 而非引用：`StatusDotBrush`/`CardBorderBrush` 每次 get 都新建 `SolidColorBrush`（`InputDataCardModel.cs:61-68`）。
5. 页面无命令、无可写属性，UI 自动化（FlaUI 等）只能做**只读断言**：卡片数量、文本内容、状态点颜色、滚动虚拟化行为。