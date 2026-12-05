# AnalogDataView 规格文档（模拟量监控页）

> 版本 1.5　基线：`Allinone/Views/AnalogDataView.xaml`（231 行）+ `AnalogDataView.xaml.cs`（12 行，仅 `InitializeComponent`）、`Allinone/ViewModels/AnalogDataViewModel.cs`（617 行）、`Allinone/Files/analog.json`（963 行，内嵌资源 `Files.analog.json`）。把 **View + ViewModel 视为独立应用**，作为全功能自动化测试规格依据；除注明文件外，`:N` 均指 `AnalogDataViewModel.cs` 行号。
> 导航注册：`App.xaml.cs:417` → `RegisterForNavigation<AnalogDataView, AnalogDataViewModel>()`，宿主区域 `ContentRegion`

> 版本 1.5 变更（右键菜单样式统一）：根右键菜单改用 App 级共享样式 `Styles/ContextMenuStyles.xaml`（`DataContextMenuStyle` / `DataContextMenuItemStyle`），菜单项文案改为「外部加载analog_json文件」并新增文档导入图标。

> 版本 1.4 变更（取消固定路径自动加载，改右键菜单手动加载外部 JSON）：① 删除「运行目录 `{BaseDirectory}\Files\analog.json` 优先 → 内嵌资源兜底」的自动加载，**默认只加载内嵌资源 `Files.analog.json`**；② 新增 `LoadExternalConfigCommand`（根 `UserControl` 右键菜单「外部加载analog_json文件」，`OpenFileDialog` 选定文件后立即生效，失败沿用回退语义）与公开可测入口 `AsyncReloadConfiguration(string filePath)`；③ `IJsonConfigLoader` 契约改为两方法（`AsyncLoad<T>(embeddedResourceName, ct)` 仅内嵌 / `AsyncLoadFromFile<T>(filePath, embeddedResourceName, ct)` 读指定外部文件、失败回退内嵌），删除 `ExternalSubDirectory`/`_baseDirectory`/`ResolveExternalPath` 与两参构造函数；④ `AsyncLoadConfiguration(CancellationToken)` 重构为 `AsyncReloadCore(CancellationToken, string? filePath)`（`filePath == null` 走内嵌、非 null 走外部文件）；⑤ 删除常量 `ExternalConfigFileName`；⑥ 新增命令体异常兜底 `OnCommandFailure`（仅 LogError，不弹窗）。**页特异性**：`AsyncReloadCore` 卡片填充后重建 `_cardsView = CollectionViewSource.GetDefaultView(Cards)` 并重设 `Filter = FilterBySearchText`，**保证重载后搜索过滤仍生效**。

> 版本 1.3 变更（测试结构合规）：原 `Allinone.Tests/ViewModels/DataPageActivationTests.cs` 违反 Coding §1.3（共享夹具与测试类同文件）与 Quality §12.1（类名非 `{被测类名}Tests`），拆为 `DataPageConfigFixture`（移入 `TestInfrastructure/`）+ `InputDataViewModelTests` / `AnalogDataViewModelTests` / `OutputDataViewModelTests`；本页回归用例路径随之更新（无行为变更）。

> 版本 1.2 变更（外观归位）：`AnalogDataCardModel` 删除 `StatusDotBrush`（每次 get 均新建 `SolidColorBrush`，且外观不应下沉到 Model），改由 `AnalogDataView.xaml` 内联的冻结画刷 + `DataTrigger`（`IsRunning`）映射；圆环动画三属性（`RingColor`/`RingOpacity`/`RingDashOffset`）为逐帧动画数据，仍由模型暴露。

> 版本 1.1 变更（P1-2）：① 配置加载新增可取消令牌链 `_loadCts`——导航离开/销毁即取消在途加载，续体不写已失活页面状态、不注册观察者；② `AsyncLoadConfiguration` 把读文件 + 解析全链路纳入 `try`，取消异常向上传播、致命异常经 `FatalExceptionClassifier.IsFatal` 分级放行；③ 文档行号引用与测试用例同步刷新。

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
| UC-AN-06 | 离开页面 | 正在监控 | 导航到其他页 | 取消在途配置加载 + 取消 CAN 观察者、熄灭全部行；页面不缓存（`KeepAlive=false`） |
| UC-AN-07 | 无硬件/无配置降级 | CAN 不可用或配置缺失 | 进入本页 | 表格为空或全 `--`，仅记录 Warn 日志，不弹窗、不崩溃 |
| UC-AN-08 | 异步加载期间快速离开 | 大配置（加载耗时明显） | `OnNavigatedTo` 未完成即 `OnNavigatedFrom` | 在途加载被取消（`:357→473-480`），续体既不写卡片状态也不注册观察者（`:292, 306`） |
| UC-AN-09 | 取消后重新进入 | 承接 UC-AN-08 | 再次导航进入本页 | 新取消源生效（`:275-281`），配置正常加载并注册观察者（`:286, 326-331`） |
| UC-AN-10 | 右键加载外部配置 | 页面激活 | 在页面空白区右键 → 「外部加载analog_json文件」→ 选定合法 `analog.json`（取消选择则不生效） | 表格立即按所选文件重建，且**搜索过滤仍生效**；Info 记来源为文件绝对路径 |

### 1.3 功能清单

| # | 功能 | 触发 | 实现位置 | 说明 |
|---|---|---|---|---|
| F-01 | 异步加载 ADC 配置（可取消） | `OnNavigatedTo`（异步） | `AnalogDataViewModel.cs:286` → `AsyncReloadCore` | 经 `IJsonConfigLoader` **默认只加载内嵌资源 `Files.analog.json`**（`filePath == null` 走 `AsyncLoad`，不再自动读运行目录固定路径）；读文件 + 解析全链路在 `try` 内（P1-1）；外部来源改由 F-13 手动触发 |
| F-02 | 建立 CanId→信号映射表 | `OnNavigatedTo` 时异步加载中 | `AnalogDataViewModel.cs:166-197` | `Dictionary<uint, List<AnalogParseInfo>>` |
| F-03 | 生成表格行（卡片） | `OnNavigatedTo` 时异步加载中 | `AnalogDataViewModel.cs:199-207` | 加载前先 `Cards.Clear()` 重置（`:128`），再按 `FrameIndex`→`ByteIdx` 排序追加 |
| F-04 | 注册 CAN 报文观察者 | 配置加载完成且会话有效 | `AnalogDataViewModel.cs:326-331` | `ObserverExtensions.CreateMessageObserver` + `AttachObserver` |
| F-05 | 解析 Rx 报文为 AD 值 | 收到报文 | `AnalogDataViewModel.cs:396-440` | `AdValue = message.Data[ByteIdx]` |
| F-06 | 活跃指示（绿点/灰点） | 收到报文 / 离开 / 断开 | `Views/AnalogDataView.xaml:21-32` | `IsRunning` 经 `DataTrigger` 切换冻结画刷（`AnalogStatusDotIdleBrush` ↔ `AnalogStatusDotActiveBrush`），外观不下沉到 Model |
| F-07 | 位变化圆环动画 | AD 值百/十/个位变化 | `AnalogDataViewModel.cs:514-540, 549-594` | 30 帧 / 600 ms，颜色按变化位 |
| F-08 | EnumId 模糊搜索 | 搜索框输入 | `AnalogDataViewModel.cs:84-95, 602-608` | `ICollectionView.Filter`，忽略大小写；水印「输入 EnumId 关键字…」固定右端显示（`AnalogDataView.xaml:74-81`，与 HwaCodeGenerationView 搜索框一致） |
| F-09 | 记录总数显示 | 配置加载后 | `AnalogDataView.xaml:104-111` | 绑定 `Cards.Count`（**总数，非过滤后条数**） |
| F-10 | 通道状态响应 | 通道连接/断开 | `AnalogDataViewModel.cs:443-465` | 断开时整表复位 |
| F-11 | 离开/销毁清理 | `OnNavigatedFrom` / `Destroy` | `AnalogDataViewModel.cs:351-385` | 双重清理（Engineering §3.2） |
| F-12 | 在途加载取消 | `OnNavigatedFrom` / `Destroy` | `AnalogDataViewModel.cs:357, 376` → `CancelPendingLoad`（`:473-480`） | 换出 `_loadCts` 后 `Cancel` + `Dispose`（幂等，P1-2） |
| F-13 | 右键加载外部配置 | 根 `UserControl` 右键菜单「外部加载analog_json文件」 | `LoadExternalConfigCommand` | `Microsoft.Win32.OpenFileDialog`（`Filter="JSON 配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"`、`InitialDirectory={BaseDirectory}\Files`）选定文件后经 `AsyncReloadConfiguration(path)` 立即重建表格；取消静默返回；读取/解析失败 Warn 后回退内嵌资源；重载后搜索过滤仍生效 |

### 1.4 非功能需求

| 类别 | 要求 | 代码依据 |
|---|---|---|
| 性能 | 表格开启行/列虚拟化 + Recycling，支撑百级至万级行 | `Styles/DataGridStyles.xaml:205-209` |
| 性能 | 配置读文件不得阻塞 UI 线程 | 经 `IJsonConfigLoader` 统一加载（`await` 异步，默认内嵌 → 右键选定外部文件、失败回退内嵌）：`AnalogDataViewModel.cs:136` |
| 并发 | 报文回调在派发线程解析、UI 更新经 Dispatcher 封送 | `AnalogDataViewModel.cs:400-439` |
| 抗竞态 | 异步初始化期间导航离开不得写状态、不得注册观察者：`ActivationScope` 代际守卫 + `_loadCts` 取消令牌双重约束 | `AnalogDataViewModel.cs:271, 306, 357` |
| 异常 | 配置读取/反序列化非致命异常降级为空配置 + 分级日志，不抛出；取消异常（`OperationCanceledException`）向上传播；致命异常经 `FatalExceptionClassifier.IsFatal` 放行 | 经 `IJsonConfigLoader` 统一加载（默认内嵌 → 外部文件失败回退内嵌）：`AnalogDataViewModel.cs:136-137`（调用）、`:219-229`（取消传播 + 致命分级）、`:237-256`（`LogConfigLoadResult` 分级记录：回退 Warn / 双源失败 Error） |
| 异常 | 动画任务异常自行分级（致命异常上抛、其余记 Debug），避免 `UnobservedTaskException` | `AnalogDataViewModel.cs:582-593` |
| 资源 | 观察者注册与在途加载取消均须对称回收（离开 + 销毁 + `App.OnExit`）：`CancelPendingLoad` 换出取消源，`DetachObserver` 注销观察者 | `AnalogDataViewModel.cs:357, 360, 376, 379`；`App.xaml.cs:104-139` |
| 生命周期 | 非持久化页：离开即从 Region 移除 | `AnalogDataViewModel.cs:348` `KeepAlive => false` |
| 日志 | Debug/Info/Warn 受 `ENABLE_LOG_ANALOGDATA` 条件编译控制；Error 始终输出 | `AnalogDataViewModel.cs:60-67`；`Allinone.csproj:8` |
| 编码 | 配置读取显式 UTF-8；非 UTF-8（U+FFFD）检出并告警 | 经 `IJsonConfigLoader` 统一加载（默认内嵌 → 外部文件失败回退内嵌）：`AnalogDataViewModel.cs:136-137, 252-255`；`Globals/JsonConfigLoader.cs:74, 193-199` |

---

## 2. 设计

### 2.1 MVVM 结构

```
AnalogDataView.xaml (只读 DataGrid + 搜索栏)
    │ prism:ViewModelLocator.AutoWireViewModel=True   (AnalogDataView.xaml:8)
    ▼
AnalogDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime  (:43)
    ├── ILogService            —— 分级日志（条件编译包装）
    ├── ICanServiceManager     —— CAN 门面：IsAvailable / AttachObserver / DetachObserver / GetConnectedChannel
    ├── ActivationScope        —— 激活代际守卫，异步初始化竞态防护 (:259)
    ├── CancellationTokenSource? _loadCts —— 在途配置加载取消源（P1-2，:102）
    └── IJsonConfigLoader      —— 配置加载（默认内嵌资源 `Files.analog.json`；右键菜单可选定外部文件，失败回退内嵌；DI 注册 App.xaml.cs:322）
            ▲
            └── CanMessageSubject 单消费者派发循环（Observer/CanMessageSubject.cs:168-209）
```

View 不引用任何 Service；ViewModel 不引用任何硬件 DLL，全部经 `ICanServiceManager` 门面，配置读取亦经 `IJsonConfigLoader` 抽象（不直接做文件 IO）（符合 Engineering §1.1 / Quality §10.5）。

### 2.2 状态管理

| 状态 | 类型 | 可见性 | 变更来源 | 备注 |
|---|---|---|---|---|
| `Cards` | `ObservableCollection<AnalogDataCardModel>` | 公共只读属性（:76） | 配置加载时先 `Cards.Clear()` 重置（:128），再逐行 `Add` | UI 直接绑定 `Cards.Count` |
| `CardsView` | `ICollectionView`（:79） | 公共 | 懒加载 `??=`；加载完成后再赋值同一默认视图（:216） | `DataGrid.ItemsSource` |
| `SearchText` | `string`（:84-95） | 公共读写 | 搜索框 `UpdateSourceTrigger=PropertyChanged` | 变更即 `Refresh()` |
| `_signalMap` | `Dictionary<uint,List<AnalogParseInfo>>?`（:73） | 私有 | 配置加载 | 报文热路径只读访问 |
| `_frameConfig` | `AnalogFrameConfig?`（:55） | 私有 | 配置加载 | 校验失败置 null |
| `_configLoader` | `IJsonConfigLoader`（:47） | 私有只读 | 构造函数注入（非空校验 :109） | 统一配置加载：默认内嵌 `Files.analog.json`；右键选定外部文件后读该文件（失败回退内嵌） |
| `_loadCts` | `CancellationTokenSource?`（:102） | 私有 | `OnNavigatedTo` 换入新源（:275-281）；`CancelPendingLoad` 换出并取消（:473-480）；右键重载同样换新源 | 在途配置加载取消源（P1-2）：离开/销毁即取消读文件与加载续体 |
| `EmbeddedConfigResource` | `const string`（:50） | 私有常量 | 编译期常量 | 默认内嵌资源逻辑名 `Files.analog.json`（已删除常量 `ExternalConfigFileName`，外部文件改由右键菜单手动选定） |
| `_canObserver` | `ICanMessageObserver?`（:58） | 私有 | 注册/注销 | 非空即视为已注册（幂等门闩 :310） |
| `_activationScope` | `ActivationScope`（:259） | 私有 | `Enter/Leave` | 异步初始化竞态防护 |
| 行状态 | `AdValue` / `IsRunning` / `RingColor` / `RingOpacity` / `RingDashOffset` | 行模型公共 | 报文回调（UI 线程） | `AnalogDataCardModel.cs:39-126`；其中 `IsRunning` 不直接绑定——驱动 `DataTrigger` 切换状态点画刷 |
| 行内部状态 | `PreviousAdValue`（-1 = 未收数据）、`IsRingAnimating` | `internal` | 动画判定 | `AnalogDataCardModel.cs:129-132` |

**唯一命令**：`LoadExternalConfigCommand`（`DelegateCommand`，由 `AsyncCommandGuard.AsyncRun(AsyncLoadExternalConfig, OnCommandFailure)` 包裹，经根 `UserControl` 右键菜单触发外部配置加载），其余交互为绑定输入（搜索框）与被动数据刷新；重载后搜索过滤仍生效。

### 2.3 依赖注入

| 依赖 | 注册位置 | 生命周期 | 用途 |
|---|---|---|---|
| `ILogService` | `App.xaml.cs:320` | Singleton | 日志 |
| `ICanServiceManager` | `App.xaml.cs:369` | Singleton | 观察者注册、可用性查询、已连通道查询 |
| `IJsonConfigLoader` | `App.xaml.cs:322` | Singleton | 配置加载（默认内嵌资源；右键选定外部文件失败回退内嵌）；构造函数注入，非空校验 `AnalogDataViewModel.cs:109` |
| `AnalogDataView`/`AnalogDataViewModel` | `App.xaml.cs:417` | 导航注册（每次导航新建 VM，因 `KeepAlive=false`） | Prism 导航 |

构造函数仅做非空校验与字段赋值，**不做配置加载、不做硬件操作**（`AnalogDataViewModel.cs:104-112`，签名 `AnalogDataViewModel(ILogService log, ICanServiceManager canManager, IJsonConfigLoader configLoader)`，非空校验 :107-109，注释 :111 明确说明加载延后到 `OnNavigatedTo`），符合 Engineering §1.4。

### 2.4 生命周期（非持久化页）

```
导航进入 → OnNavigatedTo(async void)
             ├─ _activationScope.Enter()                        (:271)
             ├─ 换入新 _loadCts（旧源 Cancel + Dispose）         (:275-281)
             ├─ try { await AsyncReloadCore(loadCts.Token, null) }  (:286)  ← 唯一 await 点（可取消，默认内嵌资源）
             │     └─ 取消（页面已失活）→ 记 Info 静默 return    (:288-293)
             ├─ finally：CAS 判定后终结本次取消源               (:295-303)
             ├─ if (!session.IsCurrent) return                  (:306)  ← 竞态门闩
             ├─ if (_canObserver != null) return                (:310)  ← 重复注册门闩
             ├─ if (!_canManager.IsAvailable) return + Warn     (:312-316)
             ├─ if (_signalMap 为空) return + Warn              (:318-322)
             └─ CreateMessageObserver → AttachObserver          (:326-331)

导航离开 → OnNavigatedFrom：Leave() → CancelPendingLoad() → DetachObserver() → 全部 IsRunning=false  (:351-366)
对象销毁 → Destroy()：Leave() → CancelPendingLoad()（销毁兜底） → DetachObserver() → 全部 IsRunning=false  (:370-385)
应用退出 → App.OnExit 遍历 Region 视图调用 IDestructible.Destroy                (App.xaml.cs:104-139)
```

对比 SidebarView（`KeepAlive => true`，常驻）：本页 `KeepAlive => false`（:348），离开即被 Region 移除，下次进入通常是**全新实例**；但 `IsNavigationTarget` 恒真（:345），同一实例仍可能被重复 `OnNavigatedTo`——此时 `AsyncReloadCore` 开头已 `Cards.Clear()` 重置（:128），故重复导航**不会**累积卡片、`CardIndex` 与 `Cards` 下标始终对齐（测试需覆盖，见 6.2 EX-05）。

### 2.5 关键 OOP 决策

1. **ActivationScope（代际句柄状态机）**：`Enter()` 返回不可变句柄并自增代际，`Leave()` 再自增使所有在途句柄失效，`IsCurrent` 是唯一校验点（`Globals/ActivationScope.cs:26-58`）。解决"await 期间导航离开 → 观察者注册到已销毁 VM 且永不注销"的泄漏（回归测试 `Allinone.Tests/ViewModels/AnalogDataViewModelTests.cs:167-196`）。
2. **匿名观察者工厂**：`ObserverExtensions.CreateMessageObserver(id, onMessage, onStatus)` 用私有 `AnonymousObserver` 封装两个委托（`Observer/ObserverExtensions.cs:15-45`），ViewModel 无需为一次订阅定义类型；`id` 用 `$"AnalogDataViewModel_{Guid.NewGuid():N}"`（:327）保证唯一，避免 `CanMessageSubject` 按 `ObserverId` 覆盖注册（`CanMessageSubject.cs:93`）。
3. **信号解析元信息值类型**：私有 `struct AnalogParseInfo { CardIndex, ByteIdx }`（:611-615）——热路径按索引直取，避免高频回调中构造对象（Engineering §6）。
4. **索引对齐的独立计数器**：`cardIndex` 与循环变量 `i` 分离（:175、:208），跳过 `FrameIndex` 未匹配的信号后仍保证 `映射表.CardIndex ≡ Cards 下标`。
5. **动画状态下沉到行模型**：`RingColor/RingOpacity/RingDashOffset` 由行模型暴露，XAML 用 `StrokeDashArray="62.83 62.83"` + `StrokeDashOffset` 绑定实现"从空到满"绘制（`AnalogDataView.xaml:195-206`），周长常量与模型一致（`AnalogDataCardModel.cs:21-24`），避免在 `ItemTemplate` 中写 Storyboard 或复杂转换器（Ui §13.6）。
6. **属性设值带 epsilon 去抖**：`RingOpacity` 阈值 0.001、`RingDashOffset` 阈值 0.01（`AnalogDataCardModel.cs:106, 120`），30 帧动画下减少无效 `PropertyChanged`。
7. **视图过滤而非重建集合**：搜索用 `ICollectionView.Filter`（:217、:602-608），不重建 `ObservableCollection`，保留行对象与其动画状态。
8. **配置加载抽象为可注入加载器**：三个数据页共用的 `IJsonConfigLoader`（`Globals/IJsonConfigLoader.cs`）提供两方法——`AsyncLoad<T>(embeddedResourceName, ct)` 只读内嵌资源、`AsyncLoadFromFile<T>(filePath, embeddedResourceName, ct)` 读指定外部文件（读取/解析失败回退内嵌），另含反序列化与编码告警，返回值 `ConfigLoadResult<T>` 携带全部诊断信息且自身不写日志（Quality §10.5 依赖注入优于内部获取）；VM 仅构造注入（`AnalogDataViewModel.cs:47, 104, 109`）并在 `LogConfigLoadResult`（:237-256）分级转记。测试可注入替身（单参构造函数 `JsonConfigLoader(Func<string,string?>? embeddedResourceReader = null)`，`Globals/JsonConfigLoader.cs`）替换配置来源，**无需依赖文件系统**。加载器捕获异常时按 `FatalExceptionClassifier.IsFatal` 分级，致命异常重新抛出，`OperationCanceledException` 原样传播。
9. **加载前重置状态**：`AsyncReloadCore` 首部 `Cards.Clear()` + `_frameConfig = null` + `_signalMap = null`（:128-130）——因 `IsNavigationTarget` 恒真，同一实例可被重复导航复用，按追加语义写入会导致卡片翻倍且 `CardIndex` 与 `Cards` 下标错位。
10. **取消令牌链（P1-2）：读文件可被生命周期打断**：仅靠 ActivationScope 只能"事后丢弃续体"，无法中止在途读文件/大配置解析。故新增 `_loadCts`：`OnNavigatedTo` 进入即换新源并把 `loadCts.Token` 传至 `IJsonConfigLoader`（默认内嵌走 `AsyncLoad`、外部文件走 `AsyncLoadFromFile`，:286），`OnNavigatedFrom`/`Destroy` 经 `CancelPendingLoad`（:357, 376 → :473-480）换出源后取消——读文件立即以 `OperationCanceledException` 结束，`async void` 边界捕获后记 Info 静默退出（:288-293）；`AsyncReloadCore` 在写卡片状态前再校验一次令牌（:144）。取消源释放由 `CancelPendingLoad` 与 `OnNavigatedTo` 的 `finally` 经 CAS 二分归属，保证幂等不重复释放（:299-301，Engineering §3.1）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图层 | `Views/AnalogDataView.xaml` | 搜索栏 + 6 列只读 DataGrid + 状态列模板 | 列定义 :113-194，状态列 :161-193 |
| 视图代码 | `Views/AnalogDataView.xaml.cs` | 仅 `InitializeComponent` | :7-10 |
| ViewModel | `ViewModels/AnalogDataViewModel.cs` | 配置加载、映射、订阅、解析、动画、过滤 | 见 3.2 |
| 行模型 | `Models/AnalogDataCardModel.cs` | 表格行状态 + 动画属性（手写 `INotifyPropertyChanged`） | `RingCircumference` :24 |
| 配置模型 | `Models/AnalogSignalConfigModel.cs` | `AnalogFrameConfig` / `AnalogSignalConfig` | :10-57 |
| 帧模型（复用） | `Models/InputSignalConfigModel.cs` | `InputFrameInfo`（CanId/IsCanFd/DataLength/ArrayName） | :31-56 |
| 激活会话 | `Globals/ActivationScope.cs` | 代际句柄状态机 | :26-58 |
| 观察者工厂 | `Services/Can/Observer/ObserverExtensions.cs` | 匿名观察者 | :15-24 |
| 派发主题 | `Services/Can/Observer/CanMessageSubject.cs` | 有界队列 4096、批量 64、异常隔离 | :32-35, :168-209 |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs` | 内嵌资源按 UTF-8 读取 | :10-31 |
| 配置加载（共享） | `Globals/IJsonConfigLoader.cs` / `Globals/JsonConfigLoader.cs` / `Globals/ConfigLoadResult.cs` | 内嵌资源默认加载 / 指定外部文件按需加载（失败回退内嵌）的统一 JSON 加载与诊断（不写日志） | `AsyncLoad<T>` / `AsyncLoadFromFile<T>` 接口与实现；`SourceDisplay`/`Warning`/`EncodingWarning`/`Error` 见 `ConfigLoadResult.cs:12-35` |
| 样式 | `Styles/DataGridStyles.xaml` | Material 表格样式 + 虚拟化 | :171-209 |

### 3.2 关键方法流程

**A. `AsyncReloadCore(CancellationToken, string? filePath)`（:124-230）**

1. 状态重置（:128-130）：`Cards.Clear()`、`_frameConfig = null`、`_signalMap = null`——`IsNavigationTarget` 恒为 true 时同一实例可被重复导航复用，按追加语义写入会使卡片翻倍且 `CardIndex` 与 `Cards` 下标错位。
2. `try` 入口（:132，P1-1）：读文件与解析整条链路纳入 `try`，非致命异常在此收敛为"加载失败"，不逃出 `async void OnNavigatedTo`。
3. 经 `IJsonConfigLoader` 统一加载（:136-137）：`filePath == null` 走 `AsyncLoad<AnalogFrameConfig>(EmbeddedConfigResource, cancellationToken)`（默认内嵌资源），否则走 `AsyncLoadFromFile<AnalogFrameConfig>(filePath, EmbeddedConfigResource, cancellationToken)`（读指定外部文件、失败回退内嵌）；**令牌随调用传入**，导航离开/销毁即取消；加载顺序与编码处理详见 5.1（默认内嵌 → 右键选定外部文件、失败回退内嵌）。
4. `LogConfigLoadResult(result)`（:138，方法 :237-256）分级记录：外部文件被拒并回退内嵌 → Warn（:239-242）；双源均不可用 → Error 并 return（:244-248）；成功 → Info「使用配置文件: {SourceDisplay}」（:250）；有编码告警 → Warn（:252-255，文案含「不是有效的 UTF-8 编码」）。
5. `!result.Success || result.Value == null` → 直接返回（:140），此时表格为空。
6. `cancellationToken.ThrowIfCancellationRequested()`（:144，P1-2）——读文件可能在取消生效前已完成；此处再校验，确保已失活页面不写入任何卡片状态。
7. 校验：`Signals` 为空 → Warn + `_frameConfig=null` + 返回（:148-153）；`Frames` 为空 → Warn + 返回（:155-160）。
8. `Frames.ToDictionary(f => f.FrameIndex)`（:163）——**FrameIndex 重复时抛异常**，由 :223 捕获，`_frameConfig`/`_signalMap` 置 null（整表不可用）。
9. `Signals.OrderBy(FrameIndex).ThenBy(ByteIdx)`（:169-172）→ 顺序遍历：`FrameIndex` 未匹配 → Warn 跳过（:180-185）；否则把 `(CardIndex, ByteIdx)` 加入 `_signalMap[(uint)frame.CanId]`（:193-197），并追加行 `Title=EnumId, AdcType, CanInfo=$"0x{CanId:X} Byte{ByteIdx}", Description, AdValue="--", IsRunning=false`（:199-207）。
10. Info 汇总"卡片数 + 监听 CAN ID 列表"（:211-213）。
11. 重建并绑定过滤器：`_cardsView = CollectionViewSource.GetDefaultView(Cards); _cardsView.Filter = FilterBySearchText;`（:216-217）——**每次加载（含右键重载）都重建视图并重设 `Filter`，保证重载后搜索过滤仍生效**。
12. `catch (OperationCanceledException) → throw`（:219-222）：取消向上传播，不降级为加载失败。
13. `catch (Exception ex)`（:223-229）：`FatalExceptionClassifier.IsFatal(ex)` → throw（交全局防线，:225）；其余 LogError + `_frameConfig=null` + `_signalMap=null`（:226-228）。

**B. `HandleMessageReceived(sender, message)`（:396-440）——热路径**

1. 非 `CanDirectionType.Rx` 直接返回（:398）。
2. 本地快照 `var map = _signalMap`（:400）避免加载与回调交错的读撕裂；null 返回（:401）。
3. `map.TryGetValue(message.Id, ...)` 未命中返回（:402）——**匹配裸 CAN ID，不含 FD 标志位**。
4. 在派发线程构造定长数组 `(cardIndex, rawValue, adValue)[signals.Count]`（:405）：`DataLength > ByteIdx` → `raw = Data[ByteIdx]`；否则 `(-1, "--")`（:409-417）。
5. `UiDispatcher.TryBeginInvoke(...)`（:422，优先级 `DispatcherPriority.Normal`）在 UI 线程：`idx < Cards.Count` 守卫（:426）→ 写 `AdValue`、`IsRunning=true`（:429-430）→ `rawVal >= 0` 时 `TriggerRingAnimationIfNeeded`（:433-435）。

**C. `TriggerRingAnimationIfNeeded(card, newAdValue)`（:514-540）**

`IsRingAnimating` → 跳过（:516）；读 `PreviousAdValue` 后立即写入新值（:518-519）；`old < 0`（首帧）→ 不动画（:522）；相等 → 返回（:525）；拆分百/十/个位（:528-529）；优先级 百(红 #E53935) > 十(橙 #FB8C00) > 个(绿 #43A047)（:503-508, :531-535）；设 `RingColor` 后 fire-and-forget `AsyncAnimateRing`（:538-539）。

**D. `AsyncAnimateRing(card)`（:549-594）**

`IsRingAnimating=true` → `RingOpacity=1.0`、`RingDashOffset=周长`（空环）→ 30 步、每步 20 ms（600/30）：`RingDashOffset = 周长 × (1-progress)`，`progress > 0.5` 后 `RingOpacity = 1-(progress-0.5)×2` 线性淡出 → 结束 `RingOpacity=0`、`IsRingAnimating=false`（:553-580）；`catch OperationCanceledException / ObjectDisposedException` 容忍静默（:582-583），`catch (Exception ex)` 经 `FatalExceptionClassifier.IsFatal` 分级（致命上抛）后记 Debug（:584-588），`finally` 复位 `IsRingAnimating`（:589-593，字段置位不抛异常故不再包 try-catch）。因该方法由 UI 线程的 Dispatcher 回调启动，`await Task.Delay` 续体回到 UI 线程，属性变更满足 Engineering §2.3。

**E. `HandleChannelStatusChanged(sender, status)`（:443-465）**

`IsConnected == false` → Warn + Dispatcher 内整表复位（`AdValue="--"`、`IsRunning=false`、`PreviousAdValue=-1`、`RingOpacity=0`，:448-457，其中 `PreviousAdValue=-1` 确保重连后首帧不误触发动画）；已连接 → 查询 `GetConnectedChannel()` 记 Info（:461-463）。

**F. `DetachObserver()`（:482-495）**：`_canObserver == null` 返回（幂等，:484）；`DetachObserver` + 置 null + Info（:487-489）；异常 → Error 日志不外抛（:491-494）。

**G. `FilterBySearchText(item)`（:602-608）**：`SearchText` 空/空白 → 全部通过（:604）；非 `AnalogDataCardModel` → false（:605）；`Title.Contains(SearchText, OrdinalIgnoreCase)`（:607）。

**H. `CancelPendingLoad()`（:473-480，P1-2）**：`cts = Interlocked.Exchange(ref _loadCts, null)`（:475）先换出再取消 → `cts == null` 直接返回（幂等，:476）→ `try { cts.Cancel(); } catch (ObjectDisposedException) { }`（容忍 CTS 已被并发释放，Engineering §4.3，:478）→ `cts.Dispose()`（:479）。调用点：`OnNavigatedFrom`（:357）与 `Destroy`（:376）。竞争消解：`OnNavigatedTo` 的 `finally` 仅在 `Interlocked.CompareExchange(ref _loadCts, null, loadCts)` 仍返回 `loadCts` 时才 `Dispose`（:299-301），故"离开路径先换出并释放"与"导航续体后收尾"不会重复释放。

### 3.3 模块依赖图

```
AnalogDataView.xaml ──绑定──> AnalogDataViewModel ──> ILogService
      │                              │
      │                              ├──> ICanServiceManager ──> CanServiceManager ──> CanMessageSubject
      │                              │                                  │
      │                              │                          （派发线程回调）
      │                              ├──> ObserverExtensions.CreateMessageObserver
      │                              ├──> ActivationScope
      │                              ├──> CancellationTokenSource（_loadCts，BCL new）
      │                              ├──> IJsonConfigLoader ──> JsonConfigLoader ──> Files.analog.json（内嵌资源，默认加载）
      │                              │                                        └──> 右键选定外部 .json（按需，失败回退内嵌）
      │                              └──> AnalogFrameConfig / AnalogSignalConfig / InputFrameInfo
      └──样式──> Styles/DataGridStyles.xaml
行数据：AnalogDataViewModel.Cards ──> AnalogDataCardModel ──> CardsView(ICollectionView) ──> DataGrid
```

### 3.4 线程模型

| 阶段 | 线程 | 依据 |
|---|---|---|
| 构造 | UI 线程（Prism 解析视图） | `App.xaml.cs:417` |
| `OnNavigatedTo` 同步段 | UI 线程 | Prism 导航同步调用 |
| `IJsonConfigLoader.AsyncLoad` / `AsyncLoadFromFile`（内部经 `Task.Run` 读文件） | IO 完成线程；续体回 UI（捕获 `DispatcherSynchronizationContext`） | `AnalogDataViewModel.cs:136`；`JsonConfigLoader.cs`（受 `cancellationToken` 约束） |
| JSON 反序列化 + `Cards.Clear/Add` | UI 线程（await 续体） | `AnalogDataViewModel.cs:141-217` |
| `HandleMessageReceived` 前段 | `CanMessageSubject` 单消费者派发线程 | `CanMessageSubject.cs:168-179` |
| 行属性写入 | UI 线程（`UiDispatcher.TryBeginInvoke`） | :422 |
| 圆环动画 30 帧 | UI 线程（`Task.Delay` 续体） | :564-576 |
| `OnNavigatedFrom` / `Destroy` | UI 线程 | Prism / `App.OnExit` |

**无锁设计**：ViewModel 不使用任何锁；跨线程共享只有 `_signalMap`（加载后只读 + 本地快照读取）与行模型属性（写仅在 UI 线程）。背压由 `CanMessageSubject` 有界队列（4096，满则丢新帧 + Warn）承担（`CanMessageSubject.cs:32-35, 158-160`）。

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
| `LoadExternalConfigCommand` | `DelegateCommand { get; }` | 输入 | 根 `UserControl` 右键菜单「外部加载analog_json文件」入口（`AsyncCommandGuard` 包裹 `AsyncLoadExternalConfig`） |
| `AsyncReloadConfiguration` | `Task AsyncReloadConfiguration(string filePath)` | 输入 | 公开可测入口：按指定文件重建表格；`null`/空白抛 `ArgumentNullException(nameof(filePath))` |

`AnalogDataCardModel` 公共成员：`Title` / `AdcType` / `CanInfo` / `Description` / `AdValue` / `IsRunning` / `RingColor` / `RingOpacity` / `RingDashOffset`；常量 `RingRadius=10.0`、`RingCircumference≈62.83`；`internal PreviousAdValue`、`internal IsRingAnimating`。状态点颜色**不在模型内**（无 `StatusDotBrush`），由 `Views/AnalogDataView.xaml:21-32` 的 `DataTrigger` + 冻结画刷映射（Ui §13.5.2）。

### 4.2 依赖服务调用

| 服务 | 调用点 | 时机 | 失败处理 |
|---|---|---|---|
| `ICanServiceManager.IsAvailable` | :312 | 注册前 | false → Warn + 不注册 |
| `ICanServiceManager.AttachObserver` | :331 | 会话有效且映射非空 | 异常 → Error + `_canObserver=null`（:337-341） |
| `ICanServiceManager.DetachObserver` | :487 | 离开 / 销毁 | 异常 → Error（不外抛，:491-494） |
| `ICanServiceManager.GetConnectedChannel` | :461 | 通道连接事件 | 仅日志 |
| `IJsonConfigLoader.AsyncLoad<T>` / `AsyncLoadFromFile<T>` | `AsyncReloadCore` :136-137 | `OnNavigatedTo`（默认内嵌）/ 右键菜单（外部文件）异步加载 | 双源不可用 → `Success=false` + Error（不抛出）；外部被拒 → 回退内嵌 + Warn；`ct` 取消 → 以 `OperationCanceledException` 结束并向上传播（:219-222） |
| `ILogService.Debug/Info/Warn` | :60-65 | 全流程 | 受 `ENABLE_LOG_ANALOGDATA` 控制 |
| `ILogService.Error(...)` | :66-67 | 异常路径 | 始终输出 |

**本页只订阅、不发送**：无 `AsyncSend`、无 `AsyncConnectChannel`、无 `AsyncSwitchHardware` 调用，是纯只读监控页。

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

### 5.1 加载顺序与来源

| 顺序 | 位置 | 依据 |
|---|---|---|
| 1（默认） | 内嵌资源 `Files.analog.json`（`Allinone.Files.analog.json` 或裸逻辑名），`OnNavigatedTo` 自动加载 | `JsonConfigLoader.cs`；`csproj:44-46`；`EmbeddedResourceHelper.cs:15-27` |
| 2（按需） | 页面右键菜单「外部加载analog_json文件」选定的任意 `.json` 文件（`OpenFileDialog` 初始目录 `{BaseDirectory}\Files`），读取/解析失败回退内嵌 | `AnalogDataViewModel.AsyncLoadExternalConfig`；`JsonConfigLoader.AsyncLoadFromFile` |

来源解析：**默认只加载内嵌资源，不再自动读取运行目录固定路径**（原先"运行目录 `Files\analog.json` 优先 → 从 `BaseDirectory` 上溯最多 4 级查找裸文件名"的逻辑**已删除**）。外部文件仅在右键菜单选定后经 `AsyncLoadFromFile` 读取，存在但读取失败或 JSON 非法时，记入 `ConfigLoadResult.Warning` 并**回退内嵌资源**（不回退即失败）；仅当两种来源都不可用时 `Success=false`，`Error` 汇总两处失败原因。内容含 U+FFFD（非 UTF-8，如 GBK 中文）时产出 `EncodingWarning`（文案含「不是有效的 UTF-8 编码」），加载**继续**。外部命中时 `SourceDisplay` 为文件绝对路径，回退内嵌时为「内嵌资源 Files.analog.json」。

写入：**本页不写任何文件**（analog.json 由 HwaJsonGenerationView 生成，默认不再被数据页自动读取——需在本页右键菜单手动选定该目录下的文件加载）。编码：读取显式 UTF-8，仓库内配置为 UTF-8 无 BOM。

### 5.2 analog.json 结构

根对象（`AnalogFrameConfig`，`Models/AnalogSignalConfigModel.cs:10-26`）：

| 字段 | 类型 | 必需 | 本页使用 | 说明 |
|---|---|---|---|---|
| `GeneratedAt` | string | 否 | 否 | 生成时间戳（当前值 `2026-08-02 15:44:53`） |
| `SourceFiles` | string[] | 否 | 否 | 来源 C 文件（当前 `["Hwa_Io_Gen.c"]`） |
| `Frames` | `InputFrameInfo[]` | **是** | 是 | 为空 → Warn 并放弃加载（:155-160） |
| `SignalCount` | int | 否 | 否 | 冗余计数，代码不校验（当前 117，与 `Signals.Length` 一致） |
| `Signals` | `AnalogSignalConfig[]` | **是** | 是 | 为空 → Warn 并放弃加载（:148-153） |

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
| 导航目标名 | `"AnalogDataView"` | `SidebarViewModel.cs:178`（`TargetView`）↔ `App.xaml.cs:417` 注册名 |
| 内嵌资源逻辑名 | `Files.analog.json` | `Allinone.csproj:44-46` |
| 条件编译符号 | `ENABLE_LOG_ANALOGDATA` | `Allinone.csproj:8` |

### 5.5 校验规则（自动化数据驱动用）

| 规则 | 违反后行为 | 依据 |
|---|---|---|
| 外部文件必须为合法 JSON | 仅记 `Warning` 并**回退内嵌资源**（不失败、不抛异常）；内嵌资源亦不可用才 Error + `_frameConfig`/`_signalMap` 置 null、表格为空 | `AnalogDataViewModel.cs:136-140`、`:237-256`；`JsonConfigLoader.AsyncLoadFromFile` |
| 默认仅加载内嵌资源；外部文件须经右键菜单显式选定 | 未选定外部文件即只读内嵌资源，不回退亦不报错 | `AnalogDataViewModel.AsyncReloadCore`（`filePath == null` 走 `AsyncLoad`） |
| `Frames` 非空 | Warn，放弃加载 | :155-160 |
| `Signals` 非空 | Warn，放弃加载 | :148-153 |
| `FrameIndex` 在 `Frames` 内唯一 | 异常 → 整表不可用（**当前无友好提示**） | :163, :223 |
| 信号 `FrameIndex` 必须存在于 `Frames` | 该信号 Warn 跳过，其余正常 | :180-185 |
| `ByteIdx` 应 < 运行期报文 `DataLength` | 该行显示 `--`（不抛异常） | :409-417 |
| 字段名大小写不敏感 | 可解析 | `JsonConfigLoader.cs:29-33` |
| 编码 UTF-8（无 BOM） | 非 UTF-8 中文描述将乱码；检出 U+FFFD 产出 `EncodingWarning` → VM 转记 Warn | `JsonConfigLoader.cs:74, 193-199`；`AnalogDataViewModel.cs:252-255` |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-AN-01 | Mock `ILogService`；Mock `ICanServiceManager.IsAvailable=true`；注入 `IJsonConfigLoader` 替身（返回内嵌来源的 `ConfigLoadResult<AnalogFrameConfig>`，2 帧 / N 信号） | 构造 VM，UI 线程调用 `OnNavigatedTo`，轮询等待 | `Cards.Count == N`；`AttachObserver` 调用 1 次 |
| AC-AN-02 | 同上加载完成 | 检查首行 | `Title==EnumId`、`AdcType` 一致、`CanInfo=="0x7FF Byte0"`、`AdValue=="--"`、`IsRunning==false` |
| AC-AN-03 | 同 AC-AN-01 | 检查行顺序 | 按 `FrameIndex` 升序、同帧内 `ByteIdx` 升序 |
| AC-AN-04 | 配置含 `FrameIndex=9`（Frames 无此项）的 1 个信号 | 加载完成 | 该信号不生成行；其余行数 = 有效信号数；产生 Warn 日志 |
| AC-AN-05 | 已注册观察者，捕获 `AttachObserver` 传入的 observer | 调用 `observer.OnMessageReceived(this, Rx 报文 Id=0x7FF, Data[0]=0x7B)` 并泵 Dispatcher | `Cards[0].AdValue=="123"`、`IsRunning==true`（状态点颜色断言改比对 `AnalogDataView.xaml` 的 `AnalogStatusDotActiveBrush` 颜色 #00A86B——模型已无 `StatusDotBrush`） |
| AC-AN-06 | 同上 | 注入 `Direction=Tx` 的报文 | 所有行保持 `--` / `IsRunning==false`（Tx 被过滤，:398） |
| AC-AN-07 | 同 AC-AN-05 | 注入 `Id=0x123`（未配置） | 无任何行变化 |
| AC-AN-08 | 首帧已收（`AdValue="10"`） | 再注入同一行 `Data[i]=20`（十位变化） | 触发动画：`RingColor` 为橙 #FB8C00；`RingOpacity` 由 1 渐降；≤1 s 后 `RingOpacity==0` |
| AC-AN-09 | 首帧已收（`AdValue="10"`） | 注入 `Data[i]=110`（百位变化） | `RingColor` 为红 #E53935 |
| AC-AN-10 | 首帧已收（`AdValue="10"`） | 注入 `Data[i]=11`（个位变化） | `RingColor` 为绿 #43A047 |
| AC-AN-11 | 尚未收到任何报文（`PreviousAdValue==-1`） | 注入第一帧 | 仅刷新 `AdValue`，**不触发动画**（`RingOpacity` 保持 0，:522） |
| AC-AN-12 | 已收 `AdValue="55"` | 注入相同值 55 | 不触发动画（:525） |
| AC-AN-13 | 某行动画进行中（`IsRingAnimating==true`） | 连续注入多次变化 | 不叠加新动画；`PreviousAdValue` 不被中途更新（:516） |
| AC-AN-14 | 正在监控，多行为绿 | 注入 `ChannelStatusInfo(ch, Disconnected)` 并泵 Dispatcher | 全部行 `AdValue=="--"`、`IsRunning==false`、`RingOpacity==0`；Warn 日志 |
| AC-AN-15 | 断开后重连 | 注入 `Connected` 状态，再注入报文 | `GetConnectedChannel()` 被调用；重连首帧不触发动画（`PreviousAdValue` 已复位为 -1） |
| AC-AN-16 | 已注册观察者 | 调用 `OnNavigatedFrom` | `DetachObserver` 调用 1 次；全部行 `IsRunning==false` |
| AC-AN-17 | 已 `OnNavigatedFrom` | 再调用 `Destroy` | 不重复 `DetachObserver`（`_canObserver` 已置 null，:484）；无异常 |
| AC-AN-18 | 加载完成 3 行（Title 含 `AN_MUX_1,MUX_CH0` 等） | 设置 `SearchText="mux_1"` | `CardsView` 过滤后仅含匹配行；`Cards.Count` 不变（记录数显示为总数） |
| AC-AN-19 | 已过滤 | 设置 `SearchText=""` / 空白串 | 全部行恢复可见（:604） |
| AC-AN-20 | `IsAvailable=false` | `OnNavigatedTo` 并等待加载完成 | `Cards` 正常生成；`AttachObserver` 调用 0 次；Warn 日志 |
| AC-AN-21 | 注入内嵌读取替身（指向真实 analog.json） | `OnNavigatedTo` | 默认加载内嵌资源，117 行（真实 analog.json 基线），Info 含「使用配置文件: 内嵌资源 Files.analog.json」 |
| AC-AN-22 | 观察者已注册 | 检查 `observer.ObserverId` | 以 `AnalogDataViewModel_` 前缀 + 32 位十六进制 Guid；两个实例互不相同（:327） |
| AC-AN-23 | 页面属性 | 读取 `KeepAlive` / `IsNavigationTarget(ctx)` | `false` / `true`（:348, :345） |
| AC-AN-24 | View 已加载 | 检查 `DataGrid` | 6 列（EnumId/AdcType/数据来源/AD 值/备注/状态）；`IsReadOnly==true`、行虚拟化开启（`DataGridStyles.xaml:205-209`） |
| AC-AN-25 | 注入挂起式 `IJsonConfigLoader` 替身（`TaskCompletionSource<ConfigLoadResult<AnalogFrameConfig>>` + `ct.Register(() => gate.TrySetCanceled(ct))`）；`IsAvailable=true` | 同一 Dispatcher 动作内 `OnNavigatedTo` → `OnNavigatedFrom` → 泵空队列 | 加载器收到的令牌 `CanBeCanceled==true`；离开后 `IsCancellationRequested==true`；`Cards` 为空、`AttachObserver` 0 次（确定性证明"令牌确实传到加载器"，不依赖读文件耗时；`AnalogDataViewModelTests.cs:204-245`） |
| AC-AN-26 | 内嵌替身已加载；`SearchText` 已设置过滤 | 调用 `AsyncReloadConfiguration(合法文件路径)`（用例 `AnalogDataViewModel_ReloadFromValidFile_RebuildsCardsAndKeepsSearchFilter`） | `Cards` 按文件内容重建；视图与 `Filter` 重建后 `SearchText` 过滤仍生效；Info 记来源为文件绝对路径 |
| AC-AN-27 | 同上 | `AsyncReloadConfiguration(不存在的文件路径)`（用例 `AnalogDataViewModel_ReloadFromMissingFile_FallsBackToEmbedded`） | Warn「外部配置文件不可用，已回退内嵌资源」，`Cards` 按内嵌资源生成 |
| AC-AN-28 | 同上 | `AsyncReloadConfiguration(null/空白)`（用例 `AnalogDataViewModel_ReloadWithBlankPath_ThrowsArgumentNullException`） | 抛 `ArgumentNullException(nameof(filePath))` |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-01 | 异步加载期间导航离开 | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom`（离开既使激活会话失效、又取消在途加载，续体随即以取消结束），再留出传播/收尾时间 | `AttachObserver` 调用 0 次——该断言**不依赖"加载是否已完成"**（`ActivationScope` + `_loadCts` 双重约束，消除取消生效时机的竞态）；再次 `OnNavigatedTo` 后恰好 1 次并正常注册（`AnalogDataViewModelTests.cs:167-196`） |
| EX-02 | 外部文件 JSON 语法错误 | 构造 `{ "Frames": [` 的临时文件并经 `AsyncReloadConfiguration(路径)` 加载（内嵌资源可用） | 记 `Warning` 并**回退内嵌资源** → Warn「外部配置文件不可用，已回退内嵌资源 —— …」；`Cards` 按内嵌配置正常生成；不抛出到调用方 |
| EX-02b | 外部与内嵌均不可用 | 注入返回「双源失败」的加载器替身（外部非法 JSON 且内嵌读取返回 null） | `Success=false` → Error「未找到可用的 analog.json 配置 —— …」（`LogConfigLoadResult`，:244-248）；`Cards` 为空；不抛出 |
| EX-03 | `Frames` / `Signals` 为空数组 | 两种配置各一份 | Warn 日志；`Cards` 为空；不注册观察者（`:148-160` 放弃加载、`:312-322` 注册前守卫） |
| EX-04 | `FrameIndex` 重复 | 两个 `FrameIndex=0` 的帧 | `ToDictionary`（:163）异常被 :223 捕获；`_frameConfig`/`_signalMap` 置 null；无观察者注册 |
| EX-05 | 同一实例重复进入 | 连续两次 `OnNavigatedTo`（同实例） | `AsyncReloadCore` 首部 `Cards.Clear()`（:128）→ **`Cards.Count` 不翻倍**、内容与单次导航一致，且 `_signalMap` 中 `CardIndex` 与 `Cards` 下标对齐（`:175, :193-208`）；测试须显式覆盖以防回归 |
| EX-06 | 报文长度不足 | `Id=0x7FF`，`Data` 仅 3 字节 | `ByteIdx>=3` 的行显示 `--`（`rawValue=-1`，不触发动画）；`IsRunning` 仍置 true |
| EX-07 | AD 值边界 | 注入 0 与 255 | `AdValue=="0"` / `"255"`；0→255 判定为百位变化（红环） |
| EX-08 | 高频报文压力 | 以 1 kHz 注入 0x7FF | UI 不冻结；无异常；队列过载时 `CanMessageSubject` 输出"派发队列已满"Warn（`CanMessageSubject.cs:160`） |
| EX-09 | 动画期间销毁 | 动画进行中调用 `Destroy` | 无 `UnobservedTaskException`；`IsRingAnimating` 最终为 false（`finally` 复位，:589-593） |
| EX-10 | 无 WPF 应用上下文 | Dispatcher 不可用（`Application.Current` 为 null / 已关闭）时注入报文 | `UiDispatcher.TryBeginInvoke` 返回 false 并静默丢弃，不抛 `NullReferenceException`（:422, :448） |
| EX-11 | 构造参数为 null | `new AnalogDataViewModel(null, canMgr, loader)` / `(log, null, loader)` / `(log, canMgr, null)` | 抛 `ArgumentNullException`（:107-109） |
| EX-12 | `AttachObserver` 抛异常 | Mock 设置抛出 | Error 日志；`_canObserver` 置 null；后续 `Destroy` 不再 `DetachObserver`（:337-341） |
| EX-13 | 搜索非常规字符 | `SearchText=","`（MUX 名含逗号） | 匹配所有 `AN_MUX_*` 行，不抛异常 |
| EX-14 | 万级信号配置 | 10 000 信号配置（参照测试夹具） | 加载完成后行数一致（`Cards.Clear()` + 批量 `Add`）；批量追加期间建议先将 `CardsView.Filter` 置 null，避免过滤视图逐项求值（`AnalogDataViewModelTests.cs:187-192`） |
| EX-15 | 动画期间非致命异常 | 动画首帧（`RingOpacity` 写入）时由 `PropertyChanged` 订阅方抛 `InvalidOperationException`（模拟 UI 绑定/渲染异常） | `catch (Exception ex)` 经 `FatalExceptionClassifier.IsFatal` 判定非致命 → 记 Debug「圆环动画异常中断」后自吞（不逃逸为 `UnobservedTaskException`）；`finally` 复位 `IsRingAnimating=false`，该卡片后续动画不被永久跳过（回归测试 `AnalogDataViewModelTests.cs`） |
| EX-16 | 在途加载被取消（P1-2） | 注入挂起式 `IJsonConfigLoader` 替身（`TaskCompletionSource` + `ct.Register(() => gate.TrySetCanceled(ct))`），同一 Dispatcher 动作内 `OnNavigatedTo` → `OnNavigatedFrom` → 泵空队列 | 加载器收到的令牌 `CanBeCanceled==true`、离开后 `IsCancellationRequested==true`；`Cards` 为空、`AttachObserver` 0 次（Quality §11.3；`AnalogDataViewModelTests.cs:204-245`） |

### 6.3 可测性说明（mock 点）

| Mock 点 | 类型 | 用法 |
|---|---|---|
| `ILogService` | 接口（`Services/Logging/Abstractions/ILogService.cs:10`） | `Mock<ILogService>(MockBehavior.Loose)`；可断言 Warn/Error 调用 |
| `ICanServiceManager` | 接口（`Services/Can/Abstractions/ICanServiceManager.cs`） | `SetupGet(IsAvailable)`；`Setup(AttachObserver).Callback(...)` **捕获 observer 实例作为报文注入入口** |
| 报文注入 | `ICanMessageObserver.OnMessageReceived(sender, CanMessage)` | 直接在测试线程调用，无需真实硬件；`CanMessage` 为公共可构造不可变类型 |
| 状态注入 | `ICanMessageObserver.OnChannelStatusChanged(sender, ChannelStatusInfo)` | `new ChannelStatusInfo(ch, ChannelConnectionState.Disconnected)` |
| 配置注入 | 可注入接口替身（首选）或真实加载器 + 临时目录 | 首选注入 `Mock<IJsonConfigLoader>`（返回自造 `ConfigLoadResult<AnalogFrameConfig>`）；**验证取消语义时改为"挂起式替身"**——返回 `TaskCompletionSource<ConfigLoadResult<AnalogFrameConfig>>.Task` 并在 `ct.Register` 中 `TrySetCanceled`，从而确定性地断言"令牌已传入且离开即取消"，不依赖读文件耗时（参照 `AnalogDataViewModelTests.cs:204-245`）；或构造真实加载器（单参 `JsonConfigLoader(Func<string,string?>? embeddedResourceReader = null)`，内嵌读取委托指向内存字典），**无需依赖文件系统**；外部文件路径由 `AsyncReloadConfiguration(路径)` 直接给定 |
| UI 线程 | `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync` | `Tests/TestInfrastructure/DispatcherHelper.cs`、`WpfApplicationFixture.cs` |
| 异步等待 | 条件轮询 + 超时 | `OnNavigatedTo` 是 `async void`，禁止用固定 `Task.Delay` 断言，须轮询 `Cards.Count` / 调用计数 |
| 私有方法 | 反射工具 | `Tests/TestInfrastructure/PrivateMethodInvoker.cs` 可直连 `TriggerRingAnimationIfNeeded` / `FilterBySearchText` 做单元级验证 |
| 内部状态 | `internal` 成员 | `PreviousAdValue` / `IsRingAnimating` 生产程序集未开放 `InternalsVisibleTo`，测试经反射读取（`BindingFlags.Instance \| BindingFlags.NonPublic`，见 `AnalogDataViewModelTests.cs` 的 `IsRingAnimatingField`） |

**不可测/需真机的部分**：真实硬件驱动路径（TOSUN/Kvaser）与 `CanMessageSubject` 背压丢帧仅在集成测试中验证；圆环视觉效果（`StrokeDashOffset` 渲染）建议以属性值序列断言替代像素比对。**配置来源不受此限**：加载器经 `IJsonConfigLoader` 注入，测试可替换替身或注入自造 `embeddedResourceReader` 单参构造，无需真实文件系统或安装目录；对话框门控命令不做单测。
