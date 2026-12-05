# HwaCodeGenerationView 规格文档（HWA C 代码生成页）

> 本文档把 `HwaCodeGenerationView` + `HwaCodeGenerationViewModel` 视为**一个独立应用**，为全功能自动化测试提供规格依据。
> 所有断言均以代码事实为准，关键处标注 `文件:行号`。

| 项目 | 值 |
|---|---|
| View | `Allinone/Views/HwaCodeGenerationView.xaml`（921 行，三列 GridSplitter 布局）+ `HwaCodeGenerationView.xaml.cs`（仅 `InitializeComponent`，无业务逻辑） |
| ViewModel | `Allinone/ViewModels/HwaCodeGenerationViewModel.cs`（1012 行） |
| 视图-VM 绑定 | `prism:ViewModelLocator.AutoWireViewModel="True"`（HwaCodeGenerationView.xaml:7） |
| 导航注册 | `RegisterForNavigation<HwaCodeGenerationView, HwaCodeGenerationViewModel>()`（App.xaml.cs:430） |
| 宿主 Region | `ContentRegion`（Constants/RegionNames.cs:10，由 SidebarViewModel.cs:255 `RequestNavigate` 驱动） |
| 生命周期 | `KeepAlive => false`（HwaCodeGenerationViewModel.cs:1103）→ 导航离开即销毁重建 |
| 日志开关 | `ENABLE_LOG_HWACODEGEN`（Allinone.csproj:8，条件编译方法见 VM:59-66） |
| CAN ID 配置 | `Files/hwa_canid_config.json`（内嵌资源，csproj:50-55）；三优先级加载：外部 JSON → 内嵌资源 → 硬编码默认（HwaCanIdConfigProvider.cs） |

---

## 1. 需求规格

### 1.1 视图职责（一句话）

拖拽/浏览加载 C 语言 `.h` 头文件（可附带 `.c` 源文件），解析 `INPUTS_ENUM / OUTPUTS_ENUM / AN_MCU_ENUM / AN_MUX_ENUM` 枚举成员，按类别开关与总线模式（CAN/CANFD）生成 HWA IO 测试用 C 代码并导出为 `.c` 文件。

### 1.2 用户场景（Use Case）

| UC | 场景 | 交互路径 | 代码入口 |
|---|---|---|---|
| UC-01 | 拖拽加载并自动生成 | 把若干 `.h`/`.c` 拖到拖拽区 → 新增文件成功即**自动执行后台解析+代码生成**（无手动按钮）；无效路径/全部重复仅提示不触发 | `DropZoneFileDropBehavior`（XAML:363）→ `DropFilesCommand` → `AsyncExecuteDropFiles`（VM:931）→ `LoadFiles`（VM:809，返回 bool）→ `AsyncExecuteAutoParseAndGenerate`（VM:1055） |
| UC-02 | 点击浏览加载并自动生成 | 单击拖拽区 → 打开多选对话框（过滤 `*.h;*.c`）→ 选定新增文件后**与拖拽一致自动解析+生成** | `MouseLeftButtonDownCommandBehavior`（XAML:364）→ `BrowseFileCommand` → `AsyncExecuteBrowseFile`（VM:899） |
| UC-03 | 解析枚举（自动链路内） | 拖入/浏览后自动后台解析 → DataGrid 填充成员（默认全部勾选）→ 解析成功立即生成代码 | `AsyncExecuteAutoParseAndGenerate` → `AsyncExecuteParse`（VM:948；代际校验用 `ActivationScope.IsActive`，非 Enter 句柄） |
| UC-04 | 按类别筛选/批量勾选 | 勾选/取消 Input / Output / Adc 复选框 → 该类别成员显示与勾选状态同步变化 | `ShowInput/ShowOutput/ShowAdc`（VM:549-585）→ `ToggleCategorySelection` + `ApplyCategoryFilter` |
| UC-05 | 切换总线模式 | 勾选/取消 CANFD → 全部 `CodePreview` 立即按 64B/8B 帧长重算，**已解析时自动按新模式重新生成代码**（经统一请求入口 `RequestRegeneration` 即时路径，取消防抖）；**异步解析/生成期间 CheckBox 禁用**（`IsInputEnabled`） | `IsCanFd`（VM:680-688）；`IsEnabled="{Binding IsInputEnabled}"`（XAML:379） |
| UC-07 | 类别级勾选（行勾选列已删） | DataGrid 不含行级复选框；生成范围由 Input/Output/Adc 类别开关决定 → 该类全部成员 `IsSelected` 联动、徽章计数实时更新；**静置 300ms 后自动按最新勾选重新生成代码**（无手动生成按钮） | `Member_PropertyChanged`（VM:777）→ `RefreshCategoryCounts` + `RequestRegeneration()`（防抖，VM:1117-1131）→ `OnRegenDebounceTick`（VM:1103）→ `AsyncExecuteGenerate` |
| UC-08 | 生成代码预览（自动） | 解析成功后自动生成；勾选变化防抖后重新生成 → 状态栏显示行数，`GeneratedCode` 填充完整 C 文件文本 | 自动链路（VM:1063）/ 防抖 Tick（VM:1103）→ `RequestRegeneration(debounce:false)` 即时 / `AsyncExecuteGenerate`（VM:1133，幂等守卫 `!HasEnums \|\| IsBusy` 直接返回） |
| UC-09 | 保存 .c 文件 | 点「保存 .c 文件」→ 另存对话框（默认名 `Hwa_Io_Gen_{yyyyMMdd_HHmmss}.c`，带生成时间戳多次导出互不覆盖）→ UTF-8 无 BOM 落盘 | `SaveCommand` → `ExecuteSave`（VM:1122）→ `CodeFileSaver.SaveTextUtf8`（Globals/CodeFileSaver.cs:45） |
| UC-10 | CanId 面板常驻展开、拖拽调宽 | 右侧 CanId 面板**常驻展开**（无收起开关）；三列布局左 70*/右 30*，左列 `MinWidth=760` / 右列 `MinWidth=360`（按 1K=1920 全屏核算，默认比例不触边界；大窗口右列按 30% 比例放大不设上限），经 GridSplitter 鼠标拖拽调节宽度（防挤压左侧） | 列定义（XAML:231-239）Column 0 `Width="70*" MinWidth=760` / Column 2 `Width="30*" MinWidth=360` |
| UC-11 | 帧 ID 校验（编辑即校验） | 编辑任一帧单元格即**立即全量校验**（格式/范围 + 跨函数重复分配），结果区 ListBox 逐条显示（绿色=通过/红色=问题），**重复帧单元格橙色高亮**；校验不通过时保存会被拒绝并提示原因（门控在保存前校验内，按钮不置灰），改回合法值即自动放行 | `OnFrameCellEdited`（VM:540）→ `RunFrameIdValidation`（VM:345）→ `BuildFrameIdValidationReport`（VM:369）；`CanIdValidationFailed`（VM:290）作为 `ExecuteSave`（VM:1218）保存前中止依据，**不参与** `SaveCommand`（VM:150）的 CanExecute |
| UC-12 | 手动修正帧 ID（编辑即生效） | 在帧映射手动修正列表直接编辑某帧 CAN ID（蓝色高亮 = 已修正，红色 = 非法输入）→ **修正即时并入生效配置**（无需「应用」操作），代码随即按修正后帧 ID 防抖重生成（300ms） | `CanIdFrameCell.Text`（TwoWay+UpdateSourceTrigger=PropertyChanged）→ `OnFrameCellEdited`（VM:540）维护 `_manualFrameIds`（VM:64）→ `CurrentCanIdConfig`（VM:243）= `_canIdBaseConfig.WithFrameIdOverrides(_manualFrameIds)` 实时投影 → `RequestRegeneration()`（VM:551） |

> **已移除用例**：UC「修改 CanId 基址」（面板基址输入框）与 UC「切换帧方向」（帧号递减/递增 RadioButton）——基址与帧方向仅经配置链（外部 JSON > 内嵌资源 > 内置默认）确定，面板唯一编辑入口为帧映射手动修正单元格；UC「恢复默认」按钮、UC「帧ID校验」与 UC「仅本次生效」两按钮均已移除——校验改为帧单元格编辑**即时触发**、修正改为编辑**即时并入生效配置**（`ResetCanIdConfigToDefault()` 保留为编程/测试入口）；UC「搜索成员」已移除——搜索框无实际作用，成员显示仅由类别筛选（ShowInput/ShowOutput/ShowAdc）控制，`SearchText` 属性一并删除。

### 1.3 功能清单

| # | 功能 | 输入 | 输出/可见效果 | 约束 |
|---|---|---|---|---|
| F-01 | 多文件加载与分类 | 任意路径集合 | `.h` 进 `_loadedFiles`，`.c` 进 `_loadedCFiles`（VM:811-836） | 无有效 `.h`/`.c` → `StatusText="未发现有效的 .h / .c 文件"` 返回 false（VM:818-822）；全部重复返回 false（VM:838-842）；新增成功返回 true 触发自动链路 |
| F-02 | 加载即复位 | — | 清空 `EnumMembers`、`GeneratedCode`、`HasEnums=false`，`HasFile=true`（VM:790-798） | 清空前逐个退订 `PropertyChanged`（VM:794-796） |
| F-02b | 清空头文件复位 CanId 面板 | — | `ExecuteClearFiles`（VM:901-932）：恢复**配置链默认**（OnNavigatedTo 记录的外部 JSON > 内嵌资源 > 硬编码，`_defaultCanIdConfig`），清除运行时基址覆盖与全部手动修正，帧映射区域回落 JSON 默认值；清空校验结果与重复高亮 | 与 `ResetCanIdConfigToDefault`（硬编码 `HwaCanIdConfig.Default`）语义不同：清空头文件恢复的是配置链加载结果（VM:1228-1231 记录默认） |
| F-03 | 目标枚举推断 | 文件名 | 名含 `INPUT`→3 个目标；含 `OUTPUT`→1 个目标；否则空（HeaderParser.cs:179-193） | 大小写不敏感（`ToUpperInvariant`） |
| F-04 | 枚举解析 | `.h` 文本 | `EnumMemberModel` 列表（含 `GlobalIndex`、`Category`、`IsSelected=true`） | 按 Category 独立计数；显式值可跳跃（VM:590-592） |
| F-05 | 输出类型判定 | `.h` 的 `OUTPUTS_DEFINE` / `.c` 的 `c_s_DOUT_CONFIG` 的 `u8_outputType` | Output 成员 `IsPwm`（VM:580-587，判据 DoutConfigModel.cs:50-51）与 `OutputTypeKind`（`OutputTypeClassifier.Classify`，已知 22 类宏） | `IsPwm`：`OutputType` 或 `GrpName` 含 `PWM`，由 `OutputLayoutPlanner` 消费以判定解包形态（进而决定 `HWA_vTestOutput` / `HwaRxCalloutGenerator` / 缓冲帧数布局）；`OutputTypeKind`：精确匹配已知宏（未识别为 `Unknown`），决定 `OutputMonitor` 与侧栏预览的 getter 形态——PWM 类（8 个 `*_PWM_OUT` 宏）与 `L9305_POINT_OUT` 归一化为 `((x>0)?1:0)`，其余已知类型（数字/驱动开关量）与 `Unknown` 为裸调用 |
| F-06 | 代码预览 | 成员 + 总线策略 | 每行 `CodePreview`（VM:756-817） | 与最终生成代码同格式（复用 `CodeGenHelpers`） |
| F-07 | 代码生成 | 勾选集合 + 全量快照 | 7 段 C 代码（VM:95-104 顺序） | 未勾选成员以 `//` 注释保留位序（CodeGenHelpers.cs:104） |
| F-08 | 文件保存 | `GeneratedCode` | UTF-8 无 BOM `.c` 文件 | IO 异常转 `SaveFileResult`，不抛出（CodeFileSaver.cs:52-77） |
| F-09 | 忙状态守卫 | `IsBusy` | 异步解析/生成中 4 个命令（Save/Browse/Drop/Clear）`CanExecute=false` + `IsInputEnabled=false` 禁用 CanFd CheckBox（VM:212-227） | 见 §2.2 命令表 |
| F-15 | 文件输入自动链路 | 拖拽/浏览新增文件（`LoadFiles` 返回 true） | 自动后台解析 → 解析成功立即生成代码（`AsyncExecuteAutoParseAndGenerate` VM:1055）；无效/重复文件仅提示不触发 | 代际校验用 `ActivationScope.IsActive`（`AsyncExecuteParse` 内部 Enter 会取代外层句柄）；解析失败/取消时 `HasEnums=false` 不生成 |
| F-16 | 勾选防抖自动重生成 | 类别开关 `ShowInput/ShowOutput/ShowAdc` → `ToggleCategorySelection` 批量置 `IsSelected`（DataGrid 行级勾选列已删除） | `Member_PropertyChanged` → `RequestRegeneration()`（VM:1117-1131）：守卫前置（`!HasEnums \|\| IsBusy \|\| !IsActive`）→ `DispatcherTimer` 300ms 停止-重启，连续勾选仅最后一次触发 → Tick 到期 `AsyncExecuteGenerate` | `LoadFiles`/`ExecuteClearFiles`/`OnNavigatedFrom`/`Destroy` 停止在途防抖；CanFd 切换/解析完成走 `RequestRegeneration(debounce:false)` 即时路径，帧修正编辑走 `RequestRegeneration()` 防抖路径 |
> **类别勾选对代码生成的影响**（F-16 细化）：生成入口 `AsyncExecuteGenerate` 取 `EnumMembers.Where(m => m.IsSelected)`，`IsSelected` 由 Input/Output/ADC 三个类别开关批量驱动——
> - **纳入/排除**：勾选=该类全部 `IsSelected=true` 参与生成；取消=该类成员不生成，但输出中仍以 `//` 注释保留位序占位（不破坏帧序）。
> - **帧数与帧ID联动**：取消某类会减少对应 Monitor 帧数并经 `Generate` 重算帧 ID，CanId 面板预览与帧ID校验同步更新。
> - **自动重生成**：切换后走 `RequestRegeneration()` 防抖路径，静置 300ms 自动重新生成；异步生成期间 checkbox 由 `IsInputEnabled` 禁用。
> - **粒度为类别级**：行级勾选列已删除，仅能整类纳入/排除，不支持单独排除单个成员。
> - **重解析后保持**：类别开关切换仅改 `IsSelected`，而**输入/输出宏展开**开关会触发完整重解析重建成员（默认全勾选）；重解析后在 `AsyncExecuteParse` 内经 `ApplyCategorySelectionToMembers` 把已取消的类别（`ShowX=false`）成员重新置为未勾选，保证 `SelectedCount` 与类别 CheckBox 显示一致——隐藏类别成员不会被悄悄重新勾选（回归 `MacroToggleAfterInputUncheck_KeepsInputUnselected_CountReconciled`）。
> - **与 CanFd 维度正交**：本三开关决定"是否纳入"，CanFd 只改变帧长（64B/8B），二者互不影响。
>
| F-17 | INPUTS_ENUM 宏展开开关 | 搜索栏「输入宏展开」CheckBox（`InputEnumMacroExpandEnabled`，默认勾选，`IsEnabled="{Binding IsInputEnabled}"`，XAML:670-694） | **开启**：Service `ParseCore` 预读阶段构建 `HeaderMacroTable` 宏上下文，`HeaderParser` 解析 `INPUTS_ENUM`/`AN_MCU_ENUM`/`AN_MUX_ENUM` 前先 `Expand(source)` 展开内嵌宏 token（对象宏/函数宏，如 `SLAVE1/2_DIGITAL_INPUT_TABLE` + `DI1/DI2_DEFINE`）；**关闭**：宏上下文传 null，回退不展开的原样解析 | 开关影响**成员集合本身**（展开/不展开产生不同成员），故已解析时切换走 `AsyncExecuteAutoParseAndGenerate` 完整重解析而非 `RequestRegeneration` 防抖路径；忙态 `IsInputEnabled=false` 禁用；实现见 VM:707-729、HwaCodeGenService.cs:72-100 |
| F-18 | OUTPUTS_ENUM 宏展开开关 | 搜索栏「输出宏展开」CheckBox（`OutputEnumMacroExpandEnabled`，默认勾选，`IsEnabled="{Binding IsInputEnabled}"`，XAML 中 CanFd/输入宏展开同行列组，垂直排列） | **开启**：`HeaderParser` 解析 `OUTPUTS_ENUM` 时将 `OUTPUTS_TABLE` 占位还原为真实 `SO_XX` 成员；**关闭**：占位 token 不展开且被降级剔除（非真实成员），不产生输出成员 | 输入/输出两条展开路径**相互独立**，分别由两个开关控制；已解析时切换走完整重解析；忙态禁用；实现见 VM:732-756、HeaderParser.cs:112-135 |
| F-10 | CanId 配置三优先级加载 | 外部 `Files/hwa_canid_config.json` / 内嵌资源 | `OnNavigatedTo` 异步加载 → `_canIdBaseConfig`（基址部分）→ `ResetCanIdPanelOverrides` 同步面板（VM:1276-1313） | 外部文件非法/缺失逐级回退；加载失败保留硬编码默认 |
| F-11 | 帧映射手动修正列表 | 帧单元格（`0x000`–`0x7FF`，含接收回调帧） | 全量帧无截断（帧数口径与生成器一致）；每帧独立可编辑单元格 + WrapPanel 整块换行，单元格不拆断、各列对齐；最后一行无底部分隔线 | 默认帧 ID 按配置基址自动计算（基址输入已移除，仅经配置链变更）；单元格非法文本 → 红色底线/红字即时反馈（`CanIdFrameIdValidationBehavior`）+ 校验失败时保存被拒绝并提示原因 |
| F-12 | 帧 ID 校验（编辑即校验） | 帧单元格编辑事件（覆盖帧映射区域全部单元格） | 每次编辑即时全量校验：格式/范围错误（期望 0x000 – 0x7FF）+ 跨函数重复 ID 报告（结果区 ListBox 逐条显示，外层 Border 描边，条目悬停浅灰/选中浅蓝，绿色=通过/红色=问题；**参与重复分配的帧单元格橙色高亮**；结果按当前状态整体重建、不做历史追加，仅清空头文件时清空）；校验不通过 → 保存被拒绝并提示原因（按钮不置灰） | 校验经 `RunFrameIdValidation`（VM:345）→ `BuildFrameIdValidationReport`（VM:369）：非法单元格报格式错误，合法值按 CanId 分组检测重复占用（含 Rx 接收回调跨函数）并置 `CanIdFrameCell.HasValidationIssue` 高亮（XAML DataTrigger 橙色）；`ExecuteSave`（VM:1213）保存前再兜底 `RunFrameIdValidation()` 一次（VM:1220-1221） |
| F-13 | 配置驱动生成 | `CurrentCanIdConfig`（基址 + `FrameIdOverrides` 实时投影） | 生成器经 `GenerationContext.GetMonitorCanId` 取帧 ID：**帧级修正优先**，无修正时按基址+帧方向计算，双向钳制 [0x000,0x7FF] | `BitPackMonitorGenerator`/`AdcMonitorGenerator` 无硬编码基址 |
| F-14 | 帧映射手动修正 | 预览列表每帧 ID 文本框（支持 `0x`/`&h` 前缀或纯十六进制） | 修正帧蓝色高亮（`IsManual` 触发 DataTrigger）；非法输入红色底线/红字即时反馈（`CanIdFrameIdValidationBehavior`：TextChanged 校验，非法以本地值注入红画刷——本地值优先级最高，高于聚焦蓝/手动蓝触发器；合法 ClearValue 交还触发器并恢复原始 ToolTip；校验口径复用 `HwaCanIdConfig` 解析与常量，与 Model `IsValid` 同源）；修正值会话内持久（基址/帧数变化时保留，为绝对 ID）；改回计算值自动移除修正；编辑即刻并入生效配置参与代码生成（防抖重生成），不参与 JSON 持久化 | 修正文本非法（格式错/超 `0x7FF`）→ 红色反馈 + 校验不通过 → 「保存 .c 源文件」保存前校验拒绝并提示（按钮不置灰） |

### 1.4 非功能需求

| 类别 | 要求 | 实现依据 |
|---|---|---|
| 性能（UI 不冻结） | 文件 I/O 与正则解析全部在 `Task.Run` 后台执行，UI 线程只做集合填充 | VM:474-493、VM:506-547、VM:559-607 |
| 性能（去重读取） | 同一 `.h` 只读一次：预读缓存 `hFileContents` 供主解析复用 | VM:474-493、VM:569-571 |
| 性能（计数缓存） | 类别计数单次遍历缓存，不在属性 getter 里做 LINQ | VM:67-69、VM:275-280、VM:322-352 |
| 内存 | 单文件上限 10 MB，超限抛 `InvalidOperationException` 并按文件级失败降级 | VM:72、VM:849-855 |
| 并发安全 | 解析期间禁止换文件（`Browse`/`Drop` 守卫），迭代 `_loadedFiles` 用 `ToList()` 快照 | VM:115-121、VM:478、VM:523、VM:562 |
| 异常 | 单文件解析失败只计入 `parseErrors` 不中断整体；顶层 `catch` 写 `StatusText` + Error 日志 | VM:601-605、VM:636-640 |
| 异常（命令层隔离） | 命令回调（Browse/Drop/Parse/Generate）与 `IsCanFd` setter 全部 try-catch：非致命异常转 `StatusText` 提示 + Error 日志（不逃逸 UI 线程/绑定引擎），致命异常经 `when (!FatalExceptionClassifier.IsFatal(ex))` 过滤器放行给全局防线 | VM:676-690、VM:880-924、VM:1017-1031 |
| 行高自适应 | DataGrid 行高由全局样式 `MaterialDataGridStyle` 的 `RowHeight=NaN` 决定：单行取 `MinRowHeight=28` 地板，`枚举类型`/`成员名`/`生成代码预览` 三列 `TextWrapping=Wrap` 换行后行高自动扩展（内容不裁剪；与 CanToolView 既有自适应行为统一） | DataGridStyles.xaml:194-198、XAML:624/639/691 |
| 操作按钮配色 | 右侧 CanId 面板按钮区**一行两个** Outlined 按钮（共享 `CanIdSmallButtonStyle` 基样式——模板统一、悬停/按下底色经派生样式 Style.Triggers 覆写，列等宽 `ColumnDefinition Width=*`）：保存 .c 源文件 Teal 系 Outlined——透明底 + Teal 700 `#00796B` 描边/文字 + 悬停 Teal 50 `#E0F2F1` + 按下 Teal 100 `#B2DFDB`；清空 .h 头文件 Blue 系 Outlined——透明底 + Blue 700 `#1976D2` 描边/文字（页面主题色）+ 悬停 Blue 50 `#E3F2FD` + 按下 Blue 100 `#BBDEFB`；均禁用降透明 50%。**帧ID校验（Green `#388E3C`）与仅本次生效（深红橙 `#BF360C`）两按钮已随「编辑即校验 / 编辑即生效」改版一并移除**（F-12 / UC-12）；解析枚举/生成代码按钮此前已移除（F-15 自动链路） | XAML:126-185（`CanIdSmallButtonStyle` + 2 个派生 `CanIdSaveButtonStyle`/`CanIdClearButtonStyle`）、XAML:625-636（按钮使用处） |
| CanFd/输入/输出宏展开开关 | 三个功能开关与 Input/Output/Adc 类别 CheckBox **同款样式**（标签作为 CheckBox 内容文本、`FontSize=11`、`FontWeight=Medium`、整体前景 `#37474F`），提示文案保持「FD帧支持 / 输入宏展开 / 输出宏展开」；三开关自定义配色与类别区分——FD帧支持 青 `#00838F`、输入宏展开 绿 `#388E3C`、输出宏展开 棕 `#6D4C41`（类别为蓝/紫/橙）；忙态 `IsInputEnabled=false` 禁用 | XAML:375-400 |
| 资源 | `Destroy()` 退订全部成员事件并清空 5 个集合，快照失败兜底为空列表 | VM:870-894 |
| 编码 | 读按 UTF-8（非法字节→U+FFFD）；写 UTF-8 无 BOM | VM:839-844、CodeFileSaver.cs:54 |

---

## 2. 设计

### 2.1 MVVM 结构

```
HwaCodeGenerationView.xaml  (纯声明：三列 GridSplitter 布局/样式/DataGrid 列/2 个 Behavior)
        │  绑定：SaveCommand/DropFilesCommand/BrowseFileCommand/ClearFilesCommand
        │        StatusText/DropHintText/EnumMembers/ShowXxx/IsCanFd/各计数
        │        CanIdPreviewRows(预览)/CanIdValidationText(校验结果)
        │        IsInputEnabled(忙态禁用CanFd)/CanIdValidationIssues(校验问题条目)
        ▼
HwaCodeGenerationViewModel  (BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime)
        │            ├── IHwaCodeGenService        (解析+生成+预览 业务门面)
        │            ├── IHwaCanIdConfigProvider   (CAN ID 配置三优先级加载)
        │            ├── IBusStrategy              (CAN / CANFD 协议差异)
        │            └── ILogService
        ▼
HwaCodeGenService (编排 HeaderParser + DoutConfigParser + 7 个 IFunctionGenerator)
        │            ├── IHeaderParser             (枚举解析)
        │            ├── IDoutConfigParser         (输出配置/PWM 判定)
        │            └── List<IFunctionGenerator>  (7 个生成器，策略+编排)
        │                            └── GenerationContext 携带 HwaCanIdConfig
        ▼
Common/CodeGenHelpers、Common/HwaCanIdConfig（共享格式化/配置模型）、Globals/CodeFileSaver（保存结果对象）
```

View 不引用任何 Service；拖拽与点击均通过 `Behaviors/` 转命令，code-behind 零业务逻辑（HwaCodeGenerationView.xaml.cs:11-17）。CanId 面板输入/预览全部纯绑定（Ui §13.5），无任何事件处理器与 x:Name 访问。

### 2.2 状态管理

**可观察属性**

| 属性 | 类型 | 初值 | 变更副作用 |
|---|---|---|---|
| `DropHintText` | string | `"将 .h 头文件拖拽到此区域"`（VM:42） | 仅显示 |
| `LoadedFilePath` / `LoadedFileName` | string | 空 | 保存/浏览对话框默认目录、生成头注释 `Source:` |
| `StatusText` | string | `"就绪 — 请拖入 .h 头文件"`（VM:45） | 唯一用户可见结果通道 |
| `GeneratedCode` | string | 空 | 触发 `SaveCommand` CanExecute 重算（VM:112-113） |
| `HasFile` / `HasEnums` | bool | false | `HasFile` 驱动 Clear 命令；`HasEnums` 是自动生成/防抖重生成的幂等守卫条件 |
| `IsBusy` | bool | false | 驱动 4 个命令 CanExecute + 联动 `IsInputEnabled`（setter 内 `RaisePropertyChanged`） |
| `IsInputEnabled` | bool（计算属性 `!IsBusy`） | true | 异步解析/生成期间禁用三个功能开关 CheckBox（IsCanFd/输入宏展开/输出宏展开，XAML:379 绑定）；消除总线切换与后台成员填充的数据竞争 |
| `TargetEnumName` | string | `"INPUTS_ENUM"`（VM:49） | 单文件加载时按文件名推断覆盖（VM:418-422），仅显示参考 |
| `ShowInput/ShowOutput/ShowAdc` | bool | true | **同时**批量改该类别成员 `IsSelected` + 重建过滤（VM:205-233） |
| `IsCanFd` | bool | **true**（默认勾选 FD 帧，按 CANFD 生成） | 切换 `_bus` 策略 → 清空 `GeneratedCode` → 重算全部预览 → **已解析时经 `RequestRegeneration(debounce:false)` 按新模式立即重新生成**（VM:680-688） |
| `SelectedCount` / `{Input,Output,Adc}TotalCount` | int | 0 | 只读缓存，由 `RefreshCategoryCounts` 推送 |
| `EnumMembers` | `ObservableCollection<EnumMemberModel>` | 空 | DataGrid 数据源；默认视图承载过滤器 |
| `CanIdValidationText` | string | 空 | 帧 ID 校验结果文本（由帧单元格编辑**即时写入**；每次按当前状态整体重建，仅清空头文件时清空）；setter 同步按 `\n` 拆分重建 `CanIdValidationIssues`（含时间戳行头） |
| `CanIdValidationIssues` | `ObservableCollection<CanIdValidationEntry>` | 空 | 校验结果条目集合（每条问题一行、携带所属结果状态以独立着色，面板结果区 ListBox 数据源；由 `CanIdValidationText` setter 联动维护） |
| `HasCanIdValidationResult` | bool | false | 计算属性 `!string.IsNullOrEmpty(CanIdValidationText)`，驱动结果区 Visibility |
| `IsCanIdValidationPassed` | bool | false | 最近一次校验是否通过，驱动结果区前景色（绿 `CanIdSuccess` / 红 `CanIdError`）；翻转时联动通知 `CanIdValidationFailed` |
| `CanIdValidationFailed` | bool | false | 计算属性 `HasCanIdValidationResult && !IsCanIdValidationPassed`（VM:290）——**作为 `ExecuteSave` 保存前中止判断依据**，**不参与 `SaveCommand` 的 CanExecute**（保存按钮不按校验结果置灰）；未校验或校验通过均为 false |
| `CanIdPreviewRows` | `ObservableCollection<CanIdPreviewRow>` | 4 行默认 | 面板帧映射手动修正 ListBox 数据源（VM:301）；每行持可编辑 `FrameCells`（基址/帧方向仅经配置链确定，面板唯一编辑入口为帧单元格） |
| `CurrentCanIdConfig` | `HwaCanIdConfig` | `HwaCanIdConfig.Default` | **只读投影** `_canIdBaseConfig.WithFrameIdOverrides(_manualFrameIds)`（VM:243），无独立「应用」步骤；基址变更（配置链加载 / `ApplyCanIdConfig` / 重置）与帧单元格编辑时 `RaisePropertyChanged` |
| `CanIdConfigSourceDisplay` | string | `"硬编码默认"` | 配置来源描述（供 StatusText 提示） |

**命令与 CanExecute**

| 命令 | 类型 | CanExecute | 观察属性 | 代码 |
|---|---|---|---|---|
| `SaveCommand` | `DelegateCommand` | `!string.IsNullOrWhiteSpace(GeneratedCode) && !IsBusy` | GeneratedCode, IsBusy | VM:148-152（**帧 ID 校验结果不置灰按钮**——校验失败时按钮仍可点，由 `ExecuteSave` 保存前兜底校验中止并 `StatusText` 提示原因） |
| `BrowseFileCommand` | `DelegateCommand`（async 执行体） | `!IsBusy` | IsBusy | VM:135-138（P1-9）→ `AsyncExecuteBrowseFile`（VM:899）：选文件成功且 `LoadFiles` 返回 true → 自动链路 |
| `DropFilesCommand` | `DelegateCommand<string[]>`（async 执行体） | `!IsBusy` | IsBusy | VM:139-141（M-14）→ `AsyncExecuteDropFiles`（VM:931）：`LoadFiles` 返回 true → 自动链路 |
| `ClearFilesCommand` | `DelegateCommand` | `HasFile && !IsBusy` | HasFile, IsBusy | VM:142-144 |

> **已移除命令**：`ParseCommand` / `GenerateCommand`（解析枚举/生成代码按钮已删除）——解析与生成合并为文件输入自动链路（F-15），勾选调整经防抖自动重生成（F-16）。`AsyncExecuteParse` 与 `AsyncExecuteGenerate` 保留为私有方法，由自动链路/防抖 Tick 调用；CanId 面板的 `ResetCanIdPanelCommand`（恢复默认）、`ValidateFrameIdsCommand`（帧ID校验）与 `ApplyCanIdOnlyCommand`（仅本次生效）三命令**均已删除**——校验改由帧单元格编辑即时调用私有 `RunFrameIdValidation()`（VM:345），修正改由 `CurrentCanIdConfig` 只读投影即时生效（无需应用动作），`ResetCanIdConfigToDefault()`（VM:326）保留为编程/测试入口。

### 2.3 依赖注入

| 依赖 | 注册 | 生命周期 |
|---|---|---|
| `ILogService` → `LogService` | App.xaml.cs:360 | Singleton |
| `IHeaderParser` → `HeaderParser` | App.xaml.cs:382 | Singleton |
| `IDoutConfigParser` → `DoutConfigParser` | App.xaml.cs:383 | Singleton |
| `IHwaCanIdConfigProvider` → `HwaCanIdConfigProvider` | App.xaml.cs:385 | Singleton |
| `IHwaCodeGenService` → `HwaCodeGenService` | App.xaml.cs:386 | Singleton |

构造函数三参数全部 `?? throw new ArgumentNullException`（VM:117-124），构造体内只做字段赋值、命令初始化、预览集合初值（VM:125-155），无 IO、无后台任务——符合 Engineering §1.4。业务逻辑（解析、生成、预览、配置加载）全部封装在 `HwaCodeGenService` / `HwaCanIdConfigProvider` 中。

### 2.4 生命周期

| 阶段 | 行为 |
|---|---|
| 导航进入 | `OnNavigatedTo` 异步加载 CAN ID 配置（三优先级），加载成功后写入 `_canIdBaseConfig` 并调用 `ResetCanIdPanelOverrides` 同步面板（VM:1276-1313）；await 续体经 `!_activationScope.IsActive` 校验防 zombie 写；`IsNavigationTarget => true`（VM:1315） |
| 导航离开 | `OnNavigatedFrom` 取消在途解析 CTS + `_activationScope.Leave()` 失效代际（VM:1048-1053） |
| 持久化 | `KeepAlive => false`（VM:1055）→ 离开后 Region 移除视图并触发 `Destroy` |
| 销毁 | `Destroy()` 取消解析 + 失效代际 + 退订成员事件 + 清空 `EnumMembers/_loadedFiles/_loadedCFiles`（VM:1065-1091） |
| 应用退出 | `App.OnExit` 遍历所有 Region View 调 `IDestructible.Destroy`（App.xaml.cs:101-133） |

### 2.5 关键 OOP 决策

1. **守卫前置 + 提交后置**：命令层用 `IsBusy`（前置守卫）阻断"解析中换文件"，解析结果先在 `HwaCodeGenService` 后台聚合到 `HwaParseResult`，最后一次性在 UI 线程提交到 `EnumMembers`（VM:451-470）——避免续体把旧文件结果灌进新文件 UI。
2. **解析后台化 + 缓存复用**：`HwaCodeGenService.AsyncParse` 内部 `Task.Run` 把 I/O 与正则移出 UI 线程；预读产出 `Dictionary<path,text>` 供主解析复用，杜绝二次读盘（HwaCodeGenService.cs:90-105，P1-18）。
3. **结果对象替代异常穿透**：`CodeFileSaver.SaveTextUtf8` 把 5 类 IO 异常转 `SaveFileResult.Fail(...)`，命令层只做"成功/失败提示 + 日志"（CodeFileSaver.cs:57-76、VM:529-561，P0-9）。
4. **生成器策略 + 列表编排**：7 个 `IFunctionGenerator` 按声明顺序执行，各自 `ShouldGenerate` 自判（HwaCodeGenService.cs:57-68）；新增函数段只需新增实现类，不改 Service/ViewModel 流程。
5. **总线策略模式**：`IBusStrategy`（BytesPerFrame / CanIdFlagSuffix / RxPduIdExpr / AppendCopyToGlobalArrays）把 CAN 与 CANFD 差异集中到 `CanStrategy`（8B）与 `CanFdStrategy`（64B + `CANIF_FD_FLAG`），生成器内无 `if (isCanFd)` 分支。
6. **不变量下沉解析层**：`GlobalIndex ≥ 0` 由 `HeaderParser` 保证（负显式值告警并回退自动计数，HeaderParser.cs:146-150），生成端无需防御 `arr[-1]` / `<< -1`。
7. **业务逻辑门面**：`IHwaCodeGenService` 封装解析+生成+预览全流程，ViewModel 仅负责 UI 状态绑定与命令编排（SRP/DIP）。
8. **配置不可变 + 三优先级加载**：`HwaCanIdConfig` 为 init-only 不可变对象（生成期间无法被 Apply 突变）；`IHwaCanIdConfigProvider` 实现"外部 JSON → 内嵌资源 → 硬编码默认"逐级回退，VM 不感知来源细节（DIP）。默认值以 `private const` 常量注入，避免静态实例 ↔ 实例属性默认值的循环初始化依赖（曾致 cctor 抛 NRE，HwaCanIdConfig.cs:34-39）。
9. **CanId 面板常驻 + 拖拽调宽**：右侧面板无收起开关，三列布局左 `70*`/右 `30*`，左列 `MinWidth=760` / 右列 `MinWidth=360`（无上限，大窗口随比例放大）；经 GridSplitter 鼠标拖拽调节，防挤压左侧功能区（XAML:231-239）。面板预览/帧数刷新由解析、帧数变更、Apply 等路径统一触发（`RefreshCanIdFrameCounts`+`RefreshCanIdPreview`），不再依赖展开 setter。
10. **异常过滤器统一分级（P0 修复）**：命令回调与属性 setter 统一用 `catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))`——非致命转状态提示 + Error 日志（不逃逸 UI 线程/绑定引擎），致命异常被过滤器放行（保留原始堆栈，交由全局防线崩溃进程）。分级逻辑集中在 `Globals/FatalExceptionClassifier.cs`（与 App 全局处理器共用同一标准），`when` 过滤器优于 catch 内 rethrow：不进入 catch 块、不重置堆栈、finally 照常执行。

---

### 2.6 代码生成链路（Mediator 收敛 + 后台执行）

- **唯一写入点**：所有输入源变更最终收敛到 `AsyncExecuteGenerate`（唯一写 `GeneratedCode` 处），
  由统一入口 `RequestRegeneration(debounce)` 调度——`debounce=true` 走 300ms 防抖合并（连续勾选），
  `debounce=false` 即时生成（解析后首次 / CanFd 切换）。
- **全部入口**：新增文件（`AsyncExecuteAutoParseAndGenerate` 即时）、类别勾选（`IsSelected` 事件链防抖）、
  FD帧支持（`IsCanFd` setter 即时）、输入/输出宏展开（setter 完整重解析+生成）、帧修正编辑（防抖 300ms）。
- **后台执行**：`AsyncExecuteGenerate` 经 `Task.Run` 在后台线程调用 `IHwaCodeGenService.Generate`
  （大枚举不阻塞 UI），结果经 await 续体回 UI 线程写 `GeneratedCode` / 状态文案。
- **三重并发守卫**：
  1. `IsBusy`：解析/生成期互斥，`IsInputEnabled => !IsBusy` 同步禁用输入与命令。
  2. `_generating`（Interlocked 0/1）：后台化生成本身防重入，同一时刻仅一个在途。
  3. `ActivationScope` + `_parseCts`：解析 `session.IsCurrent` 代际校验；生成经 `_parseCts.Token`
     取消——页面销毁取消 token → `OperationCanceledException` 静默返回，防 zombie 写。
- **忙期脏标记**：`RequestRegeneration` 被 `IsBusy` 拦断（且 `HasEnums && IsActive`）时置
  `_pendingRegenDirty`，解析回落空闲（`IsBusy=false`）后补一次生成，避免忙期变更静默丢弃。

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图 | Views/HwaCodeGenerationView.xaml | 布局/样式/DataGrid 7 列/2 个 Behavior | CanId 面板按钮区一行两按钮 Outlined 样式（共享 `CanIdSmallButtonStyle` 基样式 + 2 个派生，XAML:126-185）、拖拽区 110px（湖绿系配色资源 XAML:46-62，1px 描边为横向渐变 #87C4C4→#5DAFAF→#438989，左亮右暗）、类别徽章、搜索框底线风格+水印靠右（:535-584）、PWM 徽章 |
| ViewModel | ViewModels/HwaCodeGenerationViewModel.cs | 状态、命令、编排 | `_loadedFiles`、`_loadedCFiles`、`_doutConfigByName`、`_bus`、`_codeGenService` |
| 代码生成服务 | Services/HwaIoGen/HwaCodeGenService.cs | 解析+生成+预览业务门面 | `AsyncParse`、`Generate`、`UpdateCodePreviews`、`_generators` |
| 头文件解析 | Services/HwaIoGen/HeaderParser.cs | 注释剥除、条件编译处理、`OUTPUTS_TABLE` 展开、成员/显式值解析、哨兵过滤 | `ParseEnums`(:47)、`ExpandOutputTablePlaceholder`(:211)、`TryParseEnumValue`(:258) |
| 输出配置解析 | Services/HwaIoGen/DoutConfigParser.cs | `c_s_DOUT_CONFIG` 硬编码格式 + `OUTPUTS_DEFINE` 宏格式 | `ParseHardcoded`(:61)、`ParseOutputsTable`(:95) |
| 总线策略 | CanStrategy.cs / CanFdStrategy.cs | 帧长、FD 标志、拷贝循环形态 | `BytesPerFrame` 8/64 |
| 生成器×7 | GlobalDeclarationsGenerator / BitPackMonitorGenerator(Input,Output) / HwaTestInputGenerator / HwaTestOutputGenerator / HwaRxCalloutGenerator / AdcMonitorGenerator | 各生成一个 C 段 | 见 §3.4 |
| 生成上下文 | GenerationContext.cs | 传递 `AllMembers` / `DoutConfigByName` / `Bus` / `CanIdConfig` | 只读快照（:17-24）；`GetMonitorCanId` 委托配置计算 |
| **Output 布局规划（单点）** | Services/HwaIoGen/Common/OutputLayoutPlanner.cs + OutputLayout.cs / OutputLayoutEntry.cs / OutputLayoutForm.cs / HBridgeGroupPlan.cs | 输入「Output 成员表 + DOUT 配置 + 帧长」→ 每成员 `(形态, 绝对字节, 位偏移)`、H 桥分组、`TotalBytes` / `FrameCount` | `Plan`：数字量 1 bit 位打包 / PWM 通道独占 1 字节（先强对齐） / H 桥仅 `DRV780X_PWM_OUT`、`SILM9210x_PWM_OUT`、`SA5290x_INTPWM_OUT` 三种半桥驱动类型，同 `portName`（芯片选择器）内 `pinIndex` 相邻奇偶通道配对（1,2）(3,4)(5,6)(7,8) 占 2 bit（不跨字节）；生成器、全局缓冲声明、接收回调、预览帧数四处共用 |
| 共享格式化 | Globals/CodeGenHelpers.cs | 帧后缀、getter 表达式、位打包行 | `AdcFrameSuffix`、`GetGetterExpr`、`ShouldNormalizeGetter`（按 `OutputTypeKind` 分派 getter 形态）、`AppendBitPackBytes`（CanId 计算已迁移至 GenerationContext/HwaCanIdConfig） |
| 输出类型归类 | Services/HwaIoGen/Common/OutputTypeClassifier.cs + Models/Hwa/OutputTypeKind.cs | `u8_outputType` 宏 → 枚举（22 类已知 + `Unknown`）；逐枚举分派是否归一化 getter | `Classify`、`UsesNormalizedGetter`（PWM 类（8 个 `*_PWM_OUT` 宏）+ `L9305_POINT_OUT` 归一化；其余已知类型与 `Unknown` 按 `IsPwm` 启发式兜底，避免 grpName 标 PWM 的通道被写成裸调用） |
| CanId 配置模型 | Services/HwaIoGen/Common/HwaCanIdConfig.cs | 4 基址 + `FrameIdOrder` + `FrameIdOverrides` + 校验/帧 ID 计算/预览映射 | `Validate`(:183 含覆盖表校验)、`GetMonitorCanId`(:106，帧级修正优先、钳制 [0,0x7FF])、`WithFrameIdOverrides`(:151)、`BuildFrameOverrideKey`（`"函数名:帧序号"`）、`Default` |
| CanId 配置来源 | Common/HwaCanIdConfigSource.cs + Common/HwaCanIdConfigLoadResult.cs | 枚举（ExternalFile/EmbeddedResource/FallbackHardcode）+ 加载结果 | 一类型一文件 |
| CanId 配置供应器 | Services/HwaIoGen/HwaCanIdConfigProvider.cs | 三优先级加载 | `AsyncLoad` |
| CanId 配置接口 | Services/HwaIoGen/Abstractions/IHwaCanIdConfigProvider.cs | 配置供应契约 | XML 注释完整 |
| 面板修正行模型 | Models/CanIdPreviewRow.cs | 修正列表 ListBox 显示模型 | sealed 类，单构造 `(FunctionName, FrameCount, FrameCells, IsLastRow=false)`（基址输入移除后错误占位行机制随之删除，基址经配置链预校验）。计算属性 `DisplayName`（`"InputMonitor(3)"`）；`IsLastRow=true` 的行不渲染底部分隔线 |
| 帧修正单元格模型 | Models/CanIdFrameCell.cs | 每帧可编辑 CAN ID 单元格 | `BindableBase`；`(FrameIndex, ComputedValue, manualValue, edited)` 构造。`Text`（TwoWay，`"0x5FF"` 格式）变更时自行解析 → 更新 `ParsedValue`/`IsManual` → 经 `Edited` 回调通知 VM；`IsValid` = 十六进制可解析且 [0x000,0x7FF]；`IsManual`（解析值≠计算值）驱动 UI 蓝色高亮；`HasValidationIssue`（校验发现重复分配）驱动 UI 橙色高亮，由 VM 校验链路设置/重置；`FrameLabel` = `"帧00="` 前缀 |
| 帧ID验证行为 | Behaviors/CanIdFrameIdValidationBehavior.cs | 帧单元格 TextBox 的输入过滤 + 非法文本红色错误反馈（两层防护） | `Behavior<TextBox>`：①输入过滤（事前拦截）——PreviewTextInput 仅放行 hex 字符（x/X/h/H 仅限 `0x`/`&h` 前缀位置）、hex 部分长度 ≤ 3 位（0x7FF）、Ctrl+V 粘贴清洗（剔除非 hex、截断超长、保留前缀）、禁用输入法；②值校验（事后反馈）——TextChanged 复用 `HwaCanIdConfig.TryParseCanIdHex` + Min/Max（与 Model `IsValid` 同源）；非法 → 本地值注入 `ErrorBrush`（XAML 经 `{StaticResource CanIdError}` 注入）标红底线/文字 + `ErrorTooltip`；合法 → ClearValue 交还聚焦蓝/手动蓝触发器、恢复原始 ToolTip；分离时清除错误视觉 |
| 保存器 | Globals/CodeFileSaver.cs | UTF-8 无 BOM 写盘 + 结果对象 | `SaveTextUtf8`(:45) |

### 3.2 `LoadFiles` 分类流程（VM:736-791）

1. 按扩展名 + `File.Exists` 双条件拆成 `hFiles` / `cFiles`（VM:737-742）；
2. `hFiles.Count == 0 && cFiles.Count == 0` → `StatusText="未发现有效的 .h / .c 文件"`，**不修改任何已有状态**并返回（VM:744-748）；
3. **追加模式**写入 `_loadedFiles` / `_loadedCFiles`（HashSet 去重、`OrdinalIgnoreCase`，重复路径跳过并提示"文件已加载，无需重复添加"）（VM:750-763）；
4. `LoadedFilePath` 取首个 `.h`（仅首次）；`LoadedFileName` = 全部 `.h` 文件名逗号连接（VM:765-767）；
5. `DropHintText`：总数 1 → 单文件名；否则 `已加载 X 个 .h + Y 个 .c 文件：...`（VM:768-774）；
6. `HasFile=true`、`StatusText="新增 N 个文件，累计 M 个文件 — 点击「解析枚举」开始"`、`GeneratedCode=""`（VM:774-777）；
7. 退订旧成员事件 → `EnumMembers.ClearItemsBatch()` → `HasEnums=false`（VM:779-782）；
8. `TargetEnumName` 保持默认 `INPUTS_ENUM`（仅显示参考，解析由 Service 内部推断）。

### 3.3 `AsyncExecuteParse` 流程（VM:845-937）

| 阶段 | 线程 | 动作 | 代码 |
|---|---|---|---|
| 0 前置 | UI | `!HasFile` 直接返回；替换 CTS + 代际进入；`IsBusy=true` 经 `UiDispatcher.TryBeginInvoke(DispatcherPriority.Background)` 延迟设置（代际号防过期回调覆盖 false，VM:847-866） | :845-866 |
| 1 复位 | UI | 退订旧成员事件 | :869-871 |
| 2 解析 | 后台 | 委托 `_codeGenService.AsyncParse(_loadedFiles, _loadedCFiles, ct)` — Service 内部 Task.Run 执行预读+输出配置+枚举解析 | :874 |
| 3 代际校验 | UI | `session.IsCurrent` 为 false 则静默退出（防 zombie 续体） | :877 |
| 4 缓存+提交 | UI | `_doutConfigByName = result.DoutConfigByName`；`UpdateCodePreviews` 前置 → 订阅成员事件 → `EnumMembers.ReplaceAll`（单次原子替换防闪烁） | :880-891 |
| 5 收尾 | UI | `HasEnums` → `RefreshCategoryCounts` → 三分支 `StatusText` | :893-909 |
| 6 finally | UI | 递增忙状态代际号；`IsBusy=false`（仅当前代际，异常路径同样释放） | :922-929 |

状态文案三分支（自动化断言锚点）：`解析完成（N 个文件失败）— M 个成员` / `解析完成 — T 个文件共 M 个成员，点击「生成代码」` / `未找到任何目标枚举定义，请确认文件内容`（VM:479/483/488）。

### 3.4 `AsyncExecuteGenerate` 生成器链（VM:939-957）

1. `selected = EnumMembers.Where(IsSelected)`；为空 → `StatusText="没有勾选任何枚举成员，请至少勾选一项"` 并返回（VM:941-944）；
2. 快照全量成员，委托 `_codeGenService.Generate(allMembers, _doutConfigByName, _bus, LoadedFileName, CurrentCanIdConfig)`（VM:947-949 附近，传参为「基址 + 帧修正表」实时投影）；
3. Service 内部构造 `GenerationContext{ AllMembers, DoutConfigByName, Bus, CanIdConfig }`，写 4 行文件头注释，遍历 7 个 `IFunctionGenerator`（HwaCodeGenService.cs:117-145）；
4. `GeneratedCode = result`；行数 = `Split('\n').Length`；`StatusText="代码生成完毕 — 勾选 N 个成员生成 L 行代码，点击「保存 .c 文件」导出"`（VM:950-956）。

| 顺序 | 生成器 | ShouldGenerate 条件 | 产物要点 |
|---|---|---|---|
| 1 | `GlobalDeclarationsGenerator` | 恒 true（:15） | `UINT8 g_u8_intputData{i}[帧长]` + `g_u8_hwa_test_msg{i}[帧长]`；Output 数组个数 = `OutputLayoutPlanner.Plan(...).FrameCount`（真实占用字节数，:29-33）；Input 仍按 `GlobalIndex/8+1` 估算 |
| 2 | `BitPackMonitorGenerator(Input)` | 有勾选 Input（:27-28） | `void InputMonitor(void)`：局部数组 + memset + 逐帧 `\|=` 位打包 + `id=0x5FF-f` + `HWATESTMSG_TRANSMIT_FN` |
| 3 | `HwaTestInputGenerator` | 有勾选 Input | `void HWA_vTestInput(void)`：`^=` XOR 打包后按策略拷贝到 `g_u8_intputDataN`（:91） |
| 4 | `BitPackMonitorGenerator(Output)` | 有勾选 Output | `void OutputMonitor(void)`：`HWA_GetOutputStatus`，PWM 成员用 `((...>0)?1:0)`；`id=0x6FF-f` |
| 5 | `HwaTestOutputGenerator` | 有勾选 Output | `void HWA_vTestOutput(void)`：布局全部来自 `OutputLayoutPlanner`，本生成器只按 `OutputLayoutForm` 渲染——H 桥（`TLE9210X_LOW/HIGH/HIGHZ`）、SA5290x 内部 PWM H 桥（`HBridgeInternalDuty`：方向 2 bit + 共用 1 字节占空比，独立模板）、PWM 通道整字节传值、数字量按位解包 |
| 6 | `HwaRxCalloutGenerator` | 有勾选 Output | `HWA_IO_Test_Message_Received_Callout`：`#ifdef IO_TEST`，帧数 = `OutputLayoutPlanner` 的 `FrameCount`，逐帧 `CanRxPduId == 0x5F0+f && DataLength == 帧长` → `memcpy` |
| 7 | `AdcMonitorGenerator` | 有勾选 AdcMcu/AdcMux（:18-19） | `void AdcMonitor(void)`：MCU 1 槽/成员，MUX 8 槽/成员，帧末补 `0x00`；`id=0x7FF-f`；数组后缀 0-9/A-Z |

未勾选成员在第 2/3/4/5/7 段以 `//` 前缀注释输出，保留位序（CodeGenHelpers.cs:104、HwaTestInputGenerator.cs:84、HwaTestOutputGenerator.cs:77/88/97/109/120、AdcMonitorGenerator.cs:77）。

### 3.5 `ExecuteSave` 流程（VM:959-991）

1. `GeneratedCode` 空白 → 直接返回（VM:961）；
2. 目录 = `LoadedFilePath` 所在目录，空则桌面；建议名 `Hwa_Io_Gen_{yyyyMMdd_HHmmss}.c`（VM:1126-1131，时间戳精确到秒，多次导出互不覆盖）；
3. `SaveFileDialog`（过滤 `*.c`）；取消则无任何状态变更（VM:976）；
4. `CodeFileSaver.SaveTextUtf8` → 成功 `StatusText="已保存：文件名"`；失败 `StatusText="保存失败：{ErrorMessage}"` + Error 日志（VM:979-989）。

### 3.6 `UpdateCodePreviews` 流程（HwaCodeGenService.cs:269 起；VM 调用点 :616、:884）

- 先取 `AdcMcu`/`AdcMux` 有序集合，`mcuCount = MCU 成员数`；
- 按 `Category` 分组：`AdcMcu` 槽位 = `GlobalIndex`；`AdcMux` 起始槽位 = `mcuCount + GlobalIndex*8`，行尾追加 `// +CH1..CH7`（VM:768-787）；
- Input/Output：`bitIdx = GlobalIndex % 8`、`absByte = GlobalIndex / 8`、`frameIdx = absByte / BytesPerFrame`、`dispByte = absByte % BytesPerFrame`；同字节块（每 8 成员）按最长 getter 表达式 `PadRight` 对齐 `<<`（VM:796-814）；
- Adc 数组名 `s_au8_AdcData{AdcFrameSuffix(frame)}`，帧长同样取自 `_bus.BytesPerFrame`（VM:823-830）。

### 3.7 模块依赖图

```
HwaCodeGenerationView.xaml
  ├─ Behaviors.DropZoneFileDropBehavior ─────► DropFilesCommand
  ├─ Behaviors.MouseLeftButtonDownCommandBehavior ─► BrowseFileCommand
  └─ Bindings ─────────────────────────────► HwaCodeGenerationViewModel
                                                  │
                            ┌─────────────────────┴──────────────────┐
                            ▼                                        ▼
                    IHwaCodeGenService                           ILogService
                    (HwaCodeGenService)                          (LogService)
                            │
            ┌───────────────┼───────────────┐
            ▼               ▼               ▼
      IHeaderParser  IDoutConfigParser  List<IFunctionGenerator>
       (HeaderParser) (DoutConfigParser)  (7 个生成器)
                                                │
                                                ▼
                                      GenerationContext ──► CodeGenHelpers
                                                │
                                                ▼
                                        CodeFileSaver → 磁盘 .c
  Models: EnumMemberModel / DoutConfigModel / MemberCategory / HwaParseResult（被上述各方共享，无反向依赖）
```

### 3.8 线程模型

| 工作 | 线程 | 说明 |
|---|---|---|
| 命令 CanExecute / 属性变更 / 集合填充 | UI | `EnumMembers.Add`、`CodePreview` 赋值均在 await 续体（UI 上下文）执行 |
| 解析（预读 + 输出配置 + 枚举正则） | 线程池（`Task.Run`） | `HwaCodeGenService.AsyncParse` 内部统一 Task.Run（VM 仅 await） |
| 生成代码 / 预览重算 / 保存 | 后台生成 + UI 回写 | `AsyncExecuteGenerate` 经 `Task.Run` 后台调用 Service 生成（不阻塞 UI），结果经 await 回 UI 线程写 `GeneratedCode`；`ExecuteSave` 同步写盘 |
| 竞态防护 | — | 解析/生成期间 `IsBusy=true` 禁用换文件；生成 `_generating` 原子防重入；Service 返回不可变 `HwaParseResult`；`Destroy` 快照 + try/catch 兜底 |
| CanId 配置加载 | 线程池→UI | `OnNavigatedTo` await `AsyncLoad` 后经 `ConfigureAwait(true)` 回 UI 线程写属性（VM:1018-1019） |

### 3.9 右侧 CAN ID 配置面板（GridSplitter 布局）

#### 3.9.1 布局结构（XAML:256-306、708、720-858）

```
根 Grid（三列，Margin=16,16,16,12）
 ├─ Column 0（左列）：原功能区（标题栏+拖拽区+筛选排（统计/功能开关/类别 CheckBox）+DataGrid），MinWidth=760，Width=70*
 │    宽度：70*（与右列按星号份数分配）
 ├─ Column 1（中列）：GridSplitter（宽 4，ResizeBehavior=PreviousAndNext，XAML:714）
 │    宽度：Auto（常驻，鼠标拖拽调节左右列）
 └─ Column 2（右列）：CanId 配置面板（常驻展开，30*，MinWidth=360，无上限）
      Border（Margin=8,0,0,0，BorderThickness=0，CornerRadius=8，ClipToBounds）
      └─ DockPanel
           ├─ Bottom：操作按钮区（**一行两列两按钮**，共享 `CanIdSmallButtonStyle` 的 Outlined 描边视觉语言，悬停/按下浅色填充经 Style.Triggers 覆写，列等宽 `ColumnDefinition Width=*`；左：保存 .c 源文件 Teal Outlined 描边 `#00796B`（悬停 `#E0F2F1`/按下 `#B2DFDB`）| 右：清空 .h 头文件 Blue Outlined 描边 `#1976D2`（悬停 `#E3F2FD`/按下 `#BBDEFB`）；上方无分隔线——白底与滚动区连为一体，XAML:615-638；按钮样式 XAML:126-185）
           └─ Fill：ScrollViewer（配置来源提示 + 修正列表 + 校验结果；基址输入框与帧方向 RadioButton 已移除，基址/帧方向仅经配置链确定）
                ├─ 「帧映射手动修正」标题 + 说明文本（直接编辑帧 ID，蓝色 = 手动修正、橙色 = 校验发现重复、红色 = 非法输入；**编辑即刻生效**并按修正值生成代码，同时自动校验全部帧 ID，校验不通过时保存会被拒绝并提示原因，XAML:649-659）
                ├─ 修正 ListBox（ItemsSource=CanIdPreviewRows，每项两行式：`DisplayName`（函数名+帧数统计）/ 嵌套 ItemsControl+WrapPanel 逐帧单元格布局——每帧一个原子编辑单元（帧标签 TextBlock `帧00=` + 可编辑 ID TextBox，样式 `CanIdFrameCellBoxStyle`：紧凑底线风格，聚焦蓝色下划线，`IsManual=True` 时 DataTrigger 蓝色 SemiBold 高亮、`HasValidationIssue=True` 时 DataTrigger 橙色 `#E65100` 字 + `#FFF3E0` 浅橙底高亮（后置优先级高于手动蓝），XAML:114-156；TextBox 挂接 `CanIdFrameIdValidationBehavior`——非法文本以本地值标红底线/红字 + 错误 ToolTip，合法清除本地值交还触发器），WrapPanel 整块换行（单元格永不被拆断，换行后各列天然对齐））
                └─ 帧ID校验结果 ListBox（ItemsSource=CanIdValidationIssues，每条问题一个条目；外层 Border 描边 + 圆角，条目悬停浅灰 `#EBEDF3`/选中浅蓝 `#E3F2FD`（重写 ItemContainer 模板，移除默认蓝底）；绿色=通过/红色=问题，`Visibility` 由 `HasCanIdValidationResult` 控制）
```

- **GridSplitter 常驻拖拽**：左右列宽度由列定义钳制下限——左 `MinWidth=760` / 右 `MinWidth=360`（XAML:232-237），窗口过窄时两侧不被挤压、无限拖拽受限；按 1K=1920 全屏默认 70*/30* 比例不触边界。无面板开关（CheckBox 已移除），常驻展开。

#### 3.9.2 配置数据流

```
外部 Files/hwa_canid_config.json ──┐
内嵌 Files/hwa_canid_config.json ──┼─► IHwaCanIdConfigProvider.AsyncLoad ─► HwaCanIdConfigLoadResult
硬编码 HwaCanIdConfig.Default ────┘        （三优先级逐级回退）              { Config, Source, SourceDisplay }
                                                                                    │ OnNavigatedTo（UI 线程）
                                                                                    ▼
_canIdBaseConfig（配置链加载 / ApplyCanIdConfig 后更新的**基址**，VM:42）──► RefreshCanIdPreview（VM:486+，计算配置剥离帧修正）
        │                                     （基址经配置链预校验，失败回退 Default）
        │
        │   帧映射手动修正：CanIdFrameCell.Text ──► OnFrameCellEdited（VM:540）
        │       ├─ 合法且 IsManual → _manualFrameIds[key] = 修正值（VM:64，key=BuildFrameOverrideKey）
        │       ├─ 合法且 =计算值 → _manualFrameIds.Remove(key)（改回即移除）
        │       └─ 非法 → 单元格 IsValid=false（红色反馈），校验报告计入格式错误
        │
        │   └─ 生效配置 = CurrentCanIdConfig（VM:243）＝ _canIdBaseConfig.WithFrameIdOverrides(_manualFrameIds)
        │                                        ▲ 只读实时投影，编辑即生效（无「应用」步骤）
        │
        └─ RunFrameIdValidation（VM:345）──► BuildFrameIdValidationReport（VM:369）
                                     （非法单元格报格式/范围错误 + 合法值按 CanId 分组检测跨函数重复分配
                                      → CanIdValidationText / IsCanIdValidationPassed；CanIdValidationFailed
                                        作为 ExecuteSave 保存前中止依据（不再置灰保存按钮））
                                                                                    │
 AsyncExecuteGenerate 传参 ──────────────────────────────────────────────────────────────┤
                                                                                    ▼
                              GenerationContext.CanIdConfig ──► ctx.GetMonitorCanId(func, frame)
                                        └─► BitPackMonitorGenerator / AdcMonitorGenerator 生成 s_pduInfo.id
```

#### 3.9.3 配置模型契约（HwaCanIdConfig）

| 成员 | 类型/默认 | 说明 |
|---|---|---|
| `InputMonitorBaseId` | int，init-only，默认 `0x5FF` | InputMonitor 帧 0 基址 |
| `OutputMonitorBaseId` | int，init-only，默认 `0x6FF` | OutputMonitor 帧 0 基址 |
| `AdcMonitorBaseId` | int，init-only，默认 `0x7FF` | AdcMonitor 帧 0 基址 |
| `RxCalloutBaseId` | int，init-only，默认 `0x5F0` | HWA_IO_Test_Message_Received_Callout 接收回调帧 0 基址（CanRxPduId） |
| `FrameOrder` | `FrameIdOrder`，默认 `Decrement` | 递减=帧0基址、帧1基址-1…；递增=帧1基址+1…；**仅作用于 3 个 Monitor，接收回调不受影响** |
| `FrameIdOverrides` | `IReadOnlyDictionary<string,int>`，默认空 | 帧映射手动修正表：key = `BuildFrameOverrideKey(funcName, frameIndex)`（`"InputMonitor:3"`），value = 该帧手动指定的 CAN ID（绝对值，覆盖基址+方向计算）。仅会话内生效（帧单元格编辑即并入生效配置），**不参与 JSON 持久化** |
| `BuildFrameOverrideKey(funcName, frameIndex)` | → string 静态 | 构造帧级覆盖 key：`"函数名:帧序号"` |
| `WithFrameIdOverrides(overrides)` | → `HwaCanIdConfig` | 不可变拷贝：基址等字段保持 + 替换覆盖表（VM 在 `CurrentCanIdConfig` 投影时传入 `_manualFrameIds`） |
| `GetMonitorCanId(funcName, frameIndex)` | → int | **帧级修正优先**（命中 `FrameIdOverrides` 直接返回）；无修正按基址+方向计算，钳制 `[0x000, 0x7FF]`；未知函数名回落 Input 基址 |
| `GetRxCalloutPduId(frameIndex)` | → int | 同样支持帧级修正（key 用 `RxCalloutFuncName`）；无修正时帧序号**恒递增**（`RxCalloutBaseId + f`，接收命令按序递增的协议语义），上界钳制 `0x7FF` |
| `Validate()` | → string? | 四基址范围校验 + 覆盖表值域校验（`[0x000, 0x7FF]`），全部合法返回 null |

**输入解析规则**（`TryParseCanIdHex`，HwaCanIdConfig.cs:90；供帧单元格侧 `CanIdFrameCell` 调用——基址输入已移除，基址不再经文本解析）：可带 `0x`/`0X`/`&h` 前缀或不带（纯十六进制），`int.TryParse(NumberStyles.HexNumber)` 溢出返回 false；空串/空白返回 false。

**帧数估算**（`RefreshCanIdFrameCounts`，VM:435-464）——与生成器同口径，均按总线帧长（`_bus.BytesPerFrame`：CAN=8 / CANFD=64）切帧：
- InputMonitor/OutputMonitor（BitPackMonitorGenerator 口径）：`⌈成员数 / (帧字节×8)⌉`（CAN 64 成员/帧、CANFD 512 成员/帧），下限 1
- AdcMonitor（AdcMonitorGenerator 口径）：槽位 = `AdcMcu 数 + AdcMux 数 × 8`，`⌈槽位 / 帧字节⌉`（CAN 8 槽/帧、CANFD 64 槽/帧），下限 1
- 接收回调 Rx（HwaRxCalloutGenerator 口径）：`OutputLayoutPlanner` 单点规划的 Output 缓冲真实帧数（数字量位打包 / PWM 通道整字节强对齐 / H 桥 2 bit 不跨字节 / SA5290x H 桥另加 1 字节共用占空比），下限 1

预览**全量帧显示、无截断**——帧数与生成器输出一一对应（生成器按实际成员数切帧，无上限）。

**修正列表刷新触发点**（`RefreshCanIdFrameCounts`+`RefreshCanIdPreview` 成对调用）：① 构造函数（初始默认，VM:155）；② 基址文本/帧方向变更；③ **解析完成**（`AsyncExecuteParse` 成员填充后，VM:987——面板展开时解析新文件修正列表即时同步，无需重开面板；已修正值为绝对 ID，刷新后保留）；④ **清空文件**（`ExecuteClearFiles` 后，修正列表回落单帧默认，VM:871）；⑤ **总线模式切换**（`IsCanFd` setter——帧切分口径随 CAN↔CANFD 变化，修正列表联动刷新，VM:673）。

**帧映射手动修正语义**：
- 修正值为**绝对 CAN ID**（覆盖基址+方向计算结果），会话内持久——基址变更、帧方向切换、帧数变化、文件重新解析后均保留；
- 改回计算值（如把 `0x5FA` 改回 `0x5FD`）自动移除修正（`CreateFrameCell` VM:522 冗余清理 + `OnFrameCellEdited` VM:540）；
- 帧级修正的清空入口：① 编程入口 `ResetCanIdConfigToDefault()`（恢复硬编码默认）；② **清空头文件**（`ExecuteClearFiles` 恢复配置链默认，VM:901-932）；③ **导航进入加载基址**（`OnNavigatedTo` 成功后 `ResetCanIdPanelOverrides` 一并清空，VM:1303）。帧单元格编辑后 `_manualFrameIds` 经 `WithFrameIdOverrides` **即时**并入 `CurrentCanIdConfig`，此后生成的代码按修正后帧 ID 输出；
- 修正**不持久化**：外部/内嵌 JSON 不含覆盖表，重启或重新加载配置后修正值丢失（仅会话内有效）。

**面板同步**（`ResetCanIdPanelOverrides`，VM:435-440）：基址切换（`ResetCanIdConfigToDefault` / `OnNavigatedTo` 加载成功 / `ExecuteClearFiles`）后清空 `_manualFrameIds`、通知 `CurrentCanIdConfig` 并刷新预览——基址变更后旧帧修正失去参照意义故一并丢弃，保证面板显示与实际生效配置一致（原 `SyncCanIdPanelFromCurrent` 随「编辑即生效」改版删除：生效配置已是只读投影，无需回写）。

#### 3.9.4 三优先级加载与外部 JSON 格式

| 优先级 | 来源 | 触发回退条件 |
|---|---|---|
| 1 | 外部 `Files/hwa_canid_config.json`（exe 同目录） | 文件不存在 / JSON 非法 / 字段越界 |
| 2 | 内嵌资源 `Files.hwa_canid_config.json`（csproj EmbeddedResource） | 资源缺失或非法（理论不可达） |
| 3 | 硬编码 `HwaCanIdConfig.Default`（0x5FF/0x6FF/0x7FF 递减 + 接收回调 0x5F0） | 最终兜底，恒可用 |

```json
{
  "InputMonitorBaseId": 1535,
  "OutputMonitorBaseId": 1791,
  "AdcMonitorBaseId": 2047,
  "RxCalloutBaseId": 1520,
  "FrameOrder": 0
}
```

（基址为十进制：1535=0x5FF、1791=0x6FF、2047=0x7FF、1520=0x5F0；`FrameOrder`：0=递减、1=递增，仅作用于 3 个 Monitor。旧版 JSON 无 `RxCalloutBaseId` 字段时反序列化回落默认 0x5F0，行为不变。）

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 签名 | 说明 |
|---|---|---|
| `EnumMembers` | `ObservableCollection<EnumMemberModel>` | 只读引用（getter-only 初始化，VM:196） |
| `DropHintText` / `StatusText` / `GeneratedCode` / `LoadedFilePath` / `LoadedFileName` / `TargetEnumName` | `string` 读写 | 双向可写（测试可直接赋值） |
| `HasFile` / `HasEnums` / `IsBusy` | `bool` 读写 | `IsBusy` 公开可写 → 单测可直接驱动守卫（HwaCommandGuardTests 即此用法） |
| `ShowInput` / `ShowOutput` / `ShowAdc` / `IsCanFd` | `bool` 读写 | 带副作用（见 §2.2） |
| `InputEnumMacroExpandEnabled` | `bool` 读写（默认 true） | 输入（INPUT/ADC）X-Macro 宏展开开关：置 false 已解析时触发完整重解析（VM:707-729）；忙态禁用 |
| `OutputEnumMacroExpandEnabled` | `bool` 读写（默认 true） | 输出（OUTPUT）OUTPUTS_TABLE 占位展开开关：置 false 已解析时触发完整重解析（VM:732-756）；忙态禁用 |
| `SelectedCount` | `int { get; private set; }` | 只读 |
| `InputTotalCount` / `OutputTotalCount` / `AdcTotalCount` | `int` 只读 | 缓存字段投影（类别 CheckBox 标签计数，仅显总数） |
| `SaveCommand` / `BrowseFileCommand` / `DropFilesCommand` | `DelegateCommand` | 见命令表（Parse/Generate 命令已移除，自动链路替代） |
| `ClearFilesCommand` | `DelegateCommand` | 清空已加载文件，重置初始状态 |
| `CurrentCanIdConfig` | `HwaCanIdConfig` 只读 | 当前生效配置 = 基址 + 帧修正表实时投影（见 §2.2 属性表；VM:243） |
| `CanIdValidationText` / `CanIdValidationIssues` / `HasCanIdValidationResult` / `IsCanIdValidationPassed` / `CanIdValidationFailed` | string / `ObservableCollection<CanIdValidationEntry>` / bool | 帧 ID 校验结果；其中 `CanIdValidationFailed` 为 `ExecuteSave` 保存前中止依据（见 §2.2 属性表） |
| `CanIdPreviewRows` | `ObservableCollection<CanIdPreviewRow>` | 修正 ListBox 数据源（每行持可编辑 `FrameCells`） |
| `ApplyCanIdConfig(HwaCanIdConfig)` | `string?` | 仅内存生效，**只写基址、不触碰帧修正表**（帧修正由面板单元格编辑独立维护）；返回 null=成功，否则错误文本（VM:311-323） |
| `ResetCanIdConfigToDefault()` | `void` | 回退内嵌默认（不删除外部 JSON）并清空帧修正（VM:326-334） |
| `LoadFiles(IEnumerable<string>)` | `void` | 公共加载入口（VM:748） |
| `OnNavigatedTo` / `OnNavigatedFrom` / `IsNavigationTarget` / `KeepAlive` / `Destroy` | Prism 契约 | 见 §2.4 |
| `AsyncExecuteParse` | `private Task` | 私有；测试通过反射调用（HwaParseBackgroundTests.cs:47-49） |

### 4.2 依赖服务调用

| 服务 | 方法 | 调用点 | 入参 | 返回/用途 |
|---|---|---|---|---|
| `IHwaCodeGenService` | `AsyncParse(headerFiles, cFiles, ct)` | VM:457 | `.h` + `.c` 路径 + 取消令牌 | `HwaParseResult`（成员 + 配置 + 错误） |
| `IHwaCodeGenService` | `Generate(allMembers, doutConfigByName, bus, sourceName, canIdConfig)` | VM:969 | 成员快照 + 配置 + 总线 + 源名 + CanId 配置 | 生成的 C 代码字符串（CanIdConfig 注入 GenerationContext） |
| `IHwaCodeGenService` | `UpdateCodePreviews(members, bus)` | VM:473,253 | 成员列表 + 总线策略 | 就地修改成员 `CodePreview` |
| `IHwaCanIdConfigProvider` | `AsyncLoad(ct)` | VM:1018 | 取消令牌 | `HwaCanIdConfigLoadResult`（Config + Source + SourceDisplay） |
| `ILogService` | `Debug/Info/Warn/Error` | VM:57-64 | — | `Debug/Info/Warn` 受 `ENABLE_LOG_HWACODEGEN` 条件编译 |
| `CodeFileSaver`（静态） | `SaveTextUtf8(path, content)` | VM:549 | 目标路径 + 文本 | `SaveFileResult` |

### 4.3 数据模型契约

**`EnumMemberModel`**（Models/EnumMemberModel.cs，`BindableBase`）

| 字段 | 类型 | 语义 | 备注 |
|---|---|---|---|
| `EnumTypeName` | string | typedef 别名 / tag / `anonymous` | HeaderParser.cs:85-87 |
| `MemberName` | string | C 标识符 | 搜索匹配字段 |
| `ExplicitValue` | string? | `=` 右侧原文 | 无显式值为 null |
| `Category` | `MemberCategory?` | Input/Output/AdcMcu/AdcMux；null=未分类不参与统计与显示 | 过滤器 `_ => false`（VM:308）、计数 `default: break`（VM:336） |
| `GlobalIndex` | int | 同类别内索引，位打包依据 | 解析层保证 ≥ 0 |
| `IsPwm` | bool | 仅 Output 有意义 | 由 `DoutConfigModel.IsPwmType` 推导；消费方收敛为 `OutputLayoutPlanner`（决定 `HWA_vTestOutput` 解包形态、全局缓冲与接收回调帧数）——4 处消费方不再各自用该启发式重推布局（**不**决定 `OutputMonitor` getter 形态） |
| `OutputTypeKind` | `OutputTypeKind`（默认 `Unknown`） | 仅 Output 有意义 | 由 `OutputTypeClassifier.Classify(u8_outputType)` 推导；决定 `OutputMonitor` 与侧栏预览的 getter 形态（PWM 类 + `L9305_POINT_OUT` → 三元归一化，其余已知类型与 `Unknown` → 裸调用） |
| `DisplayIndex` | int（只读） | `GlobalIndex + 1` | DataGrid「序号」列 |
| `IsSelected` | bool（可观察） | 默认 true | 变更触发 `RefreshCategoryCounts` |
| `CodePreview` | string（可观察） | 单行 C 代码预览 | ViewModel 推送 |

**`DoutConfigModel`**（6 字段 + 2 便捷属性）：`OutputIndex`（对应枚举成员名）、`OutputType`、`GrpName`、`PortName`、`PinIndex`、`ActiveLevel`；`IsPwmType = OutputType 或 GrpName 含 "PWM"`（:50-51）；`PinIndexNumber`（:58-75，取 `PinIndex` 尾部连续数字，如 `SA52106HHP_HB12` → 12，无法提取时为 `null`，供 H 桥按通道号奇偶配对）。`u8_outputType` → `OutputTypeKind` 的归类由 `OutputTypeClassifier.Classify` 承担（本模型不含该属性，避免 Model 层依赖 Service 层）。

> **H 桥判据（2026-10-09 修订）**：仅 `OutputType` 为 `DRV780X_PWM_OUT` / `SILM9210x_PWM_OUT` / `SA5290x_INTPWM_OUT` 三种半桥驱动类型的成员参与 H 桥分组，且须同 `portName`（芯片选择器）内两成员的 `pinIndex` 通道号构成相邻奇偶对（1,2）(3,4)(5,6)(7,8) 才成组；其余输出类型（含 `grpName` 含 "PWM" 的 `SA521xxhhp_PWM_OUT` 等单通道 PWM）、缺通道号或相邻通道号不成对的成员退回 PWM 通道分支。分组键为 `portName`（`HBridgeGroupPlan.GroupKey`）。**`activeLevel` 不参与判据**——`activeLevel=HBridge` 仅表示该通道支持驱动层软件实时置高低电平（通道能力标记），不代表该成员参与 H 桥配对。**`SA5290x_INTPWM_OUT` 组额外占用 1 字节正/反转共用占空比**（`HBridgeGroupPlan.DutyByteIdx` / `IsDutyControlled`，强对齐到字节边界），生成器据此走 `HBridgeInternalDuty` 独立模板而非通用 H 桥模板。

**`OutputLayout` / `OutputLayoutEntry` / `OutputLayoutForm` / `HBridgeGroupPlan`**：Output 消息缓冲布局的单点结果——`Entries`（逐成员 `MemberName`/`GlobalIndex`/`Form`/`ByteIdx`/`BitIdx`/`GroupIndex`）、`HBridgeGroups`（`GroupKey` + 组内成员名 + 组占用字节/位 + `DutyByteIdx`）、`TotalBytes`（真实占用字节数，≥1）、`FrameCount`（按帧长向上取整，≥1）、`Find(memberName)`。`OutputLayoutForm` = `Digital` / `PwmChannel` / `HBridge` / `HBridgeInternalDuty`。

**`GenerationContext`**（不可变 init-only）：`AllMembers: IReadOnlyList<EnumMemberModel>`、`DoutConfigByName: IReadOnlyDictionary<string, DoutConfigModel>`、`Bus: IBusStrategy`（默认 `CanStrategy`）。

**`IBusStrategy`**：`BytesPerFrame`（8/64）、`CanIdFlagSuffix`（`""` / `" | CANIF_FD_FLAG"`）、`TypeName`（CAN/CANFD）、`FrameLengthLabel`（`CAN 8B`/`CANFD 64B`）、`RxPduIdExpr(id)`、`AppendCopyToGlobalArrays(...)`（CAN 合并循环 / CANFD 每数组独立循环）。

**`SaveFileResult`**：`Success: bool`、`ErrorMessage: string?`，工厂 `Ok()` / `Fail(msg)`（CodeFileSaver.cs:11-30）。

---

## 5. 文件交互格式

### 5.1 输入 `.h` 约束

| 项 | 规则 | 依据 |
|---|---|---|
| 文件名 | 含 `INPUT` → 解析 `INPUTS_ENUM`(Input) + `AN_MCU_ENUM`(AdcMcu) + `AN_MUX_ENUM`(AdcMux)；含 `OUTPUT` → `OUTPUTS_ENUM`(Output)；其它 → 不解析 | HeaderParser.cs:179-193 |
| 枚举块形态 | `typedef enum [Tag] { ... } Alias;` / `enum Tag { ... };` / 匿名 enum；类型名匹配（不区分大小写）才解析 | HeaderParser.cs:74-93 |
| 注释 | 行注释与块注释先剥除 | HeaderParser.cs:53-54 |
| 条件编译 | `#if 0 ... #else X #endif` 保留 X；`#if 0 ... #endif` 整块删除；其余 `#` 指令行整行删除 | HeaderParser.cs:58-63 |
| 显式值 | 支持 `0x1F` / 十进制 / 已知符号引用 / `SYMBOL ± offset`；解析成功则跳转计数器 | HeaderParser.cs:258-288 |
| 负显式值 | 告警 + 回退自动计数（不跳转），保证 `GlobalIndex ≥ 0` | HeaderParser.cs:146-150 |
| 过滤规则 | C 关键字成员丢弃；`NUM_OF_*` 丢弃；Adc 类别中成员名含 `SLAVE_COUNT` 作为哨兵丢弃但记录其值供后续引用 | HeaderParser.cs:112-135 |
| `OUTPUTS_TABLE` 宏 | 枚举体内 `OUTPUTS_TABLE` 占位符被替换为全部 `OUTPUTS_DEFINE(X, ...)` 首参（去重、跳过 `#define` 行） | HeaderParser.cs:211-249 |
| `OUTPUTS_DEFINE` | 6 个 C 标识符参数：`(outputIndex, outputType, grpName, portName, pinIndex, activeLevel)` | DoutConfigParser.cs:32-40 |
| X-Macro 宏展开 | 枚举体内嵌的宏 token（对象宏/函数宏）在解析前先展开为真实成员名序列 | HeaderParser.cs:51-55；HeaderMacroTable.cs |

#### 5.1.1 X-Macro（宏展开枚举）支持

`INPUTS_ENUM` 等枚举可能内嵌 X-Macro 表 token，例如：

```c
typedef enum {
    SI_BRAKE_PEDAL_SIG1_IN, ...
#if (YTM32No1MaxDigitalInputByte > 0)
    SLAVE1_DIGITAL_INPUT_TABLE,        // ← 对象宏，定义于 hwa_YTM32Config1.h
#endif
    ...
} INPUTS_ENUM;
```

其中 `hwa_YTM32Config1.h / hwa_YTM32Config2.h`：

```c
#define DI1_DEFINE(u8_signalName, u8_signalType, u8_mux, u8_channel) u8_signalName
#define SLAVE1_DIGITAL_INPUT_TABLE \
        DI1_DEFINE(SI_S1_F_WIPER_LOW_SPEED_OUT_DIAG_IN, AINTYPE_MUX_DG, DG_MUX_A_1, MUX_CH0),\
        DI1_DEFINE(SI_S1_HORN_CONTROL_OUT_DIAG_IN, ...), ...
```

机制：

- **宏上下文收集**：`HwaCodeGenService` 预读所有 `.h` 时，将每个文件经 `HeaderMacroTable.Capture()` 收集对象宏 + 函数宏（剥注释、拼接反斜杠续行）统一累积（HwaCodeGenService.cs:93-106）。`hwa_YTM32Config1.h/2.h` 文件名不含 `INPUT/OUTPUT`，不会被当作枚举目标解析，仅作为宏上下文来源。
- **解析前展开**：`HeaderParser.ParseEnums` 在剥注释 / 移除 `#define` 行 **之前** 调用 `HeaderMacroTable.Expand()`，把枚举体内的宏 token 还原为真实成员名序列（对象宏内联 + 函数宏实参替换，多轮防自引用循环）（HeaderParser.cs:51-55）。
- **不展开 include**：宏定义需作为输入文件一并手动拖入（`hwa_YTM32Config1.h`、`hwa_YTM32Config2.h`），HeaderParser 不会自动跟随 `#include`。
- **修复前缺陷**：不传宏上下文时，`SLAVE1_DIGITAL_INPUT_TABLE` 会被当作一个字面伪成员解析，真实 Slave 输入全部丢失，导致 `GlobalIndex` 位打包错位（回归基线见 HeaderParserTests）。

### 5.2 输入 `.c` 约束

- 必须能定位 `c_s_DOUT_CONFIG` 标识符，其后首个 `{` 到首个 `};` 之间为数组体（DoutConfigParser.cs:65-71）；
- 条目形态 `{MEMBER, TYPE, GRP, PORT, PIN, LEVEL}`，6 项均为 `[A-Za-z_0-9]+`（首两项须以字母/下划线开头）（DoutConfigParser.cs:22-29）；
- 若数组体为 `{ OUTPUTS_TABLE }` 且传入了 `.h` 文本，则改走宏格式解析（DoutConfigParser.cs:50-53）；
- `.c` 结果仅补充 `.h` 未覆盖的 `OutputIndex`（VM:533-537）。

### 5.3 输出 `.c` 文件结构（生成段布局）

```
/**
 * Auto-generated by Allinone CodeGenerator
 * Source: <LoadedFileName>
 * Generated: yyyy-MM-dd HH:mm:ss
 */

// === Global buffers (auto-generated, sized by CAN/CANFD frame length) ===
// Frame length: CAN 8B | CANFD 64B
UINT8 g_u8_intputData0[8] = {0};
UINT8 g_u8_hwa_test_msg0[8] = {0};

void InputMonitor(void)          // 段 2：|= 位打包 + 每帧 HWATESTMSG_TRANSMIT_FN
void HWA_vTestInput(void)        // 段 3：^= 位打包 + 拷贝到全局
void OutputMonitor(void)         // 段 4：HWA_GetOutputStatus（PWM → ((x>0)?1:0)）
void HWA_vTestOutput(void)       // 段 5：H 桥 / PWM 通道 / 数字量解包
void HWA_IO_Test_Message_Received_Callout(...)  // 段 6：#ifdef IO_TEST + memcpy
void AdcMonitor(void)            // 段 7：MCU 1 槽 / MUX 8 槽 + 0x00 填充
```

单行范式（对齐宽度按同字节块内最长 getter 表达式）：

```
    s_au8_inputData0[0] |=  HWA_GetInput(DIN_XXX)                << 0;
//  s_au8_inputData0[0] |=  HWA_GetInput(DIN_YYY)                << 1;   // 未勾选 → // 前缀
    s_au8_outputData0[1] |=  ((HWA_GetOutputStatus(SO_ZZZ)>0)?1:0) << 3; // PWM
    s_au8_AdcData0[5] = HWA_GetAnalogMcuData(AIN_XXX);
```

`SA5290x_INTPWM_OUT` 组的独立范式（方向 2 bit + 正/反转共用 1 字节占空比，与通用 H 桥模板不同）：

```c
    /* SA5290x internal-PWM H-bridge group (shared duty) */
    if((g_u8_hwa_test_msg0[12]&0x08)>>3)                        // bit0：驱动 N 侧
    {
        HWA_SetOutput(SO_HB_RES5_P_OUT, TLE9210X_LOW);           // P 侧低边拉低
        HWA_SetOutput(SO_HB_RES5_N_OUT, g_u8_hwa_test_msg0[13]); // N 侧 = 占空比 0-100
    }
    else if((g_u8_hwa_test_msg0[12]&0x10)>>4)                    // bit1：驱动 P 侧
    {
        HWA_SetOutput(SO_HB_RES5_N_OUT, TLE9210X_LOW);           // N 侧低边拉低
        HWA_SetOutput(SO_HB_RES5_P_OUT, g_u8_hwa_test_msg0[13]); // P 侧用同一占空比字节
    }
    else
    {
        HWA_SetOutput(SO_HB_RES5_P_OUT, TLE9210X_HIGHZ);
        HWA_SetOutput(SO_HB_RES5_N_OUT, TLE9210X_HIGHZ);
    }
```

通用 H 桥（`DRV780X_PWM_OUT` / `SILM9210x_PWM_OUT`）仍输出 `TLE9210X_HIGH`；`SA5290x_INTPWM_OUT` 若输出 `TLE9210X_HIGH` 只有 1% 占空比，故改用整字节占空比，并为该形态单列 `OutputLayoutForm.HBridgeInternalDuty` 分支（`HwaTestOutputGenerator.AppendSelectedOutputLine`）。

### 5.4 CAN ID 与帧分配（基址可配置，见 §3.9）

| 段 | ID 规则（默认） | 依据 |
|---|---|---|
| `InputMonitor` | `InputMonitorBaseId ± frameIndex`（默认 `0x5FF` 递减；基址/方向由 `HwaCanIdConfig` 配置） | GenerationContext.GetMonitorCanId → HwaCanIdConfig.cs（下溢/上溢钳制到 [0x000,0x7FF]） |
| `OutputMonitor` | `OutputMonitorBaseId ± frameIndex`（默认 `0x6FF`） | 同上 |
| `AdcMonitor` | `AdcMonitorBaseId ± frameIndex`（默认 `0x7FF`） | 同上 |
| `HWA_IO_Test_Message_Received_Callout` | `RxCalloutBaseId + frameIndex`（默认 `0x5F0`，**帧号恒递增**，不受 FrameOrder 影响），CANFD 追加 ` \| CANIF_FD_FLAG` | GenerationContext.GetRxCalloutPduId → HwaCanIdConfig.cs（上溢钳制） |
| Adc 数组后缀 | 帧 0-9 → `0..9`；10-35 → `A..Z`；≥36 → 数字 | CodeGenHelpers.cs:42-47 |

> 注意：4 个基址全部由 CanId 配置面板/JSON 控制。自定义基址时仍无跨函数冲突检测（如 Input 基址区间与 RxCallout 区间重叠）——观察点见 §6.2。

### 5.5 编码与大小

| 项 | 规则 |
|---|---|
| 读编码 | 严格 UTF-8（不依赖 BOM），非法字节替换为 U+FFFD（VM:839-844） |
| 写编码 | `new UTF8Encoding(false)` → UTF-8 无 BOM（CodeFileSaver.cs:54） |
| 运行时兜底 | `System.Text.Encoding.Default=true`（Allinone.csproj:89） |
| 单文件上限 | 10 MB（`MaxFileSizeBytes`，VM:72）；超限异常文案 `文件大小 X.X MB 超过限制 10 MB`（VM:853-854） |
| 拖拽扩展名白名单 | `.h;.c`（DropZoneFileDropBehavior.cs:61） |
| 浏览对话框过滤 | `C 文件 (*.h;*.c)` / `*.h` / `*.c` / `*.*`，多选（VM:438-441） |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| TC-HWA-001 | 新建 VM（3 个 mock） | 读取初始状态 | `StatusText="就绪 — 请拖入 .h 头文件"`；`DropHintText="将 .h 头文件拖拽到此区域"`；`HasFile=HasEnums=IsBusy=false`；`TargetEnumName="INPUTS_ENUM"`；`EnumMembers` 为空 |
| TC-HWA-002 | 同上 | 分别检查 4 命令 CanExecute | `Parse=false`（无文件）、`Generate=false`、`Save=false`、`Browse=true` |
| TC-HWA-003 | 存在 `hwa_inputs_cfg.h` | `LoadFiles([该文件])` | `HasFile=true`；`LoadedFilePath` 为该路径；`DropHintText` 为文件名；`StatusText="已加载 1 个文件  —  点击「解析枚举」开始"`；`ParseCommand.CanExecute()=true` |
| TC-HWA-004 | 同上 + 1 个 `.c` | `LoadFiles([h, c])` | `DropHintText` 含 `已加载 1 个 .h + 1 个 .c 文件`；`StatusText` 显示 2 个文件 |
| TC-HWA-005 | 任意状态 | `LoadFiles(["a.txt"])`（无 `.h`） | `StatusText="未发现有效的 .h 头文件"`；`HasFile` 与 `EnumMembers` 不变（无副作用） |
| TC-HWA-006 | 已加载单 `.h`，mock `InferTargetAndCategory` 返回 `("OUTPUTS_ENUM", Output)` | `LoadFiles` | `TargetEnumName=="OUTPUTS_ENUM"` |
| TC-HWA-007 | mock `InferTargetAndCategory` 返回 null | `LoadFiles(单 .h)` | `TargetEnumName==""`（空串，非 null） |
| TC-HWA-008 | 已加载 `.h`，mock parser 返回 2 个 Input 成员 | 反射调 `AsyncExecuteParse` 并 await | `EnumMembers.Count==2`；`HasEnums=true`；解析回调所在线程 ID ≠ UI 线程 ID（既有测试 HwaParseBackgroundTests.cs:53-92） |
| TC-HWA-009 | 同上 | 解析完成后读 `StatusText` | 形如 `解析完成 — 1 个文件共 2 个成员，点击「生成代码」` |
| TC-HWA-010 | mock `InferTargetsAndCategories` 返回空列表 | 解析 | `HasEnums=false`；`StatusText="未找到任何目标枚举定义，请确认文件内容"` |
| TC-HWA-011 | 2 个 `.h`，其中 1 个路径在解析前删除/锁定使读取抛异常 | 解析 | `StatusText` 形如 `解析完成（1 个文件失败）— N 个成员`；成功文件的成员仍进入集合 |
| TC-HWA-012 | 已解析出成员 | 再次 `LoadFiles(新文件)` | `EnumMembers` 清空、`HasEnums=false`、`GeneratedCode==""` |
| TC-HWA-013 | 已解析 Input+Output+Adc 成员 | 读取计数属性 | `InputTotalCount/OutputTotalCount/AdcTotalCount` 与各类别数量一致；`SelectedCount == 所有选中成员之和`（默认全选） |
| TC-HWA-014 | 已解析成员 | `ShowOutput = false` | 该类别全部成员 `IsSelected=false`（`IsSelected` 不再对外暴露类别选中数，仅以总量/总选中判定）；默认视图过滤后不含 Output 行 |
| TC-HWA-015 | 承接 014 | `ShowOutput = true` | Output 成员重新全部 `IsSelected=true`；计数恢复 |
| TC-HWA-017 | 已解析成员 | 单个成员 `IsSelected=false` | `SelectedCount` 减 1（事件链 VM:355-358） |
| TC-HWA-018 | 已解析 Input 成员（GlobalIndex 0..8） | 读取 `CodePreview` | `GlobalIndex=8` 的行为 `s_au8_inputData1[0] \|=  ... << 0;`（CAN 模式跨帧切数组） |
| TC-HWA-019 | 承接 018 | `IsCanFd = true` | 同一成员预览变为 `s_au8_inputData0[1] ... << 0;`；`GeneratedCode` 自动按 CANFD 模式重建（非空）；`SaveCommand.CanExecute()=true` |
| TC-HWA-020 | 已解析 Output 成员且其 dout 配置 `OutputType="PWM_OUT"` | 解析后读 `IsPwm` / `OutputTypeKind` 与预览 | `IsPwm=true`、`OutputTypeKind=PWM_OUT`；预览含 `((HWA_GetOutputStatus(X)>0)?1:0)` |
| TC-HWA-020b | 已解析 Output 成员且其 dout 配置 `OutputType="L9305_POINT_OUT"`（非 PWM） | 解析后读 `IsPwm` / `OutputTypeKind` 与预览 | `IsPwm=false` 但 `OutputTypeKind=L9305_POINT_OUT`；预览仍含 `((HWA_GetOutputStatus(X)>0)?1:0)`（该类型在归一化白名单内） |
| TC-HWA-020c | 已解析 Output 成员，其成员名在 `c_s_DOUT_CONFIG` 中无对应条目 | 解析后读 `OutputTypeKind` 与预览 | `OutputTypeKind=Unknown`；预览为裸调用 `HWA_GetOutputStatus(X) << n` |
| TC-HWA-020d | 已解析 Output 成员，其 dout 配置 `OutputType="NSD83xx_OUT"`（已知数字量，`GrpName` 不含 PWM） | 解析后读 `IsPwm` / `OutputTypeKind` 与预览 | `IsPwm=false`、`OutputTypeKind=NSD83xx_OUT`；预览为裸调用 `HWA_GetOutputStatus(X) << n`（不在归一化白名单） |
| TC-HWA-020e | 同 020d 但 `GrpName` 含 `PWM`（如 `DIA5810x_PWM1`） | 解析后读 `IsPwm` 与预览 | `IsPwm=true` → 预览含 `((HWA_GetOutputStatus(X)>0)?1:0)`（`IsPwm` 启发式兜底生效） |
| TC-HWA-021 | 已解析 AdcMcu 3 个 + AdcMux 1 个 | 读 AdcMux 首成员预览 | 起始槽 = `3 + GlobalIndex*8`，行尾含 `// +CH1..CH7` |
| TC-HWA-022 | `HasEnums=true` 但全部成员取消勾选 | 执行 `GenerateCommand` | `StatusText="没有勾选任何枚举成员，请至少勾选一项"`；`GeneratedCode` 保持原值 |
| TC-HWA-023 | 已解析并勾选 Input 成员 | 执行 `GenerateCommand` | `GeneratedCode` 含 `Auto-generated by Allinone CodeGenerator`、`UINT8 g_u8_intputData0[8]`、`void InputMonitor(void)`、`void HWA_vTestInput(void)`；不含 `void OutputMonitor(void)`、`void AdcMonitor(void)` |
| TC-HWA-024 | 已勾选 Output 成员 | 生成 | 含 `void OutputMonitor(void)`、`void HWA_vTestOutput(void)`、`HWA_IO_Test_Message_Received_Callout`、`#ifdef IO_TEST`、`CanRxPduId == 0x5F0` |
| TC-HWA-025 | 已勾选 Adc 成员 | 生成 | 含 `void AdcMonitor(void)`、`s_au8_AdcData0[8]={0}`、`s_pduInfo.id = 0x7FF;` |
| TC-HWA-026 | 勾选 1 个、取消 1 个同字节 Input 成员 | 生成 | 未勾选行以 `//` 前缀出现且位序保留（`<< bitIdx` 不变） |
| TC-HWA-027 | `IsCanFd=true` 且有勾选成员 | 生成 | 声明数组为 `[64]`；`s_pduInfo.id` 行以 ` \| CANIF_FD_FLAG` 结尾；接收回调判据为 `(0x5F0 \| CANIF_FD_FLAG)` 且 `DataLength == 64` |
| TC-HWA-028 | `GeneratedCode` 非空，目标目录可写 | 调 `CodeFileSaver.SaveTextUtf8(path, code)` | 返回 `Success=true`；文件首 3 字节 ≠ `EF BB BF`（无 BOM）；重新读取内容与 `GeneratedCode` 相同 |
| TC-HWA-029 | 目标路径指向不存在的目录 | 同上 | `Success=false`；`ErrorMessage` 以 `目标目录不存在：` 开头 |
| TC-HWA-030 | 路径为空字符串 | 同上 | `Success=false`；`ErrorMessage=="保存路径不能为空。"` |
| TC-HWA-031 | 任意状态 | `IsBusy=true` | `Parse/Generate/Save/Browse/DropFiles` 全部 `CanExecute=false`（既有测试覆盖 Browse/Drop：HwaCommandGuardTests.cs:42-93） |
| TC-HWA-032 | — | `new HwaCodeGenerationViewModel(log, null)` | 抛 `ArgumentNullException`，`ParamName=="codeGenService"`（HwaCommandGuardTests.cs:27-32） |
| TC-HWA-033 | — | 构造时传 `null` log | 抛 `ArgumentNullException("log")`（VM:88-90） |
| TC-HWA-034 | 已解析成员 | 调 `Destroy()` | `EnumMembers` 为空；后续修改原成员 `IsSelected` 不再改变 `SelectedCount`（事件已退订） |
| TC-HWA-035 | — | 读 `KeepAlive` | `false`（导航离开即销毁） |
| TC-HWA-036 | 新建 VM（3 个 mock） | 读 CanId 面板初始状态 | 面板常驻展开（无 `IsCanIdPanelVisible` 折叠属性）；`HasCanIdValidationResult==false`（未校验且不拦保存）；`CanIdPreviewRows.Count==4` 且各行 `FrameCells[0].Text` = `0x5FF`/`0x6FF`/`0x7FF`/`0x5F0`（按默认配置基址计算）（`Constructor_CanIdPanel_InitialState_MatchesDefaults`） |
| TC-HWA-037 | 新建 VM | 面板常驻展开后经解析/Apply 路径 | `CanIdPreviewRows` 刷新为 4 行默认预览（InputMonitor/OutputMonitor/AdcMonitor/接收回调）；解析完成即即时同步（同 TC-HWA-046 回归，无需重开面板） |
| TC-HWA-046 | 同 TC-036 | 先 `ApplyCanIdConfig` 自定义四基址，再 `ResetCanIdConfigToDefault()` | `CurrentCanIdConfig` 四基址回到 0x5FF/0x6FF/0x7FF/0x5F0；预览单元格同步回落默认计算值；帧级修正全部清空；外部 JSON 文件不被删除 |
| TC-HWA-047 | 已加载 Input 成员并 Apply 基址 0x600 | 执行自动生成链路 | `GeneratedCode` 含 `s_pduInfo.id = 0x600;`（配置驱动生成） |
| TC-HWA-050 | 已构造 VM | 传 null `canIdConfigProvider` 构造 | 抛 `ArgumentNullException("canIdConfigProvider")` |
| TC-HWA-051 | 新建 VM | `ApplyCanIdConfig(RxCalloutBaseId=0x600 配置)` | `CurrentCanIdConfig.RxCalloutBaseId==0x600` 且其余基址保持默认；`GetRxCalloutPduId(0)==0x600`；接收回调预览单元格同步 `"0x600"`（基址输入已移除，基址仅经配置链变更）（`ApplyCanIdConfig_RxBaseChange_TakesEffectInPreviewAndEffectiveConfig`） |
| TC-HWA-053 | `HwaCanIdConfig{RxCalloutBaseId=0x5F0}`，FrameOrder=Decrement | `GetRxCalloutPduId(1)` | 返回 `0x5F1`（恒递增，不受 FrameOrder 影响） |
| TC-HWA-054 | `RxCalloutBaseId=0x7FE` | `GetRxCalloutPduId(2)` | 返回 `0x7FF`（上界钳制） |
| TC-HWA-055 | `RxCalloutBaseId=0x800` | `Validate()` | 返回含 `RxCalloutBaseId = 0x800` 的错误文本 |
| TC-HWA-056 | 已解析 130 Input（3 帧） | 手动修正 InputMonitor 帧 2 → `0x5FA`（**无需点按钮**） | `CurrentCanIdConfig.GetMonitorCanId("InputMonitor",2)==0x5FA`（修正帧按手动值）；帧 0/1 保持计算值 0x5FF/0x5FE；`FrameIdOverrides` 含 key `"InputMonitor:2"`（`FrameCell_Edit_ImmediatelyUpdatesEffectiveConfig`） |
| TC-HWA-057 | 同上 | 单元格输入非法文本 `GG` | 单元格 `IsValid=false`（红色反馈）；校验结果区报格式/范围错误且 `CanIdValidationFailed=true`，但「保存 .c 源文件」**不置灰**（仍可点击，点击后由保存前校验中止并提示「已取消保存」）；改回合法值后校验通过（`FrameCell_EditToInvalidText_FailsValidationThenFixRestores` / `SaveCommand_FrameValidationFailed_StaysExecutable_GateMovedIntoExecuteSave` / `ExecuteSave_FramesInvalid_AbortsWithoutDialog`） |
| TC-HWA-058 | 同上 | 修正帧 2 → `0x5FA` 后再改回计算值 `0x5FD` | 覆盖表移除该 key；`GetMonitorCanId` 回落计算值 |
| TC-HWA-059 | 同上 | 修正帧 2 → `0x5FA` 后改基址 `0x600` | 修正列表重建：未修正帧按新基址重算（0x600/0x5FF），帧 2 保留 `0x5FA` 且 `IsManual==true`（修正值为绝对 ID） |
| TC-HWA-060 | 同上 | 修正若干帧后调用 `ResetCanIdConfigToDefault()`（编程入口；原「恢复默认」「帧ID校验」「仅本次生效」三按钮均已移除） | 全部修正清空，帧 ID 回到默认计算值，`IsManual==false`（`ResetCanIdConfigToDefault_ClearsManualOverrides`） |
| TC-HWA-061 | 已解析含 PWM 的 Output（Rx 2 帧） | 修正接收回调帧 1 → `0x6AB`（编辑即生效） | `CurrentCanIdConfig.GetRxCalloutPduId(1)==0x6AB`（接收回调帧级修正同样即时生效）（`FrameCell_RxEdit_ImmediatelyUpdatesEffectiveConfig`） |
| TC-HWA-062 | Mock 解析 2 成员 + Generate 计数 | 拖入合法 .h | `GeneratedCode=="// V1"`、`HasEnums=true`、`Generate` 恰好调用 1 次（自动链路，无手动按钮）（HwaAutoPipelineTests） |
| TC-HWA-063 | 无 | 拖入不存在路径 | `StatusText` 含「未发现有效」；`AsyncParse` 从未调用 |
| TC-HWA-064 | 承接 062 完成首次链路 | 再次拖入同一文件 | `StatusText` 含「无需重复添加」；`AsyncParse` 仍仅 1 次 |
| TC-HWA-065 | 无 | `IsBusy=true` → 读 `IsInputEnabled` → `IsBusy=false` | 忙态 `IsInputEnabled=false`（CanFd 禁用），复位后恢复 true |
| TC-HWA-066 | 承接 062 | 取消勾选首个成员，等待 300ms 防抖 | `GeneratedCode=="// V2"`（按最新勾选自动重生成） |
| TC-HWA-067 | Mock AsyncParse 抛 `InvalidOperationException` | 拖入合法 .h | `StatusText` 含「解析失败」；`GeneratedCode` 保持空；不生成 |
| TC-HWA-068 | 承接 062 | 读 `SaveCommand.CanExecute()` | `IsBusy=false` 且 `CanExecute()=true`（生成后保存按钮禁用必须解除） |
| TC-HWA-069 | 承接 062 | `IsCanFd = true` | `GeneratedCode=="// V2"`（总线口径变化自动重生成）；`SaveCommand.CanExecute()=true` |
| TC-HWA-070 | 订阅 `SaveCommand.CanExecuteChanged` 计数 | 拖入合法 .h 完成自动链路 | 事件触发次数 >0（WPF Button 依赖该事件刷新禁用状态；防命令通知链回归） |
| TC-HWA-071 | 新建 VM（3 个 mock） | 读 `InputEnumMacroExpandEnabled` 初始值 | 默认 `true`（宏展开默认开启） |
| TC-HWA-072 | 拖入合法 .h 完成自动链路 | 设 `InputEnumMacroExpandEnabled = false` | 宏开关影响成员集合 → 触发**完整重解析**：`AsyncParse` 再次被调用且第 4 参 `It.IsAny<bool>()` 实参为 `false`；`GeneratedCode` 按关闭口径重生成（Verify Times.Exactly(2)） |
| TC-HWA-073 | 新建 VM（3 个 mock） | 读 `OutputEnumMacroExpandEnabled` 初始值 | 默认 `true`（输出宏展开默认开启） |
| TC-HWA-074 | 拖入合法 .h 完成自动链路 | 设 `OutputEnumMacroExpandEnabled = false` | 触发**完整重解析**且第 5 参实参为 `false`、第 4 参（输入宏展开）保持 `true`（两开关独立）；Verify Times.Exactly(2) |
| TC-HWA-075 | `ParseEnums`（Output 类别） | 传 `expandOutputPlaceholder=false` | `OUTPUTS_TABLE` 占位不还原为真实成员，结果为空（占位 token 被降级剔除） |
| TC-HWA-076 | `ParseEnums`（Input 类别） | 传 `macroContext=null` | 普通枚举成员按原样解析不展开（输入/输出路径互不干扰） |
| TC-HWA-077 | 已解析 130 Input + 100 Output，`ShowInput=false` 后设 `InputEnumMacroExpandEnabled=false` | 宏展开重解析（成员重建默认全勾选）后校验 | `ShowInput` 保持 `false`；Input 成员全部仍 `IsSelected=false`（`SelectedCount` 不为 230/全选回升），Output 100 项保持勾选——`ApplyCategorySelectionToMembers` 保证类别勾选一致性（HwaParseBackgroundTests `MacroToggleAfterInputUncheck_KeepsInputUnselected_CountReconciled`） |
| TC-HWA-078 | 6 个数字量 + 6 个 PWM 通道按 `GlobalIndex` 交替 | `OutputLayoutPlanner.Plan(...)` | `TotalBytes==12`（PWM 前强对齐丢弃半字节必须计入）、`FrameCount==2`；旧估算式 `6+⌈6/8⌉=7` 字节会欠分配（OutputLayoutPlannerTests `Plan_InterleavedDigitalAndPwm_TotalBytesCountsDiscardedNibbles`） |
| TC-HWA-079 | 7 个数字量（占满 bit0-6）+ 同 `portName`、`pinIndex` 通道号 1/2（`DRV780X_PWM_OUT`）的 2 成员 | 同上看 H 桥组位置 | 组整体跳到下一字节（`bitIdx>6` 不跨字节），组首 `(byte1,bit0)`、次成员 `(byte1,bit1)`（`Plan_HBridgeAtBit7_JumpsToNextByteWithoutCrossing`） |
| TC-HWA-079a | 同 `portName`、`pinIndex` 通道号 1/2（声明顺序颠倒为 2 在前） | `Plan(...)` | 成组且组内顺序取通道号升序（通道 1 在前）；通道 2 落组首相邻位 `(0,1)`（`Plan_HBridgeChipPins1And2_FormsHBridgeInPinOrder`） |
| TC-HWA-079b | 同 `portName`、`pinIndex` 通道号 1..4 | `Plan(...)` | 形成 2 组 (1,2)(3,4)，共占 4 bit → `TotalBytes==1`（`Plan_HBridgeChipPins1To4_FormsTwoHBridgeGroups`） |
| TC-HWA-079c | 同 `portName`、`pinIndex` 通道号 1/3（不成相邻奇偶对） | `Plan(...)` | 不成组，两成员均退回 PWM 通道分支，`HBridgeGroups` 为空（`Plan_HBridgeChipPinsNotAdjacentPair_NoHBridgeGroup`） |
| TC-HWA-079d | 同 `portName`、`pinIndex` 为空（无法提取通道号） | `Plan(...)` | 不成组，均退回 PWM 通道分支（`Plan_HBridgeChipWithoutPinIndex_NoHBridgeGroup`） |
| TC-HWA-079e | 同 `portName`、`pinIndex` 通道号 1/2/5 | `Plan(...)` | 仅 (1,2) 成组，通道 5 无通道 6 配对退回 PWM 通道分支（`Plan_HBridgeChipLeftoverOddPin_FallsBackToPwmChannel`） |
| TC-HWA-079f | 非 H 桥类型（`SA521xxhhp_PWM_OUT`）、同 `portName` 相邻通道号 HB1/HB2 | `Plan(...)` | 不参与 H 桥分组，两成员均退回 PWM 通道分支（`Plan_NonHBridgeOutputType_SameChipAdjacentPins_NoHBridgeGroup`） |
| TC-HWA-079g | 同 `portName`、`pinIndex` 通道号 7/8（`SA5290x_INTPWM_OUT`） | `Plan(...)`，帧长 8 | 方向 2 bit（`ByteIdx=0`/`BitIdx=0,1`）+ 共用占空比 `DutyByteIdx=1`，`TotalBytes==2`，`Form==HBridgeInternalDuty`（`Plan_Sa5290xIntPwmPins7And8_AddsSharedDutyByte`） |
| TC-HWA-079h | 3 个数字量（占 bit0-2）+ 上述 SA5290x 组 | `Plan(...)` | 方向位接在 `bit3/bit4`，占空比字节仍强对齐到 `byte1`（丢弃剩余 3 bit），`DutyByteIdx==1`（`Plan_Sa5290xDutyByte_AlignsAfterDirectionBits`） |
| TC-HWA-079i | 上述 SA5290x 组 | 生成 `HWA_vTestOutput` | 输出独立注释 `/* SA5290x internal-PWM H-bridge group (shared duty) */`、方向位条件 `if`/`else if`、`TLE9210X_LOW` + 共用占空比字节传值，且不含 `TLE9210X_HIGH);`（`Generate_Sa5290xHBridge_UsesSharedDutyTemplate`） |
| TC-HWA-080 | 数字量 + PWM + H 桥混合成员 | 生成 `HWA_vTestOutput` 后从文本反推 `(帧号, 帧内字节)` | 与 `plan.Entries` 的 `ByteIdx`/`BitIdx` 逐条一致（HwaTestOutputGeneratorTests `Generate_GeneratedAddresses_MatchPlannerEntries`） |
| TC-HWA-081 | 同 TC-078 的交错成员表 | 生成全局声明与接收回调 | 声明 `g_u8_hwa_test_msg0[8]` 与 `msg1[8]` 两个数组；回调生成 2 个 `memcpy` 分支（GlobalDeclarationsGeneratorTests / HwaRxCalloutGeneratorTests） |
| TC-HWA-082 | 无任何 Output 成员 | `Plan(空表, 帧长 8)` 与预览帧数 | `TotalBytes==1`、`FrameCount==1`，接收回调仍生成 1 个分支（下限兜底，与既有行为一致） |

### 6.2 边界与异常场景

| 场景 | 触发方式 | 期望行为 | 依据 |
|---|---|---|---|
| 负 `GlobalIndex` 已钳制 | `.h` 中 `MEM = -1` | 解析层 Warn 日志并回退为自动计数；生成代码中无 `[-1]` / `<< -1` | HeaderParser.cs:146-150 |
| 显式值溢出/超长表达式 | `MEM = SYM + 99999999999999` | `int.TryParse` 失败 → 该显式值忽略，沿用当前计数器；**不抛 OverflowException**、不中断整个文件解析 | HeaderParser.cs:279-285（P2-17） |
| CAN ID 下溢 | 帧数超过基址（`frameIndex > 0x5FF`） | `GetMonitorCanId` 返回 0，不生成负 ID | CodeGenHelpers.cs:30-35（P2-9） |
| Adc 帧号 ≥ 36 | 大量 MUX 成员（CAN 模式） | 数组后缀回退为数字，仍是合法 C 标识符 | CodeGenHelpers.cs:42-47 |
| 解析中换文件被禁用 | `IsBusy=true` 时触发 Drop/Browse | 命令不执行，`_loadedFiles` 不被修改 | VM:115-121；HwaCommandGuardTests.cs:85-93 |
| 构造失败零副作用 | 传 null 依赖 | 抛 `ArgumentNullException`，未注册任何事件/未创建后台任务 | VM:90-92（构造体内无 IO） |
| 保存失败结果化 | 目录不存在 / 无权限 / 文件被占用 / 路径非法 / 格式不支持 | 5 类异常各自映射到 `SaveFileResult.Fail(前缀文案)`；`StatusText="保存失败：..."`；不抛异常到命令层 | CodeFileSaver.cs:57-76、VM:715-719 |
| 保存对话框取消 | `SaveFileDialog` 返回非 true | 无状态变更、无日志 | VM:706 |
| 超大文件 | 单文件 > 10 MB | 该文件计入 `parseErrors`，其余文件正常解析 | VM:849-855、VM:601-605 |
| 非法字节文件 | 含非 UTF-8 字节的 `.h` | 非法字节替换 U+FFFD，合法枚举仍被解析 | VM:839-844 |
| 无枚举文件 | 文件名不含 INPUT/OUTPUT | `InferTargetsAndCategories` 返回空 → 该文件跳过（不计入 `parseErrors`，但 `totalFiles++`） | HeaderParser.cs:191-192、VM:574-599 |
| 未分类成员（`Category=null`） | 直接构造 `EnumMemberModel` 注入集合 | 过滤器判定不可见；不计入任何计数；`CategoryToMode(null)` 归为 Input | VM:308、VM:336、VM:743 |
| 空 `EnumMembers` 生成 | `HasEnums` 被外部置 true 后生成 | 走"未勾选"分支返回，`GeneratedCode` 不变 | VM:649-654 |
| 帧内 ID 冲突风险 | 自定义基址时 Input 区间与 RxCallout 区间可能重叠（默认 0x5FF-15 == 0x5F0 已因 Input 帧数 < 16 而不触发） | 已由帧 ID 校验的**跨函数重复检测**覆盖：`BuildFrameIdValidationReport` 把 Input/Output/Adc/Rx 全部帧并入同一 CanId 分组表，重复即报「重复 ID 0xNNN」并置橙色高亮 | HwaCanIdConfig.GetMonitorCanId vs GetRxCalloutPduId；`BuildFrameIdValidationReport`（VM:369） |
| 帧单元格输入溢出 | 帧单元格输入 `FFFFFFFFFF` | `int.TryParse(HexNumber)` 返回 false → `IsValid=false` → 校验报告计入格式/范围错误、保存前校验拒绝该次保存，**不抛 OverflowException** | CanIdFrameCell 解析（HwaCanIdConfig.TryParseCanIdHex） |
| 外部 JSON 非法 | 外部文件写坏 JSON | Provider 逐级回退内嵌资源，页面正常显示内嵌默认 | HwaCanIdConfigProvider.cs |
| OnNavigatedTo 竞态 | 配置加载 await 期间导航离开 | `!_activationScope.IsActive` 校验后放弃写状态，不抛不写 | VM:1024（规则 11.3） |
| 生成器抛非致命异常 | mock `Generate` 抛 `InvalidOperationException` | `StatusText="代码生成失败：..."`；`GeneratedCode` 清空；异常不逃逸命令层 | VM:1017-1031；HwaCommandExceptionIsolationTests.cs |
| 生成器抛致命异常 | mock `Generate` 抛 `OutOfMemoryException` | 异常过滤器放行，冒泡给全局防线（进程崩溃语义），finally 复位 IsBusy | HwaCommandExceptionIsolationTests.cs |
| 解析器抛非致命/致命异常 | mock `AsyncParse` 抛普通/OOM 异常 | 非致命：`StatusText="解析失败：..."` + 任务正常完成；致命：任务 faulted 携带原异常 | HwaCommandExceptionIsolationTests.cs |
| 总线切换抛非致命/致命异常 | mock `UpdateCodePreviews` 抛普通/OOM 异常 | 非致命：`StatusText="总线模式切换失败：..."` 不逃逸绑定引擎；致命：setter 放行 | HwaCommandExceptionIsolationTests.cs |
| Browse/Drop 命令层异常 | 对话框 COM 失败 / `LoadFiles` 内部异常 | 命令层 try-catch 转 `StatusText` 提示 + Error 日志，不逃逸 Behavior/绑定调用链 | VM:880-924 |

### 6.3 可测性说明

| 项 | 说明 |
|---|---|
| Mock 点 | `ILogService`、`IHeaderParser`、`IDoutConfigParser`、`IHwaCanIdConfigProvider` 四个构造注入接口（Moq `MockBehavior.Loose`，见 HwaCommandGuardTests.cs:17-24）；`AsyncLoad` 可按需 Setup |
| 无需 mock 的可控点 | `IsBusy`、`HasFile`、`HasEnums`、`GeneratedCode` 均为公共可写属性，可直接构造守卫场景；帧修正经 `CanIdPreviewRows` 单元格 `Text` 驱动（`ApplyCanIdConfig(HwaCanIdConfig)` 可直接注入配置级基址变更；面板常驻展开，无折叠属性） |
| 私有方法访问 | `AsyncExecuteParse` 通过反射 `BindingFlags.Instance \| NonPublic` 调用（HwaParseBackgroundTests.cs:47-49） |
| UI 线程要求 | 涉及 `ObservableCollection` 与 `CollectionViewSource` 的用例需 `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync`（HwaParseBackgroundTests.cs:23、62、85） |
| 线程断言手法 | 在 mock 回调里记录 `Thread.CurrentThread.ManagedThreadId` 与 UI 线程 ID 比较（HwaParseBackgroundTests.cs:69/79/88-89） |
| 纯函数直测 | `HwaCanIdConfig`（`GetMonitorCanId` / `GetRxCalloutPduId` / `Validate` / `Default`）、`OutputTypeClassifier`（`Classify` 11 类已知宏 + 未识别回落 / `UsesNormalizedGetter` 逐枚举分派）、`CodeGenHelpers`（`AdcFrameSuffix` / `GetGetterExpr` / `BuildBitPackLine` / `ShouldNormalizeGetter`）、`CodeFileSaver.SaveTextUtf8`、`HeaderParser`、`DoutConfigParser`、`BitPackMonitorGenerator`（`L9305_POINT_OUT` 三元 vs 数字量/`Unknown` 裸调用）、7 个 `IFunctionGenerator`（构造 `GenerationContext` 即可，无需 UI 线程） |
| 生成器快照测试建议 | 固定 `AllMembers` + `Bus` + `CanIdConfig` 后对 `Generate(ctx)` 输出做全文快照，可覆盖对齐宽度、注释位序、帧切分、CanId 基址等格式细节 |
| 既有测试基线 | `HwaCommandGuardTests.cs`（构造非空校验 + 忙态守卫）、`HwaParseBackgroundTests.cs`（解析后台化 + 成员填充）、`Services/HwaCanIdConfigTests.cs`（CanId 帧映射/校验/钳制/帧级覆盖/生成器消费配置，覆盖 4 基址默认值、范围校验、递增递减、接收回调恒递增与钳制、边界、未知函数名回落、FrameIdOverrides 覆盖优先与 WithFrameIdOverrides 拷贝、RxCalloutGenerator 配置驱动）、`ViewModels/HwaCanIdPanelTests.cs`（面板级 VM 交互 27 个 Fact：TC-HWA-036 初始状态 / 046 重置默认 / 051 接收回调基址生效 / 回归-面板展开时解析完成修正列表即时同步 / 回归-清空文件后回落单帧 / 回归-AdcMonitor 帧数估算与生成器总线口径一致 / 回归-超 8 帧全量显示无截断 / TC-056 单元格编辑即时并入生效配置 / TC-057 非法文本校验失败后修复恢复 / TC-058 改回计算值移除修正 / TC-059 基址变更后修正保留且其余帧重算 / TC-060 ResetCanIdConfigToDefault 编程入口清空修正 / TC-061 接收回调帧级修正即时生效 / 帧 ID 校验：默认映射通过报告 + 格式错误 + 超范围 + 跨函数重复分配 + 下次编辑整体重建结果 / 保存门控：重复 ID 阻止保存且保留修正 + `SaveCommand` 禁用直至校验通过 + `ExecuteSave` 非法帧中止保存不弹对话框 / 校验结果 ListBox：Issues 集合填充 + 重复帧高亮标记 + 修复后高亮重置 / 帧编辑触发防抖自动重生成 + 多问题分号换行分隔 / 清空头文件：基址覆盖后恢复配置链默认（0x600 基址））、`Behaviors/CanIdFrameIdValidationBehaviorTests.cs`（验证行为 11 个 Fact：非法格式标红 / 超范围标红 / 合法初始无本地值且保留原始 ToolTip / 非法→合法清除本地值并恢复 ToolTip / 合法→非法标红 / 分离清除错误视觉 / 输入过滤：非 hex 键入拦截 / hex 长度封顶 3 位 / 前缀字符位置校验 / 粘贴混合文本清洗截断 / 无前缀超长 hex 粘贴截断） |
| 覆盖缺口（建议补） | 生成器输出格式、`ExecuteSave` 结果分支、类别开关的"批量勾选"副作用、`parseErrors` 降级路径、面板级 VM 交互（TC-HWA-036~050 中 038/039/042/043/047/048 尚无自动化用例） |
