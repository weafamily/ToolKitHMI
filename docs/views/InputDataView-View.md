# InputDataView 规格文档（输入信号监控页）

> 版本 1.9　基线：`Views/InputDataView.xaml`(118 行)、`ViewModels/InputDataViewModel.cs`、`Styles/InputDataCardStyles.xaml`(144 行)、`Models/Input/InputDataCardModel.cs`(64 行)。把 **View + ViewModel 视为独立应用**，作为全功能自动化测试规格依据。除注明文件外，`:N` 均指 `InputDataViewModel.cs` 行号。

> 版本 1.9 变更（右键菜单样式统一）：根右键菜单改用 App 级共享样式 `Styles/ContextMenuStyles.xaml`（`DataContextMenuStyle` / `DataContextMenuItemStyle`——白底 10px 圆角 + 柔和投影、26px 浅蓝图标底片、悬停整行浅蓝底蓝字、禁用态文字转灰且图标降透明），菜单项文案改为「外部加载input_json文件」并新增文档导入图标；`RecognizesAccessKey=False` 保证下划线原样显示。

> 版本 1.8 变更（新增右下角悬浮统计徽标与点亮计数属性）：`InputDataViewModel` 新增只读绑定属性 `TotalCardCount`（卡片总数，重载时先置 0、卡片重建完成后回填）与 `LitCardCount`（当前点亮数，即位=1 的卡片数），并新增私有方法 `SetCardRunning`（`IsRunning` 的唯一变更入口，幂等且增量维护点亮计数）与 `ClearAllRunning`（熄灭全部卡片并一次性归零计数）；`InputDataView.xaml` 顶层由单个 `ItemsControl` 改为「`Grid`[`ItemsControl`, 悬浮 `Border` 徽标]」，徽标位于 `ItemsControl`（及其模板内 `ScrollViewer`）之外、不可命中（`IsHitTestVisible=False`），配置为空（`TotalCardCount==0`）时自动隐藏；新增回归用例 `InputDataViewModel_LitCount_TracksBitChangesAndResets`（对应 TC-IN-36）。

> 版本 1.7 变更（取消固定路径自动加载，改右键菜单手动加载外部 JSON）：① 删除「运行目录 `{BaseDirectory}\Files\input.json` 优先 → 内嵌资源兜底」的自动加载，**默认只加载内嵌资源 `Files.input.json`**；② 新增 `LoadExternalConfigCommand`（根 `UserControl` 右键菜单「外部加载input_json文件」，`OpenFileDialog` 选定文件后立即生效，失败沿用回退语义）与公开可测入口 `AsyncReloadConfiguration(string filePath)`；③ `IJsonConfigLoader` 契约由单方法改为两方法——`AsyncLoad<T>(embeddedResourceName, ct)`（仅读内嵌）与 `AsyncLoadFromFile<T>(filePath, embeddedResourceName, ct)`（读指定外部文件、失败回退内嵌）；加载器删除 `ExternalSubDirectory`/`_baseDirectory`/`ResolveExternalPath` 与两参构造函数；④ `AsyncLoadConfiguration(CancellationToken)` 重构为 `AsyncReloadCore(CancellationToken, string? filePath)`（`filePath == null` 走内嵌、非 null 走外部文件）；⑤ 删除常量 `ExternalConfigFileName`；⑥ 新增命令体异常兜底 `OnCommandFailure`（仅 LogError，不弹窗）。

> 版本 1.6 变更（断链基线缺陷修复）：`HandleChannelStatusChanged` 断开分支除熄灭卡片外**同步重置解析基线**（`PendingHigh` 清零 + `HasPending` 复位）；旧实现只熄灭卡片，重连后 ECU 上报「断链前为 1」的同一位会被 `HandleMessageReceived` 的 `changed=false` 短路吞掉，卡片锁死熄灭直到该位再次 0→1 翻转（视觉状态与真实信号长期不一致）。新增回归用例 `InputDataViewModelTests.cs:248-274`，对应 TC-IN-30。

> 版本 1.5 变更（测试结构合规）：原 `Allinone.Tests/ViewModels/DataPageActivationTests.cs` 违反 Coding §1.3（夹具与测试类同文件）与 Quality §12.1（类名非 `{被测类名}Tests`），拆为 `DataPageConfigFixture`（移入 `TestInfrastructure/`，独立文件）+ `InputDataViewModelTests` / `AnalogDataViewModelTests` / `OutputDataViewModelTests` 三个按被测类命名的文件；本页回归用例路径随之更新（无行为变更）。

> 版本 1.4 变更（合规整改）：① Ui §13.1——`InputDataView.xaml` 的 `ItemsSource` 显式声明 `Mode=OneWay`；② Quality §11.2——反序列化结果由 `_frameConfig` 字段降为 `AsyncLoadConfiguration` 局部变量 `frameConfig`（函数返回即失去引用，大配置不再于页面存续期常驻）；③ Quality §11.1——删除已不存在的构建期日志开关描述（原文声称 `ENABLE_LOG_INPUTDATA` 条件编译；实际日志一律经 `ILogService`，Debug/Release 输出差异由组合根注册的实现决定，见 Engineering §5.2），并校正 `RegisterForNavigation` 与文件行数基线。

> 版本 1.3 变更（资源类型契约修复）：`InputDataCardStyles.xaml` 的 `CardBorderThickness` 由 `sys:Double` 改回 `Thickness`——`StaticResource` 不做类型转换，`double` 值赋给 `BorderThickness`（`Thickness` 类型）会在卡片首次渲染时抛 `InvalidOperationException`（「"2" 不是属性"BorderThickness"的有效值」）并被全局异常处理器弹框；新增回归测试 `Allinone.Tests/Styles/DataCardStyleResourceTests.cs` 覆盖资源键类型契约与 `DataTrigger` 画刷切换。

> 版本 1.2 变更（P1/P2 整改）：① P1-1 —— 配置加载的 `await` 全链路纳入 `try`，取消异常向上传播（由 `async void` 边界统一处理）、致命异常按 `FatalExceptionClassifier` 分级放行；② P1-2 —— 新增 `_loadCts` 取消令牌链（导航离开/销毁即取消在途加载，续体不写已失活页面状态）；③ P2 —— 卡片颜色/尺寸/字体魔法值收敛为 `InputDataCardStyles.xaml` 资源键、`InputDataCardModel.AccentBrush` 死代码删除、`InputDataView.xaml` 补 `VirtualizingPanel.CacheLength`。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

按 `input.json` 描述的位布局，把 ECU 上报的 CAN 输入帧实时解析为若干「数字输入信号卡片」，位=1 点亮、位=0 熄灭，供测试人员一屏观察全部 DI 通道状态。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 前置 | 主流程 | 成功判据 |
|---|---|---|---|---|
| UC-IN-01 | 打开输入监控页 | 应用已启动 | 侧边栏「输入采集输出控制 → INPUT」（`SidebarViewModel.cs:155-163`）→ 导航到 `InputDataView` | 渲染出全部信号卡片，默认灰点 + 浅灰边框 |
| UC-IN-02 | 观察 DI 信号翻转/复位 | 页面激活、通道已连接 | ECU 周期上报 `0x5FF` 帧，某位 0→1，随后 1→0 | 对应卡片状态点与边框绿↔灰（位有变化才刷新，无变化帧零 UI 开销） |
| UC-IN-03 | CAN 不可用时进入 | 驱动不可用 | 导航进入 | 卡片正常渲染但全灭；Warn「CAN 管理器不可用，跳过观察者注册」（`:284`） |
| UC-IN-04 | 通道断链 | 页面激活中 | 通道 Connected → Disconnected | 所有卡片强制熄灭，并**重置解析基线**（`:457-468,470-476`）——保证重连后同位模式仍能重新点亮 |
| UC-IN-05 | 离开页面 | 页面激活中 | 导航到其它视图 | 在途配置加载被取消 + 观察者注销 + 映射表置空 + 全部卡片熄灭（`:328,331,334,336-339`） |
| UC-IN-06 | 配置缺失/损坏 | 内嵌资源 `Files.input.json` 不可用（或右键选定外部文件损坏且内嵌亦不可用） | 导航进入 / 右键选定文件 | 卡片 0 张，Error/Warn，页面不崩溃（`:130,138-150,222-228`） |
| UC-IN-07 | 异步加载期间快速离开 | 大配置（加载耗时明显） | `OnNavigatedTo` 未完成即 `OnNavigatedFrom` | 在途加载被取消（`:482-489`），续体既不写卡片状态也不注册观察者（`:276`） |
| UC-IN-08 | 加载中取消后重新进入 | 承接 UC-IN-07 | 再次导航进入 | 新取消源生效，配置正常加载并注册观察者（`:245-251`） |
| UC-IN-09 | 右键加载外部配置 | 页面激活 | 在页面空白区右键 → 「外部加载input_json文件」→ 选定合法 `input.json`（取消选择则不生效） | 卡片立即按所选文件重建，Info 记来源为文件绝对路径 |
| UC-IN-10 | 观察点亮统计 | 页面激活、配置加载成功 | 查看右下角悬浮统计徽标 | 徽标大字显示当前点亮数、小字显示「共 N 张」（N=卡片总数），随信号翻转实时更新；配置为空时徽标隐藏（`TotalCardCount==0`） |

### 1.3 功能清单

| # | 功能 | 触发 | 位置 | 说明 |
|---|---|---|---|---|
| F-01 | 配置加载（默认内嵌） | `OnNavigatedTo` | `AsyncReloadCore` | **默认只加载内嵌资源 `Files.input.json`**（`filePath == null` 走 `AsyncLoad`，不再自动读运行目录固定路径）；整条链路在 `try` 内（P1-1）；外部来源改由 F-10 手动触发（见 5.1） |
| F-02 | 信号映射构建 + 卡片生成 | 加载成功后 | `:153-216` | `CanId → FrameParseState`（定长 `SignalParseInfo[]` + 预分配 `bool[]` 位缓冲），按 `FrameIndex/ByteIdx/BitOffset` 升序生成卡片 |
| F-03 | 卡片展示 + UI 虚拟化 | 数据绑定 / 滚动 | `InputDataView.xaml`（`Grid` 内 `ItemsControl`） | `ItemsSource={Binding Cards, Mode=OneWay}`，模板 `DataCardTemplate`；`VirtualizingWrapPanel` + `Recycling` + `CanContentScroll=True` + `CacheLength=1,1(Page)` |
| F-04 | 观察者注册 | `OnNavigatedTo` 末段 | `:294-312` | `ObserverExtensions.CreateMessageObserver` + `AttachObserver` |
| F-05 | 报文位解析 → 点亮/熄灭 | CAN Rx 报文 | `:375-404,427-452` | 仅 `Direction==Rx`；位运算写入预分配缓冲，位有变化才请求合并刷新 |
| F-06 | 通道状态联动 | 通道状态变更 | `:445-484` | 断开→全灭 **+ 重置解析基线**（`:457-468`）；连接→记录活跃通道 |
| F-07 | 观察者注销 | `OnNavigatedFrom` / `Destroy` | `:491-504` | 幂等（`_canObserver==null` 直接返回） |
| F-08 | 在途加载取消 | `OnNavigatedFrom` / `Destroy` | `:482-489` | `CancelPendingLoad` 换出 `_loadCts` 后 `Cancel` + `Dispose`（幂等，P1-2） |
| F-09 | 分级日志 | 全流程 | `:56-60` | 经 `ILogService` 转发（Debug/Info/Warn/Error）；**无构建期条件编译**，是否落盘由组合根注册的实现决定（Debug 全量、Release 静默，Engineering §5.2） |
| F-10 | 右键加载外部配置 | 根 `UserControl` 右键菜单「外部加载input_json文件」 | `LoadExternalConfigCommand` | `Microsoft.Win32.OpenFileDialog`（`Filter="JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"`、`InitialDirectory={BaseDirectory}\Files`）选定文件后经 `AsyncReloadConfiguration(path)` 立即重建卡片；用户取消静默返回；读取/解析失败 Warn 后回退内嵌资源 |
| F-11 | 悬浮统计徽标（点亮计数） | 数据绑定 / 卡片状态变化 | `InputDataView.xaml`（`Grid` 第二层悬浮 `Border`） | 右下角悬浮徽标显示当前点亮数与卡片总数：大字 `{Binding LitCardCount}`、小字 `{Binding TotalCardCount, StringFormat='共 {0} 张'}`；计数由 `SetCardRunning`/`ClearAllRunning` 增量维护（不为统计全量扫描卡片）；纯展示层（`IsHitTestVisible=False`），`TotalCardCount==0` 时隐藏 |

> 本页唯一的用户交互是根 `UserControl` 上的右键菜单「外部加载input_json文件」（`LoadExternalConfigCommand`，见 F-10）；无输入框、卡片不可点击（`InputDataCardStyles.xaml:58-72` 无 `Cursor`/交互触发器）——卡片不可点击仍是与 OutputDataView 的核心差别。右下角悬浮统计徽标（F-11）为**纯展示层**，不承载任何交互。

### 1.4 非功能需求

| 维度 | 要求 | 依据 |
|---|---|---|
| 渲染性能 | 大信号量下仅渲染可视区域，并预留一屏容器缓存 | `InputDataView.xaml:18-24,35-40` |
| 派发吞吐 | 观察者派发有界队列 4096、批量 64 条/批，满则丢新帧 + Warn | `CanMessageSubject.cs:32,35,155-161` |
| 线程模型 | 位运算在派发线程完成并写入预分配缓冲；UI 更新按 Dispatcher 周期合并为一次 `FlushPendingStates` | `:383-403,427-452` |
| 异常隔离 | 观察者回调异常由 Subject 逐条捕获，不影响其它观察者 | `CanMessageSubject.cs:179-194` |
| 异常分级 | 加载链路的取消异常向上传播（`async void` 边界统一处理）；非致命异常收敛为「加载失败」，致命异常经 `FatalExceptionClassifier.IsFatal` 放行给全局防线 | `:218-228`、`FatalExceptionClassifier.cs:27-42` |
| 资源回收 | `KeepAlive=false` + `OnNavigatedFrom` + `Destroy` 双重注销（并置空映射表使在途刷新失效） | `:319,325,328,334,348,351,357` |
| 抗竞态 | 异步加载期间离开不得写状态/注册观察者：`ActivationScope` 代际守卫 + `_loadCts` 取消令牌双重约束 | `ActivationScope.cs:26-40`、`:241,276,328,482-489` |
| 热路径零分配 | 报文回调不新建对象（信号元信息定长数组 + 位状态缓冲预分配，缓冲随映射表整体重建） | `:202-212,383-397` |
| 统计开销 | 点亮计数随状态变化增量维护（`FlushPendingStates` 保持 O(变化信号数)），**不为统计全量扫描卡片集合**；熄灭全部卡片时计数一次性归零 | `SetCardRunning`/`ClearAllRunning`（Engineering §6） |
| 编码 / 容错 | 配置读取显式 UTF-8（无 BOM）；加载器检出 U+FFFD 并经 `ConfigLoadResult.EncodingWarning` 上报，VM 转记 Warn 告警，避免中文静默乱码；默认仅内嵌资源，右键菜单选定的外部文件读取/解析失败时回退内嵌资源；缺失、字段非法、帧未匹配均降级为空/跳过，不抛到 UI | `JsonConfigLoader.cs:74,193-199`、`:128,138-150,222-228,538-557` |
| 零硬编码 | 卡片颜色/尺寸/间距/字体统一收敛为 `InputDataCardStyles.xaml` 资源键，样式与模板中无散落魔法值 | `InputDataCardStyles.xaml:33-55`（Ui §13.5.4） |

---

## 2. 设计

### 2.1 MVVM 结构

```
InputDataView.xaml (UserControl, prism:ViewModelLocator.AutoWireViewModel=True)
  └─ Grid （新增承载层：仅用于把悬浮徽标放在 ItemsControl 之外）
       ├─ ItemsControl ItemsSource={Binding Cards, Mode=OneWay}
       │    ├─ ControlTemplate: ScrollViewer(CanContentScroll=True) + ItemsPresenter
       │    ├─ ItemsPanel:      wp:VirtualizingWrapPanel(Horizontal)
       │    └─ ItemTemplate:    DataCardTemplate (InputDataCardStyles.xaml:110)
       │          ├─ Border{Style: DataTrigger on IsRunning}   (InputDataCardStyles.xaml:58-72)
       │          ├─ TextBlock{CanInfo / EnumId / Description}
       │          └─ Ellipse{Style: DataTrigger on IsRunning}  (InputDataCardStyles.xaml:96-107)
       └─ Border （悬浮统计徽标，右下角；后声明即在上层）
            ├─ Style: DataTrigger TotalCardCount==0 → Collapsed
            ├─ TextBlock{LitCardCount}（大字）
            └─ TextBlock{TotalCardCount, StringFormat='共 {0} 张'}（小字）
InputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime (:40)
  ├─ ILogService _log (:42)   ├─ ICanServiceManager _canManager (:43)
  ├─ IJsonConfigLoader _configLoader (:44)
  ├─ ActivationScope _activationScope (:85)   ├─ ICanMessageObserver? _canObserver (:57)
  └─ CancellationTokenSource? _loadCts (:92, P1-2)
```

- `RegisterForNavigation<InputDataView, InputDataViewModel>()`（`App.xaml.cs:444`）完成 View↔VM 绑定；模板资源 `DataCardTemplate` 由 `App.xaml:15` 全局合并，**仅本页使用**——`OutputDataView` 局部合并 `Styles/OutputDataCardStyles.xaml` 并使用其独立的 `OutputDataCardTemplate`（`OutputDataCardStyles.xaml:51`），`AnalogDataView` 走 `DataGrid`（`AnalogDataView.xaml:107`），二者均不经本模板。
- 代码隐藏仅 `InitializeComponent()`（`InputDataView.xaml.cs:7-10`），符合 Engineering §1.1「View 不得直连 Service」。

### 2.2 状态管理

| 类型 | 名称 | 语义 |
|---|---|---|
| 集合属性 | `Cards : ObservableCollection<InputDataCardModel>`（`:82`，public get-only） | 唯一对外可观察状态（卡片集合） |
| 绑定属性 | `TotalCardCount` / `LitCardCount`（public get / private set，`SetProperty` 通知） | 卡片总数 / 当前点亮数；供右下角悬浮统计徽标绑定，重载时先置 0、卡片重建完成后回填 |
| 私有 | `_signalMap : Dictionary<uint,FrameParseState>?` | 报文解析索引（构建后**只读**，含预分配位缓冲） |
| 局部 | `frameConfig`（`AsyncReloadCore` 内） | 反序列化结果；**仅本次加载使用**，函数返回即失去引用，不在页面存续期常驻（Quality §11.2） |
| 私有 | `_flushScheduled : int`（`:79`，`Interlocked` 读写） | UI 刷新是否已在 Dispatcher 队列（0/1），实现多帧合并为一次刷新 |
| 私有 | `_canObserver`（`:57`） / `_activationScope`（`:85`） | 订阅句柄（非空即已注册）/ 激活代际守卫 |
| 私有 | `_loadCts : CancellationTokenSource?`（`:92`） | 在途配置加载的取消源（P1-2）：每次导航进入换新，离开/销毁换出并取消释放 |
| 常量 | `EmbeddedConfigResource = "Files.input.json"`（`:46`） | 默认内嵌资源逻辑名（已删除外部覆盖文件名常量 `ExternalConfigFileName`，外部文件改由右键菜单手动选定） |
| 卡片状态 | `IsRunning`（`InputDataCardModel.cs:47-58`） | 单一通知属性；边框/状态点颜色由 XAML `DataTrigger` 映射（外观不下沉到 Model） |

**加载即替换**：`AsyncReloadCore` 入口先 `Cards.Clear()`、把 `_signalMap` 置 null，并把统计归零（`TotalCardCount=0`、`LitCardCount=0`）（反序列化结果 `frameConfig` 为局部变量，无需重置）——因 `IsNavigationTarget` 恒为 `true`，同一实例可被重复导航复用，此举保证加载语义为「替换」而非「追加」；卡片重建完成后回填 `TotalCardCount = Cards.Count`（加载失败路径提前返回，故保持 0）；右键外部重载与导航进入共用同一入口。

**取消源换新（P1-2）**：`OnNavigatedTo` 每次进入以 `Interlocked.Exchange` 换入新 `_loadCts`，旧源就地 `Cancel` + `Dispose`（`:245-251`）；本次源在 `finally` 中以 CAS（`CompareExchange` 后 `ReferenceEquals`）判定是否由自己 `Dispose`，避免与 `CancelPendingLoad` 重复释放（`:265-273`）。

**唯一命令**：`LoadExternalConfigCommand`（`DelegateCommand`，ctor 内由 `AsyncCommandGuard.AsyncRun(AsyncLoadExternalConfig, OnCommandFailure)` 包裹），经根 `UserControl` 右键菜单触发外部配置加载；命令体异常由 `OnCommandFailure` 兜底（仅 LogError，不弹窗）。卡片本身仍不可点击。

### 2.3 依赖注入

| 依赖 | 注入方式 | 用途 | 非空校验 |
|---|---|---|---|
| `ILogService` | 构造函数（`:94`） | 分级日志 | `:97` 抛 `ArgumentNullException("log")` |
| `ICanServiceManager` | 构造函数（`:94`） | `IsAvailable`/`AttachObserver`/`DetachObserver`/`GetConnectedChannel` | `:98` 抛 `ArgumentNullException("canManager")` |
| `IJsonConfigLoader` | 构造函数（`:94`） | 加载配置：默认 `AsyncLoad` 读内嵌资源 `Files.input.json`；右键选定文件后 `AsyncLoadFromFile` 读该外部文件（失败回退内嵌） | `:99` 抛 `ArgumentNullException("configLoader")` |

构造函数只做字段赋值 + Debug 日志，**不加载配置、不触碰硬件**（`:100-101` 注释明示配置加载延后），符合 Engineering §1.4。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 创建 | 构造函数（`:94-102`） | 赋值 + 日志 |
| 激活 | `OnNavigatedTo`（`:237-313`，`async void`） | ① `_activationScope.Enter()` → ② 换入新 `_loadCts`（旧源取消释放）→ ③ `await AsyncReloadCore(loadCts.Token, null)`（默认内嵌资源）：取消则记 Info 并静默 return，`finally` 按 CAS 终结本次取消源 → ④ `session.IsCurrent` 校验（失效即静默返回）→ ⑤ 幂等短路 `_canObserver != null` → ⑥ `IsAvailable` 校验 → ⑦ `_signalMap` 非空校验 → ⑧ 创建并注册观察者 |
| 复用 / 持久化 | `IsNavigationTarget`（`:316`）/ `KeepAlive`（`:319`） | 恒 `true` / **false**（数据采集页，导航离开即从 Region 移除并触发 `Destroy`） |
| 失活 | `OnNavigatedFrom`（`:322-340`） | `Leave()`（`:325`）→ `CancelPendingLoad()`（`:328`）→ `DetachObserver()`（`:331`）→ 置空 `_signalMap`（使在途刷新失效，`:334`）→ `ClearAllRunning()` 熄灭全部卡片并归零点亮计数 |
| 销毁 | `Destroy`（`:345-363`，`IDestructible`） | 与失活同构（兜底）+ `CancelPendingLoad()`（`:351`）；`App.xaml.cs:101-132` 在 `OnExit` 遍历 Region 主动调用 |

### 2.5 关键 OOP 决策

**① ActivationScope 会话守卫（P0-12）**　`OnNavigatedTo` 是 `async void`，`await` 期间用户可能已导航离开；旧实现会把观察者注册到已销毁 VM 且永不注销（常驻泄漏）。`ActivationScope` 把「是否仍属当前激活会话」封装为 *RAII 句柄 + 单一校验点*：`Enter()` 自增代际并返回不可变 `ActivationHandle`（`ActivationScope.cs:26-30`）；`IsCurrent`（`ActivationScope.cs:58`：`_active && 代际未被取代`）是唯一判据（`:276`）；`Leave()` 幂等、自增代际使全部在途句柄失效（`ActivationScope.cs:36-40`），由 `OnNavigatedFrom`/`Destroy` 调用（`:325,348`）。

**② 观察者模式 + 匿名观察者工厂**　VM 不实现 `ICanMessageObserver`，而由 `ObserverExtensions.CreateMessageObserver` 生成内部 `AnonymousObserver`（`ObserverExtensions.cs:15-45`）包装两个回调委托：避免 VM 类型泄漏到服务层、避免被 Subject 强引用；`ObserverId = "InputDataViewModel_{GUID:N}"`（`:298`）唯一可追踪，同一 VM 二次注册不会互相覆盖（`CanMessageSubject.cs:93` 以 Id 为键）；只注册 Manager 层主题，不接触硬件层 Subject（Can §7.5）。

**③ 解析元信息值类型化**　`SignalParseInfo`（`:507-512`）为 `private struct`（三个 `int`）；加载期一次性落成 `SignalParseInfo[]`（`:185-190`），热路径按下标读取、零堆分配。

**④ 计算与呈现分离 + 跨线程边界收窄**　派发线程只做位运算并把结果写入该帧预分配的 `bool[] PendingHigh`（`:383-397`，与信号定长数组同索引对齐），UI 线程在 `FlushPendingStates` 中只做属性赋值（`:441-450`）——跨线程边界压缩为**每 Dispatcher 周期至多一次** `UiDispatcher.TryBeginInvoke`，由 `_flushScheduled` 抢占标志合并（Engineering §2.3）。

**⑤ 外观归位：Model 只暴露状态，颜色映射留在 View**　`InputDataCardModel` 只保留 `IsRunning` 单一通知属性（`InputDataCardModel.cs:47-58`），删除原先每次 get 都新建 `SolidColorBrush` 的 `StatusDotBrush`/`CardBorderBrush` 派生属性（以及从未绑定的死属性 `AccentBrush`，P2-5 按 Quality §11.2 删除）；边框与状态点颜色由 `Styles/InputDataCardStyles.xaml` 的 `DataTrigger Binding="{Binding IsRunning}"` + `po:Freeze` 冻结共享画刷（`CardActiveBrush`/`CardBorderIdleBrush`/`StatusDotIdleBrush`，`InputDataCardStyles.xaml:33-38,68-70,103-105`）完成。收益：① 合规（外观不得下沉到 Model，Ui §13.5.2/§13.5.4）；② 性能（消除每帧每卡片的新建画刷与跨线程校验开销，Engineering §6）；③ `IsRunning` 通知次数由 3 次降为 1 次。

**⑥ 加载器抽象（默认内嵌 + 外部按需）**　配置来源解析由 `IJsonConfigLoader`（`Globals/`）承担：默认来源为内嵌资源（`AsyncLoad<T>(embeddedResourceName, ct)`），外部文件改由调用方显式传入路径（`AsyncLoadFromFile<T>(filePath, embeddedResourceName, ct)`，失败回退内嵌），VM 消费 `ConfigLoadResult<T>`（`Success`/`Value`/`SourceDisplay`/`EncodingWarning`/`Warning`/`Error`），不关心路径探测与容错细节。收益：① 三页（Input/Analog/Output）共享同一份来源优先级与编码告警逻辑；② 加载器无日志依赖、无状态、无固定外部目录概念，测试可注入 `embeddedResourceReader` 替身，无需操作真实文件（Quality §10.5 依赖注入优于内部获取）。

**⑦ 合并刷新 + 无锁单写单读（P0 性能修复）**　高频报文下「每帧一次 `TryBeginInvoke`」会让 UI 队列积压（Engineering §6 / §2.3）。改法：① `FrameParseState`（`:518-531`）持有预分配 `bool[] PendingHigh` 与 `HasPending` 脏标记，接收线程只在**位确有变化**时置脏并调 `RequestFlush()`（`:400-403`）；② `RequestFlush` 以 `Interlocked.Exchange(ref _flushScheduled, 1)` 抢占，仅第一个报文真正入队（`:413`），`FlushPendingStates` 起始复位标志（`:430`）——同一 Dispatcher 周期内多帧合并为一次刷新，且「先复位再处理」保证处理期间新到的报文不会丢刷新；③ 调度失败（应用关闭/Dispatcher 停止）立即复位标志，避免刷新被永久抑制（`:416-419`）；④ 并发安全不靠锁：`PendingHigh` 元素为单字节 `bool`、单写单读原子，`HasPending` 由接收线程置位、UI 线程清除，`_signalMap` 引用赋值原子——符合 Engineering §2.2「同一资源单一保护点」。副作用：导航离开时置空 `_signalMap`（`:334,357`），使已入队但未执行的刷新回调**自然失效**，从结构上消除「陈旧刷新重新点亮已熄灭卡片」的竞态（回归用例 `InputDataViewModel_NavigateAwayWithPendingFlush_CardsStayOff`）。

**⑧ 取消令牌链：读文件可被生命周期打断（P1-2）**　仅靠 `ActivationScope` 代际守卫（①）只能「事后丢弃续体」，无法中止在途的读文件/大配置解析（10000 信号场景下会白耗 IO 与线程）。故新增 `_loadCts`：`OnNavigatedTo` 进入即换新源并把 `loadCts.Token` 传至 `IJsonConfigLoader.AsyncLoad`/`AsyncLoadFromFile`（`:256`），`OnNavigatedFrom`/`Destroy` 经 `CancelPendingLoad` 换出源后取消（`:482-489`）——读文件立即以 `OperationCanceledException` 结束，`async void` 边界捕获后记 Info 静默退出（`:258-264`，取消是生命周期行为而非故障，对齐 `UdsToolViewModel`/`HwaCodeGenerationViewModel` 既有约定）；`AsyncReloadCore` 在写卡片状态前再校验一次令牌（`:134`），覆盖「文件已读完但取消已生效」的窗口。取消源释放由 `CancelPendingLoad` 与 `OnNavigatedTo` 的 `finally` 经 CAS 二分归属，保证幂等不重复释放（Engineering §3.1）。

**⑨ 悬浮统计徽标：计数做进变更入口，而非刷新时全量扫描**　徽标需实时反映「点亮数 / 总数」，但 10000 卡片场景下每帧全量 `Count(c => c.IsRunning)` 会把 O(变化信号数) 的合并刷新退化为 O(卡片数)。设计要点：
- **徽标必须位于 `ItemsControl`（及其模板内 `ScrollViewer`）之外**：否则它会随卡片内容一起滚动、甚至被虚拟化裁掉（虚拟化只实例化可视区容器）。这正是给根节点新增外层 `Grid` 的唯一目的——`ItemsControl` 的布局与虚拟化配置**完全不变**，仅多一层承载悬浮层（后声明即在上层）。
- **`IsHitTestVisible="False"`**：徽标是纯展示层，若可命中会吞掉其覆盖区域的鼠标事件；而本页的右键菜单（F-10）依赖命中测试把右键事件冒泡到根 `UserControl`，故徽标覆盖区域同样必须能弹出右键菜单。
- **计数增量化**：`IsRunning` 收敛为单一私有写入口 `SetCardRunning`（幂等——先 `if (card.IsRunning == value) return;`，同一帧重复上报同一状态不重复计数；仅在真变化时 `LitCardCount ± 1`）；批量熄灭走 `ClearAllRunning`（一次性 `LitCardCount = 0`，不复用逐张增量——批量清空的增量总和恒为 `-LitCardCount`，逐张计算只会让 O(n) 遍历再做一遍无效通知）。被否决的方案：(a) 把徽标放进 `ItemsControl`/模板内——会随滚动漂移并被虚拟化裁掉；(b) 在 `FlushPendingStates` 中为统计全量扫描卡片——把合并刷新复杂度从 O(变化信号数) 拉回 O(卡片数)，抵消 ⑦ 的性能收益（Engineering §6）。
- **位置选右下角**：不干扰左上起读动线，也不占用顶部区域（后续若加搜索框/工具条不冲突）。徽标画刷键 `CardBorderIdleBrush`/`CardActiveBrush`/`CardSubTextBrush` 均来自 `Styles/InputDataCardStyles.xaml`（`App.xaml:15` 已全局合并），不新增硬编码颜色。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件（行数） | 职责 | 关键成员 |
|---|---|---|---|
| 视图 + 样式 | `Views/InputDataView.xaml`、`Styles/InputDataCardStyles.xaml`(144) | 虚拟化瀑布流宿主 + 右下角悬浮统计徽标；卡片模板与样式（含运行状态画刷、`DataTrigger` 与全部外观资源键） | 顶层 `Grid`[`ItemsControl`, 悬浮 `Border`]、`DataCardTemplate`(:110)、`DataCardBorderStyle`(:58)、`DataCardStatusDotStyle`(:96)、资源键(:33-55) |
| 视图模型 | `ViewModels/InputDataViewModel.cs`(559) | 配置加载（可取消） / 映射构建 / 订阅 / 位解析 / 合并刷新 | 见 3.2 |
| 卡片模型 | `Models/Input/InputDataCardModel.cs`(64) | 单卡片可观察状态（仅 `IsRunning` 一个状态属性驱动外观） | `IsRunning`(:47-58) |
| 配置模型 | `Models/Input/InputFrameConfig.cs`(25)、`InputFrameInfo.cs`(34)、`InputSignalConfig.cs`(30) | `input.json` POCO（一类型一文件） | `InputFrameConfig`/`InputFrameInfo`/`InputSignalConfig` |
| 配置加载器 | `Globals/IJsonConfigLoader.cs`、`JsonConfigLoader.cs`、`ConfigLoadResult.cs` | 内嵌资源（默认来源）与调用方指定外部文件的统一加载与容错（外部失败回退内嵌） | `AsyncLoad<T>(embeddedResourceName, ct)`、`AsyncLoadFromFile<T>(filePath, embeddedResourceName, ct)`、`TryDeserialize`、`BuildEncodingWarning` |
| 会话守卫 | `Globals/ActivationScope.cs`(61) | 激活代际状态机 | `Enter`/`Leave`/`ActivationHandle.IsCurrent` |
| 观察者 | `Services/Can/Observer/ObserverExtensions.cs`(47)、`CanMessageSubject.cs`(230) | 匿名观察者；有界队列 + 单消费者批量派发 + 异常隔离 | `CreateMessageObserver`、`Attach`/`Detach`/`NotifyMessageReceived` |
| CAN 门面 + 报文 | `Services/Can/Abstractions/ICanServiceManager.cs`(104)、`Common/CanMessage.cs`(65) | 服务契约；不可变报文 + 构造校验 | `IsAvailable`/`AttachObserver`/`DetachObserver`、`CanMessage.cs:40-45` |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs`(70) | 内嵌资源文本读取（UTF-8），由 `JsonConfigLoader` 调用 | `ReadResourceAsString`(:10-31) |

### 3.2 关键方法流程

#### 3.2.1 `AsyncReloadCore(CancellationToken, string? filePath)` → 信号映射构建

```
0. 状态重置：Cards.Clear() / _signalMap=null / TotalCardCount=0 / LitCardCount=0（frameConfig 为局部变量，无需重置）
   —— IsNavigationTarget 恒 true 时同一实例可被重复导航复用，按追加语义写入
      会使卡片翻倍、CardIndex 与 Cards 索引错位；统计随卡片集合一并归零
1. try 入口（P1-1）：整条加载链路纳入 try，非致命异常在此收敛为"加载失败"            (:122)
2. filePath == null（OnNavigatedTo 默认路径）
       → await _configLoader.AsyncLoad<InputFrameConfig>("Files.input.json", cancellationToken)
     filePath != null（右键菜单选定外部文件）
       → await _configLoader.AsyncLoadFromFile<InputFrameConfig>(filePath, "Files.input.json", cancellationToken)
   —— 默认只读内嵌资源（不再自动读 {BaseDirectory}\Files\input.json）；外部文件失败由加载器记 Warning 后回退内嵌（见 5.1）
3. LogConfigLoadResult(result)（:128 → :538-557）：外部文件被拒并回退 → Warn（:540-543）；
   整体失败 → Error 并 return（:545-549）；成功 → Info「使用配置文件: {SourceDisplay}」（:551）；
   非 UTF-8 内容 → 额外 Warn（:553-556）
4. !result.Success || result.Value == null → return（Cards 保持空，不构建映射）(:123)
5. cancellationToken.ThrowIfCancellationRequested()（P1-2，Quality §11.3）                 (:134)
   —— 读文件可能在取消生效前已完成；此处再校验，确保已失活页面不写入任何卡片状态
6. Signals 空 → Warn「没有有效信号配置」+ return                    (:133-137)
   Frames  空 → Warn「没有有效的帧配置」+ return                    (:139-143)
7. frameByIndex = Frames.ToDictionary(f => f.FrameIndex)                               (:153)
   ※ FrameIndex 重复将抛 ArgumentException，被 :215 兜底捕获 → 映射整体置 null
8. sorted = Signals.OrderBy(FrameIndex).ThenBy(ByteIdx).ThenBy(BitOffset)              (:159-163)
9. 遍历 sorted，cardIndex 独立自增（跳过无效信号仍与 Cards 对齐）                        (:167-200)
   9.1 FrameIndex 未在 Frames 中 → Warn + continue（不占 cardIndex）                     (:171-176)
   9.2 canId = (uint)frame.CanId；signalsByCanId[canId] += {CardIndex, ByteIdx, BitOffset}(:178-190)
   9.3 Cards.Add(InputDataCardModel{ EnumId, Description, IsRunning=false,
        CanInfo = $"0x{CanId:X} Byte{ByteIdx}.{BitOffset}" })                             (:192-198)
10. 落成定长数组 + 预分配位缓冲（P0 性能）：每个 CanId 建一个 FrameParseState
    { Signals = List.ToArray(), PendingHigh = new bool[count] }，再整体赋给 _signalMap
    —— 报文回调路径此后全程零堆分配（Engineering §6）                                        (:202-212)
    随后回填 TotalCardCount = Cards.Count（卡片总数，供悬浮徽标绑定；加载失败路径提前返回故保持 0）
11. LogInfo 汇总：卡片数、CAN ID 个数与列表                                             (:214-216)
12. catch (OperationCanceledException) → throw（取消向上传播，不降级为加载失败）          (:218-221)
13. catch (Exception ex)：FatalExceptionClassifier.IsFatal → throw（交全局防线）；
    其余 LogError + _signalMap=null                                 (:215-220)
```

关键不变式：`Cards[i]` 与所有 `SignalParseInfo.CardIndex == i` 一一对应（每次加载先 `Cards.Clear()`，故重复导航后依然成立）；`_signalMap` 构建完成后为**只读**（热路径仅 `TryGetValue`，不再写字典）；每帧 `Signals` 与 `PendingHigh` 同索引对齐且长度一致。

> **事实提示（可测边界）**：`Cards.Clear()`（`:118`）保证同实例重复 `OnNavigatedTo` **不再累积卡片**——`Cards.Count` 恒等于「本次配置的有效信号数」，`CardIndex` 与 `Cards` 索引始终对齐（旧实现的「卡片翻倍 / 索引错位」已消除）。加载失败路径（`:130` / `:222-228`）同样保持 `Cards` 为空。

#### 3.2.2 `HandleMessageReceived()` 位解析 → 合并刷新（`:375-404` / `:410-420` / `:427-452`）

```
入口线程：CanMessageSubject 派发线程（单消费者循环 CanMessageSubject.cs:167-208）
1. message.Direction != Rx → return                       (:377)  屏蔽自发 Tx 回显
2. map = _signalMap（本地快照）；null → return              (:379-380)
3. map.TryGetValue(message.Id) 未命中 → return              (:381)
4. signals = frameState.Signals / pending = frameState.PendingHigh（预分配缓冲）  (:383-384)
5. 逐信号（仅位运算，无分配）：DataLength > ByteIdx → bit = (Data[ByteIdx] >> BitOffset) & 1；
   pending[i] != bit → 写回 pending[i] 并置 changed=true                            (:386-397)
6. !changed → return（周期性稳定帧零 UI 工作）                                        (:400)
7. frameState.HasPending = true; RequestFlush()                                    (:402-403)

RequestFlush（接收线程）(:410-420)
8. Interlocked.Exchange(ref _flushScheduled, 1) != 0 → return（已有刷新在队列，合并）  (:413)
9. UiDispatcher.TryBeginInvoke(FlushPendingStates, Normal) 返回 false（无 Dispatcher/已停止）
   → 复位 _flushScheduled=0，避免刷新被永久抑制                                       (:416-419)

FlushPendingStates（UI 线程）(:427-452)
10. 先复位 _flushScheduled=0（处理期间新报文可再次入队，刷新不丢）                     (:430)
11. map 为 null（导航离开已置空）→ return（在途刷新自然失效）                          (:432-433)
12. 仅遍历 HasPending 的帧：清除脏标记 → 逐信号 SetCardRunning(Cards[CardIndex], pending[i])
    （幂等：仅状态真变化时写 IsRunning 并同步 LitCardCount；CardIndex < Cards.Count 索引越界守卫） (:436-451)
```

- 步骤 2 的本地快照使「加载期重建 `_signalMap`」与「派发线程读取」无撕裂风险（引用赋值原子）。
- 步骤 12 的 `CardIndex < Cards.Count` 是索引越界防线，覆盖「映射已更新但 Cards 尚未补齐」的瞬时窗口；`UiDispatcher.TryBeginInvoke` 在无 Dispatcher 时（单测/关机期）返回 false，`RequestFlush` 复位标志并静默丢弃。
- 步骤 5 的 `changed` 判定使**稳定周期帧不产生任何 UI 工作**；合并刷新把同一 Dispatcher 周期内到达的多帧收敛为一次遍历（回归用例 `InputDataViewModel_BurstFrames_CoalescedFlushKeepsLastState`、`InputDataViewModel_RxFrameBits_AppliedToAllCards`）。

#### 3.2.3 `HandleChannelStatusChanged()`（`:445-484`）与 `DetachObserver()`（`:501-514`）
断开：LogWarn（含 `ChannelNumber`，`:454`）+ **重置各帧解析基线**（`PendingHigh` 清零 + `HasPending` 复位，`:457-468`）+ `UiDispatcher.TryBeginInvoke(ClearAllRunning, Normal)` 熄灭全部卡片并把 `LitCardCount` 一次性归零（`:470-476`）。连接：`connected = _canManager.GetConnectedChannel()`（`:480`，**未包 try-catch**）+ LogInfo 记录活跃通道。
`DetachObserver`：`_canObserver==null` 直接返回（幂等，`:503`）→ `DetachObserver` → 置 null → LogInfo；异常记 Error 但 **不重置 `_canObserver`**（`:510-513`）。

> **为什么必须重置基线**：位解析以 `PendingHigh` 为“上一帧状态”基线，只有位发生变化才请求刷新（`:390-391` 短路）。若断开仅熄灭卡片而保留基线，重连后 ECU 上报与断链前相同的位模式时 `changed` 恒为 false → 不请求刷新 → 卡片保持熄灭，直到该位再次 0→1 翻转（视觉状态与真实信号长期不一致）。`HandleChannelStatusChanged` 与 `HandleMessageReceived` 同处派发线程，故复位写操作不与报文解析交错。

> **事实提示**：`:480` 若在硬件切换/释放窗口抛 `ObjectDisposedException`/`InvalidOperationException`，异常在派发线程抛出，由 `CanMessageSubject.cs:188-193` 捕获记 Error——不会崩溃，但与 `OutputDataViewModel.cs:300-309` 的显式降级风格不一致，属可观测差异点（TC-IN-13）。

#### 3.2.4 `CancelPendingLoad()` 取消令牌链（`:482-489`，P1-2）

```
1. cts = Interlocked.Exchange(ref _loadCts, null)   (:484)  先换出再取消
2. cts == null → return                             (:485)  幂等：无在途加载时零开销
3. try { cts.Cancel(); } catch (ObjectDisposedException) { } (:487)
   —— CTS 已被并发释放（Engineering §4.3 容忍语境）
4. cts.Dispose()                                    (:488)
```

- 调用点：`OnNavigatedFrom`（`:328`）与 `Destroy`（`:351`）——覆盖「正常导航离开」与「Region 移除 / `App.OnExit` 兜底」两条失活路径。
- 竞争消解：`OnNavigatedTo` 的 `finally` 只在 `Interlocked.CompareExchange(ref _loadCts, null, loadCts)` 仍返回 `loadCts` 时才 `Dispose`（`:269-272`），因此「离开路径先换出并释放」与「导航续体后收尾」不会重复释放；「后续导航已换入新源」时由新源持有者负责。
- 与 `ActivationScope` 的分工：`_loadCts` 负责**中止在途 IO**（省资源），`IsCurrent`（`:276`）负责**拒绝写已失活页面状态**（保正确），二者互补而非冗余（Quality §11.3）。

### 3.3 模块依赖图

```
InputDataView.xaml ──DataBinding──> InputDataViewModel.Cards ──> InputDataCardModel
      │        └─ 悬浮徽标绑定 TotalCardCount / LitCardCount        │
      │ StaticResource                     │
      ▼                                    ├── ILogService                      (DI)
Styles/InputDataCardStyles.xaml            ├── ICanServiceManager               (DI)
  （App.xaml:15 全局合并，仅本页使用）        │      └── CanMessageSubject.Attach/Detach
                                           ├── IJsonConfigLoader                (DI)
                                           │      └── EmbeddedResourceHelper（static）
                                           ├── ActivationScope（Globals, new）
                                           ├── CancellationTokenSource（BCL, new）
                                           ├── ObserverExtensions（static）
                                           └── InputFrameConfig / InputFrameInfo / InputSignalConfig（Models/Input）

依赖方向：View → ViewModel → Service 接口 → 实现；无反向依赖；VM 不引用任何硬件 DLL（Engineering §1.1）
```

### 3.4 线程模型

| 执行体 | 线程 | 说明 |
|---|---|---|
| 构造函数 / `OnNavigatedTo` 前半段 | UI（Prism 解析 VM、导航） | 仅赋值；`Enter()` 后立即 `await`（`:237`） |
| `File.ReadAllTextAsync` | 线程池 IO | `JsonConfigLoader.cs:74`（`ConfigureAwait(false)`，受 `cancellationToken` 约束） |
| `await` 续体（映射构建 + `Cards.Add`） | **UI 线程**（捕获 `DispatcherSynchronizationContext`） | `Cards.Clear()`(:118) 与 `Cards.Add`(:192) 均在 UI 线程；信号量极大时出现可观测 UI 停顿（导航离开时经令牌取消提前终止） |
| `HandleMessageReceived` / `HandleChannelStatusChanged` | Subject 单消费者派发线程 | `CanMessageSubject.cs:67,167-208` |
| 卡片属性写入（`FlushPendingStates` / 断链熄灭） | UI 线程（`TryBeginInvoke`） | `:416,448,460` |
| `OnNavigatedFrom` / `Destroy` | UI 线程（Prism 导航 / Region 移除 / `App.OnExit`） | `:322,345` |

同步原语：**本页不使用任何锁**。安全性来自六条约束：① `_signalMap` 构建完成后不再修改，热路径经本地快照读取（引用赋值原子）；② 所有卡片属性写入串行化到 UI 线程；③ `_flushScheduled` 仅经 `Interlocked.Exchange` 读写（抢占式合并标志，无复合读改写）；④ 每帧 `PendingHigh` 为单写单读：接收线程按 `i` 写入 `bool` 元素，UI 线程读取同索引元素，单字节读写原子；`HasPending` 由接收线程置位、UI 线程清除，漏置最多让某帧晚一个周期刷新（不会丢最终状态）；⑤ `ActivationScope` 的 `_generation/_active` 仅在 UI 线程读写（`Enter`/`Leave`/`IsCurrent` 全部由 UI 线程发起），故其非 `volatile` 字段（`ActivationScope.cs:16-17`）在本页使用模式下无可见性问题；⑥ `_loadCts` 的换入/换出/终结全部经 `Interlocked.Exchange` / `CompareExchange` 完成，释放归属由 CAS 唯一裁定（`:246,269,484`）。

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 语义 | 行号 |
|---|---|---|---|
| `Cards` | `ObservableCollection<InputDataCardModel> { get; }` | 卡片集合（唯一绑定源） | `:82` |
| `TotalCardCount` / `LitCardCount` | `int { get; private set; }` | 卡片总数 / 当前点亮数（右下角悬浮统计徽标的数据源）；重载时先置 0、卡片重建完成后回填 `TotalCardCount` | —— |
| `IsNavigationTarget` / `KeepAlive` | `bool` → `true` / `bool => false` | 恒可作为导航目标 / 非持久化 | `:316,319` |
| `OnNavigatedTo` | `async void OnNavigatedTo(NavigationContext)` | 加载配置（默认内嵌，可取消）+ 注册观察者 | `:237` |
| `OnNavigatedFrom` / `Destroy` | `void` | 取消在途加载 + 注销 + 置空映射表 + 全灭（后者为 `IDestructible` 兜底） | `:322,345` |
| `LoadExternalConfigCommand` | `DelegateCommand { get; }` | 右键菜单入口：弹 `OpenFileDialog` 选定外部 JSON 后立即重载 | —— |
| `AsyncReloadConfiguration` | `Task AsyncReloadConfiguration(string filePath)` | 公开可测入口：按指定外部文件重载（`filePath` 为 null/空白抛 `ArgumentNullException(nameof(filePath))`） | —— |
| 构造函数 | `InputDataViewModel(ILogService, ICanServiceManager, IJsonConfigLoader)` | 依赖注入 | `:94` |

私有成员（仅可行为间接验证）：`AsyncReloadCore`、`AsyncLoadExternalConfig`、`OnCommandFailure`、`CancelPendingLoad`、`LogConfigLoadResult`、`HandleMessageReceived`、`RequestFlush`、`FlushPendingStates`、`HandleChannelStatusChanged`、`DetachObserver`、`SetCardRunning`（`IsRunning` 唯一变更入口，幂等 + 增量维护 `LitCardCount`）、`ClearAllRunning`（熄灭全部卡片并一次性归零 `LitCardCount`；调用点：`OnNavigatedFrom`、`Destroy`、`HandleChannelStatusChanged` 断链分支）、`SignalParseInfo`、`FrameParseState`。

### 4.2 依赖服务调用表

| 服务成员 | 调用点 | 期望 | 失败处理 |
|---|---|---|---|
| `IJsonConfigLoader.AsyncLoad<InputFrameConfig>(embeddedResourceName, ct)` / `AsyncLoadFromFile<InputFrameConfig>(filePath, embeddedResourceName, ct)` | `AsyncReloadCore` | 默认读内嵌资源；`filePath` 非空时读指定外部文件、读取/解析失败记 `Warning` 后回退内嵌；两源均失败 → `Success=false`、`Error="{外部原因}；{内嵌原因}"`；`ct` 取消时以 `OperationCanceledException` 结束 | 不抛业务异常（仅传播取消/致命异常）；失败经 `Success=false` + `Error` 上报，VM 记 Error 并跳过注册（`:545-549`）；取消向上传播（`:218-221`） |
| `ICanServiceManager.IsAvailable` | `:282` | 为 false 时跳过注册 | Warn（`:284`） |
| `ICanServiceManager.AttachObserver(ICanMessageObserver)` | `:302` | 注册成功 | try-catch → Error + `_canObserver=null`（`:308-312`）；Subject 已释放时抛 `ObjectDisposedException`（`CanMessageSubject.cs:88-92`） |
| `ICanServiceManager.DetachObserver(ICanMessageObserver)` | `:496` | 注销成功 | try-catch → Error（`:500-503`），`_canObserver` 不复位 |
| `ICanServiceManager.GetConnectedChannel()` | `:470` | 返回活跃通道号，`<0` 表示无 | **未捕获**（依赖 Subject 异常隔离） |
| `ILogService.Debug/Info/Warn` / `Error(...)` | `:56-59` / `:60` | —— | 全部经 `ILogService` 转发，**无构建期条件编译**；是否落盘由组合根注册的实现决定（Engineering §5.2） |
| `ObserverExtensions.CreateMessageObserver(id, onMessageReceived, onChannelStatus)` | `:297-300` | 返回 `ICanMessageObserver` | `id` 空或回调 null 抛 `ArgumentNullException`（`ObserverExtensions.cs:20-21`） |

### 4.3 消息契约

**`CanMessage`（`Services/Can/Common/CanMessage.cs`，不可变类）**：本页使用 `Id`（映射键，与 `frame.CanId` 匹配，`:16`）、`Data`（位解析源，构造时防御性 Clone，`:18,50`）、`DataLength`（`=> Data.Length`，越界守卫依据，`:20`）、`Direction`（**必须 Rx** 才处理，`:22`）；`TimestampUs`/`Channel`/`FrameType`/`IsCanFd`/`BitRateSwitch` 未使用。
构造约束（自动化测试可直接利用，`CanMessage.cs:40-45`）：`channel ∉ [0,31]` → `ArgumentOutOfRangeException`；`data` 为 null/空/>64 → `ArgumentException`；`id > 0x1FFFFFFF` → `ArgumentException`。

**`ChannelStatusInfo`（`Services/Can/Common/ChannelStatusInfo.cs`）**：`IsConnected`（`=> State == Connected`，`:33`）为**分支判据**（`:457`）；`ChannelNumber` 仅用于日志（`:459,471`）；`State` 枚举 `Disconnected/Connecting/Connected/Faulted`（`:6-12`）；`ErrorMessage`/`Timestamp` 未使用。

**卡片状态字段（`InputDataCardModel`）**

| 字段 | 类型 | 来源 | 绑定位置 |
|---|---|---|---|
| `EnumId` | string | `sig.EnumId`（`:194`） | `InputDataCardStyles.xaml:130-134` |
| `CanInfo` | string | `$"0x{CanId:X} Byte{ByteIdx}.{BitOffset}"`（`:195`） | `InputDataCardStyles.xaml:125` |
| `Description` | string（默认 `"--"`，`InputDataCardModel.cs:18`） | `sig.Description` | `InputDataCardStyles.xaml:137-140` |
| `IsRunning` | bool | 位解析结果（`pending[i]`，`:448`） | 不直接绑定：驱动两个 `DataTrigger`（`InputDataCardStyles.xaml:68-70`、`:103-105`）切换边框/状态点画刷 |

> **外观映射（P0-1 归位后 + P2-3 资源化）**：颜色不再由 Model 派生属性提供，而是 `Styles/InputDataCardStyles.xaml` 中三条 `po:Freeze` 共享画刷（`CardActiveBrush #00A86B`、`CardBorderIdleBrush #E6E8EC`、`StatusDotIdleBrush #9AA0A6`，定义于 `:33-38`）配合 `DataTrigger Binding="{Binding IsRunning}"` 完成——符合 Ui §13.5.2「外观不得下沉到 Model/VM」；尺寸/间距/字体同文件 `:41-55` 资源键化（Ui §13.5.4）。原 `InputDataCardModel.AccentBrush`（从未绑定）已按 Quality §11.2 删除。

**悬浮统计徽标（界面元素，绑定 `InputDataViewModel` 的 `TotalCardCount` / `LitCardCount`）**：位于 `InputDataView.xaml` 顶层 `Grid` 的第二层（后声明即在上层），右下角 `Border`——`Width/Height=56`、`CornerRadius=28`、`HorizontalAlignment=Right`、`VerticalAlignment=Bottom`、`Margin="0,0,33,16"`、`Background="#F2FFFFFF"`、`BorderBrush={StaticResource CardBorderIdleBrush}`、`BorderThickness=1`、`IsHitTestVisible=False`；内含单个居中的 `TextBlock`，其中两个相邻 `Run`：`{Binding LitCardCount, Mode=OneWay}`（FontSize=18、SemiBold、`CardActiveBrush`）+ `{Binding TotalCardCount, Mode=OneWay, StringFormat=' / {0}'}`（FontSize=12、`CardSubTextBrush`），渲染为单行 `12 / 67`（点亮数在前、总数在后）。两个 `Run` 同处一个 `TextBlock` 故自动共享基线，两种字号无需手工对齐（改用并排 `StackPanel` 需手调 `VerticalAlignment`）；两个 `Run` 必须紧邻写在同一行——`Run` 之间的换行与缩进会被当作空白字符渲染成空格。**`Mode=OneWay` 不可省略**：`Run.Text` 的元数据 `BindsTwoWayByDefault=True`（与 `TextBlock.Text` 的 `False` 不同，反射实测），而 `LitCardCount`/`TotalCardCount` 是只读属性，省略 Mode 时 XAML 加载即抛 `InvalidOperationException`（「无法对只读属性进行 TwoWay 或 OneWayToSource 绑定」）。单行居中位于圆的最宽弦（约 54px），实测内嵌配置 67 张时整行宽约 46px，余量充足。直径取 56 是遮挡与可读性的折中：卡片宽 170，再大（如 112）会盖住右下角整张卡片的信息；主字随直径下调（20→18），分母取 12 与主字拉开层级。**已知取舍**：总数涨到 5 位（如 `12 / 10000`）时单行会超出 56 圆的弦宽——外壳宽度固定，超出部分会被裁掉。边距**不以视图边缘为基准，而以右邻元素为基准**：底部 16；右侧 33 = 16 + 滚动条宽度——右邻是 `ItemsControl` 内 `VerticalScrollBarVisibility="Auto"` 的垂直滚动条（宽 = `SystemParameters.VerticalScrollBarWidth` ≈ 17.33），故右侧须先让出滚动条宽度，徽标到滚动条的视觉间距才与到底边的相等（若按视图边缘取等值 16，扣掉滚动条后视觉只剩约 16−17.33 即负值——徽标会压到滚动条上）。`Border.Style` 中 `DataTrigger Binding="{Binding TotalCardCount}" Value="0"` → `Visibility=Collapsed`：配置加载失败卡片为空时隐藏徽标，避免「0 / 0」噪声。徽标在 `ItemsControl`（及其模板内 `ScrollViewer`）之外，故不随卡片滚动、不被虚拟化裁掉；`IsHitTestVisible=False` 保证其覆盖区域仍能把右键事件冒泡到根 `UserControl`（右键菜单见 F-10）。三个画刷键均来自 `Styles/InputDataCardStyles.xaml`（`App.xaml:15` 已全局合并）。

---

## 5. 文件交互格式

### 5.1 读写行为总览

| 项 | 内容 |
|---|---|
| 文件 | `input.json`（**只读**，本页从不写文件） |
| 加载顺序 | ① **默认来源**：内嵌资源 `Files.input.json`（`AsyncLoad`，**不读任何外部文件、无回退**）；② 用户经根 `UserControl` 右键菜单「外部加载input_json文件」选定文件后，经 `AsyncLoadFromFile(filePath, "Files.input.json", ct)` 读取该绝对路径文件并立即生效。**不再自动读取 `{BaseDirectory}\Files\input.json`**（加载器已删除 `ExternalSubDirectory`/`_baseDirectory`/`ResolveExternalPath`） |
| 外部文件容错 | 选定的外部文件读取失败或 JSON 非法 → **不阻断加载**，记录原因（`ConfigLoadResult.Warning`，文案「外部配置文件不可用，已回退内嵌资源」由 VM 拼）后回退内嵌资源；两来源均失败 → `Success=false`、`Error="{外部原因}；{内嵌原因}"` |
| 兜底 | 内嵌资源，逻辑名 `Files.input.json`（`Allinone.csproj:48-49`）；查 `Allinone.Files.input.json` 后回退无前缀名（`EmbeddedResourceHelper.cs:15-28`）；外部文件命中时 `SourceDisplay` 为文件绝对路径 |
| 编码 | **强制 UTF-8（无 BOM）**：外部文件 `File.ReadAllTextAsync(path, Encoding.UTF8, ct)`（`JsonConfigLoader.cs:74`），嵌入资源 `StreamReader(stream, Encoding.UTF8)`（`EmbeddedResourceHelper.cs:19`）。加载器检出 U+FFFD 后经 `EncodingWarning` 上报（`JsonConfigLoader.cs:193-199`），VM 转记 Warn（`:553-556`）——GBK/ANSI 保存的 `input.json` 中文描述会解码为 `□`，此告警使乱码不再静默 |
| 取消 | 读取受 `_loadCts` 令牌约束（P1-2）：导航离开/销毁即取消，`File.ReadAllTextAsync` 抛出 `OperationCanceledException` 并向上传导（`:218-221,482-489`） |
| 反序列化 | `System.Text.Json`，`PropertyNameCaseInsensitive=true`、`PropertyNamingPolicy=null`（`JsonConfigLoader.cs:29-33`）→ 字段名大小写不敏感，仍以 `[JsonPropertyName]` 声明名为准 |
| 大小上限 | 无显式限制（全文一次性读入内存） |

### 5.2 结构字段表

**根对象 `InputFrameConfig`（`Models/Input/InputFrameConfig.cs:9-25`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `GeneratedAt` / `SourceFiles` | string / string[] | 否 | 生成时间戳与来源 C 文件名，仅供人阅读（`:11-15`） |
| `Frames` | `List<InputFrameInfo>` | **是** | 空/缺失 → Warn 并整体放弃加载（`:145-150`） |
| `SignalCount` | int | 否 | 声明值，程序**不做一致性校验**（实际以 `Signals.Count` 为准） |
| `Signals` | `List<InputSignalConfig>` | **是** | 空/缺失 → Warn 并整体放弃加载（`:138-143`） |

**`InputFrameInfo`（`Models/Input/InputFrameInfo.cs:9-34`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 信号引用键；**必须唯一**（`ToDictionary` `:153` 重复即抛 → 加载失败） |
| `CanId` | int | **是** | 十进制 CAN ID（不含 FD_FLAG），`(uint)` 转换后与 `CanMessage.Id` 比较（`:381`） |
| `CanIdHex` / `ArrayName` | string | 否 | 仅供人阅读/追溯（如 `s_au8_inputData0`） |
| `IsCanFd` / `DataLength` | bool / int | 否 | 本页**均不使用**（仅监听不发送；帧长以 `CanMessage.DataLength` 为准，`:389`） |

**`InputSignalConfig`（`Models/Input/InputSignalConfig.cs:9-30`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `FrameIndex` | int | **是** | 未在 `Frames` 中命中 → Warn + 跳过该信号（`:171-176`） |
| `ByteIdx` | int | **是** | 0-based 字节索引；运行时以 `DataLength > ByteIdx` 守卫（`:389`），越界视为熄灭；**负值在 `Data[ByteIdx]` 处抛 `IndexOutOfRangeException`**（由 Subject 异常隔离吞掉并记 Error） |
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
| V-IN-01 | 文件必须是合法 JSON | 该来源被判定不可用：右键选定的外部文件 → Warn 后回退内嵌资源；两来源均不可用 → `ConfigLoadResult.Success=false`，VM 记 Error（`:545-549`）后直接返回，`Cards` 保持空 |
| V-IN-02/03 | `Frames` / `Signals` 非空 | Warn「没有有效的帧配置」（`:147`）/「没有有效信号配置」（`:140`）+ 放弃加载 |
| V-IN-04 | `Frames[].FrameIndex` 唯一 | `ToDictionary` 抛 `ArgumentException` → `:222` 兜底，全部卡片丢失 |
| V-IN-05 | `Signals[].FrameIndex` 存在于 `Frames` | Warn + 跳过该信号（其它信号仍正常，`:171-176`） |
| V-IN-06/07 | `ByteIdx < 帧长`；`BitOffset ∈ [0,7]` | 前者运行时视为常灭（不报错，`:389`）；后者无校验，`>7` 恒灭 |
| V-IN-08 | 编码 UTF-8 无 BOM | BOM 由 `System.Text.Json`/`StreamReader` 容忍；GBK/ANSI 中文描述按 UTF-8 解码产生 U+FFFD（界面显示 `□`），由加载器检出（`JsonConfigLoader.cs:193-199`）并经 VM 记 Warn 提示另存为 UTF-8（`:553-556`），不再静默；**乱码不阻断加载** |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-IN-01 | `log=null` / `canManager=null` / `configLoader=null` | 构造 VM | 分别抛 `ArgumentNullException("log")`（`:97`）/ `("canManager")`（`:98`）/ `("configLoader")`（`:99`） |
| TC-IN-02 | 构造完成，未导航 | 断言 `Cards` 与 Mock 交互 | `Cards.Count==0`；`AttachObserver` 0 次（构造不注册，`:100-101`） |
| TC-IN-03 | 内嵌资源 `Files.input.json` 含 1 帧 + N 有效信号（或经 `AsyncReloadConfiguration` 注入等价文件）；`IsAvailable=true` | UI 线程 `OnNavigatedTo(ctx)`，轮询等待 | `Cards.Count==N`；`AttachObserver` 恰好 1 次；`ObserverId` 以 `InputDataViewModel_` 开头 |
| TC-IN-04 | 同 TC-IN-03 | 检查首张卡片 | `EnumId` 为按 `(FrameIndex,ByteIdx,BitOffset)` 升序的首个信号；`CanInfo=="0x5FF Byte0.0"`；`IsRunning==false` |
| TC-IN-05 | 配置含 2 信号：`FrameIndex=0` 有效、`FrameIndex=9` 无效 | `OnNavigatedTo` | `Cards.Count==1`；Warn 含「在 Frames 中未找到」；有效信号 `CardIndex==0`（跳过项不占位，`:167,175`） |
| TC-IN-06 | 已注册观察者，信号 `Byte0.0` | 以 `Rx, Id=0x5FF, Data[0]=0x01` 触发回调并泵送 Dispatcher；随后发 `Data[0]=0x00` | `Cards[0].IsRunning` 依次 `true`→`false`；外观不落在 Model——由 `IsRunning` 驱动的两个 `DataTrigger` 切换冻结画刷（`InputDataCardStyles.xaml:68-70`、`:103-105`），断言应针对 `IsRunning`（或样式中资源键的 `SolidColorBrush.Color`），**不再存在 `StatusDotBrush`/`CardBorderBrush`/`AccentBrush` 属性** |
| TC-IN-07 | 已注册观察者 | 发 `Direction=Tx, Id=0x5FF, Data[0]=0x01`；再发未配置的 `Id=0x123` | 所有卡片 `IsRunning` 保持 false（`:377` 过滤 Tx；`:381` 未命中直接返回） |
| TC-IN-08 | 信号 `ByteIdx=7`，收到 `DataLength=4` 的 Rx 帧 | 触发回调 | 该卡片 `IsRunning==false`（帧长不足视为熄灭，`:389-390`），不抛异常 |
| TC-IN-09 | 多信号同帧（`Byte0.0` 与 `Byte0.1`），`Data[0]=0x02` | 触发一次回调 | `Byte0.0` 卡片 false、`Byte0.1` 卡片 true（单次 `FlushPendingStates` 内按帧缓冲逐项落值） |
| TC-IN-10 | 卡片已点亮 | 触发 `OnChannelStatusChanged(state=Disconnected)` 并泵送 | 全部卡片 `IsRunning==false`；Warn 含「CAN 通道已断开」（`:454`）；**各帧解析基线被清零**（`:457-468`，与 TC-IN-30 联动） |
| TC-IN-11 | `IsAvailable=false` | `OnNavigatedTo` | `Cards` 正常填充；`AttachObserver` 0 次；Warn 含「CAN 管理器不可用」（`:284`） |
| TC-IN-12 | 配置 `Signals` 为空数组 | `OnNavigatedTo` | `Cards.Count==0`；`AttachObserver` 0 次（`:288-292` 映射空短路）；Warn 含「没有有效信号配置」 |
| TC-IN-13 | `GetConnectedChannel()` 设为抛 `InvalidOperationException` | 触发 `OnChannelStatusChanged(state=Connected)` | 异常从回调抛出（`:480` 无 try-catch），经 `CanMessageSubject.cs:188-193` 隔离并记 Error，进程不崩溃 |
| TC-IN-14 | 未右键选定外部文件（默认） | `OnNavigatedTo` | 走内嵌资源分支，`SourceDisplay` 为「内嵌资源 Files.input.json」，Info 含「使用配置文件: 内嵌资源 Files.input.json」（`:551`），`Cards.Count==63` |
| TC-IN-15 | 注入合法外部 JSON 文件（`AsyncReloadConfiguration` 传入临时路径） | 调 `AsyncReloadConfiguration(path)` | 卡片按所选文件重建，`SourceDisplay` 为文件绝对路径；无 Warn/Error（现有用例 `InputDataViewModel_ReloadFromValidFile_RebuildsCardsFromFile`） |
| TC-IN-16 | 注入非法 JSON 的外部文件（内嵌资源可用） | 调 `AsyncReloadConfiguration(path)` | **回退内嵌资源继续加载**：Warn 含「外部配置文件不可用，已回退内嵌资源」（`:542`）；Info 含「使用配置文件: 内嵌资源 Files.input.json」（`:551`）；`Cards.Count==63`；无 Error |
| TC-IN-16b | 外部与内嵌资源同时不可用（外部文件非法 + 加载器内嵌读取委托返回 null） | 调 `AsyncReloadConfiguration(path)` | `Cards.Count==0`；Error 含「未找到可用的 input.json 配置」（`:547`）；不抛到调用方 |
| TC-IN-17 | 已注册观察者 | `OnNavigatedFrom(ctx)`，随后 `Destroy()` | `DetachObserver` 累计 1 次（幂等，`:493`）；全部卡片 `IsRunning==false`（`:336-339,359-362`）；不抛异常 |
| TC-IN-18 | 已注册观察者，未离开 | 直接 `Destroy()` | `DetachObserver` 1 次；卡片全灭 |
| TC-IN-19 | 大配置（10000 信号）拉长加载窗口 | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom` | 观察者 0 次且卡片不写入——离开既使激活会话失效（`:276`）又取消在途加载（`:328→482-489`），故**不依赖「加载是否已完成」**，断言可确定性成立——现有用例 `InputDataViewModelTests.cs:82-106` |
| TC-IN-20 | 承接 TC-IN-19 | 再次 `OnNavigatedTo` 并等待 | 新取消源 + 新激活会话生效：`Cards.Count` 达配置信号数，`AttachObserver` 恰好 1 次——现有用例 `InputDataViewModelTests.cs:102-106` |
| TC-IN-21 | 已注册观察者（`_canObserver != null`），已有 N 张卡片 | 再次 `OnNavigatedTo` 并等待加载完成 | `AttachObserver` 不再增加（`:280` 幂等短路）；`Cards.Count` **仍为 N**（`:118` 先 `Clear()` 再重建，不再累加）——**须按此实际行为断言** |
| TC-IN-22 | 生命周期契约 | 读 `KeepAlive`、`IsNavigationTarget(ctx)` | 分别为 `false`（`:319`）与 `true`（`:316`） |
| TC-IN-23 | `DetachObserver` 设为抛异常 | `OnNavigatedFrom` | 不向外抛；Error 含「注销 CAN 观察者失败」；`_canObserver` 未置空（后续 `Destroy` 会再次尝试，`:500-503`） |
| TC-IN-24 | 视图渲染（UI 冒烟） | 加载 `InputDataView` 并绑定含 N 卡片的 VM | 内容宿主为 `VirtualizingWrapPanel`；可视区外容器未实例化（虚拟化生效，`InputDataView.xaml:21-24,37-38`） |
| TC-IN-25 | `Files/input.json` 以 GBK/ANSI 写入（如含中文描述的字节 `C3 BB CC F9 C6 AC`） | `OnNavigatedTo` | `Cards` 仍按解析结果生成（乱码内容不阻断加载）；Warn 含「配置文件不是有效的 UTF-8 编码」（`:553-556`）；`Cards[].Description` 含 U+FFFD——**回归守卫：乱码必须伴随告警，不得静默**（现有用例 `InputDataViewModelTests.cs:117-153`，已改名为 `InputDataViewModel_ReloadFromNonUtf8File_LogsWarnAndKeepsLoading`） |
| TC-IN-26 | 已注册观察者，同一 Dispatcher 动作内连投 3 帧（`0xFF`→`0x00`→`0xFF`） | 触发回调后泵送 Dispatcher | 卡片 `IsRunning` 以**最后一帧**（全 1）收敛；仅产生一次 `FlushPendingStates`（合并刷新）——现有用例 `InputDataViewModelTests.cs:209-226` |
| TC-IN-27 | 已注册观察者，报文已请求刷新但刷新回调尚未执行 | 同一 Dispatcher 动作内先投全 1 帧再 `OnNavigatedFrom(ctx)`，随后等待 | 卡片保持全灭；在途刷新回调因 `_signalMap` 置空而失效，**不得重新点亮**——现有用例 `InputDataViewModelTests.cs:230-250` |
| TC-IN-28 | 配置加载替身返回**可挂起**的 Task（未完成），加载器收到的令牌被记录 | ① `OnNavigatedTo` 后断言「加载器已被调用且收到的令牌可取消」→ ② `OnNavigatedFrom` 后断言「该令牌已进入取消态」→ ③ 排空 Dispatcher 队列 | ① 令牌 `CanBeCanceled==true`（P1-2：令牌确实传至加载器，`:256`）；② 离开即取消（`:328→482-489`）；③ `Cards` 为空且未注册观察者（已取消的加载不写状态、不注册，`:134,276`）——现有用例 `InputDataViewModelTests.cs:284-320` |
| TC-IN-29 | 承接 TC-IN-28，加载替身挂起中 | 同一 Dispatcher 动作内连续两次 `OnNavigatedTo`（不插入离开） | 第一次的取消源被第二次换出并取消（`:246-251`），第一次续体静默退出；第二次以新令牌重新加载，最终状态由第二次决定（旧续体不得覆盖） |
| TC-IN-30 | 已注册观察者；全 1 帧点亮全部卡片后 `OnChannelStatusChanged(state=Disconnected)`，再投一帧**位模式相同**的全 1 帧 | ① 投全 1 帧 → ② 断链 → ③ 重连后投同位模式帧 | ① 卡片全亮；② 断链熄灭全部卡片**并重置解析基线**（`PendingHigh` 清零，`:457-468`）；③ 同位模式帧不得被 `changed=false` 短路（`:390-391`），卡片必须重新全亮——**回归守卫：断链不重置基线会导致重连后卡片锁死熄灭**（现有用例 `InputDataViewModelTests.cs:248-274`） |
| TC-IN-31 | 注入合法外部 JSON（信号数与内嵌不同） | 调 `AsyncReloadConfiguration(临时路径)` | 全部卡片替换为文件内容（`Cards.Count` 等于文件信号数），观察者不重复注册——`InputDataViewModel_ReloadFromValidFile_RebuildsCardsFromFile` |
| TC-IN-32 | 外部文件不存在 | 调 `AsyncReloadConfiguration(临时路径)` | Warn 后回退内嵌资源，卡片按内嵌配置生成——`InputDataViewModel_ReloadFromMissingFile_FallsBackToEmbedded` |
| TC-IN-33 | `filePath` 为 null / 空白串 | 调 `AsyncReloadConfiguration(null)` / `("  ")` | 抛 `ArgumentNullException(nameof(filePath))`——`InputDataViewModel_ReloadWithBlankPath_ThrowsArgumentNullException` |
| TC-IN-34 | 大配置、注入可挂起重载替身 | 重载进行中 `OnNavigatedFrom` | 在途重载被取消，卡片状态不写入、观察者不注册——`InputDataViewModel_NavigateAwayDuringReload_CancelsReloadAndWritesNothing` |
| TC-IN-35 | 外部文件非 UTF-8（GBK/ANSI） | 调 `AsyncReloadConfiguration(临时路径)` | Warn 含「配置文件不是有效的 UTF-8 编码」且加载继续——`InputDataViewModel_ReloadFromNonUtf8File_LogsWarnAndKeepsLoading`（原编码用例改名） |
| TC-IN-36 | 内嵌读取替身注入 3 信号配置 | 读取 `TotalCardCount`/`LitCardCount`，依次投 1 位帧 → 2 位帧 → **重复同位帧** → 全 0 帧 → 断链 → 导航离开 | 总数回填为 3、初始点亮数 0；1 位帧后 `LitCardCount==1` 且与 `Cards.Count(c => c.IsRunning)` 一致；2 位帧后为 2；重复上报同一状态**仍为 2（幂等，防漂移）**；全 0 帧归零；断链归零；导航离开归零——`InputDataViewModel_LitCount_TracksBitChangesAndResets`（点亮计数增量维护的回归守卫） |

### 6.2 边界与异常场景

| 场景 | 构造方式 | 期望行为 | 依据 |
|---|---|---|---|
| **无信号 / 无帧** | `Signals=[]` / `Frames=[]` | 空页面 + Warn + 不注册观察者 | `:138-150,288-292` |
| **FrameIndex 重复** | `Frames` 两项同 `FrameIndex` | 加载整体失败（Error），卡片 0 张 | `:153,222-228` |
| **信号引用悬空** | `Signals[].FrameIndex` 无对应帧 | 跳过该信号，其余正常，`CardIndex` 连续 | `:171-176` |
| **`BitOffset > 7`** | `BitOffset=8` | 卡片常灭（移位为 0），无异常、无告警 | `:390` |
| **`ByteIdx` 为负 / 帧长不足** | `ByteIdx=-1`；帧 4 字节 + `ByteIdx=7` | 前者 `Data[-1]` 抛 `IndexOutOfRangeException` 被 Subject 隔离记 Error、该卡片不更新；后者视为熄灭 | `:389-397`、`CanMessageSubject.cs:188` |
| **外部配置非法 JSON** | 右键选定 / `AsyncReloadConfiguration` 传入内容为 `"{ 非法"` 的文件 | 该来源被判定不可用并 Warn，回退内嵌资源正常加载（卡片按内嵌配置生成） | `JsonConfigLoader.cs`、`:542,551` |
| **配置文件非 UTF-8** | 外部文件（右键菜单选定）以 GBK/ANSI 保存 | 中文描述解码为 U+FFFD（界面 `□`）但加载继续；Warn 提示另存为 UTF-8 | `JsonConfigLoader.cs:193-199`、`:553-556` |
| **加载中导航离开（P1-2）** | 大配置 + 同动作 To/From | 在途读文件被取消（加载器抛 `OperationCanceledException`，`:218-221`）→ `async void` 边界记 Info 静默退出（`:258-264`）→ 不注册、不写卡片 | `:241-276,482-489` |
| **取消后重新进入** | 承接上一条，再次 To | 旧取消源被换出取消、新源重新加载，最终由新会话决定状态 | `:245-251` |
| **通道断开 / 恢复期竞态** | `state=Disconnected`；`GetConnectedChannel()` 抛异常 | 前者全部熄灭 + Warn + **同步重置解析基线**（`PendingHigh` 清零、`HasPending` 复位，`:457-468`）——否则重连后 ECU 上报同位模式会被 `changed=false` 短路，卡片锁死熄灭；后者回调抛出 → Subject 隔离，无全局弹窗 | `:445-484` |
| **导航竞态（进入→离开 / 离开→再进入）** | 大配置 + 同动作 To/From；连续 From/To | 前者不注册观察者（无泄漏）；后者新代际生效可正常注册 | `ActivationScope.cs:26-40,58` |
| **在途刷新 + 导航离开**（P0 结构性消除） | 报文已 `RequestFlush`，同动作内 `OnNavigatedFrom` | `_signalMap` 置空 → `FlushPendingStates` 起始 `map == null` 直接返回，卡片保持熄灭（不再需要代际校验兜底） | `:334,432-433` |
| **稳定周期帧（位无变化）** | 连续上报相同位模式 | `changed=false` 提前返回：不置脏、不入队，零 UI 工作 | `:386-400` |
| **派发线程写 / UI 线程读位缓冲** | 高频帧 + 合并刷新并发 | 每帧 `PendingHigh` 单写单读、元素为单字节 `bool`；`_flushScheduled` 经 `Interlocked` 抢占，无锁无撕裂 | `:386-397,436-451` |
| **重复进入同实例** | 连续两次 `OnNavigatedTo` | 观察者不重复注册；`Cards` 先清空再重建 → 数量稳定不累加、`CardIndex` 与索引始终对齐 | `:118,167,280` |
| **无 WPF Application / Dispatcher** | 纯单测无 WPF Application | `UiDispatcher.TryBeginInvoke` 返回 false，`RequestFlush` 复位标志并静默丢弃，卡片状态不更新，不抛异常 | `:416-419,460` |
| **派发队列饱和** | 高频报文压测（>4096 待派发） | 丢弃新帧 + Warn「派发队列已满」，UI 不冻结 | `CanMessageSubject.cs:32,155-161` |
| **`AttachObserver` 抛异常 / Subject 已释放** | Mock 抛出；`Dispose` 后 `Attach` | `_canObserver` 置回 null（`:311`），页面可用但无数据；Error 日志 | `:308-312`、`CanMessageSubject.cs:88-92` |

### 6.3 可测性说明

**Mock 注入点**：`ILogService`（`MockBehavior.Loose`，可 `Verify` Warn/Error 文案定位分支）；`ICanServiceManager` —— `SetupGet(m => m.IsAvailable)`、`Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>())).Callback(...)` 捕获观察者实例后直接调用其 `OnMessageReceived`/`OnChannelStatusChanged`，**无需真实硬件即可驱动全部解析逻辑**（参照 `InputDataViewModelTests.cs:64-73`）；`IJsonConfigLoader` 可注入替身直接控制 `AsyncLoad`/`AsyncLoadFromFile` 结果，**无需操作真实文件**——既可立即返回结果，也可返回**可挂起**的 `TaskCompletionSource.Task` 并在 `ct.Register` 中把任务转为取消，从而**确定性地**证明「令牌已传入且离开即取消」（`InputDataViewModelTests.cs:284-320`）；外部文件重载用例直接调 `AsyncReloadConfiguration(临时路径)` 驱动（对话框门控的 `LoadExternalConfigCommand` 不做单测）。

**测试基础设施（现有基线）**：`[Collection("WpfDispatcher")]` 提供 UI 线程与 Dispatcher 泵（`InputDataViewModelTests.cs:35`）；`DispatcherHelper.InvokeAsync(...)` 在 UI 线程执行 `OnNavigatedTo/From` 与观察者回调（`…:86-90`）；`DataPageConfigFixture` 生成 10000 信号的大配置（路径 `{BaseDir}/Files/{name}.json`），改由**内嵌读取替身**注入以拉长加载窗口（`TestInfrastructure/DataPageConfigFixture.cs`）——即**配置注入默认经 `IJsonConfigLoader` 替身**；异步完成断言用带超时轮询 `WaitUntilAsync` 而非固定 `Task.Delay`（`…:52-62`）。

报文驱动的辅助设施（`InputDataViewModelTests.cs:159-181`）：`NewRxFrame(byte[])` 构造 `CanId=0x5FF` 的 Rx 帧、`FillFrameData(byte)` 生成 64 字节全填充数据、`SetupInputVmWithObserverAsync()` 进入页面并捕获已注册的观察者——**回调直接在 UI 线程内调用**，因此同一动作内连投多帧可确定性地命中合并刷新路径。

**限制与建议**
1. `OnNavigatedTo` 为 `async void`，测试无法 `await`，必须以「可观察副作用 + 超时轮询」收敛（`Cards.Count` 或 `AttachObserver` 计数）。
2. `_signalMap`、`_canObserver`、`_loadCts` 私有且无诊断属性，只能通过 `AttachObserver` 回调捕获的观察者对象间接验证解析行为；`RequestFlush`/`FlushPendingStates`/`CancelPendingLoad` 同样私有——取消语义建议经**替身捕获令牌**验证（TC-IN-28），而非依赖加载耗时。`SetCardRunning`/`ClearAllRunning` 亦为私有，但其效果经**公开只读属性** `TotalCardCount`/`LitCardCount` 可直接断言（TC-IN-36），无需扫描卡片集合。
3. 外部文件重载用例直接调 `AsyncReloadConfiguration(临时路径)`（或注入 `IJsonConfigLoader` 替身）隔离文件系统；`DataPageConfigFixture` 生成的路径 `{BaseDir}/Files/{name}.json` 可作外部文件用例的输入，并行测试共享该路径需 Collection 串行化避免互相污染。
4. 卡片外观断言（P0-1 后）：`InputDataCardModel` **不再暴露 `StatusDotBrush`/`CardBorderBrush`/`AccentBrush`**，断言应针对 `IsRunning`；若需验证配色，从 `Styles/InputDataCardStyles.xaml` 取 `CardActiveBrush`/`CardBorderIdleBrush`/`StatusDotIdleBrush` 资源键比对 `SolidColorBrush.Color`（画刷已 `po:Freeze`，亦可用引用相等判断）。
5. 页面唯一的可写交互是右键菜单命令 `LoadExternalConfigCommand`（对话框门控，不做单测，改覆盖抽出的 `AsyncReloadConfiguration`）；其余为只读断言：卡片数量、文本内容、状态点颜色、点亮计数（`LitCardCount`/`TotalCardCount`）、滚动虚拟化行为。UI 自动化（FlaUI 等）可补测右键菜单弹出、外部文件选定路径与悬浮徽标隐藏（`TotalCardCount==0`）。
6. 帧构造受 `CanMessage` 构造校验约束（`CanMessage.cs:40-45`）：数据长度须 1~64 字节、`id ≤ 0x1FFFFFFF`——`FillFrameData` 固定用 64 字节以覆盖 `ByteIdx` 0..63 的全部信号。