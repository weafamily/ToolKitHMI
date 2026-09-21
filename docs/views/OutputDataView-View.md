# OutputDataView 规格文档（输出控制页）

> 版本 1.0　基线：`Views/OutputDataView.xaml`(46 行)、`ViewModels/OutputDataViewModel.cs`(748 行)。把 **View + ViewModel 视为独立应用**，作为全功能自动化测试规格依据。除注明文件外，`:N` 均指 `OutputDataViewModel.cs` 行号。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

按 `output.json` 的「测试帧 + 监控帧」双视角配置，点击卡片向 ECU 下发 DIG/PWM 输出控制测试帧，同时解析监控帧 Rx 报文回显 ECU 实际输出状态，形成「下发—反馈」闭环。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 前置 | 主流程 | 成功判据 |
|---|---|---|---|---|
| UC-OUT-01 | 打开输出控制页 | 应用已启动 | 侧边栏「OUTPUT」（`SidebarViewModel.cs:164-171`）→ 导航 | 卡片渲染完成，全部 `IsSelected=false`/`PwmDutyCycle=0`；并向每个 `TestCanId` 发一帧全 0 清空报文 |
| UC-OUT-02 | 开/关单个 DIG 输出 | 页面激活、通道已连接 | 点击 DIG 卡片（再点关闭） | 状态点绿/灰；`Data[TestByteIdx]` 的 `TestBitOffset` 位置 1 / 清 0，同帧其它位保持 |
| UC-OUT-03 | 开/关 PWM 输出 | 同上 | 点击 PWM 卡片（再点关闭） | 显示随机占空比 `1..100%` / `0%`；`Data[TestByteIdx]` = 占空比 / `0x00` |
| UC-OUT-04 | 观察 ECU 输出反馈 | 已下发测试帧 | ECU 上报监控帧 `0x6FF` | 卡片边框变绿（`IsRunning`），与状态点（下发意图）相互独立 |
| UC-OUT-05 | CAN 不可用/无通道时点击 | `IsAvailable=false` 或 `GetConnectedChannel()<0` | 点击卡片 | 状态**不翻转**、不发送，Warn（`:292`/`:310`） |
| UC-OUT-06 | 进入页面清空 ECU 输出 | 上次离开时仍有输出 ON | 重新导航进入 | UI 复位 + 缓存清空 + 每个测试帧发全 0（`:497,530-574`） |
| UC-OUT-07 | 离开页面 | 页面激活中 | 导航到其它视图 | 观察者注销、全部 `IsRunning=false`（`:633-645`）；**不再发送清空帧**，`IsSelected` 保持 |
| UC-OUT-08 | 连点同一卡片 | 发送拥塞 | 快速连点两次 | 最终 UI 与最后一次操作一致；旧在途失败的回滚被代际守卫丢弃（`:431-439`） |
| UC-OUT-09 | 加载期离开 / 配置缺失损坏 | 大配置；或无有效 `output.json` | 未完成加载即 `OnNavigatedFrom`；或直接进入 | 前者续体不清空输出、不注册观察者（`:492`）；后者卡片 0 张 + Error/Warn，不崩溃（`:240-245,260-264`） |

### 1.3 功能清单

| # | 功能 | 触发 | 位置 | 说明 |
|---|---|---|---|---|
| F-01 | 配置加载 | `OnNavigatedTo` | `:117-130` | 经 `IJsonConfigLoader` 加载 `output.json`：运行目录 `Files\output.json` 优先 → 内嵌资源 `Files.output.json` 兜底（不再上溯查找） |
| F-02 | 监控信号映射 + 测试帧查找表 | 加载成功 | `:164-197`、`:152-161` | `MonitorByteIdx/MonitorBitOffset` → `CanId → List<SignalParseInfo>`；`TestFrameIndex → (CanId, IsCanFd, DataLength)` |
| F-03 | 卡片生成 | 加载成功 | `:218-231` | 附带 `TestCanId/TestByteIdx/TestBitOffset/IsPwm/TestDataLen/IsCanFdFrame` |
| F-04 | 卡片点击命令 | `MouseLeftButtonUp` | `:106`、`OutputDataCardStyles.xaml:54-59` | `CardClickCommand`，`CommandParameter={Binding}` |
| F-05 | DIG 位控制 / PWM 字节控制 | `ExecuteCardClick` | `:350,361` / `:345,357` | DIG：ON `\|= 1<<bit`、OFF `&= ~(1<<bit)`；PWM：ON 随机 `1..100`、OFF `0x00` |
| F-06 | 同帧位状态保持 | `ExecuteCardClick` | `:85,331-335,392` | `_testFrameDataMap` 按 `TestCanId` 缓存整帧，只改本卡片字节/位 |
| F-07 | 异步发送 + 失败回滚 + 代际守卫 | `SendTestFrameAsync` | `:402-425`、`:394-396,431-439` | 失败/异常 → `RollbackIfCurrent`，仅最新代际允许回滚 |
| F-08 | 进入页面清空输出 | `OnNavigatedTo` | `:497,530-623` | UI 复位 + 缓存清空 + 全 0 帧广播 |
| F-09 | 监控帧位解析 | CAN Rx | `:665-700` | 与 Input 页同构，只写 `IsRunning` |
| F-10 | 通道状态联动 / 观察者管理 | 状态变更 / 导航 | `:702-721`、`:500-521,725-738` | 断链全灭；注册与注销均幂等 |
| F-11 | UI 虚拟化瀑布流 | 滚动 | `OutputDataView.xaml:26-28,39-44` | `VirtualizingWrapPanel` + `Recycling` + `CanContentScroll=True` |
| F-12 | 条件编译日志 | 全流程 | `:57-63` | `ENABLE_LOG_OUTPUTDATA`（`Allinone.csproj:8` 已开启）；Error 级无条件输出 |

### 1.4 非功能需求

| 维度 | 要求 | 依据 |
|---|---|---|
| 失败路径零副作用 | 守卫失败或报文构造失败时，UI/缓存/代际计数器均不得变化 | `:287-328,368-386`（提交点集中 `:388-396`） |
| 连点一致性 / 竞态降级 | 旧在途失败回滚不得覆盖新状态；`GetConnectedChannel()` 异常降级 Warn，不逃逸全局异常处理 | `:394-396,431-439`、`:300-309,551-561` |
| 时间戳精度 | 频率无关微秒时间戳（不假定 QPC=10MHz） | `:65-72` |
| 渲染性能 / 派发吞吐 | 虚拟化仅渲染可视区域；观察者派发有界队列 4096 + 批量 64/批，满则丢新帧 + Warn | `OutputDataView.xaml:26-28,41-42`、`CanMessageSubject.cs:32,35,156-161` |
| 资源回收 / 抗导航竞态 | `KeepAlive=false` + `OnNavigatedFrom` + `Destroy` 双重注销；加载期离开不得清空输出与注册观察者 | `:628,636,652`、`:486,492` |
| 迭代安全 / 编码 | 清空帧发送前对 `_testFrameMap` 做快照；配置读取由加载器统一以 UTF-8 读取（`JsonConfigLoader.cs:74`），编码异常经结果对象上报 | `:581-590`、`:127` |

---

## 2. 设计

### 2.1 MVVM 结构

```
OutputDataView.xaml (UserControl, prism:AutoWireViewModel=True)
  ├─ UserControl.Resources → MergedDictionaries: /Styles/OutputDataCardStyles.xaml (:10-12)
  └─ ItemsControl ItemsSource={Binding Cards}                                      (:24)
       ├─ ControlTemplate: ScrollViewer(CanContentScroll=True) + ItemsPresenter     (:29-38)
       ├─ ItemsPanel:      wp:VirtualizingWrapPanel(Horizontal)                      (:39-44)
       └─ ItemTemplate:    OutputDataCardTemplate (OutputDataCardStyles.xaml:51)
             ├─ b:EventTrigger MouseLeftButtonUp → InvokeCommandAction
             │    Command={Binding DataContext.CardClickCommand,
             │      RelativeSource={RelativeSource AncestorType=ItemsControl}}
             │    CommandParameter={Binding}                        (…:54-59)
             ├─ Border{CardBorderBrush}  ← IsRunning（ECU 反馈）
             ├─ Ellipse{StatusDotBrush}  ← IsSelected（下发意图）
             └─ TextBlock{PwmDutyText}   ← 仅 IsPwm=true 可见（DataTrigger …:109-111）
OutputDataViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime (:39)
```

- `RegisterForNavigation<OutputDataView, OutputDataViewModel>()`（`App.xaml.cs:416`）完成 View↔VM 绑定；构造依赖 `ILogService`(`App.xaml.cs:320`)、`ICanServiceManager`(`:369`)、`IJsonConfigLoader`(`:322`) 均由容器注入。
- 点击不用按钮而用 **Behavior 事件触发器** + `RelativeSource AncestorType=ItemsControl` 上溯 VM，模板内 `CommandParameter={Binding}` 把卡片模型自身作为参数；`Cursor="Hand"`（`OutputDataCardStyles.xaml:17`）是本页可交互的视觉标识（Input 页样式无此项）。
- 代码隐藏仅 `InitializeComponent()`（`OutputDataView.xaml.cs:7-10`），符合 AGENTS 2.1「View 不得直连 Service」。

### 2.2 状态管理

| 类型 | 名称 | 语义 | 行号 |
|---|---|---|---|
| 集合属性 | `Cards : ObservableCollection<OutputDataCardModel>` | 唯一对外可观察集合；**加载前先 `Cards.Clear()` 重置**（`IsNavigationTarget` 恒真，同实例重复导航复用不得累积） | `:94`（重置 `:121`） |
| 命令 | `CardClickCommand : DelegateCommand<OutputDataCardModel>` | 唯一用户入口，参数为被点击卡片 | `:97,106` |
| 依赖 / 常量 | `_configLoader : IJsonConfigLoader` / `EmbeddedConfigResource`=`"Files.output.json"` / `ExternalConfigFileName`=`"output.json"` | 统一配置加载器；内嵌资源逻辑名（兜底）/ 外部覆盖文件名（优先） | `:43` / `:46,49` |
| 私有 | `_frameConfig` / `_signalMap` | 反序列化结果 / 监控解析索引（构建后只读；**加载前重置为 null**） | `:51,75`（重置 `:122-123`） |
| 私有 | `_testFrameMap : Dictionary<int,(uint,bool,int)>` / `_testFrameDataMap : Dictionary<uint,byte[]>` | 测试帧元数据 / **每个 TestCanId 的整帧数据缓存**（跨卡片共享）；**加载前重置**（`_testFrameMap=null`、`_testFrameDataMap.Clear()`） | `:78,85`（重置 `:124-125`） |
| 私有 | `_cardGeneration : ConcurrentDictionary<Card,int>` / `_nextGeneration` | 卡片操作代际（UI 写，后台读） | `:90,91` |
| 私有 | `_canObserver` / `_activationScope` | 订阅句柄 / 激活代际守卫 | `:54,631` |

**卡片状态双通道语义（本页最重要的可测语义）**：`IsSelected` = 本工具下发意图 → 右上角状态点（绿 `#00C86B`/灰 `#9AA0A6`，`OutputDataCardModel.cs:79-91,115-117`）；`IsRunning` = ECU 监控帧回读 → 边框（绿 `#00A86B`/浅灰 `#E6E8EC`，`OutputDataCardModel.cs:64-76,120-122`）。二者相互独立，「亮点 + 灰边框」表示「已下发但 ECU 未回读」。

### 2.3 依赖注入

| 依赖 | 注入方式 | 用途 | 非空校验 |
|---|---|---|---|
| `ILogService` | 构造函数（`:99`） | 分级日志 | `:102` 抛 `ArgumentNullException("log")` |
| `ICanServiceManager` | 构造函数（`:99`） | `IsAvailable`/`GetConnectedChannel`/`SendAsync`/`Attach`/`DetachObserver` | `:103` 抛 `ArgumentNullException("canManager")` |
| `IJsonConfigLoader` | 构造函数（`:99`） | `LoadAsync<OutputFrameConfig>(内嵌资源逻辑名, 外部文件名)` 统一加载 `output.json`（外部优先 → 内嵌兜底） | `:104` 抛 `ArgumentNullException("configLoader")` |

构造函数签名 `OutputDataViewModel(ILogService, ICanServiceManager, IJsonConfigLoader)`，仅赋值 + 初始化命令 + Debug 日志（`:99-108`），不加载配置、不发送报文，符合 AGENTS 2.4。配置来源**经 `IJsonConfigLoader` 注入**（`App.xaml.cs:322` Singleton；实现 `JsonConfigLoader` 提供 `(Func<string,string?>, string)` 重载可注入内嵌读取委托与外部目录），测试可替换、不依赖硬编码路径。

### 2.4 生命周期

| 阶段 | 方法 | 行为 |
|---|---|---|
| 创建 | 构造函数（`:99-108`） | 赋值 + `CardClickCommand` 初始化 |
| 激活 | `OnNavigatedTo`（`:483-522`，`async void`） | ① `Enter()` → ② `await LoadConfigurationAsync()` → ③ `session.IsCurrent` 校验（失效即静默返回）→ ④ **`ClearAllOutputs()`** → ⑤ 注册观察者（`_canObserver==null && IsAvailable && _signalMap 非空`） |
| 复用 / 持久化 | `IsNavigationTarget`（`:625`）/ `KeepAlive`（`:628`） | 恒 `true` / **false**（离开即移除并触发 `Destroy`） |
| 失活 | `OnNavigatedFrom`（`:633-645`） | `Leave()` → `DetachObserver()` → 全部 `IsRunning=false`（`IsSelected` 与缓存不动） |
| 销毁 | `Destroy`（`:649-661`，`IDestructible`） | 与失活同构（兜底）；`App.xaml.cs:104-139` 在 `OnExit` 遍历 Region 主动调用 |

> **设计意图（清空语义在进入侧而非离开侧）**：`ClearAllOutputs` 只在 `OnNavigatedTo` 调用（`:497`）。离开时 VM 即被销毁、异步 `SendAsync` 可能无法完成，因此把「保证 ECU 不残留输出」的责任放到**下一次进入**：进入即广播全 0 帧，使 UI 初态与 ECU 实际输出一致（`:526-529` 注释「确保默认不输出」）。副作用：离开本页后 ECU 输出会保持到下次进入本页为止。

### 2.5 关键 OOP 决策

**① ActivationScope 会话守卫（P0-12）**　`Enter()` 自增代际并返回不可变句柄（`ActivationScope.cs:26-30`）；`IsCurrent`（`ActivationScope.cs:58`：`_active && 代际未被取代`）是 `await` 后的**唯一校验点**（`:492`）；`Leave()` 幂等，在 `OnNavigatedFrom`/`Destroy` 使全部在途句柄失效（`:636,652`）。本页守卫副作用更重：失效时既不注册观察者，也**不执行 `ClearAllOutputs`**（不向已切走页面对应总线发清空帧）。

**② 观察者模式 + 匿名观察者**　`ObserverExtensions.CreateMessageObserver(id: "OutputDataViewModel_{GUID:N}", …)`（`:503-508`）把两个回调委托包装为 `AnonymousObserver`（`ObserverExtensions.cs:26-45`），VM 不实现 `ICanMessageObserver`、也不被 Subject 强引用；只注册 Manager 层主题（`:510`），符合 AGENTS 7.3。

**③ P1-6 三段式重构**

| 子项 | 内容 | 位置 |
|---|---|---|
| ① 守卫前置 | 索引/位偏移校验放在状态翻转**之前**，失败路径零副作用 | `:316-328` |
| ② 提交后置 | 位运算只改 `cached.Clone()` 副本；`CanMessage` 构造成功后才「翻转 UI + 写 PWM + 回写缓存」单点提交 | `:336,388-392` |
| ③ 代际守卫 | 每次点击 `++_nextGeneration` 写入 `_cardGeneration[card]`；回滚前比对，不匹配即丢弃 | `:394-396,431-439` |
| ④ 位偏移范围 | DIG 强制 `TestBitOffset ∈ [0,7]`，否则忽略点击（避免 `~(1<<8)` 清整字节误伤同字节信号） | `:324-328` |
| ⑤ 通道竞态 | `GetConnectedChannel()` 包 try-catch，降级 Warn 不弹窗 | `:300-309,551-561` |

**④ 同帧数据缓存**　`_testFrameDataMap`（`:85`）以 `TestCanId` 为键缓存**整帧**，点击时 Clone 副本、只改本卡片字节/位、构造成功后回写（`:331-335,392`），使同一 `0x5F0` 帧上数十个 DIG 位与 PWM 字节可独立累加控制。

**⑤ 频率无关时间戳（P2-11）与 fire-and-forget 发送**　`NowTimestampUs()`（`:65-72`）= `Stopwatch.GetTimestamp() * 1e6 / Stopwatch.Frequency`，替代原「/10」的 10MHz 硬假设。`_ = SendTestFrameAsync(...)`（`:399`）与 `_ = SendClearFramesAsync(...)`（`:574`）即发即忘，但被调方 try-catch 全覆盖（`:404-424`、`:600-621`），不产生未观察任务异常。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件（行数） | 职责 | 关键成员 |
|---|---|---|---|
| 视图 + 样式 | `Views/OutputDataView.xaml`(46)、`Styles/OutputDataCardStyles.xaml`(121) | 虚拟化瀑布流宿主；卡片模板 + 点击行为 + PWM 显示 | `ItemsControl`(:24)、`OutputDataCardTemplate`(:51)、`EventTrigger`(:55) |
| 视图模型 | `ViewModels/OutputDataViewModel.cs`(748) | 配置/映射/点击/发送/回滚/清空/订阅 | 见 3.2 |
| 配置加载器 | `Globals/IJsonConfigLoader.cs`(39)、`Globals/JsonConfigLoader.cs`(201)、`Globals/ConfigLoadResult.cs`(37) | 三页（Input/Output/Analog）共用的 JSON 配置加载：外部覆盖文件优先 → 内嵌资源兜底；编码告警（U+FFFD）、失败原因汇总；**实现不写日志**（结果对象交由调用方按各自日志符号分级记录）；`OperationCanceledException` 原样上抛、致命异常重抛 | `LoadAsync<T>`、`SourceDisplay`/`Warning`/`EncodingWarning`/`Error`、`ResolveExternalPath`、`BuildEncodingWarning` |
| 卡片模型 | `Models/Output/OutputDataCardModel.cs`(128) | 卡片状态 + 测试帧元数据 | `IsSelected`/`IsRunning`/`PwmDutyCycle`/`TestCanId`… |
| 配置模型 | `Models/Output/` 下 4 个文件：`OutputFrameConfig.cs`(31)、`OutputFrameInfo.cs`(27)、`OutputSignalConfig.cs`(40)、`OutputTestFrameInfo.cs`(27) | `output.json` POCO（一类型一文件，AGENTS 1.3） | `OutputFrameConfig`/`OutputTestFrameInfo`/`OutputFrameInfo`/`OutputSignalConfig` |
| 会话守卫 | `Globals/ActivationScope.cs`(61) | 激活代际状态机 | `Enter`/`Leave`/`IsCurrent` |
| 观察者 | `Services/Can/Observer/ObserverExtensions.cs`(47)、`CanMessageSubject.cs`(225) | 匿名观察者；有界队列 + 批量派发 + 异常隔离 | `CreateMessageObserver`、`NotifyMessageReceived` |
| CAN 门面 + 报文 | `Services/Can/Abstractions/ICanServiceManager.cs`(104)、`Common/CanMessage.cs`(65) | 服务契约；不可变报文 + 构造校验 | `SendAsync`(:50)、`GetConnectedChannel`(:96)、`CanMessage.cs:40-45` |
| 资源读取 | `Globals/EmbeddedResourceHelper.cs`(70) | 嵌入资源 UTF-8 读取 | `ReadResourceAsString`(:10-31) |

### 3.2 关键方法流程

#### 3.2.1 `LoadConfigurationAsync()` → 双映射构建（`:117-246`）

```
1. 重置旧状态：Cards.Clear(); _frameConfig=null; _signalMap=null;
   _testFrameMap=null; _testFrameDataMap.Clear()                               (:119-125)
2. result = await _configLoader.LoadAsync<OutputFrameConfig>(
              "Files.output.json"(内嵌逻辑名), "output.json"(外部文件名))        (:127)
   加载器内部优先级：{BaseDir}\Files\output.json（外部覆盖，用户可手工替换）
                     → 内嵌资源 Files.output.json（随产物分发兜底）；
   外部文件存在但读取失败 / JSON 非法 → 记 Warning 后**回退内嵌**；不再上溯查找裸文件名
3. LogConfigLoadResult(result)（`:253-272`）：Warning → Warn「外部配置文件不可用，已回退内嵌资源」；
   !Success → Error「未找到可用的 output.json 配置」；成功 → Info「使用配置文件: {SourceDisplay}」；
   有编码告警 → Warn（文案含「不是有效的 UTF-8 编码」，不阻断加载）              (:128)
4. !result.Success || result.Value == null → return（卡片 0 张，不注册观察者）   (:130)
   _frameConfig = result.Value                                                  (:134)
   Signals 空 → Warn + return (:136-141)；Frames（监控帧）空 → Warn + return     (:143-148)
   ※ TestFrames 空不阻断加载（后续 testCanId 兜底 0）
5. frameByIndex = Frames.ToDictionary(FrameIndex)  ← 重复即抛，走 :240-245 兜底   (:151)
6. _testFrameMap[tf.TestFrameIndex] = ((uint)tf.CanId, tf.IsCanFd, tf.DataLength) (:152-161)
7. sorted = Signals.OrderBy(FrameIndex).ThenBy(MonitorByteIdx).ThenBy(MonitorBitOffset) (:167-171)
8. 遍历 sorted，cardIndex 独立自增（跳过无效信号仍与 Cards 对齐）                (:173-233)
   8.1 FrameIndex 未命中监控帧 → Warn + continue（不占 cardIndex）               (:179-184)
   8.2 _signalMap[(uint)frame.CanId] += {cardIndex, MonitorByteIdx, MonitorBitOffset} (:192-197)
   8.3 测试帧查表命中 → (CanId, IsCanFd, DataLength>0?DataLength:64)；
       未命中 → testCanId=0, testIsFd=false, testDataLen=64                     (:198-208)
   8.4 CanInfo = IsPwm ? "0x{TestCanId:X} Byte{TestByteIdx}"
                       : "0x{TestCanId:X} Byte{TestByteIdx}.{TestBitOffset}"    (:214-216)
   8.5 Cards.Add(OutputDataCardModel{ …见 4.3 卡片字段表 })                      (:218-231)
9. LogInfo 汇总：卡片数 / 监控 CAN ID 列表 / 测试帧数                            (:235-238)
10. 任何异常 → LogError + _frameConfig=null + _signalMap=null（_testFrameMap 不置 null）(:240-245)
```

不变式：`Cards[i]` 与所有 `SignalParseInfo.CardIndex == i` 一一对应；`_signalMap` 构建完成后为只读。

> **事实提示（可测边界）**：加载**开头即重置**（`Cards.Clear(); _frameConfig=null; _signalMap=null; _testFrameMap=null; _testFrameDataMap.Clear()`，`:119-125`），`cardIndex` 每次从 0 起（`:174`）。`IsNavigationTarget` 恒为 `true`，同实例重复 `OnNavigatedTo` 会复用同一 VM，但卡片**不会累加**（每次加载先清空），`CardIndex` 始终与 `Cards` 索引对齐、测试帧缓存也无残留。生产路径因 `KeepAlive=false` 通常每次新建实例；测试复用实例二次进入后应断言 `Cards.Count` 等于有效信号数（不累积，`DataPageActivationTests.cs:205-239`）。

#### 3.2.2 `ExecuteCardClick(card)` 全流程（`:287-400`，UI 线程）

```
G0. card == null → return                                                    (:287)
G1. !IsAvailable → Warn「CAN 管理器不可用」+ return（不翻转）                  (:292-296)
G2. channel = GetConnectedChannel() 于 try-catch 内；
      异常 → Warn「获取连接通道失败（硬件状态切换中）」+ return                (:300-309)
G3. channel < 0 → Warn「无已连接通道」+ return                                 (:310-314)
G4. dataLen = TestDataLen > 0 ? TestDataLen : 64；若 > 64 → 64                 (:317-318)
G5. TestByteIdx < 0 || >= dataLen → Warn「越界」+ return                        (:319-323)
G6. !IsPwm && (TestBitOffset < 0 || > 7) → Warn「DIG 仅支持 0..7」+ return      (:324-328)
    ══ 以上为守卫前置：任一失败 → UI/缓存/代际零变化 ══
S1. cached = _testFrameDataMap[TestCanId]；缺失或长度 != dataLen → 新建 byte[dataLen] (:331-335)
S2. data = (byte[])cached.Clone()   ← 只改副本                                 (:336)
S3. turnOn = !card.IsSelected（目标态）；pwmDuty = 0                            (:339-340)
S4. 位/字节运算（仅副本）：                                                     (:341-366)
      turnOn && IsPwm  → pwmDuty = Random.Shared.Next(1,101); data[idx]=pwmDuty
      turnOn && !IsPwm → data[idx] |= (1 << TestBitOffset)
      !turnOn && IsPwm → data[idx] = 0x00
      !turnOn && !IsPwm→ data[idx] &= ~(1 << TestBitOffset)
S5. new CanMessage(NowTimestampUs(), channel, TestCanId, data, Tx, STD,
                   isCanFd: IsCanFdFrame, bitRateSwitch: IsCanFdFrame)          (:368-381)
      构造异常 → LogError「构造 CAN 报文失败」+ return（零状态变更）            (:382-386)
C1-C3 统一提交：IsSelected = turnOn；if(IsPwm) PwmDutyCycle = pwmDuty；
      _testFrameDataMap[TestCanId] = data                                       (:388-392)
C4. generation = ++_nextGeneration; _cardGeneration[card] = generation           (:394-396)
A1. _ = SendTestFrameAsync(message, card, turnOn, generation)                    (:399)
```

`SendTestFrameAsync`（`:402-425`）：`await SendAsync` → 成功 LogInfo（ID/Ch/PWM|DIG/Byte.Bit/ON|OFF/Signal/Data 十六进制串，`:407-413`）；返回 false → Warn + `RollbackIfCurrent`（`:414-418`）；异常 → Error + `RollbackIfCurrent`（`:420-424`）。
`RollbackIfCurrent`（`:431-439`）：`_cardGeneration.TryGetValue(card, out current) && current != generation` → LogDebug 丢弃；否则 `RollbackCardState`。
`RollbackCardState`（`:444-479`）：经 `UiDispatcher.TryBeginInvoke` 在 UI 线程置 `IsSelected = !turnOn`（`:446`），并回滚 `cached` 中该字节/位；PWM 由 ON 回滚 → 置 0（`:457-461`），由 OFF 回滚 → **重新取随机占空比**（`:468-473`）。此处直接改 `cached` 引用内容而非 Clone，因回滚与点击同在 UI 线程串行，无数据竞争。

#### 3.2.3 `ClearAllOutputs()` 语义（`:530-575`）与 `SendClearFramesAsync()`（`:578-623`）

```
设计意图：进入页面即把 ECU 输出恢复「全关」，保证 UI 初态与 ECU 实际一致。
1. 遍历 Cards：IsSelected=false; PwmDutyCycle=0                              (:533-537)
2. _testFrameDataMap.Clear(); _cardGeneration.Clear()
   → 作废全部在途操作的回滚资格（清空后旧回滚无意义，P1-6 ③）                 (:540-541)
3. LogInfo「已清空所有卡片输出状态和数据缓存」                                 (:542)
4. !IsAvailable → Warn「CAN 不可用，跳过清空报文发送」+ return                  (:545-549)
5. channel = GetConnectedChannel() 于 try-catch；异常 → Warn + return           (:551-561)
6. channel < 0 → Warn「无已连接通道，跳过清空报文发送」+ return                 (:562-566)
7. _testFrameMap 空 → Warn「无测试帧配置，跳过清空报文发送」+ return            (:568-572)
8. _ = SendClearFramesAsync(channel)                                           (:574)
SendClearFramesAsync:
1. snapshot = _testFrameMap?.ToList() ?? new()  ← M-8/M-23：防迭代中重载修改     (:581-590)
2. 逐测试帧：dataLen<=0 → 64；data = new byte[dataLen]（全 0）                  (:594-598)
   构造 Tx CanMessage（isCanFd/bitRateSwitch 取该帧配置）→ await SendAsync       (:602-610)
   成功 Info / 失败 Warn / 异常 Error（逐帧独立 try-catch，互不影响）            (:613-621)
```

要点：清空**不经过** `_testFrameDataMap`（发的是新建全 0 数组），即使缓存已清仍能覆盖 ECU 上次状态；清空**不涉及** `IsRunning`（由监控帧回读自然转灭）；发送为单循环内逐帧 `await`（`:592-622`），不并发压队列。

#### 3.2.4 `HandleMessageReceived()` / `HandleChannelStatusChanged()` / `DetachObserver()`（`:663-738`）

解析与 Input 页同构：`Direction != Rx` 返回（`:665`）→ `_signalMap` 本地快照（`:667-671`）→ 派发线程内 `(Data[ByteIdx] >> BitOffset) & 1`（`:678`），帧长不足视为 false（`:680-686`）→ 单次 `UiDispatcher.TryBeginInvoke` 内以 `idx < Cards.Count` 守卫写 `IsRunning`（`:690-699`）；**绝不触碰 `IsSelected`**。
状态回调：断开 → Warn + 全部 `IsRunning=false`（`:704-713`）；连接 → `GetConnectedChannel()` **未包 try-catch**（`:715`）+ Info，异常将由 `CanMessageSubject.cs:189-194` 隔离——与点击/清空路径显式降级不一致，属可观测差异点（TC-OUT-28）。
`DetachObserver`（`:725-738`）：`_canObserver==null` 直接返回（幂等）；异常记 Error 但**不复位** `_canObserver`。

### 3.3 模块依赖图

```
OutputDataView.xaml ─Binding─> OutputDataViewModel.Cards ──> OutputDataCardModel
    │ Behaviors(EventTrigger)        │
    │ → CardClickCommand             ├── ILogService                      (DI)
    ▼                                ├── ICanServiceManager               (DI)
Styles/OutputDataCardStyles.xaml      │      ├── SendAsync（队列 + 流控）
  （局部 MergedDictionaries :10-12）   │      ├── GetConnectedChannel / IsAvailable
                                      │      └── Attach/DetachObserver → CanMessageSubject
                                      ├── ActivationScope / ObserverExtensions
                                      ├── IJsonConfigLoader                (DI；内部经 EmbeddedResourceHelper 读内嵌兜底)
                                      ├── CanMessage                      (Services/Can/Common)
                                      └── OutputFrameConfig / …           (Models)

依赖方向：View → ViewModel → Service 接口 → 实现；VM 不引用硬件 DLL（AGENTS 2.1）
所有发送经 ICanServiceManager.SendAsync（AGENTS 7.2：禁止直连硬件 TransmitAsync）
```

### 3.4 线程模型

| 执行体 | 线程 | 说明 |
|---|---|---|
| 构造 / 命令初始化 / `OnNavigatedTo` 入口 / `ExecuteCardClick` | UI | `:99-108,483-486,287-400` |
| 配置加载 `IJsonConfigLoader.LoadAsync`（内部读外部文件 `File.ReadAllTextAsync`，`JsonConfigLoader.cs:74`） | 线程池 IO | `:127` |
| `await` 续体（双映射 + `Cards.Add` + `ClearAllOutputs`） | **UI 线程** | `:134-238,497`；大配置时 UI 有可观测停顿 |
| `SendTestFrameAsync` / `SendClearFramesAsync` | 线程池（`await` 续体） | `:402,578` |
| `RollbackCardState` 主体 | UI（`TryBeginInvoke`） | `:444` |
| `HandleMessageReceived` / `HandleChannelStatusChanged` | Subject 单消费者派发线程 | `CanMessageSubject.cs:168-197` |
| `OnNavigatedFrom` / `Destroy` | UI | `:633,649` |

**本页不使用任何锁**，安全性论证：

| 共享状态 | 写方 / 读方 | 依据 |
|---|---|---|
| `_signalMap` | 加载续体（UI）/ 派发线程 | 构建后只读；热路径经本地快照取引用（`:667`），引用赋值原子 |
| `_testFrameDataMap`（普通 `Dictionary`） | 点击 / 清空 / 回滚，均在 UI | **全部访问点在 UI 线程**，串行化天然安全 |
| `_cardGeneration`（`ConcurrentDictionary`）/ `_nextGeneration` | UI 写（`++`，`:395`；Clear）/ 后台读（回滚判定 `:431`） | 并发容器 + 「相等才回滚」语义；`_nextGeneration` 无跨线程读（值随参数传递） |
| `_testFrameMap` | 加载续体（UI）/ `SendClearFramesAsync`（后台） | 后台侧先 `ToList()` 快照并 try-catch（`:581-590`） |
| 卡片属性 | 点击提交 / 回滚 / 监控更新（均落 UI 线程）/ WPF 绑定 | 全部 `PropertyChanged` 在 UI 线程触发 |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 语义 | 行号 |
|---|---|---|---|
| `Cards` | `ObservableCollection<OutputDataCardModel> { get; }` | 卡片集合 | `:94` |
| `CardClickCommand` | `DelegateCommand<OutputDataCardModel> { get; }` | 唯一命令；`null` 参数安全（`:287`） | `:97` |
| `IsNavigationTarget` / `KeepAlive` | `bool` → `true` / `bool => false` | 恒可作为导航目标 / 非持久化 | `:625,628` |
| `OnNavigatedTo` | `async void OnNavigatedTo(NavigationContext)` | 加载 + 清空输出 + 注册观察者 | `:483` |
| `OnNavigatedFrom` / `Destroy` | `void` | 注销 + `IsRunning` 全灭 | `:633,649` |
| 构造函数 | `OutputDataViewModel(ILogService, ICanServiceManager, IJsonConfigLoader)` | 依赖注入（三依赖非空校验 `:102-104`） | `:99` |

私有实现（仅可行为间接验证）：`LoadConfigurationAsync`、`LogConfigLoadResult`、`ExecuteCardClick`、`SendTestFrameAsync`、`RollbackIfCurrent`、`RollbackCardState`、`ClearAllOutputs`、`SendClearFramesAsync`、`HandleMessageReceived`、`HandleChannelStatusChanged`、`DetachObserver`、`NowTimestampUs`、`SignalParseInfo`。

### 4.2 依赖服务调用表

| 服务成员 | 调用点 | 期望 | 失败处理 |
|---|---|---|---|
| `bool IsAvailable` | `:292`(点击)、`:500`(注册)、`:545`(清空) | true 才继续 | Warn + 跳过 |
| `int GetConnectedChannel()` | `:303`(点击)、`:555`(清空)、`:717`(状态回调) | `>=0` 有效通道 | 前两处 try-catch → Warn 降级；状态回调**未捕获** |
| `Task<bool> SendAsync(CanMessage, CancellationToken=default)` | `:406`(测试帧)、`:612`(清空帧) | `true`=**已入队**（非硬件已发出，AGENTS 7.2） | 测试帧 false/异常 → 代际守卫回滚；清空帧 → Warn/Error，不回滚 |
| `void AttachObserver(ICanMessageObserver)` | `:510` | 注册成功 | try-catch → Error + `_canObserver=null`（`:516-520`）；Subject 已释放时抛 `ObjectDisposedException`（`CanMessageSubject.cs:88-92`） |
| `void DetachObserver(ICanMessageObserver)` | `:730` | 注销成功 | try-catch → Error（`:734-737`），`_canObserver` 不复位 |
| `ILogService.Debug/Info/Warn` / `Error(...)` | `:57,59,61` / `:62-63` | —— | 前者受 `ENABLE_LOG_OUTPUTDATA` 条件编译；后者始终输出 |
| `Task<ConfigLoadResult<T>> IJsonConfigLoader.LoadAsync<T>(内嵌资源逻辑名, 外部文件名, CancellationToken=default)` | `:127`(配置加载) | 返回生效配置 + `SourceDisplay`/`Warning`/`EncodingWarning`/`Error` | 双源均不可用 → `Success=false` + `Error`（VM 记 Error）；外部被拒回退内嵌 → `Warning`（VM 记 Warn）；编码异常 → `EncodingWarning`（VM 记 Warn）；`OperationCanceledException` 上抛 |
| `ObserverExtensions.CreateMessageObserver` | `:503-508` | 返回观察者 | 参数非法抛 `ArgumentNullException`（`ObserverExtensions.cs:20-21`） |

### 4.3 消息契约

**下行（Tx）测试帧 / 清空帧 —— `CanMessage` 构造参数**

| 参数 | 测试帧 | 清空帧 | 行号 |
|---|---|---|---|
| `timestampUs` / `channel` | `NowTimestampUs()` / `GetConnectedChannel()` 结果 | 同左 | `:372-374,602-604` |
| `id` | `card.TestCanId` | `_testFrameMap` 的 `CanId` | `:375,605` |
| `data` | `byte[dataLen]`，仅本卡片字节被改 | `byte[dataLen]` 全 0 | `:376,606` |
| `direction` / `frameType` | `Tx` / `STD` | `Tx` / `STD` | `:377-378,607-608` |
| `isCanFd` / `bitRateSwitch` | `card.IsCanFdFrame`（两者同值） | 测试帧 `IsCanFd` | `:379-380,609-610` |

构造校验（测试可直接命中，`CanMessage.cs:40-45`）：`channel ∉ [0,31]` → `ArgumentOutOfRangeException`；`data` null/空/>64 → `ArgumentException`；`id > 0x1FFFFFFF` → `ArgumentException`。`BitRateSwitch` 最终值 = `isCanFd && bitRateSwitch`（`CanMessage.cs:54`）；`Data` 构造时 Clone（`CanMessage.cs:50`），捕获后不会被后续修改。

**上行（Rx）监控帧使用字段**：`Direction`（必须 `Rx`，`:665`）、`Id`（`_signalMap` 键，`:669`）、`Data`/`DataLength`（解析源与越界守卫，`:678`）；其余字段未使用。
**`ChannelStatusInfo`**：`IsConnected`（`ChannelStatusInfo.cs:24`）为分支判据（`:704`），`ChannelNumber` 仅用于日志（`:706,718`），`State` 枚举 `Disconnected/Connecting/Connected/Faulted`（`ChannelConnectionState.cs:4-14`）。

**卡片状态字段（`OutputDataCardModel`）**

| 字段 | 类型 | 写入方 | 绑定/语义 |
|---|---|---|---|
| `EnumId` / `CanInfo` / `Description` | string | 加载（`:218-220`） | `OutputDataCardStyles.xaml:85/76/95`；`CanInfo` DIG=`0x5F0 Byte3.0`、PWM=`0x5F0 Byte0`（无 bit）；`Description` 默认 `"--"` |
| `IsRunning` | bool | 监控解析 / 断链 / 导航离开 | 边框 `CardBorderBrush` |
| `IsSelected` | bool | 点击提交（`:389`）、回滚（`:448`）、清空（`:535`） | 状态点 `StatusDotBrush` |
| `PwmDutyCycle` | int(0..100) | 点击（`:391`）、回滚（`:460,472`）、清空（`:536`） | `PwmDutyText`=`"{n}%"`，仅 `IsPwm` 可见（`…:109-111`） |
| `TestCanId` / `TestByteIdx` / `TestBitOffset` | uint/int/int | 加载（`:225-227`） | 发送目标 ID / 字节 / DIG 位 |
| `IsPwm` / `TestDataLen` / `IsCanFdFrame` | bool/int(默认 64)/bool | 加载（`:228-230`） | 控制模式 / 帧长与越界判据 / FD 标志 |

---

## 5. 文件交互格式

### 5.1 读写行为总览

| 项 | 内容 |
|---|---|
| 文件 | `output.json`（**只读**，本页从不写文件） |
| 外部路径优先级 | 仅 `{BaseDirectory}\Files\output.json`（`JsonConfigLoader.cs:155`；与 HWA JSON 生成器写出目录一致，保证「生成 → 页面读取」闭环）；**原先「上溯 ≤4 级查找裸文件名」的候选已删除** |
| 兜底 | 内嵌资源，逻辑名 `Files.output.json`（`Allinone.csproj:51-52`；VM 侧常量 `:46`）；加载器经 `EmbeddedResourceHelper.ReadResourceAsString` 读取，查 `Allinone.Files.output.json` 后回退无前缀名（`EmbeddedResourceHelper.cs:15-28`） |
| 编码 | **UTF-8（无 BOM）**：外部文件由加载器显式 `Encoding.UTF8` 读取（`JsonConfigLoader.cs:74`），内嵌资源 `StreamReader(stream, Encoding.UTF8)`（`EmbeddedResourceHelper.cs:19`）；检出 U+FFFD → `EncodingWarning`（VM 转记 Warn，**不阻断加载**） |
| 反序列化 / 大小上限 | 加载器内 `System.Text.Json`，大小写不敏感（`JsonConfigLoader.cs:29-33`），仍以 `[JsonPropertyName]` 声明名为准；无显式大小限制（全文一次性读入内存） |

### 5.2 结构字段表

**根对象 `OutputFrameConfig`（`Models/Output/OutputFrameConfig.cs:10-31`）**

| 字段 | 类型 | 必填 | 校验/语义 |
|---|---|---|---|
| `GeneratedAt` / `SourceFiles` | string / string[] | 否 | 生成时间与来源 C 文件，仅供阅读 |
| `TestFrames` | `OutputTestFrameInfo[]` | 建议 | **下发控制帧**；缺失不阻断加载，但所有卡片 `TestCanId=0`（`:200-202`）且清空报文被跳过（`:568-572`） |
| `Frames` | `OutputFrameInfo[]` | **是** | **监控帧**；空/缺失 → Warn「没有有效的监控帧配置」+ 放弃加载（`:143-148`） |
| `SignalCount` | int | 否 | 声明值，程序**不校验**一致性（实际以 `Signals.Count` 为准） |
| `Signals` | `OutputSignalConfig[]` | **是** | 空/缺失 → Warn + 放弃加载（`:136-141`） |

**`OutputTestFrameInfo`（`Models/Output/OutputTestFrameInfo.cs:8-27`）**

| 字段 | 类型 | 必填 | 语义/校验 |
|---|---|---|---|
| `TestFrameIndex` | int | **是** | 信号引用键；重复时后者覆盖前者（`:157` 索引赋值，不抛异常） |
| `CanId` | int | **是** | 十进制 → `(uint)TestCanId`；**必须 ≤ 0x1FFFFFFF**，否则点击时构造抛异常（`CanMessage.cs:44-45`） |
| `IsCanFd` / `DataLength` | bool / int | 否 | `IsCanFd` 传给 `isCanFd` 与 `bitRateSwitch`；`DataLength<=0` 兜底 64（`:207,597`），使用时再被 `>64 → 64` 收敛（`:318`） |
| `CanIdHex` / `ArrayName` | string | 否 | 仅供阅读/追溯（如 `g_u8_hwa_test_msg0`） |

**`OutputFrameInfo`（监控帧，`Models/Output/OutputFrameInfo.cs:8-27`）**：`FrameIndex`（**是**，信号引用键，**必须唯一**——`ToDictionary` `:151` 重复即抛 → 加载整体失败）；`CanId`（**是**，与 `CanMessage.Id` 匹配，`:186`）；`CanIdHex`/`IsCanFd`/`DataLength`/`ArrayName` 本页**不使用**（仅接收解析）。

**`OutputSignalConfig`（`Models/Output/OutputSignalConfig.cs:8-40`）**

| 字段 | 类型 | 必填 | 语义/校验 |
|---|---|---|---|
| `EnumId` | string | **是** | 卡片主标识（如 `SO_HALL_PWR_OUT`） |
| `IsPwm` | bool | **是** | true=按字节写占空比；false=按位置 1/清 0 |
| `TestFrameIndex` | int | **是** | 未命中 `_testFrameMap` → `TestCanId=0`、`TestDataLen=64`、`IsCanFdFrame=false`（**无告警**，`:198-208`） |
| `TestByteIdx` | int | **是** | 运行时守卫：`<0` 或 `>= dataLen` → 忽略点击 + Warn（`:319-323`） |
| `TestBitOffset` | int | **是** | DIG 必须 ∈ [0,7]，否则忽略点击 + Warn（`:324-328`）；PWM 时不校验、不参与运算（仅出现在日志 `:409`） |
| `FrameIndex` | int | **是** | 未在 `Frames` 中命中 → Warn + 跳过该信号（`:179-184`） |
| `MonitorByteIdx` | int | **是** | `DataLength > ByteIdx` 守卫（`:678`）；负值将抛 `IndexOutOfRangeException`（被 Subject 隔离） |
| `MonitorBitOffset` | int | **是** | 0..7；**无范围校验**，`>7` 移位恒 0（常灭） |
| `Description` | string | 否 | 中文描述，空串则卡片描述行为空 |

### 5.3 示例片段（截自 `Allinone/Files/output.json`）

```json
{
  "GeneratedAt": "2026-08-02 15:44:53",
  "SourceFiles": [ "Hwa_Io_Gen.c" ],
  "TestFrames": [
    { "TestFrameIndex": 0, "CanId": 1520, "CanIdHex": "0x5F0",
      "IsCanFd": true, "DataLength": 64, "ArrayName": "g_u8_hwa_test_msg0" }
  ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 1791, "CanIdHex": "0x6FF",
      "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_outputData0" }
  ],
  "SignalCount": 151,
  "Signals": [
    { "EnumId": "SO_HALL_PWR_OUT",      "IsPwm": false,
      "TestFrameIndex": 0, "TestByteIdx": 3, "TestBitOffset": 0,
      "FrameIndex": 0, "MonitorByteIdx": 0, "MonitorBitOffset": 3, "Description": "" },
    { "EnumId": "SO_CHARGE_LED_R_OUT", "IsPwm": true,
      "TestFrameIndex": 0, "TestByteIdx": 0, "TestBitOffset": 0,
      "FrameIndex": 0, "MonitorByteIdx": 0, "MonitorBitOffset": 0, "Description": "" }
  ]
}
```

现网基线：1 个测试帧（`0x5F0`，CAN FD，64 字节）+ 1 个监控帧（`0x6FF`，CAN FD，64 字节）+ 151 个信号，其中 `IsPwm=true` 共 **36** 个（PWM 段自 `output.json:1293` 起，`TestByteIdx` 从 0 递增、`TestBitOffset` 恒 0），其余为 DIG（`TestByteIdx` 自 3 起、`TestBitOffset` 0..7）。卡片按 `MonitorByteIdx/MonitorBitOffset` 升序排列，故 PWM 与 DIG 卡片在 UI 上交错分布。

### 5.4 校验规则汇总

| 编号 | 规则 | 违反后果 |
|---|---|---|
| V-OUT-01 | 合法 JSON | 外部文件 JSON 非法 → 记 `Warning` 并**回退内嵌资源**（加载继续）；外部与内嵌**都不可用** → Error「未找到可用的 output.json 配置」+ `_signalMap=null`，卡片 0 张（`:240-245,260-264`） |
| V-OUT-02/03 | `Frames` / `Signals` 非空 | Warn + 放弃加载（`:138`/`:145`） |
| V-OUT-04/05 | `Frames[].FrameIndex` 唯一；`Signals[].FrameIndex` 存在于 `Frames` | 前者 `ToDictionary` 抛异常 → `:240` 兜底、全部卡片丢失；后者 Warn + 跳过该信号 |
| V-OUT-06/07 | `TestFrameIndex` 存在于 `TestFrames`；`TestCanId ≤ 0x1FFFFFFF` | 前者静默兜底 `TestCanId=0`（无告警）→ 向 ID 0 发送；后者点击时构造异常 → Error + 零状态变更（`:382-386`） |
| V-OUT-08/09 | `TestByteIdx ∈ [0, min(TestDataLen,64))`；DIG `TestBitOffset ∈ [0,7]` | 忽略点击 + Warn（`:319-328`） |
| V-OUT-10/11 | `MonitorByteIdx < 帧长`；`MonitorBitOffset ∈ [0,7]` | 视为常灭（`:680-686`/`:678`），无告警 |
| V-OUT-12 | 编码 UTF-8 无 BOM | 内容含 U+FFFD（GBK/ANSI 中文）→ 加载器产出 `EncodingWarning` → VM 转记 Warn（文案含「不是有效的 UTF-8 编码」），**加载继续**，中文描述显示为乱码 |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-OUT-01 | `log=null` / `canManager=null` / `configLoader=null` | 构造 VM | 分别抛 `ArgumentNullException("log")`/`("canManager")`/`("configLoader")`（`:102-104`；现有用例 `OutputDataViewModelTests.cs:36-55`） |
| TC-OUT-02 | 构造完成，未导航 | 检查命令与集合 | `CardClickCommand` 非 null（`:106`）；`Cards.Count==0`；`SendAsync`/`AttachObserver` 0 次 |
| TC-OUT-03 | —— | `CardClickCommand.Execute(null)` | 不抛异常、不发送（`:287`） |
| TC-OUT-04 | `IsAvailable=true`、`GetConnectedChannel()=0`、`SendAsync→true`；DIG 卡片 `(byteIdx=3,bit=0)` | `Execute(card)` 后再 `Execute(card)` | 首次 `IsSelected==true`、报文 `Id==TestCanId`/`Direction==Tx`/`Data[3]==0x01`、其余字节 0；二次 `IsSelected==false`、`Data[3]==0x00` |
| TC-OUT-05 | 同 `TestCanId` 两张 DIG 卡片 `(3,0)`、`(3,5)` | 依次点击两张，再点击 `(3,0)` 关闭 | 第 2 帧 `Data[3]==0x21`（同帧位保持）；第 3 帧 `Data[3]==0x20`（仅清 bit0，不误伤 bit5）（`:331-335,392`） |
| TC-OUT-06 | PWM 卡片 `(byteIdx=0,isPwm=true)` | `Execute(card)` 后再 `Execute(card)` | 首次 `IsSelected==true`、`PwmDutyCycle ∈ [1,100]`、`PwmDutyText` 形如 `"37%"`、`Data[0]==PwmDutyCycle`；二次 `PwmDutyCycle==0`、`Data[0]==0x00` |
| TC-OUT-07 | `IsAvailable=false` | `Execute(card)` | `IsSelected==false`；`SendAsync` 0 次；Warn「CAN 管理器不可用」（`:292`） |
| TC-OUT-08 | `GetConnectedChannel()` 返回 `-1` | `Execute(card)` | `IsSelected==false`；`SendAsync` 0 次；Warn「无已连接通道」（`:310`） |
| TC-OUT-09 | `GetConnectedChannel()` 抛 `InvalidOperationException` | `Execute(card)` | **不抛出**；`IsSelected==false`；`SendAsync` 0 次（现有用例 `OutputDataViewModelTests.cs:168-184`） |
| TC-OUT-10 | 卡片 `TestByteIdx=-1`（另测 `=64` 且 `TestDataLen=64`） | `Execute(card)` | 忽略点击、零状态变更、零发送；Warn 含「越界」（`:319-323`；现有用例 `OutputDataViewModelTests.cs:83-94`） |
| TC-OUT-11 | DIG 卡片 `TestBitOffset=8`（另测 `-1`） | `Execute(card)` | 忽略点击、零发送；Warn 含「DIG 仅支持 0..7」（现有用例 `OutputDataViewModelTests.cs:97-108`） |
| TC-OUT-12 | **PWM** 卡片 `TestBitOffset=8` | `Execute(card)` | **正常发送**（`:324` 条件含 `!card.IsPwm`）；`Data[byteIdx]` 为占空比 |
| TC-OUT-13 | 卡片 `TestCanId=0xFFFFFFFF`（超 29 位） | `Execute(card)` | `IsSelected==false`、`PwmDutyCycle==0`、`SendAsync` 0 次（现有用例 `OutputDataViewModelTests.cs:111-124`） |
| TC-OUT-14 | 卡片 `TestDataLen=0`、`TestByteIdx=63` | `Execute(card)` | 兜底 `dataLen=64` → 允许发送；报文 `Data.Length==64`（`:317`） |
| TC-OUT-15 | 卡片 `TestDataLen=100`、`TestByteIdx=70` | `Execute(card)` | `dataLen` 收敛 64 → `TestByteIdx>=64` → 忽略点击 + Warn（`:318-323`） |
| TC-OUT-16 | `GetConnectedChannel()` 返回 32（非法通道） | `Execute(card)` | `CanMessage` 构造抛 `ArgumentOutOfRangeException` → Error + 零副作用（`CanMessage.cs:40-41`、`:382-386`） |
| TC-OUT-17 | `SendAsync` 返回 `false` / 抛异常（DIG） | `Execute(card)`，泵送 Dispatcher | `IsSelected` 回滚 `false`；缓存对应位被清（`:463`）；分别 Warn「测试帧发送失败」/ Error「测试帧发送异常」（`:414-424`）；异常不逃逸 |
| TC-OUT-18 | 首次 `SendAsync` 挂起、第二次成功；PWM 卡片 | 连点两次 → 放行首次并令其返回 false | 最终 `IsSelected==false` 且 `PwmDutyCycle==0`；日志出现 Debug「忽略过期操作的回滚（代际 …）」（现有用例 `OutputDataViewModelTests.cs:127-166`、`:433`） |
| TC-OUT-19 | 首次挂起后调用 `OnNavigatedTo` 触发清空，再放行首次失败 | —— | 回滚**仍执行**（`_cardGeneration` 已 Clear → `TryGetValue` 失败 → 走 `RollbackCardState`，`:431`），但缓存已清，仅 `IsSelected` 被置反——按此实测行为断言 |
| TC-OUT-20 | 配置含 1 测试帧、`IsAvailable=true`、`channel=0`；已有卡片 `IsSelected=true,PwmDutyCycle=50` | `OnNavigatedTo` 并等待 | 全部 `IsSelected==false`/`PwmDutyCycle==0`；每个 `TestCanId` 各收到 1 帧全 0 Tx 报文；Info「已清空…」+「清空输出帧发送成功」（`:542,614`） |
| TC-OUT-21 | `GetConnectedChannel()=-1` 或 `IsAvailable=false` | `OnNavigatedTo` | UI 仍复位；`SendAsync` 0 次；Warn「跳过清空报文发送」（`:545`/`:562`） |
| TC-OUT-22 | 配置无 `TestFrames` | `OnNavigatedTo` | 卡片正常生成（`TestCanId==0`）；`SendAsync` 0 次；Warn「无测试帧配置…」（`:568`） |
| TC-OUT-23 | 多测试帧，其中一帧 `SendAsync` 抛异常 | `OnNavigatedTo` | 其余测试帧仍被发送（逐帧独立 try-catch，`:600-621`）；Error「清空输出帧异常」 |
| TC-OUT-24 | 已注册观察者，监控信号 `(MonitorByteIdx=0,BitOffset=3)` | 以 `Rx, Id=0x6FF, Data[0]=0x08` 触发回调并泵送；随后 `Data[0]=0x00`；再发 `Direction=Tx` 帧与未配置 `Id` | `IsRunning` 依次 `true`→`false`，`CardBorderBrush` 绿↔浅灰，`IsSelected` **始终不变**；Tx 帧与未配置 ID 无任何影响（`:665,669`） |
| TC-OUT-25 | 监控信号 `MonitorByteIdx=63`，收到 8 字节 Rx 帧 | 触发回调 | 该卡片 `IsRunning==false`，不抛异常（`:680-686`） |
| TC-OUT-26 | 有效配置、`IsAvailable=true`（另测 `IsAvailable=false` 或 `_signalMap` 空） | `OnNavigatedTo` 并等待 | 前者 `AttachObserver` 恰好 1 次、`ObserverId` 以 `OutputDataViewModel_` 开头（`:506`）；后者 0 次（`:500-501`） |
| TC-OUT-27 | 已注册观察者、`IsSelected=true` | `OnNavigatedFrom`，随后 `Destroy()` | `DetachObserver` 累计 1 次（幂等，`:725`）；`IsRunning` 全灭；`IsSelected` 与缓存**保持**；**不发送清空帧**（`:633-645`） |
| TC-OUT-28 | 卡片 `IsRunning=true,IsSelected=true`；`GetConnectedChannel()` 抛异常 | 触发 `OnChannelStatusChanged(Disconnected)` 后再 `(Connected)` | 断开：全部 `IsRunning==false`、`IsSelected` **保持 true**（`:707-713`）；连接：异常从回调抛出（`:715`），经 Subject 隔离记 Error，进程不崩溃 |
| TC-OUT-29 | `DetachObserver` 抛异常 | `OnNavigatedFrom` | 不外抛；Error「注销 CAN 观察者失败」；`_canObserver` 未置空 → `Destroy` 会再次尝试（`:734-737`） |
| TC-OUT-30 | 大配置（10000 信号）、`GetConnectedChannel()=-1` | 同一 Dispatcher 动作内先 `OnNavigatedTo` 再 `OnNavigatedFrom`，等待加载完成；随后再次 `OnNavigatedTo` | 第一次 `AttachObserver` 0 次且 `ClearAllOutputs` 未执行（`:492` 会话失效即返回）；再次进入 `AttachObserver` 恰好 1 次、`Cards.Count` **保持等于有效信号数（不累积）**且 `CardIndex` 与 `Cards` 索引对齐（加载开头重置 `:119-125`）——现有用例 `DataPageActivationTests.cs:205-239` |
| TC-OUT-31 | 生命周期契约 | 读 `KeepAlive`、`IsNavigationTarget(ctx)` | `false`（`:628`）与 `true`（`:625`） |
| TC-OUT-32 | 报文元数据 | 连续两次点击；CAN FD 配置 `IsCanFd=true` | `TimestampUs` 单调递增且为微秒量级（`:65-72`）；报文 `IsCanFd==true` 且 `BitRateSwitch==true`（`:379-380`、`CanMessage.cs:54`） |
| TC-OUT-33 | UI 冒烟 | 加载 `OutputDataView` 并鼠标左键点击卡片；分别绑定 `IsPwm=true/false` | 命令被调用且 `CommandParameter` 为该卡片模型（`OutputDataCardStyles.xaml:54-59`）；`Cursor` 为 Hand；占空比 `TextBlock` 分别 `Visible`/`Collapsed`（`OutputDataCardStyles.xaml:109-111`） |

### 6.2 边界与异常场景

| 场景 | 构造方式 | 期望行为 | 依据 |
|---|---|---|---|
| 负 `TestByteIdx` / DIG `TestBitOffset ≥ 8` 或 `< 0` | `byteIdx=-1`；`bitOffset=8`/`-1` | 忽略点击、零状态变更、零发送（否则 `~(1<<8)` 清整字节误伤同字节信号） | `:319-328`；`OutputDataViewModelTests.cs:83-108` |
| 报文构造失败 | `TestCanId` 超 29 位、`channel` 非法 | UI/PWM/缓存/代际全不变，零发送 | `:382-386`；`OutputDataViewModelTests.cs:111-124` |
| 连点竞态 | 首次挂起后返回 false，第二次成功 | 旧回滚被丢弃，最终态 = 最后一次操作 | `:394-396,431-439`；`OutputDataViewModelTests.cs:127-166` |
| `GetConnectedChannel` 竞态 | Mock 抛 `InvalidOperationException` | 点击/清空路径降级 Warn 不弹窗；状态回调路径异常由 Subject 隔离（处理不一致，属可观测差异） | `:300-309,551-561,715` |
| 清空期间配置重载 | 迭代 `_testFrameMap` 时重新加载 | 已快照，无 `InvalidOperationException` | `:581-590` |
| 同帧多卡片互扰 | 同 `TestCanId` 不同 bit 交替点击 | 位状态累加保持，互不覆盖 | `:331-335,392` |
| PWM 回滚随机性 / 缓存长度不匹配 | PWM 由 OFF→ON 失败回滚；同 ID 先 `TestDataLen=8` 再 `=64` | 前者回滚为 ON 时**重新生成**随机占空比（可能异于原值）；后者缓存被丢弃重建，先前位状态丢失 | `:468-473`、`:331-335` |
| 无信号 / 无监控帧 | `Signals=[]` 或 `Frames=[]` | 空页面 + Warn + 不注册观察者 | `:136-148,500-501` |
| `FrameIndex` 重复（监控帧） | 两项同 `FrameIndex` | 加载整体失败（Error），0 张卡片 | `:151,240-245` |
| `TestFrameIndex` 重复 / 悬空 | 重复键 / 引用不存在测试帧 | 后者覆盖前者不抛异常；悬空静默兜底 `TestCanId=0`（无告警）→ 向 ID 0 发送 | `:157,198-208` |
| 监控帧长不足 / `MonitorByteIdx` 为负 | 8 字节帧 + `ByteIdx=63` / `ByteIdx=-1` | 前者视为熄灭；后者抛 `IndexOutOfRangeException` 被 Subject 隔离记 Error | `:678-686`、`CanMessageSubject.cs:189` |
| 导航竞态（进入→离开）/ 重复进入同实例 | 大配置 + 同动作 To/From；连续两次 `OnNavigatedTo` | 前者不清空输出（`:492` 会话失效即返回，`:497` 未执行）、不注册观察者；后者观察者仍只注册 1 次、卡片**不累加**（加载开头重置 `:119-125`）、`CardIndex` 与 `Cards` 索引对齐（`:174`） | `:119-125,174,492,497,500` |
| 无 `Application.Current` / 派发队列饱和 | 纯单测无 WPF Application；高频监控帧 >4096 待派发 | 前者 `TryBeginInvoke` 返回 false 并静默丢弃不抛异常；后者丢弃新帧 + Warn，UI 不冻结 | `:444,690`、`CanMessageSubject.cs:156-161` |
| `AttachObserver` 抛异常 / Subject 已释放 | Mock 抛出 / `Dispose` 后 `Attach` | `_canObserver=null`，页面仍可点击发送 | `:516-520`、`CanMessageSubject.cs:88-92` |

### 6.3 可测性说明

**Mock 注入点**：`ILogService`（`MockBehavior.Loose`，`Verify` Warn/Error 文案定位守卫分支）；`ICanServiceManager` —— `SetupGet(IsAvailable)`、`Setup(GetConnectedChannel())`（可 `Throws` 模拟竞态）、`Setup(SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))` 返回 true/false/挂起 `TaskCompletionSource`/抛异常、`Setup(AttachObserver(...)).Callback(...)` 捕获观察者以驱动解析路径（参照 `OutputDataViewModelTests.cs:57-65`、`DataPageActivationTests.cs:132-140`）；`IJsonConfigLoader` 用 `new JsonConfigLoader()`（默认外部目录 + 内嵌资源），或注入替身 `new JsonConfigLoader(内嵌读取委托, 外部目录)` 精确构造「外部命中 / 外部 JSON 非法回退内嵌 + Warn / 双源不可用 → Error / 非 UTF-8 乱码 → Warn」四类场景（DI 注册 `App.xaml.cs:322`）。

**卡片可直接构造（本页最强可测性优势）**：`OutputDataCardModel` 的测试帧字段均为公开 `set`（`OutputDataCardModel.cs:35-40`），点击逻辑**无需加载 `output.json`** 即可测试——`new OutputDataCardModel{…}` 后直接 `CardClickCommand.Execute(card)`（现有用例 `OutputDataViewModelTests.cs:67-80` 的 `CreateCard` 即此模式）。**报文断言方式**：在 `SendAsync` 的 `Callback<CanMessage, CancellationToken>` 中捕获报文，断言 `Id/Direction/IsCanFd/BitRateSwitch/Data` 具体字节。

**测试基础设施**：`[Collection("WpfDispatcher")]` 提供 UI 线程与 Dispatcher 泵（`OutputDataViewModelTests.cs:25`）——回滚经 `UiDispatcher.TryBeginInvoke`，断言前必须泵送或轮询；连点竞态用 `TaskCompletionSource(RunContinuationsAsynchronously)` 挂起首次发送 + `Interlocked` 计数放行（`OutputDataViewModelTests.cs:129-141`）；异步完成用带超时轮询而非固定 `Delay`（`DataPageActivationTests.cs:120-129`）；配置驱动测试经 `new JsonConfigLoader()`（默认外部目录 `{AppDomain.BaseDirectory}\Files`）读取，需在该目录落盘 `input.json`/`analog.json`/`output.json`（`DataPageActivationTests.cs:32-98` 的 `DataPageConfigFixture`）；加载器亦可注入替身（`JsonConfigLoader(Func<string,string?>, string)`）隔离文件系统，并行测试仍靠 Collection 串行化避免共享配置文件互相污染。

**限制与建议**
1. `OnNavigatedTo` 为 `async void`，无法 `await`，只能以「`Cards.Count` / `AttachObserver` 计数 / `SendAsync` 计数」+ 超时轮询收敛；`ClearAllOutputs` 亦无返回值与完成事件（fire-and-forget，`:574`），验证须轮询 `SendAsync` 次数达到 `TestFrames` 数量。
2. `_testFrameDataMap`、`_cardGeneration`、`_signalMap` 私有且无诊断出口，只能通过「后续报文的 `Data` 内容」间接验证同帧位保持与代际语义。
3. PWM 占空比来自不可注入的 `Random.Shared`（`:345,468`），断言只能用区间 `[1,100]` 与「非 0 / 为 0」，不能断言具体值，也不能断言回滚后等于回滚前的值。
4. 卡片颜色断言需比较 `SolidColorBrush.Color`：`StatusDotBrush`/`CardBorderBrush` 每次 get 均新建实例（`OutputDataCardModel.cs:115-122`）。
5. UI 自动化（FlaUI 等）可覆盖点击变色、PWM 文本可见性与百分比格式、边框随监控帧变化、虚拟化滚动；但**必须在 CAN 可用且有已连接通道时**才能触发发送路径（`IsAvailable`/`GetConnectedChannel` 由服务层决定，UI 层无法旁路）。