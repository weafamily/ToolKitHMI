# UdsToolView 规格文档（UDS 诊断工具页）

> 代码基线：`Allinone/Views/UdsToolView.xaml`（1005 行）、`Allinone/ViewModels/UdsToolViewModel.cs`（2733 行）、`Allinone/Services/Uds/**`
> 既有测试：`Allinone.Tests/ViewModels/UdsToolViewModelTests.cs`（2772 行）
> 文档编码：UTF-8 无 BOM；引用格式 `文件:行号`

---

## 1. 需求规格

### 1.1 视图职责

**一句话**：在已连接的 CAN 通道上提供 UDS 诊断的全流程操作台——选择寻址/服务/子功能/DID/负载后单发或批量执行诊断请求、执行 `$Cmd` 命令序列、维持 TesterPresent 在线、加载/导出 JSON 配置，并把协议栈发布的请求-响应事件实时呈现为可筛查的诊断日志。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 触发 | 代码入口 |
|---|---|---|---|
| UC-01 | CAN 连接后协议栈自动打开 | CAN 通道连接成功（观察者回调 → `RefreshCanStatus`） | `UdsToolViewModel.cs:271` `AsyncOnCanConnectionChanged` → `:322` `AsyncTryOpenUdsStack` |
| UC-02 | 手动发送单条诊断服务 | 点击「开始诊断」 | `UdsToolViewModel.cs:1670` `AsyncSendUdsRequest` → `:1716` `AsyncSendUdsRequestCore` |
| UC-03 | 批量遍历 DID 预设执行 | 点击「批量执行」，执行中再次点击即停止 | `UdsToolViewModel.cs:131`（命令）→ `:2049` `AsyncBatchSendDids` |
| UC-04 | 执行 `$Cmd` 命令序列 | 选中 `$Cmd` 下拉项后点击「命令执行」 | `UdsToolViewModel.cs:1859` `AsyncExecuteCmdCommand` |
| UC-05 | TesterPresent（诊断在线）开关 | 协议栈成功打开且 UDS 页面处于激活态时自动勾选（勾选即发首帧 0x3E 80，之后按 3s 周期）；页面失活期间自动开栈则暂缓，进入页面（OnNavigatedTo）后补勾；离开页面不停止已开启的 TesterPresent；CAN 断开自动取消；用户手动勾选/取消「诊断在线」CheckBox | `UdsToolView.xaml:429` → `UdsToolViewModel.cs:869` setter → `:1831` `AsyncHandleTesterPresentChange`；栈打开自动勾选入口 `:390`（`AsyncTryOpenUdsStack`），断开自动取消 `:314` |
| UC-06 | 加载 JSON 配置恢复 UI 状态（含 CanId 门禁） | 点击「加载配置」→ 文件对话框 | `UdsToolViewModel.cs:2247` `AsyncLoadConfiguration` → `UdsConfigService.cs:107` CanId 门禁 |
| UC-07 | 导出配置（导出源随「寻址配置」选中项：选中预设的关联嵌入式配置可用则导出该出厂配置，否则标准模板） | 点击「导出配置」→ 保存对话框 | `UdsToolViewModel.cs:2543` `AsyncExportConfig` → `:2575` `AsyncExportConfigCore` → `UdsConfigService.cs:202` `AsyncExportConfig` |
| UC-08 | 诊断日志查看（只读卡片列表；行详情已移除） | 选中日志行仅更新选中态，无详情联动 | `UdsToolViewModel.cs:1103` `SelectedLogEntry` |
| UC-09 | 写 DID 后自动回读 | 勾选「$2E BackRead」，执行 0x2E 成功 | `UdsToolViewModel.cs:1846`（0x2E 成功后延时 100ms 补发 0x22） |
| UC-10 | 清空诊断日志 | 日志列表右键菜单「清空日志」 | `UdsToolViewModel.cs:129` `ClearLogCommand` |
| UC-11 | 切换寻址配置热更新协议栈地址 + 单向联动安全算法 | 「寻址配置」下拉切换 | `UdsToolViewModel.cs:680` setter（`:698` LinkedOemType 联动算法、`:731` 嵌入式配置联动加载）→ `:724` `UpdateStackAddressesIfOpen` |
| UC-12 | 出厂默认/切换预设时加载嵌入式配置 | 首次导航进入页面；「寻址配置」下拉切换至含 `embeddedConfig` 关联的预设 | `UdsToolViewModel.cs:2453`（OnNavigatedTo 出厂默认，`_defaultConfigLoaded` 幂等）→ `:2144` `AsyncLoadPresetEmbeddedConfig` → `UdsConfigService.cs:125` `AsyncLoadEmbeddedConfig`（含 CanId 门禁） |

### 1.3 功能清单

| 分类 | 功能 | 绑定/实现 | 说明 |
|---|---|---|---|
| 状态展示 | 本地会话 / 安全等级 | `UdsToolView.xaml:515-525` ← `SessionInfo` | 由 `SessionChanged` 事件整体替换快照；0x10 正响应即使目标会话与当前相同也会重置安全等级（ECU 行为），测试端同步显示「未解锁」（`UdsProtocolStack.cs` Phase 5.1，`UdsIso14229SessionSecurityTests` SES-05） |
| 状态展示 | CAN 驱动状态 | `xaml:420` ← `CanStatusDisplay` | 未连接显示「未连接」，连接显示 `驱动-通道` |
| 选择项 | 寻址配置（TX/RX/FN，左栏「UDS 诊断配置」面板） | `xaml:1011` ← `CanIdSets`/`SelectedCanIdSet` | 初始项来自内嵌 JSON 资源 `Files.Uds_BuiltinCanIdPresets.json`（`VM:98`，经 `IUdsCanIdConfigProvider` 读取，每项 `{"name":"...","requestCanId":...,"responseCanId":...,"functionCanId":...,"embeddedConfig":"..."}`）；name 约定为 OemType 同名字符串，切换预设时单向联动选中同名安全算法（`VM:698`，非 OemType 名字不联动）；`embeddedConfig` 关联嵌入式 JSON 资源（csproj `EmbeddedResource` 的 `LogicalName`），切换预设时联动加载对应整套配置（见 UC-12），留空表示无关联；配置节缺失/空/全部非法时返回**空集合**（真实加载，无硬编码兜底，`VM:126` 构造期空预设不赋值）：`SelectedCanIdSet` 保持 null——不执行算法联动、不加载嵌入式出厂配置，CanId 门禁同样拒绝外部配置加载（运维需修正内嵌资源后重新发布恢复） |
| 选择项 | 安全算法（左栏「UDS 诊断配置」面板） | `xaml:1026` ← `SecurityAlgorithmOptions` | 选项集合由 `Enum.GetValues<OemType>()` 直接驱动（按枚举声明顺序，新增枚举成员自动出现，需同步在 SecurityAlgorithmFactory 注册算法实现）：AVATR/Supplier/B70KSVDC/B70KSVIU，默认 B70KSVIU（`VM:874`；切换寻址预设时经 LinkedOemType 联动覆盖，见 UC-11） |
| 选择项 | 诊断服务（SID） | `xaml:648` ← `ServiceDescriptors` | 目录来自内嵌 JSON 资源 `Files.Uds_BuiltinStandardServices.json`（`VM:106-114`，经 `IUdsStandardServiceConfigProvider` 读取，每项 `{"sid":"0x10","displayName":"诊断会话控制"}`，显示层统一拼接为 `0x{SID} - {名称}`）；0x3E 诊断在线为独立开关，不在目录；默认选中第一项 0x10 诊断会话控制（`VM:130`）；**JSON 配置不承载服务配置**（`Services` 段已删除，旧文件中的该段被反序列化忽略——服务目录与状态仅由内嵌资源/服务默认链提供）；配置节缺失/空/全部非法时返回**空集合**（真实加载，无硬编码兜底）：服务下拉无可选项、`SelectedService` 保持 null（发送命令 CanExecute 已有 null 防护，运维需修正内嵌资源后重新发布恢复） |
| 选择项 | 子功能 | `xaml:663` ← `SubFunctionOptions` | 按 SID 动态填充（`VM:1475`），0x27 仅暴露 RequestSeed 奇数等级（`VM:1499`） |
| 选择项 | DID 标识符（含自定义输入） | `xaml:678` ← `DidPresetOptions`/`CustomDid` | 回车提交自定义 DID（`VM:1587` `CommitCustomDid`） |
| 选择项 | `$Cmd` 命令序列 | `xaml:642` ← `CmdCommandOptions` | 来自配置 `CmdPresets`（`VM:1982`） |
| 输入 | 请求前缀（只读）+ 状态掩码多选（0x19 01/02，紧随「DID 标识符」下拉之后）+ 净荷 | `xaml` 前缀/净荷三级 Grid；状态掩码独立 StackPanel | 前缀由 `BuildUdsRequestPrefix` 生成；**0x19 子功能 0x01/0x02 在 DID 标识符下拉之后显示「状态掩码（多选）」**（`ToggleButton + Popup` + 8 个 `CheckBox` 绑定 `StatusMaskOptions`，**默认一个也不勾选 = 0x00**），触发按钮复用 `MaterialMultiSelectComboBoxToggleStyle`（与 `MaterialComboBoxStyle` 同底色/强调线/圆角/箭头/悬停态）；勾选结果合成 1 字节掩码写入 `DataPayload`（唯一发送来源，手输框禁用）；其余服务/子功能隐藏该下拉；净荷受 `HexByteInputBehavior MaxBytes=256` 约束；**展开/收起由 `TogglePopupBehavior`（`Behaviors/TogglePopupBehavior.cs`）统一裁决**：Popup 使用 `StaysOpen="True"`，浮层展开期间监听窗口级 `PreviewMouseDown`——点触发按钮取反、点浮层内容保持不变（支持连续多选）、点其它区域收起；从而避免 `StaysOpen=False` 自动关闭与 `ToggleButton` 反转叠加造成“选中复选框后再点下拉仍展开”；视图仍是纯 XAML 绑定，无 code-behind |
| 命令 | 加载配置 / 导出配置（左栏「UDS 诊断配置」面板底部）；开始诊断 / 批量执行(停止) / 命令执行（中栏「UDS 诊断服务」面板底部单行 3 列，自左至右为 命令执行 / 批量执行 / 开始诊断）；清空日志（右栏日志列表右键菜单） | `xaml:978-998`（加载/导出）、`xaml:533-575`（发送/批量/命令执行）、`xaml:767-773`（日志右键菜单） | 加载/导出配置停靠左栏底部并排（2 列，`Margin="14,0,14,10"`，按钮 `Height="34"` + `Padding="16,0"` 与中栏圆形按钮等高；两按钮间距 8px——导出配置 `Margin="8,0,0,0"`，与中栏按钮/圆形按钮间距一致）；中栏单行 3 列（`Margin="14,0,14,10"`，与左栏按钮及右栏进度条统一左右 14 / 底 10 内边距，三栏底边对齐）：列0=命令执行、列2=开始诊断（等宽描边按钮，`Height="34"` 与圆形按钮等高、`Padding="16,0"`，均贴底），列1=`Auto` 宽度的批量执行按钮——正圆形（34×34，`UdsBatchCircularButtonStyle`，`Margin="8,0,8,0"`，同样贴底、行高与其一致）：默认浅蓝 600 填充 + 白色 ▶，执行中红底 + ■（无悬停文本提示），悬停/按下用半透明黑叠层加深；「清空日志」改为日志 ListBox 右键菜单项（`ContextMenu` 经 `PlacementTarget.DataContext` 绑定 `ClearLogCommand`），同菜单另有「保存日志」预留项（禁用 + `ToolTipService.ShowOnDisabled` 提示「功能开发中」，后续接入导出逻辑）；菜单样式 `UdsLogContextMenuStyle`（白底圆角 6px + 1px 边框 + 投影浮层）、项模板 `UdsLogContextMenuItemTemplate`（图标取自 `Tag` 的 Segoe MDL2 字形）配 `UdsLogContextMenuItemStyle`（清空：悬停 `#FFEBEE` 红底红字）/ `UdsLogContextMenuSaveItemStyle`（保存：悬停 `#E3F2FD` 蓝底蓝字），禁用均为灰字——`xaml:315-405`。Outlined 描边样式（参考 HwaCodeGenerationView 帧ID校验按钮：透明底 + 1px 描边 + 圆角，悬停/按下浅色填充经派生样式 Style.Triggers 覆写），保留原配色——描边/文字用原色（Blue 700/Teal 600/Indigo 600/Cyan 700）+ 对应 50/100 色阶悬停/按下填充；禁用淡入淡出统一由 `UdsSmallButtonStyle` 基模板（`IsEnabled=False` 触发器 Enter/Exit Storyboard，Setter 兜底初始禁用视觉 + `RemoveStoryboard` 防快速开关动画叠加，`xaml:173-200`）。三执行按钮互斥禁用采用 180ms 淡入淡出过渡 |
| 开关 | 诊断在线 / $2E BackRead / UDS 诊断配置 | `xaml:429`/`:438`/`:447` | 三个 CheckBox（TwoWay）；「诊断在线」在页面激活时随协议栈打开自动勾选（勾选后立即发送首帧 0x3E 80，随后按 3s 周期）、页面失活期间暂缓到进入页面后补勾、CAN 断开自动取消（见 UC-05）；「UDS 诊断配置」控制左栏配置面板显隐（默认勾选/展开） |
| 进度 | 批量进度条（进度条居中；Failed/Success/进度计数在其下方居中并底部贴齐）（右栏日志列表底部） | `xaml:801-826` | 绑定 `BatchProgressValue`/`Maximum`/`BatchFailedCount`/`BatchSucceededCount`/`BatchTotalCount`；无背景、无分隔线、无圆角（与中栏底部按钮同底色），停靠底部 `Margin="14,0,14,4"`：进度条在上、提示文字在下（间距 5px，提示行固定 `Height="13"`、水平居中），进度条中线恒为距底 27（= 按钮 34/2 + 底 10），与按钮高度中线对齐；左右 14 与左/中栏按钮对齐；计数文案为英文 Failed（红）/Success（绿），进度灰；进度条 10px 胶囊，轨道 `#BBDEFB` 描边 + `#42A5F5→#1976D2` 渐变填充（`Styles/ProgressBarStyles.xaml`） |
| 日志 | ListBox 卡片行（首行左侧=时间、右侧=卡片序号 `#n`（从 1 递增，清空日志后重新计数）；服务描述行；请求行=逐帧报文（每帧独立一行、左对齐，自带 CAN ID + 帧长 + 帧数据；多帧请求时 ECU 回应的 RX 流控帧 `30 xx` 按总线真实顺序夹在请求帧之间，按接收侧配色（肯定响应绿/否定响应橙），测试端发送的 TX 流控帧仍在响应列）；响应行=逐帧报文（每帧独立一行、左对齐，自带自身 CAN ID + 帧长 + 帧数据；含 0x78 中间响应段与最终响应段，接收首帧/连续帧/流控帧均带 ID 与长度，按真实时间顺序）；右列=响应解析/NRC 描述（0x19 肯定响应逐条列出全部 DTC：`--->DTC Number:n`、每条 `$XXXXXX SS ### 描述 ###`——描述查 `DtcDescriptionCatalog`（配置 `DtcDescriptions` 节），未收录回退「未定义的故障码」，仅 0x02/0x0A（DTCAndStatusRecord 列表）统计；0x01 只解析 `--->Status Availability Mask:0xNN` 与 `--->DTC Number:n`；0x04/0x06 为快照/扩展数据记录，不按 DTC 列表计数；右列随内容自然展开，无内部滚动条） | `xaml:856-1053`（`ItemTemplate` `:893-1052`） | 行虚拟化 + Recycling + `VirtualizingPanel.ScrollUnit="Pixel"`（注意：这些附加属性须写在 ListBox 上——面板从宿主 ItemsControl 读取，写进 ItemsPanel 反而无效） + `ListBoxAutoScrollBehavior`（`xaml:891-893`）：**只在新增日志/卡片长高时跟随**——触发信号：集合 `Add/Reset`、`ScrollViewer` 的 extent 增长（Pending→终态原地补全长高，不产生集合变更）；`LayoutUpdated` 仅在存在待跟随内容时补触发，**不再按“距底 >1px”无条件滚动**（否则手动拖条时虚拟化估高替换、滚动条视觉状态刷新等布局噪声会把用户拉回底部）；手动滚动（滚轮/键盘导航/拖条）记录时间戳，其后 600ms 内的 extent 变化视为估高噪声、不标记跟随，故拖动松手不会弹回底部；新日志不受该抑制（停在中上位置时新日志到达仍会拉到底部）；落点用 `ScrollToEnd()` 并循环“布局→滚动”（最多 8 轮、距底 ≤1px 即停）收敛到真实末尾，替代 `ScrollIntoView` 的“顶对齐”语义与估高偏差；100ms 尾沿节流合并批量通知，日志风暴下至多每窗口一次滚动；序号由 `UdsLogEntry.Sequence`（`AddDiagnosticLog` 入列前赋值）驱动，列表裁剪/容器回收不影响序号；每行高度随内容自适应（Auto），长报文完整展开不截断；响应报文逐帧着色（`ResponseFrameRows` + ItemsControl）：接收帧按响应状态着色（肯定 `UdsGreen`、否定 `#E65100`），0x78 中间响应段（`IsResponsePending`）使用中性蓝灰 `#546E7A`，发送方向流控帧（TX `30 xx`）使用请求侧棕色 `#6D4C41`，与请求行一致；右列描述肯定响应 `#333333`、否定响应同报文长度的橙色 `#E65100` |
| 服务描述 | 标题行服务名 + 子功能 | `UdsLogEntry.ServiceDescription` ← `UdsServiceRegistry` | 形如 `< Diagnostic Session Control ---> 扩展会话 >`；未登记 SID 回退 `0x{SID:X2}`（见 4.3 字段表） |

### 1.4 非功能需求

| 项 | 要求 | 依据 |
|---|---|---|
| 日志内存有界 | 诊断日志上限 2000 条，超限批量裁剪最旧条目 | `VM:850` `MaxDiagnosticLogEntries`、`:858` `AddDiagnosticLog` |
| UI 不冻结 | 所有硬件/IO 操作 `async Task`；事件回调经 `UiDispatcher.TryBeginInvoke` 封送 | `VM:176`、`:183`、`:194`、`:404` |
| 互斥性 | 手动发送 / 批量 / 命令序列三者互斥（`_sendLock`，非阻塞 `WaitAsync(0)`）；加载与导出互斥（`_configLock`，阻塞等待） | `VM:1646`/`:1649`、`:1672`、`:1861`、`:2056` |
| 可取消性 | 页面级令牌贯穿所有请求；导航离开/销毁/CAN 断开即取消；作用域作废后 `Token` 恒返回「已取消」令牌（不抛异常、不需判空） | `VM:1732` `_requestScope`、`:1735` `RequestToken`、`Globals/PageRequestScope.cs` |
| 批量节流 | 每条 DID 之间延时 50ms，避免总线拥塞 | `VM:2184` |
| 持久化 | `KeepAlive = true`（运行时持续任务页） | `VM:2539` |
| 异常隔离 | 命令体异常经 `AsyncCommandGuard` 单一入口兜底（`OnCommandFailure` 记日志；`ObjectDisposedException` 视为释放竞态降级 Debug），不逃逸到 UI 线程；命令体内的业务错误仍按各自 catch 转日志条目；订阅者异常隔离在协议栈侧 | `VM:143`（命令注册）、`:208`（兜底）、`Globals/AsyncCommandGuard.cs`、`UdsProtocolStack.cs:883`/`:907`/`:1123` |
| 日志开关 | Debug/Info/Warn 走 `[Conditional("ENABLE_LOG_UDSTOOL")]`；Error 始终记录 | `VM:43-50` |

---

## 2. 设计

### 2.1 MVVM 结构

```
UdsToolView.xaml (纯声明式，code-behind 仅 InitializeComponent — UdsToolView.xaml.cs:9)
  prism:ViewModelLocator.AutoWireViewModel="True"  (xaml:11)
        │  绑定/命令/行为（HexByteInputBehavior、TextBoxCaretBindingBehavior、ListBoxAutoScrollBehavior、GridSplitterResetBehavior）
        ▼
UdsToolViewModel : BindableBase, INavigationAware, IDestructible,
                   ICanMessageObserver, IRegionMemberLifetime      (VM:35)
        │  接口依赖（构造注入，全部非空校验 VM:73-77）
        ▼
ILogService / ICanServiceManager / IUdsProtocolStack / IUdsConfigService / UdsErrorPresenterRegistry
        ▼
UdsProtocolStack → UdsTransportLayer → ICanControllerAdapter → CanServiceManager → 硬件 P/Invoke
```

- View 不引用任何 Service，全部经 ViewModel 绑定（符合 Engineering §1.1）。
- 导航注册：`App.xaml.cs:432` `RegisterForNavigation<UdsToolView, UdsToolViewModel>()`。

### 2.2 状态管理

| 状态 | 类型 | 语义 | 位置 |
|---|---|---|---|
| `IsUdsStackOpen` | 可观察镜像（private set） | `_udsStack.IsOpen` 是非通知属性，直接被 `CanExecute` 读取会造成「AsyncOpen 成功后按钮状态陈旧」，故用镜像属性 + `ObservesProperty` 声明式刷新 | `VM:254`；同步点 `:283`/`:303`/`:325`/`:347` |
| `IsSending` | 单发/命令序列在途 | setter 内显式 `RaiseCanExecuteChanged` | `VM:1180` |
| `IsBatchSending` | 批量在途 | 变更时同时刷新 `BatchSendButtonText`、批量与发送命令 | `VM:1197` |
| `IsCanConnected` | CAN 连接 | setter 触发 `AsyncOnCanConnectionChanged`（fire-and-forget） | `VM:237` |
| `IsTesterPresentRunning` | TP 开关（TwoWay） | 失败时回退到协议栈真实状态 | `VM:838`、`:2032` `RollbackTesterPresentState` |
| `SessionInfo` | 会话快照 | 不可变快照整体替换，避免逐属性通知 | `VM:1141`、`UdsSessionInfo.cs:26` |

命令使能谓词（`InitializeCommands`，`VM:117`）：

| 命令 | CanExecute | ObservesProperty |
|---|---|---|
| `SendUdsCommand` | `!IsSending && !IsBatchSending && IsCanConnected && SelectedService != null && IsUdsStackOpen` | IsSending / IsBatchSending / IsCanConnected / IsUdsStackOpen / SelectedService（`VM:121-126`） |
| `BatchSendDidsCommand` | `!IsSending && IsCanConnected && SelectedService.NeedsDataIdentifier && DidPresetOptions.Count > 0 && IsUdsStackOpen`（**不含 `!IsBatchSending`**，批量中仍可点击=停止） | 同上五项（`VM:142-149`） |
| `ExecuteCmdCommand` | `!IsSending && !IsBatchSending && IsCanConnected && SelectedCmdCommand != null && IsUdsStackOpen` | IsSending / IsBatchSending / IsCanConnected / IsUdsStackOpen / SelectedCmdCommand（`VM:153-159`） |
| `LoadConfigCommand` | `_configService != null` | —（`VM:127`） |
| `ExportConfigCommand` / `ClearLogCommand` / `CommitCustomDidCommand` | 恒为真 | —（`VM:128-130`） |

### 2.3 依赖注入

| 依赖 | 注册 | 生命周期 |
|---|---|---|
| `ILogService` | `App.xaml.cs`（Singleton） | 应用级 |
| `ICanServiceManager` → `CanServiceManager` | `App.xaml.cs:399` | Singleton |
| `ICanControllerAdapter` → `CanControllerAdapter` | `App.xaml.cs:404` | Singleton |
| `IUdsProtocolStack` → `UdsProtocolStack` | `App.xaml.cs:408` | Singleton |
| `IUdsConfigService` → `UdsConfigService` | `App.xaml.cs:396`（无路径状态——文件路径由 VM 每次显式传入） | Singleton（工厂委托） |
| `UdsErrorPresenterRegistry` | `App.xaml.cs:412` | Singleton |

构造函数只做字段赋值 + 观察者注册 + 命令初始化 + 事件订阅 + 默认选中，无硬件操作（符合 Engineering §1.4）：`VM:69-115`。

### 2.4 生命周期

| 阶段 | 方法 | 动作 |
|---|---|---|
| 构造 | `VM:69` | `AttachObserver(this)`（`:80`）、`InitializeCommands`、`SubscribeToEvents`（3 个协议栈事件）、默认 CanIdSet/服务、`RefreshCanStatus`、`PopulateCmdCommandOptions` |
| 进入 | `OnNavigatedTo`（`VM:2531`） | 仅记录日志（KeepAlive 页无需重建状态） |
| 持久化 | `KeepAlive => true`（`VM:2539`） | 页面常驻，切走不销毁 |
| 离开 | `OnNavigatedFrom`（`VM:2639`） | `_requestScope.Reset()` + `CancelBatchIfRunning()`；**令牌必须重建**（下次进入需可用令牌） |
| 销毁 | `Destroy`（`VM:2652`） | 置 `_destroyed` → `CancelBatchIfRunning()` + `_requestScope.Dispose()`（作废请求作用域，不再重建令牌）→ 等 `_sendLock` 持有者退出（2s 上限）→ `DetachObserver` + 退订 3 个事件 → `Task.Run` 内先 `AsyncStopTesterPresent` 再 `AsyncClose`（避免 UI 线程 sync-over-async 死锁）→ Dispose `_batchCts`/`_sendLock`/`_configLock` |

### 2.5 关键 OOP 设计决策

1. **可观察状态镜像**（`IsUdsStackOpen`，`VM:250-264`）：把非通知的 `IUdsProtocolStack.IsOpen` 投影为可观察属性，使 `DelegateCommand.ObservesProperty` 能声明式刷新使能；`AsyncTryOpenUdsStack` 入口先置 `false`（`VM:325`），保证所有失败 `return false` 路径均维持 `false`。
2. **非阻塞互斥**：`_sendLock`（`VM:1646`）三处 `WaitAsync(0)`——被占用直接放弃而非死等，杜绝 UI 命令排队堆积；`_configLock`（`VM:1649`）用 `WaitAsync()` 阻塞等待，保证加载/导出串行不丢操作。
3. **代际身份 / 快照隔离**：批量执行前 `DidPresetOptions.ToList()` 快照（`VM:2078`），执行期间用户切换服务不影响正在跑的列表；`_batchCts` 每次新建、finally 释放并置 null（`VM:2068`/`:2204`）。
4. **副作用抑制标志**：`_isBatchUpdatingCanIds`（`VM:55`）避免 CAN ID 中间态热更新（tx 新 / rx 旧）；`_isServiceChanging`（`VM:59`）把服务切换期间的 3 次 `DataPayload` 清空收敛为末尾统一 1 次；`_isDidInternalUpdate`（`VM:521`）阻断 `SelectedDidPreset ↔ CustomDid` 互相通知递归。
5. **订阅者异常隔离**（协议栈侧）：`PublishSessionChanged`（`UdsProtocolStack.cs:1050`）、`PublishPendingRequest`（`:1080`）、`OnDiagnosticEvent`（`:1110`）、`OnStackError`（`:1315`）均 try/catch 记 Error 后继续；会话变更「锁内只记录、锁外发布」，防订阅者同步重入自死锁。
6. **DiagnosticLog 有界化**：`BatchObservableCollection` + `RemoveRangeBatch`（`VM:852`/`:865`），超限裁剪最旧条目；**头部裁剪为逐条增量 `Remove` 通知（H-1）**，不再发 `Reset`（Reset 会让 ListBox 丢弃行容器全量重建、重置滚动与选中态——日志饱和后每新增一行都要裁剪一次，逐行 Reset 是 UI 卡顿主因）。
7. **横切契约收敛为类型**（H-2/H-3）：① 命令体异常经 `AsyncCommandGuard`（`Globals/AsyncCommandGuard.cs`）单一入口兜底，命令 lambda 只做一行转调，新增命令不再取决于作者是否记得包 try-catch（取消 → 走取消路径、其余 → `OnCommandFailure`）；② 页面级取消令牌由 `PageRequestScope`（`Globals/PageRequestScope.cs`）封装，`Reset()`（导航离开/断开，重建令牌）与 `Dispose()`（销毁，永久作废）语义分离，作废后 `Token` 恒返回「已取消」令牌——取代原可空 CTS 字段 + 手动 Cancel/Dispose（销毁置 null 会让取消点先抛 `NullReferenceException`，把用户退出误报为命令异常）。
8. **净载荷严格解析，不静默补偿**（M-1）：`HexPayload`（`Models/Uds/HexPayload.cs`）+ `HexParseError`（`Models/Uds/HexParseError.cs`）以值对象承载「HEX 文本 → 字节序列」的解析结果，`IsValid`/`InvalidTokens` 显式暴露非法状态。取代原 `ParseDataPayloadToBytes` 的「非法 token 置 `0x00` + Warn 后照常发送」——后者在 Release 下 `LogService` 整体 no-op（Engineering §5.2），用户对「输入被悄悄改写为 0x00 并已写入 ECU」零感知。落地：① 发送前阻断（`AsyncSendUdsRequestCore`，非法即 `Validation` 诊断日志 + 中止，用户可在日志列表看到原因）；② 批量预检（`AsyncBatchSendDids` 循环前整体阻断写入类服务——既避免静默置 0，也避免「部分 DID 已写入后才失败」的不一致中间态）。
9. **配置侧 HEX 归一化**（M-1 修正）：配置 JSON 的 `DefaultValue` 允许按 UDS 报文惯例书写 `0x1F`，这是**合法预期输入**，不应被判非法。但净荷框只接受纯 hex 字符（`HexByteInputBehavior`），若原样载入会被逐字符过滤而**字节错位**（`0x1F` → `01 F`，1 字节变 2 字节）。故 `PopulateDidPresets`（`VM:1691`）在载入 UI 前统一经 `HexPayload.Normalize` 归一化为「去 `0x` 前缀、大写两位、空格分隔」（`0x1F 0x2E` → `1F 2E`，`f` → `0F`）。该处是 UI 与批量发送的**唯一取值源**，故两条链路同时受益；无法解析的 token 原样保留，仍会被判定为非法（不掩盖配置错误）。与既有 DID 字段的 `0x` 剥离（`VM:1699`）保持同一思路。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 位置 | 职责 | 关键字段/成员 |
|---|---|---|---|
| 视图层 | `Views/UdsToolView.xaml` | 三栏布局（左：UDS 诊断配置（寻址配置/安全算法/加载·导出配置）/ 中：UDS 诊断服务配置 / 右：诊断日志）+ 顶部工具栏；列宽随 `IsUdsConfigPanelVisible` 触发（`xaml:454-504`） | `GridSplitterResetBehavior`（`xaml:455-461`） |
| CAN 状态模块 | `VM:209-390` | 快照读取、连接联动、栈自动开关 | `CanDriverType`/`ConnectedChannelName`/`IsCanConnected`/`IsUdsStackOpen` |
| 观察者实现 | `VM:392-407` | `ICanMessageObserver`：只处理通道状态变化，报文回调空实现 | `ObserverId = "UdsToolViewModel"` |
| 服务选择模块 | `VM:409-447`、`:1266-1580` | SID/子功能/DID 联动、请求前缀构建 | `OnServiceChanged`/`OnSubFunctionChanged`/`BuildUdsRequestPrefix` |
| DID 模块 | `VM:449-590`、`:1607-1637` | 预设填充、自定义 DID 提交与规范化 | `ResolveDidValue`（`:1453`）、`PopulateDidPresets` |
| 发送模块 | `VM:1665-2065` | 单发、命令序列、TesterPresent 启停 | `_sendLock`/`_requestScope`/`AsyncExecuteSingleUdsRequest` |
| 批量模块 | `VM:2041-2235` | DID 遍历、进度统计、取消 | `_batchCts`/`BuildBatchProgressText` |
| 配置模块 | `VM:2101-2432` | 加载（外部文件/嵌入式资源）/恢复/同步 CanIdSet/导出配置（预设出厂配置或标准模板） | `_configLock`/`RestoreUiFromCurrentConfig`（`:2183`）/`AsyncLoadPresetEmbeddedConfig`（`:2144`）/`SyncSelectedCanIdSet`（上限 20） |
| 日志模块 | `VM:1015-1103` | 日志追加/两阶段 Pending 补全/上限裁剪/清空 | `AddDiagnosticLog`、`CompletePendingEntry`、`ClearLogCommand` |
| 协议栈 | `Services/Uds/Core/UdsProtocolStack.cs` | 六阶段执行、会话/安全/TP、事件发布 | `_executionLock`（`:85`）、`_retryPolicy`（`:78`） |
| 配置服务 | `Services/Uds/UdsConfigService.cs` | JSON 加载（外部文件 `:91` / 嵌入式资源 `:125`，公共路径 `ApplyLoadedConfig` `:171` 含 CanId 门禁 `:183`）/保存/导出配置（`AsyncExportConfig` `:202`，预设资源可用性探测 `IsPresetConfigAvailable` `:252`）、预设回退、BOM 剥离（`:155`） | `_templateCache`（`:26`，Lazy）、`CurrentConfig` 深拷贝（`:39`）、`_embeddedResourceReader` 委托（`:82`，默认 `EmbeddedResourceHelper.ReadResourceAsString`，测试注入内存字典） |
| CanId 预设提供者 | `Services/Uds/AppConfigUdsCanIdConfigProvider.cs`（内嵌资源 `Files.Uds_BuiltinCanIdPresets.json`）| 内嵌 JSON 资源反序列化（JSON 字段：Name/RequestCanId/ResponseCanId/FunctionCanId/EmbeddedConfig；非法条目跳过、空/缺失/格式错误返回**空集合**——真实加载无硬编码兜底）、三元组数值匹配、`EmbeddedConfig` 字段携带（`CanIdSet.EmbeddedConfigResource`）| `GetBuiltInPresets()`/`IsMatch()`；接口 `IUdsCanIdConfigProvider` |
| 标准服务目录提供者 | `Services/Uds/AppConfigUdsStandardServiceConfigProvider.cs`（内嵌资源 `Files.Uds_BuiltinStandardServices.json`）| 内嵌 JSON 资源反序列化（JSON 字段：Sid/DisplayName；非法条目跳过、空/缺失/格式错误返回**空集合**——真实加载无硬编码兜底）、`DisplayName` 统一拼接 `0x{SID} - {原始名}`、结果缓存；VM `ServiceDescriptors` 唯一数据源（JSON 配置与导出模板均不承载服务目录） | `GetStandardServices()`；接口 `IUdsStandardServiceConfigProvider` |

### 3.2 关键方法流程

**① `AsyncOnCanConnectionChanged(bool)` → `AsyncTryOpenUdsStack()`**（`VM:271`/`:322`）

```
connected == true:
  1. _udsStack.IsOpen ? → IsUdsStackOpen = true; return（幂等，不重复 Open）      VM:279-285
  2. AsyncTryOpenUdsStack():
     a. IsUdsStackOpen = false（失败路径统一 false）                              VM:325
     b. 校验 TX/RX/FN 三个 CAN ID（IsValidCanId）→ 任一非法则 Warn + false        VM:328
     c. GetConnectedChannel() < 0 → Warn + false                                  VM:337
     d. AsyncOpen(channel, tx, rx, useCanFd=_configuredFdFrame,
                  bitRateSwitch=_configuredFdBrs, functionCanId=func)              VM:344
     e. IsUdsStackOpen = opened；成功则 SetS3Timeout(_configuredS3TimeoutSeconds)  VM:347-353
        （SetS3Timeout 抛异常仅 Warn，沿用协议栈默认值）                          VM:355
     f. 打开成功 → 页面激活（_isUdsViewActive）时 IsTesterPresentRunning = true
        （自动勾选「诊断在线」，经属性 setter 单一入口启动 TesterPresent）；
        页面失活则置 _pendingAutoTesterPresent，待 OnNavigatedTo 补勾            VM:426-439、:2648-2662
  3. 返回 false → Warn「协议栈自动打开失败」                                      VM:288
connected == false:
  1. _requestScope.Reset() + CancelBatchIfRunning()                                VM:354-355
  2. IsOpen → AsyncClose()；IsTesterPresentRunning = false                         VM:298-299
  3. IsUdsStackOpen = false                                                        VM:303
finally: SendUdsCommand.RaiseCanExecuteChanged()                                   VM:312
```

**② `AsyncSendUdsRequestCore()`**（`VM:1716`，由 `AsyncSendUdsRequest` 持 `_sendLock` 包装）

```
1. _udsStack == null → return；!IsUdsStackOpen → 追加 CanNotConnected 日志后 return   VM:1723-1736
2. subFunction = SelectedSubFunction?.Value                                            VM:1739
3. NeedsDataIdentifier(0x22/0x2E/0x2F/0x31):
     ResolveDidValue() == null → Validation「DID标识符未指定」，请求列 "22"（净荷）     VM:1747-1761
     DID == 0x0000（ISO 保留）→ Validation「DID=0x0000为保留值，校验无效」            VM:1764-1778
4. payload = HexPayload.Parse(DataPayload)（严格解析；非法 token → Validation 日志 + 中止请求）  VM:1859-1874
5. SID == 0x27 且有子功能 → 清空 DataPayload，走 AsyncRequestSecurityAccess(level, oem) VM:1791-1798
6. 其余 → AsyncExecuteSingleUdsRequest(sid, sub, didBytes, payload, RequestToken)       VM:1800
   └─ 0x2E 成功 且 IsAutoReadbackEnabled → Task.Delay(100) 后补发 0x22 同 DID           VM:1846-1850
```

**③ `AsyncBatchSendDids()`**（`VM:2049`）

```
前置：SelectedService.NeedsDataIdentifier 且 DidPresetOptions.Count > 0，否则直接 return  VM:2051-2052
获取 _sendLock（WaitAsync(0)，占用即放弃）                                                VM:2056
栈未打开 → Warn「无法开始批量执行」return                                                 VM:2059
M-1 批量预检：写入类服务（NeedsDataPayload ∧ ShouldApplyDefaultValue）的预设 DefaultValue
  含非法 HEX → Warn + Validation 日志后整体 return（不静默置 0，避免部分写入）             VM:2130-2147
初始化：_batchCts、IsBatchSending=true、进度归零、BatchTotalCount=预设数、快照 presets     VM:2068-2078
循环 i ∈ [0, total):
  ct.ThrowIfCancellationRequested()                                                       VM:2088
  栈已关闭 → Warn + break                                                                 VM:2090
  preset.DataIdentifier == 0 → skipped++，刷新进度，continue                               VM:2097-2107
  payload：0x2E 恒用 DefaultValue；0x2F 仅子功能 0x03；0x31 仅子功能 0x01；其余 null       VM:2116-2126
  （解析经 HexPayload.Parse，合法性由循环前批量预检保证）                                     VM:2205-2209
  字段直写 _selectedDidPreset + RaisePropertyChanged（绕过副作用 setter）                  VM:2130-2133
  DataPayload/UpdateRequestPreview 同步预览                                                VM:2135-2138
  ok = AsyncExecuteSingleUdsRequest(...)（OCE 向上抛；其他异常 → ok=false 继续下一个）     VM:2147-2159
  统计 succeeded/failed，刷新 BatchProgressValue/Failed/Succeeded/Total/Text               VM:2162-2179
  i < total-1 → Task.Delay(50, ct)                                                        VM:2184
finally：IsBatchSending=false、_batchCts.Dispose() 置 null、_sendLock.Release()
        （进度保持中断值，仅切换服务时由 ResetBatchProgressDisplay 归零）                  VM:2198-2207
```

**④ `AsyncExecuteCmdCommand()` — 失败即中止**（`VM:1859`）

```
_sendLock(0) → 栈未初始化/未打开 → Warn return                                     VM:1861-1874
preset == null 或 Commands.Count == 0 → Warn return                                 VM:1877
IsSending = true；foreach cmd:
  RequestToken.ThrowIfCancellationRequested()（导航/销毁/断开中断整条序列）         VM:1892
  cmd.Length == 0 → continue                                                        VM:1894
  cmd[0]==0x10 且 len≥2 → AsyncChangeSession((SessionType)cmd[1])                    VM:1902
  cmd[0]==0x11 且 len≥2 → AsyncExecute(0x11, sub=cmd[1])（含 P3 恢复等待）          VM:1908
  cmd[0]==0x27 且 len≥2 → AsyncRequestSecurityAccess(level, SelectedSecurityAlgorithm) VM:1914
  其他 → AsyncExecuteRaw(cmd, expectedSid=cmd[0])                                    VM:1920
  result == null || !result.Success →
      Warn「第 n/N 条失败（reason），序列中止」+ break（诊断日志不重复添加合成行：
      协议栈对该失败已发布 DiagnosticEvent——含真实方向/服务 SID/请求列实测帧；
      重复行 + 请求列格式不一致曾让用户误以为同一请求发送了两次）
结束：aborted ? Warn「未完成」: Info「执行完成」                                     VM:1944-1951
finally：IsSending=false、_sendLock.Release()                                        VM:1972-1976
```

**⑤ `AsyncHandleTesterPresentChange(bool)`**（`VM:1831`）

```
触发源：①栈打开成功自动置 true（VM:390）②CheckBox TwoWay 手动启停 ③CAN 断开自动置 false（VM:314）
_udsStack?.IsOpen != true → shouldRun=true 方向 Warn + Rollback（CheckBox 回退）；
                            停止方向静默回退（断开流程 AsyncClose 已停 TP，幂等）     VM:1837-1845
shouldRun → AsyncStartTesterPresent(UdsTiming.DefaultTesterPresentInterval = 3s)         VM:1849
!shouldRun → AsyncStopTesterPresent()                                                    VM:1854
异常 → LogError + RollbackTesterPresentState()（回退到 _udsStack.IsTesterPresentRunning） VM:1858-1862
协议栈侧：Start 先 AsyncStopTesterPresent 停旧（幂等，杜绝双循环）                        UdsProtocolStack.cs:759
          tick = 功能寻址 0x7DF 发送 [3E 80] 且不注册接收器 + 会话 Touch                  UdsProtocolStack.cs:809
```

**⑥ `AsyncLoadConfiguration()` — 外部文件加载**（`VM:2101`）

```
OpenFileDialog（初始目录 = _lastConfigDirectory，VM 层 UI 状态）；取消 → return    VM:2113-2119
await _configLock.WaitAsync()                                                            VM:2126
AsyncLoadConfig(filePath) == false → Warn return（不进入恢复流程）                       VM:2132
   └─ 服务层门禁：Connection 三元组（TX/RX/FN）经 IUdsCanIdConfigProvider.IsMatch
      与内嵌资源内置预设数值比较，均不匹配 → 拒绝加载（CurrentConfig 不变）      UdsConfigService.cs:172
_lastConfigDirectory = 文件所在目录（后续对话框起始目录）                                  VM:2139
RestoreUiFromCurrentConfig($"file:{filePath}")（恢复顺序见 ⑦c）                          VM:2141
finally：_configLock.Release()                                                           VM:2146
```

**⑦ `AsyncLoadPresetEmbeddedConfig()` — 嵌入式配置加载（出厂默认 + 预设切换联动）**（`VM:2144`）

```
a) 触发源（两处，均 fire-and-forget、异常全覆盖）：
   ① OnNavigatedTo 首次进入：_defaultConfigLoaded 幂等标志，取 CanIdSets 中第一个
      含 EmbeddedConfigResource 的预设加载出厂默认；无关联预设保持模板默认        VM:2439 / :2453-2461
      （KeepAlive=true 页面仅加载一次，不覆盖用户此后手动加载的外部配置）
   ② SelectedCanIdSet setter 非批量分支：用户主动切换预设且预设含
      EmbeddedConfigResource 时联动加载整套配置（DID 预设/命令序列/超时参数等）     VM:731-732
      批量分支（RestoreUi 内 SyncSelectedCanIdSet 恢复期）不触发——
      防止"外部配置加载→预设联动→再加载"循环及外部加载结果被预设配置覆盖
b) 执行流程：
   _destroyed != 0 → return（跨越 await 的续体守卫）                                      VM:2147
   await _configLock.WaitAsync()（与外部配置加载/导出配置串行化）                          VM:2153
   AsyncLoadEmbeddedConfig(resource) == false → Warn return                               VM:2156
      └─ 服务层：_embeddedResourceReader 委托读资源（默认 EmbeddedResourceHelper.
         ReadResourceAsString）→ DeserializeConfig（剥 BOM）→ ApplyLoadedConfig
         （null 字段防御 + CanId 门禁 + 触发 ConfigChanged）                      UdsConfigService.cs:108-130
   RestoreUiFromCurrentConfig($"embedded:{resource}")                                     VM:2162
c) RestoreUiFromCurrentConfig(sourceDescription)（外部文件/嵌入式资源加载的公共恢复路径） VM:2183
   _isBatchUpdatingCanIds = true（批量保护：SyncSelectedCanIdSet 不触发嵌入式联动加载）   VM:2185
   ① CAN ID：逐个 IsValidCanId 校验，非法则保留当前值 + Warn                              VM:2191-2202
      SyncSelectedCanIdSet(实际值)：匹配则选中（LinkedOemType 算法联动），
      未匹配且 < 20 则新增并选中，达上限仅 Warn
   ② 安全算法：Enum.TryParse<OemType>（配置显式指定时覆盖预设联动值，配置优先）           VM:2208-2210
   ③ S3：SessionTimeoutSeconds > 0 ? 覆盖 : 回落 5s；FdFrame/FdBrs 缓存                  VM:2214-2220
   ④ RestoreServiceStateFromConfig()（重置为目录第一项 0x10：默认子功能 Extended →
      默认 DID 预设 → 默认净荷；JSON 不承载服务状态）                                     VM:2223
   ⑤ PopulateCmdCommandOptions()（CmdPresets → 下拉）                                     VM:2226
   ⑥ Info 日志汇总（来源=file:路径 / embedded:资源名）                                    VM:2229
   finally：_isBatchUpdatingCanIds=false → UpdateStackAddressesIfOpen()（一次性热更新）   VM:2237-2239
```

**⑧ `AsyncExportConfig()`**（`VM:2543` / 核心 `:2575`）

```
导出源判定：SelectedCanIdSet.EmbeddedConfigResource 非空 且 IsPresetConfigAvailable(resource) 为真
            → exportPreset = 选中项（标题「导出预设配置 — {预设名}」，默认文件名 Uds_Config_{预设名}.json）
            否则 exportPreset = null（标题「导出 UDS 配置模板」，默认文件名 Uds_Config_Template.json）  VM:2545-2552
SaveFileDialog（上述标题/默认文件名，初始目录 _lastConfigDirectory）；取消 → return                VM:2554-2563
AsyncExportConfigCore(presetResource, path)：持 _configLock
            → _configService.AsyncExportConfig(presetResource, path)                              VM:2575-2580
服务层：先解析导出源（纯内存）再落盘——预设资源可用 → 该配置（LastModified 刷新为导出时刻）
        资源缺失/为空/非法 JSON/读取异常 → BuildTemplateConfig() 标准模板，并 Warn 说明回退       UdsConfigService.cs:202-244
        序列化 → UTF-8 写文件，**不触碰 _config**；路径非法或写失败返回 false                     UdsConfigService.cs:231-243
成功 Info / 失败 Warn；finally 必释放锁                                                          VM:2581-2594
```

### 3.3 模块依赖图（文本）

```
UdsToolView.xaml
   │ Binding / Command / Behaviors
   ▼
UdsToolViewModel
   ├── ILogService                    （条件编译日志包装 VM:43-50）
   ├── ICanServiceManager             （GetConnectionSnapshot / GetConnectedChannel / Attach·DetachObserver）
   │      └── 回调 ICanMessageObserver.OnChannelStatusChanged → RefreshCanStatus（VM:401）
   ├── IUdsProtocolStack ─────────────┐
   │      ├── AsyncOpen/AsyncClose/UpdateAddresses/SetS3Timeout
   │      ├── AsyncExecute/AsyncExecuteRaw/AsyncChangeSession/AsyncRequestSecurityAccess
   │      ├── Start·AsyncStopTesterPresent
   │      └── 事件 DiagnosticEvent / SessionChanged / StackError → VM:174/:180/:187
   ├── IUdsConfigService              （AsyncLoadConfig 外部文件加载含 CanId 门禁 / AsyncLoadEmbeddedConfig 嵌入式资源加载含门禁
   │                                   / AsyncExportConfig（预设资源可用则导出出厂配置，否则标准模板）
   │                                   / IsPresetConfigAvailable / GetPresetsForService / GetCmdPresets）
   │      ├── IUdsCanIdConfigProvider （内嵌资源 Files.Uds_BuiltinCanIdPresets.json：CanIdSets 初始数据源 + 加载门禁匹配基准 + EmbeddedConfig 关联）
   │      ├── IUdsStandardServiceConfigProvider （内嵌资源 Files.Uds_BuiltinStandardServices.json：ServiceDescriptors 唯一数据源；
   │      │                                     JSON 不承载服务目录与状态，标准模板亦不含 Services 段）
   │      └── EmbeddedResourceHelper  （嵌入式 JSON 资源读取，经 Func<string,string?> 委托注入——测试可替换）
   └── UdsErrorPresenterRegistry      （BuildErrorMessage → 错误文案生成；日志详情移除后暂无 UI 消费）
                                      │
UdsProtocolStack ─ UdsRequestPipeline / UdsSessionStateMachine / IUdsServiceFactory
   └── UdsTransportLayer ─ ICanControllerAdapter ─ CanServiceManager ─ 硬件 P/Invoke
```

### 3.4 线程模型

| 执行体 | 线程 | 约束 |
|---|---|---|
| 命令回调（`async () => await ...`） | UI 线程启动，await 后续可在线程池 | 禁止同步 IO；异常在 VM 层 catch 转日志条目 |
| `DiagnosticEvent` / `SessionChanged` | 协议栈线程（线程池） | 统一 `UiDispatcher.TryBeginInvoke` 封送（`VM:176`/`:183`/`:194`） |
| `OnChannelStatusChanged` | CAN 观察者线程 | `TryBeginInvoke(..., DispatcherPriority.Normal)`（`VM:404`） |
| `IsCanConnected` setter → `AsyncOnCanConnectionChanged` | fire-and-forget（`_ =`，`VM:245`） | 内部整体 try/catch，异常不逃逸 |
| `IsTesterPresentRunning` setter | fire-and-forget（`VM:844`） | 失败回退 UI 状态 |
| `Destroy` 的停 TP + 关栈 | `Task.Run`（`VM:2596`） | 规避 UI 线程 sync-over-async 死锁；顺序：停 TP → 关栈 |
| `DiagnosticLog` 修改 | `BatchObservableCollection` 内部调度到 UI 线程 | 批量通知，跨线程 Add 安全（`VM:852`） |
| 协议栈请求串行化 | `AsyncExecutionGate`（`UdsProtocolStack.cs:85`） | 同一时刻仅一个 Execute 占用传输层 |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 说明 |
|---|---|---|
| `CanDriverType` | `CanHardwareType { get; set; }` | 变更同时通知 `CanStatusDisplay`（`VM:212`） |
| `IsCanAvailable` | `bool { get; }` | 直读 `_canManager.IsAvailable`（`VM:223`） |
| `ConnectedChannelName` | `string { get; set; }` | 未连接为 `"—"`（`VM:226`） |
| `IsCanConnected` | `bool { get; set; }` | setter 联动协议栈开关（`VM:237`） |
| `IsUdsStackOpen` | `bool { get; private set; }` | 协议栈打开状态镜像（`VM:254`） |
| `CanStatusDisplay` | `string { get; }` | `未连接` 或 `{驱动}-{通道}`（`VM:386`） |
| `RefreshCanStatus()` | `void` | 从快照刷新，保证不抛异常（`VM:371`） |
| `SelectedService` / `ServiceDescriptors` | `UdsServiceDescriptor?` / `ObservableCollection<UdsServiceDescriptor>` | 12 项内置（`VM:412`/`:426`） |
| `SelectedSubFunction` / `SubFunctionOptions` | `EnumOption?` / `ObservableCollection<EnumOption>` | `VM:452`/`:463` |
| `SelectedDidPreset` / `DidPresetOptions` | `UdsDidDefinition?` / `ObservableCollection<UdsDidDefinition>` | `VM:471`/`:502` |
| `CustomDidInput` / `CustomDid` / `DidDisplayText` / `IsDidDropDownOpen` | `string` / `string` / `string{get;}` / `bool` | `VM:527`/`:534`/`:572`/`:585` |
| `SelectedCmdCommand` / `CmdCommandOptions` | `UdsCmdPreset?` / `ObservableCollection<UdsCmdPreset>` | `VM:510`/`:507` |
| `SelectedCanIdSet` / `CanIdSets` | `CanIdSet?` / `ObservableCollection<CanIdSet>` | `null` 不改 CAN ID，仅 Warn（`VM:628`） |
| `RequestCanId` / `ResponseCanId` / `FunctionCanId` | `string` ×3 | 初始空/空/`0x7DF`（`VM:765`/`:772`/`:779`；TX/RX 无硬编码兜底——构造期由首个预设覆盖，空预设时为空字符串待手填；0x7DF 为 ISO 14229 标准功能寻址广播地址） |
| `DataPayload` / `UdsRequestPrefix` | `string` / `string{get; private set;}` | 前缀只读（`VM:741`/`:755`） |
| `CaretIndex` / `CaretBytePosition` / `CaretIndicatorText` | `int` / `string{get;}` / `string{get;}` | 字节位 = 光标前空格数；`CaretIndicatorText` = 空负载时 `string.Empty`，否则 `"@" + CaretBytePosition`（含 `@` 前缀并入可单测逻辑，空负载不显示裸 `@`）。三者随 `DataPayload`/`CaretIndex` 变化联动通知 |
| `SelectedSecurityAlgorithm` / `SecurityAlgorithmOptions` | `OemType` / `IReadOnlyList<OemType>`（`Enum.GetValues` 驱动） | `VM:952`/`:961` |
| `IsTesterPresentRunning` | `bool { get; set; }` | TwoWay CheckBox（`VM:1003`） |
| `IsAutoReadbackEnabled` / `IsUdsConfigPanelVisible` | `bool` ×2 | `VM:1095`/`:1087`；后者默认 `true`（左栏展开） |
| `DiagnosticLog` / `MaxDiagnosticLogEntries` | `BatchObservableCollection<UdsLogEntry>` / `const int = 2000` | `VM:1017`/`:1015` |
| `SelectedLogEntry` | `UdsLogEntry?` | `VM:1103`；ListBox `SelectedItem` 绑定，仅保留选中态 |
| `SessionInfo` | `UdsSessionInfo` | `VM:1115` |
| `IsSending` / `IsBatchSending` | `bool` ×2 | `VM:1180`/`:1197` |
| `BatchProgressText` / `BatchProgressValue` / `BatchProgressMaximum` / `BatchFailedCount` / `BatchSucceededCount` / `BatchTotalCount` / `BatchSendButtonText` | `string`/`int`×5/`string{get;}` | 文本格式「失败 / 成功 / 总数」（`VM:2231`） |
| `IsServicePanelExpanded` / `IsLogPanelExpanded` | `bool` ×2 | 面板折叠（`VM:1150`/`:1157`） |
| 命令 | `SendUdsCommand` / `LoadConfigCommand` / `ExportConfigCommand` / `ClearLogCommand` / `CommitCustomDidCommand` / `BatchSendDidsCommand` / `ExecuteCmdCommand`（均 `ICommand`） | `VM:1167-1176` |
| 生命周期 | `OnNavigatedTo` / `IsNavigationTarget` / `OnNavigatedFrom` / `KeepAlive` / `Destroy` | `VM:2531-2554` |
| 观察者 | `ICanMessageObserver.ObserverId`（`"UdsToolViewModel"`）/ `OnMessageReceived`（空实现）/ `OnChannelStatusChanged` | `VM:394-405` |

### 4.2 依赖服务调用表

| 服务 | 方法/事件 | ViewModel 调用点 | 用途 |
|---|---|---|---|
| `IUdsProtocolStack` | `AsyncOpen(channel, txId, rxId, useCanFd, bitRateSwitch, functionCanId, ct)` | `VM:344` | 自动打开协议栈 |
| | `AsyncClose(ct)` | `VM:298`、`:2611` | CAN 断开/销毁关闭 |
| | `UpdateAddresses(tx, rx, func)` | `VM:728` | CAN ID 热更新（不重置会话/不断 TP） |
| | `SetS3Timeout(TimeSpan)` | `VM:353` | 应用配置 S3 超时 |
| | `IsOpen` | `VM:279`/`:713`/`:2006`/`:2059`/`:2090` | 真实状态判定（镜像同步源） |
| | `AsyncExecute(sid, sub, did, payload, ct, suppressDiagnosticEvent)` | `VM:1843`、`:1849`、`:1908` | 单发 / 回读 / 序列 0x11 |
| | `AsyncExecuteRaw(bytes, expectedSid, ct)` | `VM:1920` | 命令序列其余命令 |
| | `AsyncChangeSession(SessionType, ct)` | `VM:1902` | 序列 0x10（同步状态机） |
| | `AsyncRequestSecurityAccess(level, oem, ct)` | `VM:1796`、`:1914` | 0x27 Seed→Key 全流程 |
| | `AsyncStartTesterPresent(interval, ct)` / `AsyncStopTesterPresent()` | `VM:2015`/`:2020`、`:2601` | TP 启停 |
| | `IsTesterPresentRunning` | `VM:2034` | UI 状态回退基准 |
| | 事件 `DiagnosticEvent` / `SessionChanged` / `StackError` | 订阅 `VM:169-171`，退订 `:2576-2578` | 日志/会话/错误 |
| `IUdsConfigService` | `AsyncLoadConfig(filePath)` | `VM:2132` | 加载外部 JSON（含 CanId 门禁） |
| | `AsyncLoadEmbeddedConfig(resourceName)` | `VM:2156`（经 `AsyncLoadPresetEmbeddedConfig` `:2144`） | 加载嵌入式 JSON 配置（出厂默认/预设切换联动，含 CanId 门禁） |
| | `AsyncExportConfig(presetResourceName, filePath)` | `VM:2580` | 按导出源写文件（预设资源可用 → 出厂配置，否则标准模板；内存零影响） |
| | `IsPresetConfigAvailable(presetResourceName)` | `VM:2550` | 导出前判定选中预设资源可用性，决定标题/默认文件名（避免名实不符） |
| | `GetPresetsForService(sid)` | `VM:1610` | DID 预设（空则回落模板） |
| | `GetCmdPresets()` | `VM:1987` | `$Cmd` 原始字符串列表 |
| | `CurrentConfig`（深拷贝） | `VM:2278`、`:2254` | 恢复 UI（对话框起始目录为 VM 层 `_lastConfigDirectory`） |
| `ICanServiceManager` | `GetConnectionSnapshot()` | `VM:373` | 驱动/通道/连接状态快照（不抛异常） |
| | `GetConnectedChannel()` | `VM:337` | 打开协议栈所需通道号（<0 视为无效） |
| | `AttachObserver` / `DetachObserver` | `VM:80`/`:2568` | 观察者注册与注销 |
| | `IsAvailable` | `VM:223` | 驱动可用性 |
| `ICanControllerAdapter` | 由协议栈内部使用（VM 不直接调用） | `UdsProtocolStack.cs:192` | `Open`/`AsyncSend`/`BeginReceive`+`AsyncWait`（发送前注册、发送后起算超时，消除响应早到丢帧）/`AsyncReceive`/`ClearFrameBuffer`/`ErrorOccurred` |

### 4.3 事件契约

**`DiagnosticEvent : EventHandler<UdsLogEntry>`**——**三阶段发布**（长耗时 0x78 等待期间 UI 即时可见请求与中间响应）：阶段一（`PublishPendingRequest`，`UdsProtocolStack.cs:1073`）在请求发送前发布 `Status=Pending` 行（请求列/DLC 已就绪、响应列留空）；阶段 1.5（`PublishPendingProgress`，`UdsProtocolStack.cs:1212`）在每次收到 NRC 0x78 时按同一 `PendingId` 原位刷新进度行（响应列已含本次 0x78 帧、状态仍为 Pending）；阶段二（`OnDiagnosticEvent`，`UdsProtocolStack.cs:1103`）在最终响应/超时/取消/异常时发布携带同一 `PendingId` 的完整行。VM 按 `PendingId` 原行合并（`VM:1075-1118`），行位置与滚动位置不变；SPR 分支、发送前失败（校验/未启用/构建失败）为单阶段事件（`PendingId=0`，直接整行追加）。字段表：

| 字段 | 类型 | 取值 |
|---|---|---|
| `PendingId` | `long` | 阶段关联 ID（阶段一/阶段 1.5/阶段二配对）；0=单阶段事件（发送前失败/SPR） |
| `Timestamp` | `string` | `HH:mm:ss.fff`；`TimeDisplay` 原样返回完整串（含毫秒，`UdsLogEntry.cs:20`） |
| `Direction` | `string` | `{txId:X}(dlc={reqDlc})→{rxId:X}(dlc={respDlc})`；dlc 为该方向实际总线传输总字节数（实测帧日志收发帧长度求和，无帧日志时按编码规则推测；`UdsProtocolStack.cs:986`）；`CanIdDisplay` 用正则剔除 `(dlc=…)`（`UdsLogEntry.cs:33`）；`RequestCanId`/`ResponseCanId` 按 `→` 切分并剔除 `(dlc=…)` 后物化（错误行 `>>>` 等无箭头输入回退空串）；Pending 行为 `{txId:X}(dlc={reqDlc})→{rxId:X}`（响应 DLC 待补全） |
| `Service` | `string` | `0x{Sid:X2}`；`ServiceDescription` 由 `UdsServiceRegistry.Find(sid)` 生成——命中子功能（RequestData 中 SID 后首字节）→ `< 服务名 --->子功能名 >`，命中服务无子功能 → `< 服务名 >`，未登记 SID → `0x{SID:X2}`；0x27 按奇偶子功能状态机描述「安全访问0x{子功能:X2}请求种子/验证密钥」（直接展示报文子功能字节，不做等级换算） |
| `RequestData` | `string` | 请求 ISO-TP 有效字节流（实测帧优先：`BuildFrameStreamHex` 取**首次传输尝试**的帧字节流——超时重发场景 3 次重发去重只显示 1 次，重发次数由超时错误信息「已重发 N 次」注明；无帧日志时回退 `BuildIsoTpMessageHex` 推测，SF PCI 携带净荷长度声明如 `02 10 03`；各帧 PCI 头 + 净荷，空格分隔）；显示经 `RequestDataLines` 逐帧行渲染（`SelectRequestFrames`：发送方向请求帧 SF/FF/CF + **接收方向 ECU 回应的流控帧 `30 xx`**，按总线真实顺序夹在请求帧之间），`RequestDataLength` 给出有效字节数；Pending 行同样按 ISO-TP 编码渲染（含 PCI 头，与完成行同构——`FormatRequestDisplay(requestData, null)` 推测兜底） |
| `ResponseData` | `string` | **帧级完整交换流**——全部接收帧（含 0x78 中间响应段与最终响应段）+ 测试端流控帧（TX `30 xx`），按帧日志真实时间顺序串联（含各帧 ISO-TP PCI/物理填充），与标准总线数据流逐帧一致；`ResponseDataLength` 按显示字节计数（含流控帧）；阶段一 Pending 行为空，阶段 1.5 起填充已收帧交换流 |
| `ResponsePayload` | `string` | 重组后的 UDS 净荷 HEX（不含 PCI/填充/流控），供 `ResponseDetailLines` 解析响应数据 |
| `Status` | `UdsResponseStatus` | Positive/Negative/Timeout/Validation/Fail/Error/Exception/CanNotConnected/**Pending**（两阶段瞬态等待态，`UdsResponseStatus.cs:13`） |
| `NrcCode` | `byte?` | 仅 `Negative` 有效 |
| `StatusDetail` | `string` | 校验错误/中止原因等；传输超时含「响应超时 (Nms)，已重发 N 次仍无响应」 |
| `IsPositive` | `bool` | 状态列染色依据：正响应绿/其余红/等待响应蓝（`xaml:813-826`）；同时是状态列文本 `StatusDisplay`（`UdsLogEntry.cs:118`）的输入之一，故 setter 变更须一并通知 `StatusDisplay`——两阶段合并先置 `Status` 再置 `IsPositive`，漏通知会使肯定响应文本停留在 "Negative"（仅配色变绿） |
| `FrameLogs` | `IReadOnlyList<IsoTpFrameLog>` | 收发帧级证据：响应列交换流（全部 RX 帧 + TX 流控帧）与请求列帧流的唯一数据来源，亦供 DLC 实测；超时重发场景**保留全部重发帧**（与请求列去重互补）；阶段一 Pending 行为空，阶段 1.5/阶段二携带 |

**`SessionChanged : EventHandler<UdsSessionInfo>`**（载荷 `UdsSessionInfo.cs:26`）：`EcuAddress`、`CurrentSession`（`SessionType?`，null=未激活）、`SecurityLevel`（`Locked/Level1/Level3/Level5`）、`TesterPresentStatus`、`LastActivity`；派生 `CurrentSessionDisplay`（`:41`）、`SecurityLevelDisplay`（`:45`）直接绑定工具栏。VM 侧记 Info 后整体替换 `SessionInfo`（`VM:180-185`）。

**`StackError : EventHandler<UdsStackError>`**（载荷 `UdsStackError.cs`）：`Message`、`Exception?`、`Timestamp`、`Kind`（`UdsErrorKind`，默认 `DiagnosticError`）。VM 侧按 Kind 路由（`VM:198-223`）：`DiagnosticError` 记 Error 并追加日志条目（`Direction=BuildErrorDirection()` 请求→响应 CAN ID 对、`Service=当前选中服务 SID`、`Status=Error`、`IsPositive=false`，具体原因记录于 `StatusDetail`）；`ChannelError`（通道断开/BUS-OFF，由适配器在产生处标注）仅记 Error 文件日志、**不写入诊断日志 DataGrid**。错误类别沿 `CanControllerAdapter.ErrorOccurred(msg, ex, kind)` → `UdsProtocolStack.OnStackError(msg, ex, kind)` → `StackError` 链路传递。

**VM 本地构造的日志条目**（不来自协议栈）：`Status=CanNotConnected`（栈未打开，`VM:1732`）、`Status=Validation`（DID 未指定/0x0000，`VM:1757`/`:1774`）、`Status=Exception`（发送异常 `VM:1701`、命令序列失败 `VM:1936`/异常 `VM:1968`）。

---

## 5. 文件交互格式

### 5.1 UDS 配置文件（JSON）

- 加载：用户通过 `OpenFileDialog` 选择任意 `*.json`（对话框起始目录为 VM 层 `_lastConfigDirectory`——上次加载/导出成功所在的目录，初始为空时回退系统记住的上次位置）；服务不持有路径状态（`UdsConfigService` 构造无路径参数，文件路径每次显式传入）
- 嵌入式出厂配置：内嵌资源 `Files.Uds_BuiltinCanIdPresets.json` 预设的 `EmbeddedConfig` 字段关联嵌入式 JSON 资源（csproj `EmbeddedResource`，`LogicalName` 如 `Files.Uds_Config_B70KS_VIU.json`），格式与外部配置文件完全一致；启动/切换预设时加载（`UdsConfigService.cs:108`）
- 根对象 `UdsServiceRootConfig`（`UdsConfigModels.cs:8`）：`Connection` / `ParameterPreset` / `CmdPresets` / `DtcDescriptions` / `Version` / `LastModified` / `Description`（**不含服务目录段**——目录固定来自内嵌资源 `Files.Uds_BuiltinStandardServices.json`，旧文件中的 `Services` 段被反序列化忽略）

**`Connection`（`UdsConnectionConfig`，`UdsConfigModels.cs:38`）字段表**

| 字段 | 类型 | 默认 | ViewModel 消费 |
|---|---|---|---|
| `RequestCanId` | string | `0x7E4` | `VM:2280`（校验通过才赋值） |
| `ResponseCanId` | string | `0x7EC` | `VM:2284` |
| `FunctionCanId` | string | `0x7DF` | `VM:2288` |
| `SecurityAlgorithm` | string | `B70KSVDC` | `Enum.TryParse<OemType>`（`VM:2296`） |
| `SessionTimeoutSeconds` | int | `5` | `>0` 才覆盖，否则回落 5（`VM:2302`） |
| `FdFrame` | bool | `true` | `_configuredFdFrame` → `AsyncOpen useCanFd`（`VM:2307`/`:345`） |
| `FdBrs` | bool | `true` | `_configuredFdBrs` → `AsyncOpen bitRateSwitch`（`VM:2308`） |
| `P2TimeoutMs` | int | `50` | 协议栈 Phase 0 超时（`UdsProtocolStack.cs:466`） |
| `P2StarTimeoutMs` | int | `5000` | 0x11/0x3E 超时（`:464`/`:465`） |
| `N_BsTimeoutMs` / `N_CrTimeoutMs` | int | `75` / `75` | ISO-TP 层 |
| `STminMs` / `BlockSize` | int | `10` / `0`（不限制） | 流控帧参数 |
| `EnabledServices` | `List<string>?` | `null` | `IsServiceEnabled(sid)`：null 或空=全部启用（`UdsConfigModels.cs:101`） |

**`Services` 段（已删除）**：旧版配置文件的 `Services` 段（`Sid`/`DisplayName`/`SubFunctionId`/`Did`/`DataPayload`）已整体删除——服务目录固定来自内嵌 JSON 资源 `Files.Uds_BuiltinStandardServices.json`，服务状态（子功能/DID/净荷）由服务默认链填充：加载配置后 `SelectedService` **重置为目录第一项（0x10）**，`PopulateSubFunctionOptions`/`PopulateDidPresets` 按该服务恢复默认子功能与默认 DID 预设（`VM:2255`）。旧 JSON 中的 `Services` 段作为未知属性被 `System.Text.Json` 静默忽略（向后兼容，不报错不生效）；标准模板导出亦不生成该段（`UdsConfigService.cs:303` `BuildTemplateConfig`）。

**`ParameterPreset`（`:130`）**：键为 `"0x22"`/`"0x2E"`/`"0x2F"`/`"0x31"`；`0x22` 为 `UdsParameterPresetJson`（`IsDefault` + `DataIdentifier{DataIdentifier, DidDescription}`），写类服务额外含 `DefaultValue`（`UdsWriteParameterPresetJson`，`:225`）。VM 侧 `PopulateDidPresets` 解析 DID 十六进制，失败则 `DataIdentifier = 0` 并 Warn（`VM:1623-1630`），并优先选中 `IsDefault` 项（`:1635`）。

**`CmdPresets`（`:25`）— `$Cmd:` 格式**

```
$Cmd:{cmd1},{cmd2},...,{name}
```
- 前缀 `$Cmd:` 必需（大小写不敏感，`UdsConfigModels.cs:269`）
- 逗号分隔；**最后一个字段为序列名**，其余为连续十六进制字节流（长度必须为偶数，`:295`）
- 至少 1 条命令 + 1 个名称，否则 `TryParse` 返回 `null`（`:279`）；解析失败的单条命令被丢弃，全部失败则整条返回 `null`（`:290`）
- 模板默认值：`"$Cmd:1003,2701,解锁安全等级Level1"`（`UdsConfigService.cs:280`）

**`DtcDescriptions`（`UdsServiceRootConfig.cs:24`）— DTC 描述库**

| 字段 | 类型 | 说明 |
|---|---|---|
| `Code` | string | DTC 3 字节十六进制码（6 字符，运行时查表键；非法/空条目加载时跳过，同码保留首条） |
| `Name` / `NameEn` | string | 中文 / 英文名称（`Describe` 优先中文，缺失回退英文） |
| `FaultType` | string | 故障属性（开路/短路/过流/粘连/电压故障/网络故障…），显示为「名称（属性）」 |
| `Level` / `Effect` / `Causes` / `Repair` / `Note` | string | 故障等级 / 影响 / 可能原因 / 维修建议 / 备注（当前仅随配置承载，日志解析只用 `Name`+`FaultType`） |

- 生效时机：`UdsConfigService.AsyncLoadConfig` 通过门禁后整体替换 `DtcDescriptionCatalog.Update(DtcDescriptions)`（`UdsConfigService.cs:186`），查表随 ECU 预设（VIU/VDC）切换；配置未加载或条目缺失时返回空，调用方回退「未定义的故障码」。
- 消费点：`UdsLogEntry.BuildDtcDetailLines`（0x19 0x02/0x0A 逐条 DTC 列表）与 `ReadDtcInfoHandler`（DTC 列表/快照/扩展数据）；快照类（0x04/0x06）不按 DTC 列表计数。
- 未配置该节时按空库处理（默认值 `new List<DtcDescriptionEntry>()`），旧配置文件可直接加载。

**配置示例**

```json
{
  "Connection": {
    "RequestCanId": "0x725", "ResponseCanId": "0x7A5", "FunctionCanId": "0x7DF",
    "SecurityAlgorithm": "B70KSVIU", "SessionTimeoutSeconds": 5,
    "FdFrame": true, "FdBrs": true,
    "P2TimeoutMs": 50, "P2StarTimeoutMs": 5000, "STminMs": 10, "BlockSize": 0,
    "EnabledServices": ["0x10", "0x22", "0x27", "0x2E"]
  },
  "ParameterPreset": {
    "0x22": [ { "IsDefault": true, "DataIdentifier": { "DataIdentifier": "0xF195", "DidDescription": "ECUSoftwareVersionNumber" } } ],
    "0x2E": [ { "IsDefault": true, "DataIdentifier": { "DataIdentifier": "0xF190", "DidDescription": "VIN" }, "DefaultValue": "00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" } ]
  },
  "CmdPresets": ["$Cmd:1003,2701,解锁安全等级Level1"],
  "DtcDescriptions": [
    { "Code": "910023", "NameEn": "Left rear turn signal fault feedback", "Name": "左后转向灯故障反馈", "FaultType": "开路" }
  ],
  "Version": "1.0",
  "LastModified": "2025-01-01 00:00:00",
  "Description": "UDS 诊断服务配置"
}
```

### 5.2 导出配置

**导出源随「寻址配置」当前选中项变化**（`UdsConfigService.cs:202-244`）：

| 条件 | 导出内容 | 对话框标题 / 默认文件名 |
|---|---|---|
| 选中预设声明了 `EmbeddedConfig` 且该内嵌资源可用（`IsPresetConfigAvailable` 为真） | 该预设的出厂配置（如 `Files.Uds_Config_B70KS_VIU.json`），`LastModified` 刷新为导出时刻 | 「导出预设配置 — {预设名}」/ `Uds_Config_{预设名}.json` |
| 选中预设无关联资源（含运行期动态新增的 CanIdSet）、未选中任何预设、资源缺失/为空/非法 JSON/读取异常 | 标准模板 `BuildTemplateConfig()`，**不含 Services 段**（服务目录固定来自内嵌 JSON 资源），含 4 组 DID 预设、1 条 `$Cmd` | 「导出 UDS 配置模板」/ `Uds_Config_Template.json` |

- 回退决策在**服务层内部**完成且与写文件同一次调用：先解析导出源（纯内存）再落盘，故写失败不会被误判为"资源不可用"而二次改写成模板（VM 侧不回退重试）。
- 回退仅记 Warn 日志（`UdsConfigService.cs:223-224`），**无 UI 提示**（与既有"失败仅落日志"约定一致）。
- **导出是只读操作**：不合并当前 UI 修改，也不改内存 `_config`（两种来源均如此，`UdsConfigService.cs:202-244`、`IUdsConfigService.cs:32-49`）。
- 覆盖测试：服务层 `UdsConfigServiceTests`（资源可用导出预设内容 / `LastModified` 刷新 / 资源缺失·为空·非法 JSON·读取异常四类回退 / 可用性探测正反用例 / 只读性）；VM 层 `UdsToolViewModelTests`（资源名原样透传 · 无资源传 null · 失败不二次调用 · `_configLock` 串行化）、`UdsToolViewAcceptanceTests`（配置锁 finally 释放契约）。

### 5.3 编码与序列化

- 读：`File.ReadAllTextAsync(filePath, Encoding.UTF8)`（`UdsConfigService.cs:81`）；写：`File.WriteAllTextAsync(target, json, Encoding.UTF8)`（`:118`/`:147`）——**UTF-8 无 BOM**，符合 Coding §1.2。
- 序列化选项（`:54`）：`WriteIndented = true`、`PropertyNamingPolicy = null`（保持 Pascal 字段名）、`WhenWritingNull` 忽略 null、`UnsafeRelaxedJsonEscaping`（中文不转义）。
- 防御：JSON 显式 `null` 会覆盖默认值，故加载后对 `Connection`/`ParameterPreset`/`CmdPresets` 逐一 `??= new()`（`:87-90`）。
- `CurrentConfig` 每次访问返回 JSON 往返深拷贝，外部修改不影响服务内部状态（`:36`）。

### 5.4 校验规则

| 对象 | 规则 | 违规处理 | 位置 |
|---|---|---|---|
| CAN ID（UI/配置） | 必须 `0x`/`0X` 前缀；有效十六进制；`0 < 值 ≤ 0x1FFFFFFF` | 加载时保留当前值 + Warn；打开协议栈时拒绝打开 + Warn | `VM:600`、`:2279`、`:328` |
| CAN ID 热更新 | 解析结果任一为 0 则跳过 | Warn，不调 `UpdateAddresses` | `VM:720` |
| CAN 通道 | `GetConnectedChannel() >= 0` | 返回 false，栈不打开 | `VM:337` |
| DID | 非空且可解析；`0x0000` 为 ISO 保留值 | Validation 日志 + 中止请求 | `VM:1747`、`:1764` |
| DID 预设 | 十六进制可解析 | `DataIdentifier = 0` + Warn；批量执行时跳过 | `VM:1623`、`:2097` |
| 自定义 DID | 3 位补齐为 4 位，统一 `0x` + 大写 | 无效格式回退到预设值 | `VM:1599`、`:1455` |
| 净荷 HEX（用户输入） | 空白分隔 token 必须各自可解析为字节（`HexPayload.Parse`） | 非法 token **不静默置 0x00**：手动发送 → `Validation` 诊断日志 + 中止请求；批量 → 循环前整体阻断 | `VM:1848-1863`、`:2130-2147` |
| 净荷 HEX（配置 `DefaultValue`） | 允许 `0x` 前缀（UDS 报文惯例，合法预期输入） | 载入 UI 前经 `HexPayload.Normalize` 归一化为「无前缀、大写两位、空格分隔」；无法解析的 token 原样保留 → 后续按上行规则判非法 | `VM:1705-1711`、`HexPayload.cs` |
| 净荷长度 | ≤ 256 字节 | 由 `HexByteInputBehavior MaxBytes="256"` 在输入层限制 | `xaml:754` |
| 服务使能 | `EnabledServices` 未包含该 SID | 协议栈 Phase 0 返回 `ValidationError`「服务 0xXX 未在配置中启用」 | `UdsProtocolStack.cs:441-450` |
| CanIdSets 预设 | 上限 20 组 | 达上限不新增，仅 Warn，当前 CAN ID 仍有效 | `VM:2440`、`:2456` |
| 命令序列 | `$Cmd:` 前缀 + ≥2 字段 + 偶数长度 HEX | `TryParse` 返回 null，该条不进入下拉 | `UdsConfigModels.cs:263-305` |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望 |
|---|---|---|---|
| AC-01 | Mock 四依赖，`GetConnectionSnapshot` 返回未连接 | 构造 VM | `ServiceDescriptors.Count == 12`；`CanIdSets.Count == 2`；`SelectedService.Sid == 0x27`；`DiagnosticLog` 空；`AttachObserver(vm)` 调用 1 次 |
| AC-02 | `IsAvailable=false`，快照 `Unavailable` | 构造 VM | 不抛异常；`IsCanConnected=false`；`ConnectedChannelName == "—"`；`IsCanAvailable=false` |
| AC-03 | VM 已创建 | 任一构造参数传 `null` | 抛 `ArgumentNullException`，`ParameterName` 分别为 `log`/`canManager`/`udsStack`/`configService` |
| AC-04 | 快照 `(KVASER, true, 3, "Channel 3")` | 调 `RefreshCanStatus()` | `CanDriverType==KVASER`；`IsCanConnected=true`；`CanStatusDisplay == "KVASER-Channel 3"` |
| AC-05 | 快照通道 `-1` | 调 `RefreshCanStatus()` | `CanStatusDisplay == "未连接"`；`IsCanConnected=false` |
| AC-06 | `GetConnectedChannel()=0`，`AsyncOpen` 返回 true | 快照置已连接后 `RefreshCanStatus()` | 2s 内 `IsUdsStackOpen==true`；`AsyncOpen` 被调 1 次；`SetS3Timeout(5s)` 被调 |
| AC-07 | 同 AC-06，`AsyncOpen` 返回 false | 同上 | `IsUdsStackOpen==false`；`SendUdsCommand.CanExecute()==false`；记录 Warn |
| AC-08 | `RequestCanId` 置 `"7E4"`（缺 `0x` 前缀） | 触发连接 | 不调 `AsyncOpen`；`IsUdsStackOpen==false`；Warn 含「CAN ID 无效」 |
| AC-09 | 已连接且栈打开 | 设 `IsCanConnected=false` | 2s 内 `IsUdsStackOpen==false`；`AsyncClose` 被调；`IsTesterPresentRunning==false` |
| AC-10 | 栈打开，`SelectedService=0x22` | 读 `SendUdsCommand.CanExecute(null)` | `true`；随后 `IsCanConnected=false` → `false` |
| AC-11 | 栈打开 | 设 `IsSending=true` | `SendUdsCommand.CanExecute()==false`；`CanExecuteChanged` 被触发（≤150ms 内可观测） |
| AC-12 | 栈打开，DID 预设 2 条 | 设 `IsBatchSending=true` | `BatchSendDidsCommand.CanExecute()==true`（可点击停止）；`BatchSendButtonText == "停止执行"` |
| AC-13 | 切换 `SelectedService` 到 0x22 | 读 `DataPayloadWatermark` | 含 `$22` 与 `按标识符读取`；0x27 时含 `安全访问` |
| AC-14 | 切到 0x14 | 读 `SubFunctionOptions` | 空集合；切到 0x10 时非空 |
| AC-15 | 切到 0x27 | 读 `SubFunctionOptions` | 恰 3 项，`Value` 为 RequestSeed 奇数等级（无偶数 SendKey） |
| AC-16 | 切到 0x10 | 读 `SelectedSubFunction` | 默认选中 `SessionType.Extended`（0x03）；0x2F 默认 `ShortTermAdjustment`（0x03） |
| AC-17 | VM 已创建 | 选中 `CanIdSets[1]` | `RequestCanId/ResponseCanId/FunctionCanId` 等于该组三值 |
| AC-18 | VM 已创建 | 设 `SelectedCanIdSet = null` | 三个 CAN ID 保持原值；记录 Warn |
| AC-19 | 栈已打开 | 切换 `SelectedCanIdSet` | `UpdateAddresses(tx, rx, func)` 恰调 1 次（非 3 次） |
| AC-20 | VM 已创建 | `CustomDidInput="F190"` → 执行 `CommitCustomDidCommand` | `CustomDid == "0xF190"`；`IsDidDropDownOpen==false` |
| AC-21 | 同上 | 输入 `"F90"` / `"0xf190"` / `""` | 分别得 `"0x0F90"` / `"0xF190"` / `string.Empty` |
| AC-22 | 栈打开，服务 0x22，未选 DID 且无自定义 | 调 `AsyncSendUdsRequestCore` | 3s 内出现日志：`Status==Validation`、`StatusDetail=="DID标识符未指定"`、`RequestData=="01 22 AA AA AA AA AA AA"`；不调 `AsyncExecute` |
| AC-23 | 栈打开，服务 0x22，`CustomDid="0x0000"` | 同上 | 日志 `StatusDetail=="DID=0x0000为保留值，校验无效"`、`RequestData=="03 22 00 00 AA AA AA AA"` |
| AC-24 | 栈未打开（`IsUdsStackOpen=false`） | 调 `AsyncSendUdsRequestCore` | 追加 `Status==CanNotConnected` 日志；不调 `AsyncExecute` |
| AC-25 | 栈打开，服务 0x27 子功能 0x01 | 调 `AsyncSendUdsRequestCore` | `AsyncRequestSecurityAccess(RequestSeedLevel1, SelectedSecurityAlgorithm, token)` 调 1 次；`DataPayload` 被清空；不调 `AsyncExecute` |
| AC-26 | 栈打开，服务 0x2E，`IsAutoReadbackEnabled=true`，`AsyncExecute` 返回 Success | 发送一次 | `AsyncExecute` 共调 2 次：`(0x2E,…)` 与 `(0x22, null, 同 DID, null, …)` |
| AC-27 | 同上但 `IsAutoReadbackEnabled=false` | 发送一次 | `AsyncExecute` 仅调 1 次 |
| AC-28 | 0x22 + 3 个有效 DID 预设，`AsyncExecute` 全 Success | 调 `AsyncBatchSendDids` | `AsyncExecute(0x22, null, any, null, …)` 恰 3 次；`BatchProgressText == "0 / 3 / 3"`；`IsBatchSending==false`；`BatchSendButtonText=="批量执行"` |
| AC-29 | 0x2E + 1 个预设 `DefaultValue="AA BB CC"` | 调 `AsyncBatchSendDids` | `AsyncExecute` 的 payload 为 3 字节 `AA BB CC` |
| AC-30 | 0x22 + 3 个预设，`AsyncExecute` 全返回 `Success=false, NrcCode=0x31`（2 条时） | 调 `AsyncBatchSendDids` | `BatchFailedCount==2`、`BatchSucceededCount==0`、`BatchProgressText=="2 / 0 / 2"` |
| AC-31 | 预设含 `DataIdentifier="0000"`（3 条中第 2 条） | 调 `AsyncBatchSendDids` | `AsyncExecute` 仅 2 次；跳过项记 Warn |
| AC-32 | 服务 0x10（不需 DID） | 调 `AsyncBatchSendDids` | `AsyncExecute` 从不调用 |
| AC-33 | 无 DID 预设 | 调 `AsyncBatchSendDids` | `AsyncExecute` 从不调用 |
| AC-34 | `IsOpen=false` + 有预设 | 调 `AsyncBatchSendDids` | `AsyncExecute` 从不调用；Warn「无法开始批量执行」 |
| AC-35 | 0x22 + 5 个预设，首次 `AsyncExecute` 回调内取消 `_batchCts` | 调 `AsyncBatchSendDids` | 不向外抛异常；`IsBatchSending==false`；`BatchProgressText=="0 / 1 / 5"` |
| AC-36 | 0x22 + 5 个预设，首次回调内切换 `SelectedService` 到 0x10 | 调 `AsyncBatchSendDids` | `IsBatchSending==false`；`BatchProgressText=="0 / 0 / 0"`（`ResetBatchProgressDisplay`） |
| AC-37 | 栈打开，序列 `$Cmd:1003,2201F190,2201F191,测试序列`，`AsyncChangeSession` 返回 `Success=false` | 调 `AsyncExecuteCmdCommand` | `AsyncExecuteRaw` **从不调用**；Warn 含「序列中止」；诊断日志**不追加** VM 合成错误行（失败由协议栈 DiagnosticEvent 呈现） |
| AC-38 | 序列 `$Cmd:2201F190,2201F191,2201F192,测试序列`，第 2 条 `Success=false` | 调 `AsyncExecuteCmdCommand` | `AsyncExecuteRaw` 恰 2 次（第 3 条不执行） |
| AC-39 | 序列 `$Cmd:1003,2201F190,测试序列`，全部成功 | 调 `AsyncExecuteCmdCommand` | `AsyncChangeSession` 1 次 + `AsyncExecuteRaw` 1 次；Info「命令序列执行完成」 |
| AC-40 | 序列含 `2701` | 调 `AsyncExecuteCmdCommand` | 走 `AsyncRequestSecurityAccess`（非 `AsyncExecuteRaw`），参数为当前 `SelectedSecurityAlgorithm` |
| AC-41 | `IsOpen=false` | 设 `IsTesterPresentRunning=true` | `AsyncStartTesterPresent` 不调用；`IsTesterPresentRunning` 回退为 `false`；Warn「协议栈未打开」 |
| AC-42 | `IsOpen=true` | 设 `IsTesterPresentRunning=true` | `AsyncStartTesterPresent(3s)` 调 1 次；再置 false → `AsyncStopTesterPresent` 调 1 次 |
| AC-43 | `IsOpen=true`，`AsyncStartTesterPresent` 抛异常，`IsTesterPresentRunning`(stack)=false | 设 `IsTesterPresentRunning=true` | 记 Error；属性回退为 `false` |
| AC-44 | mock `AsyncExportConfig` 返回 true，分别以 `null` 与 `"Files.Uds_Config_B70KS_VIU.json"` 调用 | 调 `AsyncExportConfigCore(presetResource, @"C:\temp\t.json")` | 返回 `true`；服务收到的资源名与调用方一致（`null` 保持 `null`）、路径完全相同；`CurrentConfig` 不变 |
| AC-45 | 服务返回 false（含预设资源不可用的回退路径） | 同上 | 返回 `false`；记 Warn；服务**仅被调用 1 次**（VM 不做二次模板回退写入） |
| AC-46 | 外部先 `_configLock.WaitAsync()` 持锁 | 调 `AsyncExportConfigCore` | 150ms 后 `Task.IsCompleted==false`；释放锁后 5s 内返回 `true` |
| AC-47 | 已连接且栈打开，请求挂起在门闩 | 调 `OnNavigatedFrom(ctx)` | 传入 `AsyncExecute` 的 `CancellationToken.IsCancellationRequested==true`；**不得记录任何 Error** |
| AC-48 | 同上，取消后再 `OnNavigatedTo` 并发新请求 | 连续两次发送 | 收集到 2 个令牌；`tokens[0]` 已取消、`tokens[1]` 未取消 |
| AC-49 | VM 已创建 | 读 `KeepAlive` / `IsNavigationTarget(ctx)` | 均为 `true` |
| AC-50 | VM 已创建 | 调 `Destroy()` | 不抛异常；`DetachObserver(vm)` 1 次；`StackError -=` 至少 1 次；连续调 2 次仍不抛 |
| AC-51 | VM 已创建 | `Mock.Raise(StackError, new UdsStackError{Message="测试错误"})` | ≤200ms 内 `DiagnosticLog` 含该 StatusDetail 的条目；`Service=="Stack"`（协议栈级错误不借用选中服务 SID）、`Direction=="—"`、标题显示 `[ Protocol Stack ]`（默认 Kind=DiagnosticError） |
| AC-52 | VM 已创建 | 连续 `AddDiagnosticLog` 2100 条 | `DiagnosticLog.Count == 2000`；`DiagnosticLog[0].StatusDetail == "entry-100"` |
| AC-53 | VM 已创建 | 连续添加 100 条 | `Count == 100`（不裁剪） |
| AC-54 | 日志中有 2 条 | 执行 `ClearLogCommand` | `DiagnosticLog` 为空 |
| AC-57 | 配置 JSON 中 `RequestCanId="7E4"`（非法）、其余合法 | 执行加载 | `RequestCanId` 保留原值 + Warn；`ResponseCanId`/`FunctionCanId` 被更新；`UpdateStackAddressesIfOpen` 仅触发 1 次 |
| AC-58 | 配置 `SessionTimeoutSeconds=0` | 加载后触发连接 | `SetS3Timeout(TimeSpan.FromSeconds(5))` |
| AC-59 | 执行配置加载（JSON 不含服务状态段） | 执行加载 | `SelectedService.Sid==0x10`（重置为目录第一项）；`SelectedSubFunction.Value==0x03`（Extended 默认）；`CustomDid`/`DataPayload` 按该服务默认链（无则保持空） |
| AC-60 | 配置 CAN ID 组不在 `CanIdSets` 中且当前 20 组已满 | 执行加载 | 不新增项；`SelectedCanIdSet` 不变为 null；Warn 含「已达上限」 |
| AC-61 | 配置 `CmdPresets` 含 1 条合法 + 1 条 `"1003,2701,x"`（缺前缀） | 执行加载 | `CmdCommandOptions.Count == 1`；`SelectedCmdCommand` 为该合法项 |
| AC-62 | 配置文件不存在 / JSON 语法错误 | 执行加载 | `AsyncLoadConfig` 返回 false；Warn；UI 状态完全不变；`_configLock` 已释放（可立即再次导出） |
| AC-63 | 服务 0x14，`DataPayload` 为空 | 读 `UdsRequestPrefix` | `"14 FF FF FF"`；`DataPayload` 对 0x14 无效（输入框禁用且忽略，仅发送下拉选中的 DTC 组） |
| AC-64 | 服务 0x19 子功能非 0x0A，`DataPayload` 为空 | 读 `UdsRequestPrefix` | 形如 `"19 02 00"`；子功能 0x0A 时无尾随 `00` |
| AC-65 | 服务 0x2F，DID=0xFDA0，子功能 0x03 | 读 `UdsRequestPrefix` | `"2F FD A0 03"`（DID 在子功能之前，逆序） |
| AC-66 | 服务 0x2E，DID=0xF190，子功能为 null | 读 `UdsRequestPrefix` | `"2E F1 90"` |
| AC-67 | `DataPayload="12 34 56"`，`CaretIndex=6` | 读 `CaretBytePosition` | `"2"`（光标前空格数）；`DataPayload` 为空时返回 `string.Empty` |
| AC-67b | `DataPayload="12 34 56"`，`CaretIndex=6` | 读 `CaretIndicatorText` | `"@2"`（含 `@` 前缀）；空负载时返回 `string.Empty` 不显示裸 `@` |
| AC-68 | 手动发送在途（`_sendLock` 被占） | 立即调 `AsyncBatchSendDids` | 直接返回，不调 `AsyncExecute`，`IsBatchSending` 保持 false |
| AC-69 | 连接成功打开协议栈（`AsyncOpen` 成功且 `IsOpen=true`）→ 断开连接 | 打开后 `IsTesterPresentRunning==true` 且 `AsyncStartTesterPresent(3s)` 恰 1 次；断开后 `IsTesterPresentRunning==false` |
| AC-70 | VM 已创建 | `Mock.Raise(StackError, new UdsStackError{Message="CAN 通道断开: Ch=0", Kind=ChannelError})` | `DiagnosticLog` 无新增条目；文件 Error 恰 1 次（通道断开不进诊断日志） |
| AC-71 | 栈打开，序列 `$Cmd:2201F190,测试序列`，`AsyncExecuteRaw` 返回 `Success=false`（Mock 不触发 DiagnosticEvent） | 调 `AsyncExecuteCmdCommand` | `DiagnosticLog` 无 VM 合成错误行（失败由协议栈 DiagnosticEvent 呈现，不重复） |
| AC-72 | 外部配置 Connection 三元组与内嵌资源 `Files.Uds_BuiltinCanIdPresets.json` 任一预设数值匹配 / 均不匹配（含非法 CanId） | 调 `UdsConfigService.AsyncLoadConfig`（`UdsConfigServiceTests`，provider Mock 控制决策） | 匹配 → 正常加载；不匹配 → 返回 false、`CurrentConfig` 保持原值（外部数据不泄露）；provider 解析/匹配细节见 `AppConfigUdsCanIdConfigProviderTests`（含真实内嵌资源反序列化契约测试） |
| AC-73 | VM 已创建（预设 name 为 OemType 同名，如 B70KSVIU/B70KSVDC） | ① 切换 `SelectedCanIdSet` 至另一预设；② 手动改 `SelectedSecurityAlgorithm`；③ 切换至非 OemType 名字预设 | ① `SelectedSecurityAlgorithm` 变为同名算法（单向联动）；② 寻址预设与 CAN ID 不受影响（反向不联动）；③ 算法保持当前值（非 OemType 名字不联动，CAN ID 正常切换） |
| AC-74 | ① 首次 `OnNavigatedTo`（`AsyncLoadEmbeddedConfig` Mock 返回 true + 标记配置）；② 用户切换 `SelectedCanIdSet` 至含 `EmbeddedConfigResource` 的预设；③ 批量恢复期（外部配置加载触发的 `SyncSelectedCanIdSet`）；④ `AsyncLoadEmbeddedConfig` 返回 false（资源缺失/JSON 错误/门禁拒绝）；⑤ 无任何预设含 `EmbeddedConfigResource` | ①②③④⑤ 分别构造后观察 | ① 出厂默认配置恢复到 UI（标记服务/CanId/算法出现），`_defaultConfigLoaded` 置位后二次导航不再触发；② 预设关联的整套配置（DID 预设/命令序列）联动加载；③ **不**触发嵌入式加载（外部配置加载结果不被预设配置覆盖）；④ Warn 且 UI 状态不变；⑤ 保持模板默认（Debug 日志）。服务层细节见 `UdsConfigServiceTests`（资源读取/BOM 剥离/门禁）与 `AppConfigUdsCanIdConfigProviderTests`（`embeddedConfig` 属性解析与空配置返回空集合） |
| AC-75 | Provider 返回空预设集合（内嵌资源未配置/全部非法/缺失/格式错误） | 构造 VM（`UdsToolViewModelTests.Constructor_EmptyProviderPresets_...`）；provider 各空场景（`AppConfigUdsCanIdConfigProviderTests`） | VM 构造不抛异常；`CanIdSets` 为空、`SelectedCanIdSet` 为 null、算法保持默认 B70KSVIU（**不执行联动**）、不加载嵌入式出厂配置、CAN ID 属性保持模板默认（手动输入仍可用）；provider 侧 `GetBuiltInPresets` 各空场景返回空集合、`IsMatch` 恒 false（门禁拒绝外部配置加载） |
| AC-76 | 栈打开，`AsyncExecute` 正响应（适配器 Mock 返回 `62 F1 90 01`） | 订阅 `DiagnosticEvent` 收集条目 | 恰 2 条且同 `PendingId`：第 1 条 `Status=Pending`（请求列非空、响应列空），第 2 条 `Status=Positive`（响应列补全）——两阶段发布（`UdsProtocolStackTests.ExecuteAsync_TwoPhasePublish_...`） |
| AC-77 | 栈打开，`AsyncExecute` 适配器超时 / SPR 功能寻址请求 / 发送前失败（0x60） | 同 AC-76 订阅收集 | 超时：Pending → Timeout 同 ID 补全；SPR：单事件无 Pending（`PendingId=0`）；发送前失败：单事件无 Pending——防悬挂（`UdsProtocolStackTests`） |
| AC-78 | VM 已创建，`Mock.Raise(DiagnosticEvent, PendingId=1)` 上屏 Pending 行 → 再 `Raise` 同 `PendingId=1` 正响应 | 观察 `DiagnosticLog` | 行数保持 1、同一 `UdsLogEntry` 实例原地补全（`Status=Positive`、响应列填充）；清空日志后再 `Raise` 同 ID 完成 → 回退新行追加不丢失（`UdsToolViewModelTests.DiagnosticEvent_...`） |
| AC-79 | 栈打开，服务 0x2E + 合法 DID，`DataPayload="01 ZZ 03"` | 调 `AsyncSendUdsRequestCore` | 不调 `AsyncExecute`（发送被阻断）；`DiagnosticLog` 追加 `Status=Validation` 行——**不再有**「置 0x00 后照发」（`HexPayloadTests.Parse_...` 覆盖解析契约） |
| AC-80 | 栈打开，写入类服务（如 0x2E）批量，某预设 `DefaultValue` 为畸形 token（如 `"10 0xZZ"`） | 调 `AsyncBatchSendDids` | 循环前即整体阻断：不调 `AsyncExecute`（0 次）、`IsBatchSending` 保持 false、`DiagnosticLog` 追加 `Status=Validation` 行、`_sendLock` 正常释放 |
| AC-81 | 配置预设 `DefaultValue="0x1F 0x2E"`（合法预期写法） | 调 `PopulateDidPresets`（经服务切换） | `SelectedDidPreset.DefaultValue=="1F 2E"`；`DataPayload=="1F 2E"`（载入即归一化，不被 `HexByteInputBehavior` 过滤成 `01 F 0x 2E`）；发送净荷为 2 字节 `1F 2E`（`HexPayloadTests.Normalize_...`） |
| AC-82 | `UdsLogEntry.Timestamp="12:34:56.789"` | 读 `TimeDisplay` | 原样返回 `"12:34:56.789"`（含毫秒，不再按 `.` 截断）；空时间返回空串（`UdsLogEntryTests`） |
| AC-83 | `Direction="7E4(dlc=8)→7EC(dlc=8)"` | 读 `RequestCanId`/`ResponseCanId` | 分别为 `"7E4"`/`"7EC"`；`Direction=">>>"`（无箭头）或空串 → 两者均为空串（`UdsLogEntryTests`） |
| AC-84 | `RequestData="10 03 01 02 03 04 05 06 07 08 09"`、`ResponseData="50 03"` | 读 `RequestDataLines`/`RequestDataLength` | 请求按 8 字节换行（首行 `10 03 01 02 03 04 05 06`、次行 `07 08 09`），长度 11；响应单行，长度 2；非法 token 不计入长度（`UdsLogEntryTests`） |
| AC-85 | `Service="0x10"`、`RequestData="10 03"`；`Service="0x11"`；`Service="0xAA"`（未登记） | 读 `ServiceDescription` | 依次 `"< Diagnostic Session Control ---> 扩展会话 >"`、`"< ECU Reset >"`、`"0xAA"`；`Service` 为短串/空时返回空串（`UdsLogEntryTests`） |
| AC-86 | `Service="0x27"`，`RequestData` 子功能 01/02/03/04 | 读 `ServiceDescription` | 依次 `"< Security Access ---> 安全访问0x01请求种子 >"`/`安全访问0x02验证密钥`/`安全访问0x03请求种子`/`安全访问0x04验证密钥`；`27 61` → `安全访问0x61请求种子`（直接展示报文中子功能字节的十六进制值，不再换算安全等级，`UdsLogEntryTests`） |
| AC-87 | `UdsTiming.GetValidCanFdLength(length)`，length 取 0/8/9/12/33/34/36/48/49/65 | 调用静态方法 | 依次返回 0/8/12/12/48/48/48/48/64/64（≥length 的最小合法 CAN FD 长度；>64 截到 64，`IsoTpFrameParserTests`） |
| AC-88 | FD 模式编码 34B 净荷（0x27 02 + 32B 密钥） | `IsoTpFrameEncoder.EncodeSingleFrame(data, fdFrame:true)` | 帧长 48（SF escape：`00 22 …`），尾部以 `UdsTiming.CanFdPaddingByte` 填充；`FormatIsoTpFrames` 兜底渲染同样输出 48 字节（`IsoTpFrameParserTests`/`UdsMessageFormatterTests`） |
| AC-89 | 栈打开，适配器连续返回 `7F 22 78` ×3 后返回 `62 F1 90 01` | 订阅 `DiagnosticEvent` 收集条目，比较 `PendingId` 与 `ResponseData` | 首条 Pending（PendingId=X）之后每次 0x78 追加一条 `Status=Pending` 且 `PendingId=X` 的进度事件，响应列已含此前全部 RX 帧；最终 `Status=Positive` 事件 `PendingId=X`，响应列包含 3 段 0x78 + 最终正响应；VM 侧同 ID 只保留一行（`UdsProtocolStackTests.ExecuteAsync_Nrc78_PublishesProgressPerPendingWithSamePendingId` / `UdsLogEntryTests.ResponseFrameRows_ResponsePendingSegment_FlaggedAndKept`） |

### 6.2 边界与异常场景

| 场景 | 构造方式 | 期望行为 | 依据 |
|---|---|---|---|
| `AsyncOpen` 失败 | Mock 返回 false | `IsUdsStackOpen=false`；三个执行命令全部禁用；不调 `SetS3Timeout`；Warn | `VM:347`、`:288` |
| `SetS3Timeout` 抛异常 | Mock throw | 仅 Warn，`IsUdsStackOpen` 仍为 true（打开成功不回滚） | `VM:355-358` |
| 通道号 `-1` | `GetConnectedChannel()=-1` | 不调 `AsyncOpen`；Warn「无法获取已连接的 CAN 通道」 | `VM:337` |
| 命令序列失败中止 | 任一条 `Success=false` 或返回 null | 立刻 break，后续命令不执行；**不追加** VM 合成错误日志行（失败由协议栈 DiagnosticEvent 呈现，Warn 记序列中止上下文）；见 AC-71 | `VM:1925-1941` |
| 命令序列取消 | 执行中 `OnNavigatedFrom` | 抛 OCE 被捕获，记 **Info**（非 Error）；`IsSending` 复位；锁释放 | `VM:1892`、`:1953-1957` |
| NRC 0x78 重试 | 协议栈连续返回 `7F xx 78` | ISO 14229-2 语义：每次收到 0x78（含 ECU 连发）重启 P2* 窗口继续等待、不重发请求、不设次数上限；每次 0x78 按同一 `PendingId` 即时刷新 Pending 行（阶段 1.5，响应列同步追加本次 0x78 帧）；仅当 P2* 窗口内 ECU 无任何响应（含后续 0x78）→ 传输层窗口超时 → `TimeoutException` → `Status=Timeout`；P2* 窗口初值取连接配置 `P2StarTimeoutMs`，收到 0x50 正响应后按 ECU 广播的 P2*ServerMax（字节 4-5，单位 10ms）覆盖 | `UdsProtocolStack.cs:605-616`（策略构建 `:190-193`）、`:663-668`（时序采纳 `:727-747`）、`:1212-1245`（阶段 1.5） |
| 三阶段发布（UI 时效性） | 单条/批量/命令序列请求进入传输（含 0x78 长等待） | 阶段一 Pending 行发送即上屏（`StatusDisplay=Pending`、蓝色中性徽标、响应列空）；阶段 1.5 每次 0x78 按同一 `PendingId` 原位刷新帧日志（状态保持 Pending，不新增行）；阶段二最终结果携带同一 `PendingId` 原行合并（不追加新行，行位置/滚动位置不变）；Pending 行被上限裁剪淘汰或日志已清空 → 完成事件回退为新行追加；取消路径对已上屏 Pending 行补全 `Timeout` 终态（防悬挂） | `UdsProtocolStack.cs:1073-1101`（阶段一）、`:1212-1245`（阶段 1.5）、`VM:1075-1118`（阶段 1.5/二原行合并） |
| 0x78 期间批量耗时 | 单条 DID 耗时远大于 P2(50ms) | 每条记 Info「耗时=Nms」，用于识别重发/等待 | `VM:2172-2173` |
| TesterPresent 竞态（快速连点） | 连续 true/false/true | 协议栈 `Start` 内部先 `Stop` 等旧循环退出，不出现双循环；UI 状态与 `_udsStack.IsTesterPresentRunning` 一致 | `UdsProtocolStack.cs:759`、`VM:2032` |
| TP 与诊断请求隔离 | TP 运行中发单条诊断 | TP 走功能寻址 `0x7DF` + `SuppressPositiveResponse`，不注册接收器，不占用 `_rxId` 响应队列 | `UdsProtocolStack.cs:809-814`、`:533-543` |
| CAN 断开时 TP 在跑 | 断开连接 | `AsyncClose` 内先 `AsyncStopTesterPresent`；`IsTesterPresentRunning=false` | `UdsProtocolStack.cs:224`、`VM:299` |
| CAN 通道连接→关闭 | 适配器 `OnChannelStatusChanged` 收到 Disconnected/Faulted | `ErrorOccurred(ChannelError)` → `StackError(Kind=ChannelError)`：仅记 Error 文件日志，**诊断日志列表不新增错误行**（总线生命周期事件非诊断结果） | `CanControllerAdapter.cs:397-408`、`UdsProtocolStack.cs:137-140`、`VM:205-207` |
| 传输层发送失败（单发/批量/序列/TP 心跳） | 总线满载、队列淘汰或硬件发送失败 | 适配器 `ErrorOccurred(DiagnosticError)` **只记文件日志、不发布 `StackError`**：单发/批量/序列由 `AsyncExecute` catch 的 `DiagnosticEvent` 产出唯一真实行（真实 SID/实测帧），不再额外出现"当前选中服务"的空错误行；TesterPresent 心跳仅文件日志，不按 3s 周期刷诊断行；`Kind=ChannelError` 路由不受影响 | `UdsProtocolStack.cs:153-169`、`:784-789` |
| 配置字段拼错 | `SecurityAlgorithm="XXX"` / DID `"F1G0"` | 算法：`TryParse` 失败保持当前值；DID：`DataIdentifier=0` + Warn，批量执行时跳过并计入 skipped | `VM:2296`、`:1623`、`:2097` |
| 净荷含非法 token | `"12 ZZ 34"` | `HexPayload.Parse` 判非法 → 记 Warn + `Validation` 诊断日志，**请求被阻断不发送**（M-1）；配置侧 `"0x1F"` 属合法预期输入，已由 `HexPayload.Normalize` 归一化，不进入该分支 | `Models/Uds/HexPayload.cs`、`VM:1848-1864` |
| `$Cmd` 奇数长度 HEX | `"$Cmd:100,name"` | 该条命令被丢弃；若无有效命令则整条预设不入下拉 | `UdsConfigModels.cs:295`、`:290` |
| 日志裁剪 | 超 2000 条 | `RemoveRangeBatch(overflow)` 移除头部，**逐条增量 `Remove` 通知（索引恒为 0，携被移除项），零 `Reset`**（H-1：避免日志饱和后每行一次 ListBox 行容器全量重建）；`count >= Count` 时退化为单次 `Reset` 整体清空 | `Globals/BatchObservableCollection.cs`、`VM:1069-1074` |
| 服务未启用 | `EnabledServices` 不含该 SID | 协议栈返回 `ValidationError`「服务 0xXX 未在配置中启用」→ 日志 `Status=Validation` | `UdsProtocolStack.cs:441-450` |
| 批量执行中栈被关闭 | 循环中途 `IsOpen=false` | 立即 break + Warn「批量执行中止 — 协议栈已关闭」，已完成进度保留 | `VM:2090-2094` |
| 批量停止打断在途请求（取消竞态） | 请求传输等待中点「停止」 | 协议栈 OCE 分支：返回 `TransportError="请求执行被取消"`、记 **Info**（不触发 StackError，不追加错误日志行）；已上屏的 Pending 行补全 `Status=Timeout` 终态（防悬挂「等待响应」）；VM 该条不计入 failed（已成功条目正常计数） | `UdsProtocolStack.cs:650-665`、`VM:1974-1978` |
| 0x27 / 0x11 请求取消 | 种子/密钥等待中停止批量；0x11 P3 复位等待中停止 | **0x27**：新增 OCE 分支，Pending 行补全 `Status=Timeout` + `TransportError="请求执行被取消"`，不再永久悬挂（与 AsyncExecute 同构）；**0x11**：P3 等待取消只终止等待，已发布的正响应行保持不变，不追加第二条终态行；VM 对同一 `PendingId` 的重复完成事件幂等丢弃 | `UdsProtocolStack.cs:748-761`、`:957-974`、`VM:1062-1096` |
| 单条 DID 抛非取消异常 | Mock 第 2 条 throw | 记 Error 后 `ok=false` 继续下一条（不中断整批） | `VM:2154-2159` |
| `Destroy` 时 TP 在跑且栈打开 | 直接 `Destroy()` | 后台 `Task.Run` 内先 `AsyncStopTesterPresent` 再 `AsyncClose`；UI 线程不阻塞 | `VM:2596-2617` |
| 重复 `Destroy` | 连调 2 次 | 不抛异常（`_sendLock`/`_configLock` Dispose 包裹在 try/catch） | `VM:2564-2565` |

### 6.3 可测性说明

**Mock 点（构造函数 5 个依赖，全部可替换）**

| 依赖 | Mock 建议 | 关键 Setup |
|---|---|---|
| `ILogService` | `MockBehavior.Loose` | 用 `Verify(l => l.Error(...), Times.Never)` 断言「取消不是故障」 |
| `ICanServiceManager` | `MockBehavior.Strict` | `GetConnectionSnapshot`（驱动状态注入）、`GetConnectedChannel`、`AttachObserver`/`DetachObserver`、`IsAvailable` |
| `IUdsProtocolStack` | `MockBehavior.Strict` | `IsOpen`、`AsyncOpen`、`AsyncClose`、`SetS3Timeout`、`AsyncExecute`、`AsyncExecuteRaw`、`AsyncChangeSession`、`AsyncRequestSecurityAccess`、`Start/AsyncStopTesterPresent`；事件用 `Mock.Raise` 触发 |
| `IUdsConfigService` | `MockBehavior.Strict` | `CurrentConfig`、`GetPresetsForService`、`GetCmdPresets`、`AsyncExportConfig`、`IsPresetConfigAvailable`、`AsyncLoadConfig`、`AsyncLoadEmbeddedConfig`（嵌入式配置加载 Mock，配合 Info 日志断言 UI 恢复） |
| `UdsErrorPresenterRegistry` | 直接 `new()`（内置策略在无参构造注册） | 错误文案生成（日志详情链移除后暂无 UI 消费） |

**测试基础设施**（`Allinone.Tests`，xUnit + Moq + FluentAssertions）

- `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync(...)`：VM 构造与属性变更需 UI 线程（`UdsToolViewModelTests.cs:31`/`:276`）。
- `WaitUntilAsync(condition, timeout, msg)`：等待 fire-and-forget 异步链（如 `IsUdsStackOpen`），避免断言窗口竞态（`Tests:980`）。
- `SetupCanConnectedMock()`：一次性铺齐「CAN 已连接 + AsyncOpen 成功 + SetS3Timeout」，Strict Mock 不报缺失（`Tests:965`）。
- 私有方法通过反射调用：`AsyncSendUdsRequest`（`Tests:747`）、`AsyncSendUdsRequestCore`（`:956`）、`AsyncBatchSendDids`（`:947`）、`AsyncExecuteCmdCommand`（`:1500`）、`PopulateDidPresets`/`PopulateCmdCommandOptions`（`:1030`/`:1513`）、`AddDiagnosticLog`（`:1626`）、`AsyncExportConfigCore`（`:1696`）；`_batchCts`/`_configLock` 通过 `GetField` 操作（`:1200`/`:1738`）。
- 纯函数直测 `UdsMessageFormatter`（`HexDisplayToBytes`/`BytesToHex`/`BytesToAscii`/`ParseHexToUInt`/`IsValidUdsSid`/`GetResponseEchoLength`/`StripIsoTpPci`），无需 VM（`Tests:43-267`）。
- **注意事项**：`DiagnosticLog` 跨线程添加为异步调度，断言前必须 `WaitUntilAsync(() => Count >= n)`（`Tests:1463`）；批量添加日志需放在**单个** Dispatcher operation 内，逐条 `InvokeAsync` 会触发嵌套消息泵导致栈溢出（`Tests:1639-1643`）。

**尚未被既有测试覆盖、建议新增的用例**：AC-19（热更新仅 1 次）、AC-26/27（`$2E BackRead` 回读）、AC-41~43（TesterPresent 三态回退）、AC-57~62（`AsyncLoadConfiguration` 恢复顺序与非法字段容错，需将 `OpenFileDialog` 抽出或直接测 `RestoreServiceStateFromConfig`）、AC-63~66（`BuildUdsRequestPrefix` 各 SID 分支）、AC-68（`_sendLock` 互斥）。

---

## 7. 更新记录（2026-08-20 · 批量 2F 页面卡滞修复 · 最终方案）

**问题**：批量执行 0x2F 等 DID 类服务时页面卡滞——批量循环全程编排在 UI 线程，每项日志逐条插入 `DiagnosticLog` 并经 `DataGridAutoScrollBehavior` 逐条触发 DataGrid `ScrollIntoView` 强制布局；叠加 2F 长控制状态响应文本（Wrap 换行测量）与 ECU 0x78 长挂起（单条最坏 15s），UI 线程被持续占满。

**最终方案（经三轮迭代定稿：保持逐行实时通知 + 消除卡滞因素）**：

| 组件 | 说明 | 文件 |
|---|---|---|
| `UdsLogEntry.CanIdDisplay` 物化 | 由「每次渲染执行 `Regex.Replace`」改为 `Direction` 写入时预计算缓存（`[GeneratedRegex]`），渲染零成本 | `Models/Uds/UdsLogEntry.cs` |
| `DispatcherThrottle` | UI 动作固定窗口（100ms）尾沿节流器：窗口内多次 Trigger 至多执行一次 action；Dispose 后不再执行 | `Globals/DispatcherThrottle.cs` |
| `DataGridAutoScrollBehavior` 改造 | 逐条 BeginInvoke 滚动 → `DispatcherThrottle` 合并滚动；智能滚动——仅当用户已处于（或接近）底部时才自动滚动，上翻查看历史不打断 | `Behaviors/DataGridAutoScrollBehavior.cs` |
| `BatchObservableCollection.AddRange` 语义 | Reset（DataGrid 全量重建旧行→跳转/闪烁）→ **逐条 Add 通知（带索引）**；多条目范围 Add 被 WPF `ListCollectionView` 拒绝（NotSupportedException），逐条 Add 两者兼顾 | `Globals/BatchObservableCollection.cs` |
| `BatchObservableCollection.RemoveRangeBatch` 语义（H-1） | 单次 `Reset`（日志饱和后每新增一行都要裁剪一次 → 逐行全量重建，DataGrid 卡顿）→ **逐条增量 `Remove` 通知（索引恒为 0，携被移除项）**，语义与 `ObservableCollection.RemoveItem` 一致（先改内部列表、再发通知）；`count >= Count` 仍走单次 `Reset` 整体清空 | `Globals/BatchObservableCollection.cs` |
| DataGrid 请求/响应列 3 行定高换行 | `RowHeight=48`（3 行定高，2026-08-26）+ `TextWrapping=Wrap` + 各列垂直居中；**请求列显示净荷 hex 流**（取消 8 字节分行 + 0xAA 填充，数据随列宽自然换行），响应列保持实际帧日志格式（8 字节/行 + 0xCC 填充，帧级证据）；两列经 `MaxLinesTextBlock`（`Controls/MaxLinesTextBlock.cs`，FullText/MaxLines 依赖属性 + FormattedText 测量 + 二分截断）实现"≤3 行完整显示 + 超出第 3 行末尾省略号"（WPF TextBlock 无 MaxLines、MeasureOverride 密封，原生高度截断不产生省略号），单元格 `ClipToBounds` 仅作 DPI 边缘纵深防御。定高而非自动增高：变高行迫使 VSP 走"估高-纠偏"（滚动抖动/翻历史测量风暴），统一定高恢复 O(1) 精确滚动偏移——批量执行实时追加 + 自动滚动零卡滞。状态列保持单行省略号 | `Views/UdsToolView.xaml` |

**日志行为（用户定稿）**：**逐行实时通知**——每条诊断日志立即写入 `DiagnosticLog`（单条 Add 通知，日志列表增量追加，无任何聚合/缓冲/定频冲刷）；性能靠上述"渲染成本治理"而非"通知节流"保证。

**迭代轨迹（备查）**：① 全量聚合（批量结束才见→数据迟滞）→ ② 定频冲刷 500ms（每次冲刷大量报文→Reset 全量重建跳转）→ ③ 逐条 Add 替代 Reset（ListCollectionView 崩溃→改逐行）→ ④ **最终：逐行直写 + 渲染治理**（`BatchCollectionBuffer` 组件已删除，不留死代码）。

**测试**：`BatchObservableCollectionTests`（+AddRange 逐条 Add 索引/零 Reset 断言、+RemoveRangeBatch 逐条 Remove 索引/零 Reset 与「count >= Count 走单次 Reset」边界）、`DispatcherThrottleTests`（4 例）、`UdsLogEntryTests`（5 例）、`UdsToolViewAcceptanceTests.Batch_LogsAppearLive_PerLine_DuringBatch`（批量挂起窗口内日志逐行出现）；全量回归 830/830。

---

## 8. 更新记录（2026-08-26 · app.config 关联嵌入式 JSON 配置资源）

**需求**：app.config 寻址预设增加 `embeddedConfig` 字段关联嵌入式 JSON 资源——应用启动时自动加载第一个含此属性的预设配置作为出厂默认；用户切换预设时联动加载对应嵌入式配置；无关联预设时保持模板默认（仍可手动加载外部配置）。

**方案（单一数据源 + 门禁复用）**：

| 组件 | 说明 | 文件 |
|---|---|---|
| 内嵌资源 `Uds_BuiltinCanIdPresets.json` 的 `EmbeddedConfig` 字段 | 每条预设的 JSON 字段，承载关联资源名（`Files.Uds_Config_*.json`）| `Files/Uds_BuiltinCanIdPresets.json`（由 `AppConfigUdsCanIdConfigProvider` 经 `EmbeddedResourceHelper` 读取）|
| `CanIdSet.EmbeddedConfigResource` | 模型层镜像属性，随预设集合流经 Provider → VM | `Models/Uds/CanIdSet.cs` |
| `AppConfigUdsCanIdConfigProvider` | 解析 `embeddedConfig` 属性并携带；~~`FallbackPresets` 兜底默认~~（2026-08-27 已删除：空/缺失/非法返回空集合，真实加载） | `Services/Uds/AppConfigUdsCanIdConfigProvider.cs` |
| `IUdsConfigService.AsyncLoadEmbeddedConfig` | 接口新增方法：嵌入式资源加载（同样受 CanId 门禁约束） | `Services/Uds/IUdsConfigService.cs` |
| `UdsConfigService` | 实现：`_embeddedResourceReader` 委托（默认 `EmbeddedResourceHelper.ReadResourceAsString`，测试注入内存字典）→ `DeserializeConfig`（提取为私有方法 + **BOM 剥离**防御）→ `ApplyLoadedConfig`（提取的公共应用路径：null 防御 → 门禁 → 赋值 → `ConfigChanged`，外部文件/嵌入式共用） | `Services/Uds/UdsConfigService.cs` |
| `UdsToolViewModel` | ① 构造期 `_isBatchUpdatingCanIds` 批量保护（出厂默认不在构造函数加载）；② `SelectedCanIdSet` setter 非批量分支联动 `AsyncLoadPresetEmbeddedConfig`（fire-and-forget，内部异常全覆盖 + `_destroyed` 续体守卫 + `_configLock` 串行化）；③ `OnNavigatedTo` 首次进入 `_defaultConfigLoaded` 幂等加载出厂默认；④ `RestoreUiFromCurrentConfig` 提取为公共恢复路径（外部文件/嵌入式共用，批量保护防止"加载→联动→再加载"循环） | `ViewModels/UdsToolViewModel.cs` |
| 嵌入资源 | `Files/Uds_Config_B70KS_VIU.json` + `Files/Uds_Config_B70KS_VDC.json`（csproj `EmbeddedResource` + `LogicalName`，单文件发布自解压需要） | `Allinone.csproj` |

**行为要点**：服务不持有工作路径状态（`ConfigFilePath`/`SaveConfigAsync` 已随路径状态删除——文件路径由 VM 每次显式传入，对话框起始目录为 VM 层 `_lastConfigDirectory`）；批量恢复期（`SyncSelectedCanIdSet`）不触发嵌入式联动——外部配置加载结果不被预设配置覆盖；门禁对嵌入式配置同样生效（资源 CanId 与预设不一致即拒绝，防错配资源）；KeepAlive=true 页面出厂默认仅加载一次，不覆盖用户此后手动加载的外部配置。

**测试**：`UdsConfigServiceTests`（嵌入式加载成功/资源缺失/非法 JSON/BOM 剥离/门禁拒绝不触发事件/**门禁拒绝后内存配置保持上一成功值（状态零污染）**/**显式 null 字段防御填充**/真实嵌入资源契约）、`AppConfigUdsCanIdConfigProviderTests`（`embeddedConfig` 解析 + 兜底默认补全）、`UdsToolViewModelTests`（OnNavigatedTo 出厂默认恢复 + 二次导航幂等 + 切换预设联动加载 + 批量恢复期不触发 + **加载失败保持模板默认且失败后二次导航不重试** + **无 embeddedConfig 预设切换只切 CanId 不加载** + **门禁拒绝时 CanId 同步切换成功/配置不恢复/Warn 告警**）。

---

## 9. 更新记录（2026-08-27 · 取消寻址预设兜底默认，按 app.config 真实加载）

**需求**：删除 `AppConfigUdsCanIdConfigProvider.FallbackPresets` 硬编码兜底——寻址预设完全以内嵌资源 `Files.Uds_BuiltinCanIdPresets.json` 为准真实加载；资源缺失/空/全部非法时返回**空集合**，`SelectedCanIdSet` 保持 null，**不执行安全算法单向联动**。

**修改点**：

| 组件 | 修改 | 文件 |
|---|---|---|
| `AppConfigUdsCanIdConfigProvider` | 删除 `FallbackPresets` 字段；`GetBuiltInPresets` 空结果直接缓存返回（Warn 说明空集合后果）；`LoadSection` 异常措辞同步 | `Services/Uds/AppConfigUdsCanIdConfigProvider.cs` |
| `UdsToolViewModel` | 构造期 `CanIdSets.Count > 0` 守卫（空预设不再 `CanIdSets[0]` 越界）；`SelectedCanIdSet` 保持 null——C3 null guard 提前返回，算法联动（`LinkedOemType`）与嵌入式配置加载均在 guard 之后不执行；`OnNavigatedTo` 出厂默认 `FirstOrDefault` 空集合无结果不加载 | `ViewModels/UdsToolViewModel.cs:126` |

**空配置的连带行为**（单一数据源原则的自然推论）：`IsMatch` 遍历空预设恒 false → CanId 门禁拒绝一切外部/嵌入式配置加载（运维需修正 app.config 后重启恢复）；CAN ID 文本属性保持模板默认值，手动输入仍可用。

**测试**：`AppConfigUdsCanIdConfigProviderTests`（资源缺失/空/读取异常/解析异常/全部非法 → 空集合；`IsMatch_EmptyPresets_ReturnsFalse`）；`UdsToolViewModelTests`（`Constructor_EmptyProviderPresets_SelectedCanIdSetStaysNull_NoAlgorithmLinkage`：构造不抛异常 + 算法保持默认 + 不加载嵌入式配置）；全量回归 1015/1017（2 例剪贴板测试因本机环境 `CLIPBRD_E_CANT_OPEN` 失败，与本次改动无关）。

---

## 10. 更新记录（2026-10-26 · 诊断日志卡片化 + CAN FD 合法帧长补齐）

**需求**：诊断日志由固定列宽 DataGrid 改为**卡片式 ListBox 行**——标题行展示时间/服务名/子功能/状态徽章，请求与响应各占一行（CAN ID + 报文长度 + 按 8 字节换行的字节流），长报文随内容完整展开（行高 Auto），选中行不施加高亮底色；同时修正 CAN FD 帧长非法（34B 密钥 → 36B 帧）导致的发送失败。

**修改点**：

| 组件 | 修改 | 文件 |
|---|---|---|
| 日志列表视图 | DataGrid（6 列 + 3 行定高 + `MaxLinesTextBlock` 截断 + `DataGridAutoScrollBehavior`）→ **ListBox 卡片行**（`UdsLogListItemStyle`，Auto 高度、虚拟化 Recycling、`ListBoxAutoScrollBehavior`、选中不染色）；标题行 `DockPanel` 右侧状态徽章 | `Views/UdsToolView.xaml:784-930` |
| 日志模型 | 新增派生显示成员：`RequestCanId`/`ResponseCanId`（Direction 写入时物化）、`RequestDataLines`/`ResponseDataLines`（物化缓存：有帧日志时逐帧生成，每帧首行带自身 CAN ID/帧长，TX/RX 两列对齐；无帧日志回退 8 字节换行）、`RequestFrameRows`/`ResponseFrameRows`（逐行模型 + `IsTx` 方向标记：TX 与 RX 均用同一 ItemsControl 模板渲染，保证起点/列宽一致；流控帧按 `IsTx` 用请求侧颜色）、`RequestDataLength`/`ResponseDataLength`（有效 hex 字节计数，非法 token 不计）、`ServiceDescription`（SID + 子功能描述）；`TimeDisplay` 改为原样输出含毫秒的完整时间；相关 setter 补齐属性变更通知 | `Models/Uds/UdsLogEntry.cs` |
| 服务描述登记表 | 新增 `UdsServiceRegistry`（SID → 英文服务名 + 子功能中文文案；未登记 SID 回退 `0x{SID:X2}`；0x27 按奇偶子功能映射「安全访问0x{子功能:X2}请求种子/验证密钥」） | `Models/Uds/UdsServiceRegistry.cs` |
| CAN FD 合法帧长 | `UdsTiming.GetValidCanFdLength`（0-8, 12, 16, 20, 24, 32, 48, 64）+ 统一填充常量 `CanFdPaddingByte=0xCC`；SF escape 帧在编码层即补齐到合法长度（34B 净荷 → 48B），不再依赖控制器兜底（其填充原为 0xAA） | `Services/Uds/Common/UdsTiming.cs`、`Core/IsoTpFrameEncoder.cs`、`Adapter/CanControllerAdapter.cs` |
| 帧格式化兜底 | `FormatIsoTpFrames` 的 CAN FD escape 分支同步补齐合法长度（避免显示 0x28 等非法 DLC）；请求/响应填充统一取 `UdsTiming.CanFdPaddingByte` | `Services/Uds/Common/UdsMessageFormatter.cs` |
| DLC 推测 | `CalculateRequestDlc` 的 CAN FD 单帧分支改为返回合法帧长（`GetValidCanFdLength(payload+2)`），与日志/DLC 实测一致 | `Services/Uds/Core/UdsProtocolStack.cs:1267-1275` |

**设计要点**：
- **卡片行替代固定行高**：原方案用 3 行定高 + `MaxLinesTextBlock` 截断换取 O(1) 滚动偏移；卡片化改为按内容 Auto 增高，长报文（0x27 种子/密钥、0x19 DTC 批量）完整可见，代价是变高行的估值-纠偏，滚动精度略有损失但虚拟化仍生效（Recycling）。
- **单一填充常量**：请求帧与响应帧、编码器与适配器兜底、格式化显示全部引用 `UdsTiming.CanFdPaddingByte`；如需 OEM 规定的其它填充值（如 0x00），只改常量一处。
- **帧长必须合法**：ISO 11898-1 仅允许 0-8/12/16/20/24/32/48/64，36B 这类长度会被控制器截断或拒发（典型场景 0x27 02 SendKey 34B → 36B escape 帧）。
- **显示成员物化**：CAN ID 解析与分行格式在 `Direction`/`RequestData`/`ResponseData` 写入时求值，卡片行回收重建时零重复计算。

**测试**：`UdsLogEntryTests`（TimeDisplay 含毫秒、Request/ResponseCanId 解析与无箭头回退、8 字节分行与有效字节计数、ServiceDescription 服务/子功能/未登记/0x27 状态机）、`IsoTpFrameParserTests`（CAN FD 最小 8 字节填充改用 `CanFdPaddingByte`、34B 密钥 → 48B 合法帧、`GetValidCanFdLength` 边界）、`UdsMessageFormatterTests`（escape 34B → 48B 兜底渲染与填充字节）。对应验收点 AC-82~AC-88。

---

## 11. 更新记录（2026-11-21 · 0x78 中间响应即时上屏 + 响应列完整交换流）

**问题**：0x78 长等待期间只有阶段一 Pending 行（响应列为空），ECU 已回传的 `7F xx 78` 帧要等最终响应到达才一次性出现；响应列此前只取“最终有效响应段”，中间帧被丢弃，无法与总线数据流逐帧核对。

**方案**：
- 新增阶段 1.5：`PublishPendingProgress` 在每次识别到 NRC 0x78 后，按同一 `PendingId` 发布 `Status=Pending` 进度行，`ResponseData` 取当前全部帧日志交换流；订阅者异常隔离，不影响协议栈主流程（`Core/UdsProtocolStack.cs`）。
- `UdsMessageFormatter.SelectExchangeFrames` 由“最后一段接收帧”改为**全部接收帧（含全部 0x78 中间响应段）+ 发送方向流控帧**；响应列与 `BuildExchangeStreamHex` 共用该口径。
- `UdsLogEntry.BuildFrameRows` 跟踪响应段的 0x78 状态并标记 `IsResponsePending`；XAML 以中性蓝灰 `#546E7A` 渲染中间段，与最终肯定绿/否定橙区分（`Models/Uds/UdsLogEntry.cs`、`Views/UdsToolView.xaml`）。
- `UdsToolViewModel.CompletePendingEntry` 泛化为 `MergePendingEntry`，阶段 1.5 与阶段二共用；命中既有 Pending 行时原位合并、不新增行（`ViewModels/UdsToolViewModel.cs`）。
- DLC 口径不变：`CalculateResponseDlc` 仍只计最终有效响应段，0x78 帧不计入 DLC。

**测试**：`UdsProtocolStackTests.ExecuteAsync_Nrc78_PublishesProgressPerPendingWithSamePendingId`（两次 0x78 → 4 条事件、同 `PendingId`、响应列逐次累积、最终行保留全部 0x78 段）、`UdsLogEntryTests.ResponseFrameRows_ResponsePendingSegment_FlaggedAndKept`（0x78 段标记、最终段不标记）。对应验收点 AC-89；全量 1504 项通过。
