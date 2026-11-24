# HwaJsonGenerationView 规格文档（测试 JSON 文件生成 / IO 源→JSON 配置生成页）

> 视图：`Allinone/Views/HwaJsonGenerationView.xaml`（270 行）
> ViewModel：`Allinone/ViewModels/HwaJsonGenerationViewModel.cs`（648 行）
> 导航注册：`App.xaml.cs:445` `containerRegistry.RegisterForNavigation<HwaJsonGenerationView, HwaJsonGenerationViewModel>()`
> 本文档把该 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据；所有结论均标注代码出处（`文件:行号`）。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

加载 `hwa_Io_test.c` 源文件，用正则解析 4 类 IO 映射模式（InputMonitor / OutputMonitor / HWA_vTestOutput / AdcMonitor），在 3 张统计卡片展示计数，并通过页面右键菜单把结果保存到用户选择的目录下的 `input.json` / `output.json` / `analog.json` 三份测试配置（存在同名文件时先确认覆盖，原子写）。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 交互入口 | 代码位置 |
|---|---|---|---|
| UC-01 | 拖拽 `.c` 源文件到蓝色拖拽区 | `DropFilesCommand`（`AllowedExtensions=".c"`） | `HwaJsonGenerationView.xaml:202`、`HwaJsonGenerationViewModel.cs:191`-`210`、`212`-`232` |
| UC-02 | 点击拖拽区，用文件对话框浏览选择 `.c` | `BrowseFileCommand` | `HwaJsonGenerationView.xaml:204`、VM `175`-`189` |
| UC-03 | 在页面任意位置（含空白处）右键 → 菜单「解析 .c 文件」，后台读文件 + 后台解析，刷新 3 张统计卡片 | `ParseCommand`（挂在 `UserControl.ContextMenu` 上的 `MenuItem`） | `HwaJsonGenerationView.xaml:140`-`150`、VM `234`-`292` |
| UC-04 | 右键 → 菜单「保存 JSON」，弹出 `OpenFolderDialog` 选择目录；若目标目录已有同名 JSON 先确认覆盖；确认后在该目录下原子写出 3 个 JSON | `SaveCommand` → `PickOutputDirectory` → `ConfirmOverwriteExisting` | `HwaJsonGenerationView.xaml:152`-`160`、VM `294`-`364`、`366`-`389`、`391`-`420` |
| UC-05 | 目录选择框点「取消」→ 不写盘、不进入忙态、不改状态文本 | `PickOutputDirectory` 返回 `null` | VM `299`-`300`、`385` |
| UC-06 | 目标目录已存在 `input.json` / `output.json` / `analog.json` 中任一文件 → 弹「确认覆盖」YesNo 警告框；选「否」→ 直接返回，不写盘、不进入忙态、不改状态文本，并记 Info 日志 | `ConfirmOverwriteExisting`（`MessageBox`，默认按钮「否」） | VM `303`、`391`-`420`、`64` |
| UC-07 | 加载超过 10 MB 的 `.c` 文件被拒绝并提示 | `ValidateFileSize` | VM `216`、`597`-`602` |
| UC-08 | 解析/保存进行中，浏览、拖拽与两项菜单命令均被禁用 | 命令谓词 `!IsBusy` | VM `93`-`102` |
| UC-09 | 导航离开/销毁页面后取消在途任务并失效代际 | `OnNavigatedFrom` / `Destroy` → `CancelInFlightWork` | VM `616`-`622`、`624`-`631`、`637`-`646` |

### 1.3 功能清单

| # | 功能 | 触发 | 前置条件 | 结果（可观测） | 代码位置 |
|---|---|---|---|---|---|
| F-01 | 拖拽加载 | 拖入文件 | `!IsBusy`，含 `.c` 后缀项 | 取第一个 `.c`；`DropHintText="已加载：{文件名}"`；`StatusText="文件已加载 — 右键选择「解析 .c 文件」开始解析"` | VM `191`-`210`、`217`-`224` |
| F-02 | 拖拽非 `.c` | 拖入无 `.c` 的文件 | `!IsBusy` | `StatusText="仅支持 .c 源文件"`；`HasFile` 不变 | VM `206`-`209` |
| F-03 | 浏览加载 | 点击拖拽区 | `!IsBusy` | 对话框初始目录为上次文件所在目录，缺失时回落桌面 | VM `175`-`189` |
| F-04 | 大小校验 | 加载任意文件 | — | >10 MB 抛异常并被捕获 → `StatusText="加载失败：文件大小 X.X MB 超过限制 10 MB"`；`HasFile` 保持原值 | VM `216`、`227`-`231`、`597`-`602` |
| F-05 | 解析 | 右键菜单「解析 .c 文件」 | `HasFile && !IsBusy` | 3 张卡片数值刷新、`HasResult=true`、`StatusText="解析完成 — Input n 项 / Output n 项 / ADC n 项"` | VM `234`-`292`（成功路径 `261`-`269`） |
| F-06 | 保存 JSON | 右键菜单「保存 JSON」 | `HasResult && !IsBusy` | 弹出目录选择框；目标目录已有同名 JSON 时先弹覆盖确认；确认后写出 3 个 JSON；`StatusText="已保存 3 个 JSON 至 {dir}"`；取消目录或拒绝覆盖均无任何写盘 | VM `294`-`364`、`366`-`389`、`391`-`420` |
| F-07 | 忙态互斥 | 解析/保存期间 | — | 4 个命令 `CanExecute` 均为 false | VM `93`-`102` |
| F-08 | 换文件失效结果并清零统计 | 加载新文件 | 已解析过 | `HasResult=false`；`ResetStatistics()` 使 7 个计数归零 → 保存菜单项禁用（`_lastResult` 保留但不可用） | VM `220`-`222`、`424`-`433` |
| F-09 | 取消 | 导航离开/销毁 | 任务进行中 | `CancelInFlightWork`：Cancel + Dispose，`_lastResult=null` | VM `616`-`631`、`637`-`646` |
| F-10 | 统计展示 | 解析完成 | — | Input / Output / ADC 3 张卡片 + 帧数副标题 | `HwaJsonGenerationView.xaml:230`-`268` |
| F-11 | 覆盖确认 | 保存前目标目录存在 `input.json` / `output.json` / `analog.json` 中任一 | 已选择目录 | 无冲突则不弹框直接保存；有冲突弹「确认覆盖」（YesNo + Warning，默认「否」），选「否」放弃保存 | VM `303`、`391`-`420`、`64` |
| F-12 | 解析失败清零统计 | 解析异常 | 当前代际 | `HasResult=false` 且 `ResetStatistics()` 使 7 个计数归零 | VM `278`-`283`、`424`-`433` |

### 1.4 非功能需求

| 类别 | 要求 | 实现事实 |
|---|---|---|
| 文件上限 | 单文件 10 MB，防 OOM | `MaxFileSizeBytes = 10*1024*1024`（VM `54`）；`ValidateFileSize` 在**加载时**校验（VM `597`-`602`），而非解析时 |
| 取消 | 解析读文件、解析计算、保存写盘均可取消 | `Task.Run(..., ct)`（VM `253`-`258`、`327`-`340`）；`ct.ThrowIfCancellationRequested()`（VM `582`、`587`）；解析器内每个函数前检查（`IoSourceParser.cs:186`） |
| 性能 | UI 线程不做文件 IO 与正则解析 | 读文件与解析都在 `Task.Run` 内（VM `253`-`258`）；全部正则 `RegexOptions.Compiled`（`IoSourceParser.cs:29`-`132`） |
| 写盘安全 | 临时文件 + 原子替换，避免半写损坏 | `WriteJsonAsync`：写 `path + ".tmp"` → `File.Replace` 或 `File.Move`（VM `579`-`593`） |
| 数据安全 | **不静默覆盖用户数据**：保存前按 `JsonFileNames` 逐个检查目标目录，存在任一同名文件即弹「确认覆盖」YesNo 警告框（默认「否」），用户选「否」直接返回、不写盘、不进入忙态 | `JsonFileNames`（VM `64`）；`ConfirmOverwriteExisting`（VM `395`-`420`）；调用点（VM `303`） |
| 编码 | JSON 以 UTF-8 无 BOM 写出，中文不转义 | `new UTF8Encoding(false)`（VM `586`）、`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`（VM `60`）；源文件按 `Encoding.UTF8` 读取（VM `254`） |
| 容错 | 解析异常不清空已解析部分（部分成功语义） | `IoSourceParser.Parse` 末端防线把未知异常转告警（`IoSourceParser.cs:150`-`155`） |
| 日志 | 统一经 `ILogService` 输出，VM 不再使用条件编译符号 | VM `47`-`51` 的 `LogDebug/LogInfo/LogWarn/LogError` 转发；工程内已无 `ENABLE_LOG_HWAJSON` 符号定义 |
| 异常处理 | 命令内 `try/catch`，`OperationCanceledException` 单独分支（仅记日志） | VM `250`-`291`、`317`-`363` |
| 交互一致 | 右键菜单使用统一自定义样式（白底、圆角 8、细边、投影、悬停浅蓝） | `HwaContextMenu` / `HwaContextMenuItem` / `HwaContextMenuSeparator`（`HwaJsonGenerationView.xaml:54`-`136`） |

---

## 2. 设计

### 2.1 MVVM 结构

```
HwaJsonGenerationView.xaml (AutoWireViewModel=True, xaml:7)
    │  Row0 标题 + StatusText（Auto / * 两列，StatusText 右对齐 + ToolTip）  xaml:172-188
    │  Row1 拖拽区（DropZoneFileDropBehavior .c / MouseLeftButtonDownCommandBehavior）  xaml:191-227
    │  Row2 UniformGrid Columns=3：3 张统计卡片（Input / Output / ADC）  xaml:230-268
    └─ UserControl.ContextMenu（HwaContextMenu）          xaml:140-162
         ├─ MenuItem「解析 .c 文件」→ ParseCommand        xaml:142-150
         ├─ Separator                                     xaml:151
         └─ MenuItem「保存 JSON」→ SaveCommand            xaml:152-160
    ▼
HwaJsonGenerationViewModel (BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime — VM:31)
    ├── IIoSourceParser  纯函数式解析（string source → ParsedIoResult）
    ├── ILogService      分级日志
    ├── Microsoft.Win32.OpenFolderDialog  保存目录选择（模态）
    └── System.Windows.MessageBox         覆盖确认（模态，YesNo + Warning）
```

**View 层事实**：标题栏中原有的两个按钮已删除，两个动作全部由挂在 `UserControl` 上的右键菜单提供，因此页面任意位置（含空白区域）右键都会弹出菜单。两个 `MenuItem` **未绑定 `IsEnabled`**（`xaml:142`、`152`），使能完全由命令谓词 + `ObservesProperty` 驱动（VM `93`-`102`），与 EprmSignalMapping 页的 `IsEnabled` 绑定风格相反——自动化测试应直接断言 `ParseCommand.CanExecute()` / `SaveCommand.CanExecute()`。

**View 层事实：Row0 列布局与状态文字截断**——标题栏 `Grid`（`xaml:172`-`188`）的列定义由原 `* / Auto` 改为 `Auto / *`（`xaml:173`-`176`）：标题 `StackPanel` 落在 `Auto` 列（`xaml:178`-`181`），按内容自适应宽度；`StatusText` 落在剩余 `*` 列（`xaml:184`-`187`），宽度受限后 `TextTrimming="CharacterEllipsis"` 才会真正生效。`StatusText` 同时绑定 `ToolTip="{Binding StatusText}"`（`xaml:185`），被截断后仍可悬停查看完整保存路径（如 `"已保存 3 个 JSON 至 ..."`）。

**View 层事实：菜单样式**——`HwaContextMenu`（`xaml:55`-`80`，白底、圆角 8、细边、`DropShadowEffect` 投影）、`HwaContextMenuItem`（`xaml:82`-`125`，悬停底 `#E3F2FD` + 文字 `#1565C0`，禁用文字 `#BDBDBD`）、`HwaContextMenuSeparator`（`xaml:127`-`136`）。两项图标均为 16×16 矢量 `Path`（描边、无填充）：解析项蓝 `#1565C0`（`xaml:146`-`148`），保存项绿 `#388E3C`（`xaml:156`-`158`）。

**View 层事实：`Run.Text` 的绑定须显式 `Mode=OneWay`**——统计卡片内的 `<Run Text="{Binding InputFrameCount, Mode=OneWay}" />`（`xaml:238`、`:250`、`:252`、`:264`）。依据：`Run.Text` 的依赖属性元数据 `BindsTwoWayByDefault=True`（`TextBlock.Text` 为 `False`），省略 Mode 时默认按 TwoWay 建立绑定；绑到只读属性会在 XAML 加载阶段抛 `InvalidOperationException`（输入数据页悬浮徽标即因此报错），绑到可写属性虽不报错但语义错误——`Run` 不可编辑，不存在写回。故按 AGENTS 绑定模式优先级（`OneTime` > `OneWay` > `TwoWay`）显式声明 `OneWay`。此处不用 `OneTime`：统计值在重新解析后会变化，需持续同步。

### 2.2 状态管理

| 类型 | 成员 | 初值 | 位置 |
|---|---|---|---|
| 文件状态 | `LoadedFilePath` / `LoadedFileName` | `string.Empty` | VM `68`-`69`、`117`、`124` |
| 文件状态 | `HasFile` | `false`；`LoadFile` 成功置 true | VM `71`、`138`、`219` |
| 结果状态 | `HasResult` | `false`；解析成功置 true，`LoadFile` 置 false，解析异常置 false | VM `72`、`145`、`220`、`267`、`281` |
| 忙状态 | `IsBusy` | `false`；解析/保存入口置 true，`finally` 复位（仅当前代际） | VM `73`、`152`、`247`、`314`、`290`、`362` |
| 提示 | `DropHintText` | `"将 .c 源文件拖拽到此区域"` | VM `67`、`110` |
| 状态 | `StatusText` | `"就绪 — 请拖入 .c 源文件"` | VM `70`、`131` |
| 统计 | `InputFrameCount` / `InputSignalCount` / `OutputFrameCount` / `OutputTestFrameCount` / `OutputSignalCount` / `AdcFrameCount` / `AdcSignalCount` | 0 | VM `75`-`81`、`158`-`164` |
| 统计清零 | `ResetStatistics()` | 私有方法：7 个计数全部置 0；`LoadFile` 成功路径与解析异常分支各调用一次 | VM `222`、`283`、`424`-`433` |
| 私有状态 | `_lastOutputDirectory` | `null`；保存对话框确认后记录用户所选目录 | VM `39`、`387` |

> 告警状态已移除：VM 中不再有 `WarningCount` 属性与 `Warnings` 集合，`Destroy` 也不再清空告警集合。解析服务侧的 `ParsedIoResult.Warnings` 仍会产出（用于部分成功语义），但本页不展示、不计数。

**`HasFile` / `HasResult` / 统计的联动**：`LoadFile` 成功时依次置 `LoadedFilePath`、`LoadedFileName`、`HasFile=true`、`HasResult=false`，并立即调用 `ResetStatistics()`——换文件即清空上一文件的 7 个计数，避免卡片残留旧数值（VM `217`-`222`）；解析成功由 `UpdateStatistics(result)` 逐项填充（VM `266`、`435`-`444`）；解析异常且 `session.IsCurrent` 时 `HasResult=false` 与 `ResetStatistics()` 同步执行（VM `281`-`283`）。注意：`LoadFile` 的异常路径（大小超限等）只写 `StatusText`，不改 `HasFile`/`HasResult`，也不清零统计（VM `227`-`231`）。

**命令 CanExecute 矩阵**（VM `93`-`102`）：

| 命令 | 谓词 | ObservesProperty |
|---|---|---|
| `BrowseFileCommand` | `!IsBusy` | `IsBusy` |
| `DropFilesCommand` | `_ => !IsBusy` | `IsBusy` |
| `ParseCommand` | `HasFile && !IsBusy` | `HasFile`、`IsBusy` |
| `SaveCommand` | `HasResult && !IsBusy` | `HasResult`、`IsBusy` |

### 2.3 依赖注入

| 注入接口 | 实现 | 注册位置 | 生命周期 |
|---|---|---|---|
| `ILogService` | `LogService`（测试/降级为 `NullLogService`） | `App.xaml.cs:346`、`:348` | Singleton |
| `IIoSourceParser` | `IoSourceParser` | `App.xaml.cs:380` | Singleton |

两个参数均 `?? throw new ArgumentNullException`（VM `88`-`89`）；构造体内仅做字段赋值、4 个命令初始化与一条 Debug 日志（VM `85`-`105`），无业务逻辑、无后台任务，符合 AGENTS §2.4。

### 2.4 生命周期

| 阶段 | 行为 | 位置 |
|---|---|---|
| `OnNavigatedTo` | 仅 Info 日志“页面激活” | VM `606`-`609` |
| `IsNavigationTarget` | 恒 `true` | VM `611` |
| `KeepAlive` | `false` —— 工具页，切换视图即销毁 | VM `614` |
| `OnNavigatedFrom` | `CancelInFlightWork()` → `_activationScope.Leave()` → Info 日志（**会取消在途任务**） | VM `616`-`622` |
| `Destroy` | Warn 日志 → `CancelInFlightWork()` → `_activationScope.Leave()` → `_lastResult=null`（**不再清空告警集合**） | VM `624`-`631` |
| 代际校验 | `_activationScope.Enter()` 后在写状态前检查 `session.IsCurrent`；`Leave()` 使旧续体失效 | VM `245`、`261`、`278`、`288`、`290`、`312`、`343`、`355`、`362`、`620`、`629` |

> 差异说明：本页在 `OnNavigatedFrom` 与 `Destroy` 两处都会取消在途任务（`CancelInFlightWork`，VM `637`-`646`），并配合 `ActivationScope` 失效旧代际，杜绝 zombie 续体写已销毁 VM（规则 11.3）。EprmSignalMapping 页同样在 `OnNavigatedFrom` 取消（见该文件 `OnNavigatedFrom`），不再以固定行号引用。测试应同时覆盖 `OnNavigatedFrom` 与 `Destroy` 两条取消触发路径。

### 2.5 关键 OOP 设计决策

| 决策 | 语义 | 代码依据 |
|---|---|---|
| **纯函数式解析器** | `IIoSourceParser.Parse(string source, ct)` 只吃字符串、不碰文件系统，文件读取留在 ViewModel | `IIoSourceParser.cs:19`、VM `253`-`258` |
| **解析中禁用换文件（P1-9）** | Browse/Drop 命令谓词含 `!IsBusy`，防止解析续体把旧文件结果灌入新文件 UI | VM `93`-`96` |
| **CTS 替换先取消后释放（P2-16）** | 新建 CTS → 赋值字段 → `Cancel` 旧实例 → `Dispose` 旧实例（各自 try/catch） | VM `239`-`243`、`306`-`310` |
| **单一 CTS 服务两条流水线** | 解析与保存共用 `_cts`，后启动者取消前者；命令互斥（`!IsBusy`）使 UI 路径不会真正重叠 | VM `35`、`240`、`307` |
| **原子文件写** | 先写 `.tmp`，存在目标则 `File.Replace`，否则 `File.Move`；序列化后与写盘后各检查一次取消 | VM `579`-`593` |
| **保存目录由用户选择** | `PickOutputDirectory` 先弹 `OpenFolderDialog`，取消返回 `null`；默认目录按「上次选择 → 程序 Files → 我的文档」回落 | VM `366`-`389` |
| **覆盖前显式确认** | 目录选定后、进入忙态前，按 `JsonFileNames` 检查目标目录；有同名文件才弹「确认覆盖」（YesNo、默认 No），无冲突不弹框；用户选「否」直接返回，杜绝静默覆盖用户既有配置 | VM `64`、`303`、`395`-`420` |
| **静态构建函数** | `BuildInputConfig` / `BuildOutputConfig` / `BuildAnalogConfig` 为 `private static`，无实例状态依赖，纯映射 | VM `448`、`485`、`539` |
| **负索引归零** | 输出信号缺失位置（`-1`）在序列化时钳制为 0，保证 JSON 消费端不必处理负值 | VM `527`-`531` |
| **部分成功语义** | 解析器内层异常转 `Warnings` 并返回已解析部分，UI 仍显示统计（告警不在本页展示） | `IoSourceParser.cs:150`-`155`、`178`-`179` |
| **加载即校验大小** | 10 MB 判定在 `LoadFile` 阶段拦截，解析阶段不再重复校验 | VM `216`、`597`-`602` |
| **统一日志门面** | VM 只经 `LogDebug/LogInfo/LogWarn/LogError` 转发到 `ILogService`，无 `ENABLE_LOG_HWAJSON` 条件编译 | VM `47`-`51` |

> 遗留事实：日志消息前缀仍为 `[SettingsViewModel]`（VM `225`、`230`、`269`、`274`、`285`、`346`、`351`、`357`、`416`），该页由旧 SettingsView 演化而来；日志断言用例需按此前缀匹配（覆盖确认放弃路径的日志为 `[SettingsViewModel] 用户放弃覆盖已有 JSON`）。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图 | `Views/HwaJsonGenerationView.xaml` | 标题/拖拽区/3 张统计卡片 3 行布局 + `UserControl.ContextMenu` | `xaml:140`、`191`、`230` |
| ViewModel | `ViewModels/HwaJsonGenerationViewModel.cs` | 文件加载、解析编排、统计映射与清零、目录选择、覆盖确认、JSON 构建与原子写 | `234`、`294`、`424`、`448`、`579` |
| 解析器 | `Services/HwaIoGen/Parsers/IoSourceParser.cs` | 注释/`#if 0` 剥离、数组声明、PDU 映射、函数切分、4 模式匹配、输出信号合并 | `137`、`162`、`664` |
| 解析契约 | `Services/HwaIoGen/Abstractions/IIoSourceParser.cs` | `Parse(source, ct)` 单方法接口 | `19` |
| 中间模型 | `Models/Hwa/ParsedIoResult.cs` | `ParsedIoResult`（8 个集合，含仍产出但不展示的 `Warnings`） | `9`-`34` |
| 中间模型 | `Models/Hwa/ParsedFrameInfo.cs` / `ParsedTestFrameInfo.cs` / `ParsedSignalInfo.cs` / `ParsedOutputSignal.cs` / `ParsedAdcSignal.cs` | 帧信息 / 测试帧 / 通用信号 / 输出信号 / ADC 信号 | `6`-`14` / `6`-`9` / `6`-`12` / `6`-`14` / `6`-`10` |
| JSON 模型 | `Models/Input/InputFrameConfig.cs` / `InputSignalConfig.cs` / `InputFrameInfo.cs` | `input.json` 根配置与信号行 | `9`-`25` / `9`-`30` / `9`-`34` |
| JSON 模型 | `Models/Output/OutputFrameConfig.cs` / `OutputTestFrameInfo.cs` / `OutputFrameInfo.cs` / `OutputSignalConfig.cs` | `output.json` 根配置与信号行 | `10`-`31` / `8` / `8` / `8`-`40` |
| JSON 模型 | `Models/Analog/AnalogFrameConfig.cs` / `AnalogSignalConfig.cs` | `analog.json` 根配置与信号行 | `11`-`27` / `9`-`34` |
| 拖拽行为 | `Behaviors/DropZoneFileDropBehavior.cs` | 按 `AllowedExtensions` 过滤后以 `string[]` 执行命令；`DragOver` 反馈 Copy/None | `32`、`88`-`131` |

### 3.2 关键方法流程

#### 3.2.1 `LoadFile(string path)`（VM `212`-`232`）

1. `ValidateFileSize(path)`：`FileInfo.Length > 10 MB` 抛 `InvalidOperationException`（VM `597`-`602`）；
2. 赋值 `LoadedFilePath` / `LoadedFileName`，`HasFile=true`，`HasResult=false`（旧结果不可再保存）（VM `217`-`220`）；
3. `ResetStatistics()`：7 个计数清零，换文件后卡片不残留上一文件的数值（VM `222`）；
4. `DropHintText="已加载：{名}"`，`StatusText="文件已加载 — 右键选择「解析 .c 文件」开始解析"`（VM `223`-`224`）；
5. 异常路径：`StatusText="加载失败：{msg}"` + Error 日志；`HasFile`/`HasResult` 与统计均不被修改（VM `227`-`231`）。

#### 3.2.2 `ExecuteParseAsync()`（VM `234`-`292`）

| 步骤 | 内容 | 代码 |
|---|---|---|
| ① 守卫 | `!HasFile \|\| LoadedFilePath` 空 → 直接返回 | `236` |
| ② CTS 换代 | 新建 CTS 赋值 → 取消旧 → 释放旧 → 取 token | `239`-`243` |
| ③ 进入本次代际 | `_activationScope.Enter()` 得到 `session` | `245` |
| ④ 进入忙态 | `IsBusy=true`；`StatusText="解析中…"`（这里不再清空任何告警集合） | `247`-`248` |
| ⑤ 后台读文件 | `await Task.Run(() => File.ReadAllText(LoadedFilePath, Encoding.UTF8), ct)` | `253`-`254` |
| ⑥ 后台解析 | `await Task.Run(() => _ioSourceParser.Parse(source, ct), ct)` | `257`-`258` |
| ⑦ 代际校验 | `if (!session.IsCurrent) return;` | `261` |
| ⑧ 应用结果 | `_lastResult = result`；`UpdateStatistics(result)`；`HasResult=true`；`StatusText` 输出三类计数 | `263`-`269` |
| 取消 | **不修改 `StatusText`**，仅 Info 日志 `"解析已取消"` | `271`-`275` |
| 异常 | `StatusText="解析失败：{msg}"`；`HasResult=false`；`ResetStatistics()` 同步清零 7 个计数；Error 日志 `"解析异常"` | `276`-`286` |
| 收尾 | `finally { if (session.IsCurrent) IsBusy = false; }` | `287`-`291` |

解析器内部（`IoSourceParser.cs:137`-`209`）：`Parse` 先 `StripComments`（`143`、`687`-`700`，含 `//`、`/* */` 与 `#if 0` 块 `702`-`748`）→ 空串直接返回空结果（`140`）→ 末端防线把未知异常转告警并返回已解析部分（`150`-`155`）→ `ParseCore`：提取数组声明 `UINT8 name[N]`（`165`，`ExtractArrayDeclarations` `213`-`227`）→ 提取测试帧 CanId + 关联数组（`168`，`ExtractTestFrameMap` `236`，`memcpy(g_u8_hwa_test_msgN,`）→ 全局 PDU 映射 `s_pduInfo.sdu/id`（`174`，`ExtractPduMap` `750`-`789`）→ 按 `void Name(void) {` 切分函数（`177`，`SplitFunctions` `290`，未闭合按文件尾截取并告警 `178`-`179`）→ 按函数名分发 `InputMonitor` / `OutputMonitor` / `HWA_vTestOutput` / `AdcMonitor`（`184`-`203`，每个函数前检查取消 `186`）→ `MergeOutputSignals`（`206`，`664`-`675`，移除 `TestByteIdx==-1` 的信号并告警 `672`）。

四类模式的正则锚点（`IoSourceParser.cs:29`-`132`）：

| 模式 | 源码形态 | 落到 |
|---|---|---|
| InputMonitor | `s_au8_inputData{N}[b] \|= HWA_GetInput(ENUM) << bit;` | `InputSignals` + `InputFrames`（正则 `29`-`31`） |
| OutputMonitor（普通） | `s_au8_outputData{N}[b] \|= HWA_GetOutputStatus(ENUM) << bit;` | `OutputSignals`（Monitor 位置）；`IsPwm` 不由该形态决定（正则 `35`-`37`） |
| OutputMonitor（三元归一化） | `s_au8_outputData{N}[b] \|= ((HWA_GetOutputStatus(ENUM)>0)?1:0) << bit;` | 同上——三元是「PWM 类 + `L9305_POINT_OUT`」的 getter 形态，**不代表 PWM**；`IsPwm` 由 `HWA_vTestOutput` 形态给出（正则 `42`-`44`） |
| OutputMonitor（H 桥归一化） | `s_au8_outputData{N}[b] \|= ((HWA_GetOutputStatus(ENUM)>0 && (HWA_GetOutputStatus(ENUM)!=TLE9210X_HIGHZ))?1:0) << bit;` | H 桥成员专用：输出高阻（`TLE9210X_HIGHZ=255`）时上报 0，避免误判为有输出；与三元形态互斥，同样**不代表 PWM**（正则 `46`-`51`） |
| HWA_vTestOutput（PWM） | `HWA_SetOutput(ENUM, g_u8_hwa_test_msg{N}[b]);` | `OutputSignals`（Test 位置，`TestBitOffset=0`）；整字节传值 → `IsPwm=true`（正则 `48`-`50`） |
| HWA_vTestOutput（DIG） | `HWA_SetOutput(ENUM, (g_u8_hwa_test_msg{N}[b]&0xMM)>>bit);` | 同上（含位偏移）；掩码位解包 → `IsPwm=false`（正则 `54`-`56`） |
| HWA_vTestOutput（H 桥三态组） | `if((msg{N}[b]&0xMM)>>bit0){HWA_SetOutput(E0,TLE9210X_LOW);HWA_SetOutput(E1,TLE9210X_HIGH);} else if(...>>bit1){...} else {...TLE9210X_HIGHZ...}` | `OutputSignals`（Test 位置）：`if` 条件取 `frame/byte/bit0`、`else if` 条件取 `bit1`；`if` 分支体按电平落位（`TLE9210X_LOW→bit0`、`TLE9210X_HIGH→bit1`）；组内成员各占 1 bit → `IsPwm=false`；`TLE9210X_HIGHZ` 的 `else` 分支不参与位置推导（正则 `69`-`80`、成员正则 `78`-`80`，处理逻辑见 `ParseHwaTestOutput` `483`-`587`） |
| HWA_vTestOutput（SA5290x 共用占空比组） | `if((msg{N}[b]&0xMM)>>bit0){HWA_SetOutput(E0,TLE9210X_LOW);HWA_SetOutput(E1,msg{N}[d]);} else if(...>>bit1){...} else {...TLE9210X_HIGHZ...}` | 先由 `_testOutputSa5290xRe`（`82`-`98`）识别：`if` 分支体含整字节传值（`body0` 命中 `g_u8_hwa_test_msg`）即判为 SA5290x；两成员仍映射方向位（`bit0`/`bit1`、`IsPwm=false`），并由 `_hBridgeDutyMemberRe` 取共用占空比字节写入 `TestDutyByteIdx`（另一成员同值）；通用 H 桥正则随后跳过该块，避免重复解析 |
| AdcMonitor（MCU） | `s_au8_AdcData{N}[b] = HWA_GetAnalogMcuData(ENUM);` | `AdcSignals`，`AdcType="MCU"`（正则 `84`-`86`） |
| AdcMonitor（MUX） | `s_au8_AdcData{N}[b] = HWA_GetAnalogMuxData(AN_MUX_x, MUX_CHy);` | `AdcSignals`，`EnumId="AN_MUX_x,MUX_CHy"`，`AdcType="MUX"`（正则 `90`-`92`） |

#### 3.2.3 `UpdateStatistics(ParsedIoResult r)`（VM `435`-`444`）

按序赋值 7 个计数（`InputFrames.Count`、`InputSignals.Count`、`OutputMonitorFrames.Count`、`OutputTestFrames.Count`、`OutputSignals.Count`、`AdcFrames.Count`、`AdcSignals.Count`）。**不再搬运告警**：`r.Warnings` 仍由解析服务产出，但本页既不计数也不绑定展示。清零由独立的 `ResetStatistics()` 负责（见 3.2.7）。

#### 3.2.4 `ExecuteSaveAsync()`（VM `294`-`364`）

1. `_lastResult == null` → 直接返回（`296`）；
2. `outputDir = PickOutputDirectory()`；为 `null`（用户取消）→ 直接返回，**不写盘、不置 `IsBusy`、不改 `StatusText`**（`299`-`300`）；
3. **覆盖确认**：`ConfirmOverwriteExisting(outputDir)` 返回 `false`（用户选「否」）→ 直接返回，**不写盘、不置 `IsBusy`、不改 `StatusText`**，仅记 Info 日志 `"用户放弃覆盖已有 JSON"`（`303`、`414`-`418`）；
4. CTS 换代（与解析一致，`306`-`310`）；`_activationScope.Enter()`（`312`）；`IsBusy=true`；`StatusText="保存 JSON 中…"`（`314`-`315`）；
5. `Directory.CreateDirectory(outputDir)`（UI 线程执行，`319`）；
6. 取 `sourceFileName = LoadedFileName`、`now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")`（`321`-`322`）；
7. `await Task.Run(async () => { ... }, ct)` 内依次构建并写出 `input.json`、`output.json`、`analog.json`（`327`-`340`，具体写盘 `331`、`335`、`339`）；
8. 代际校验（`343`）；成功：`StatusText="已保存 3 个 JSON 至 {outputDir}"` + Info 日志（`345`-`346`）；
9. 取消：**不修改 `StatusText`**，仅 Info 日志 `"保存已取消"`（`348`-`352`）；其他异常：`StatusText="保存失败：{msg}"` + Error 日志 `"保存异常"`（`353`-`358`）；`finally` 仅在当前代际复位 `IsBusy`（`359`-`363`）。

#### 3.2.5 `WriteJsonAsync<T>(path, data, ct)` —— 原子写（VM `579`-`593`）

```
json = JsonSerializer.Serialize(data, _jsonWriteOptions)   // WriteIndented, 原样属性名, 宽松转义   (581)
ct.ThrowIfCancellationRequested()                                                              (582)
tmp  = path + ".tmp"                                                                          (585)
await File.WriteAllTextAsync(tmp, json, new UTF8Encoding(false), ct)   // UTF-8 无 BOM           (586)
ct.ThrowIfCancellationRequested()                                                              (587)
File.Exists(path) ? File.Replace(tmp, path, null) : File.Move(tmp, path)                       (589-592)
```

注意：两处取消检查发生在替换之前，取消时 `.tmp` 文件可能残留（无清理逻辑），测试需覆盖该残留断言。

#### 3.2.6 `PickOutputDirectory()`（VM `366`-`389`）

1. 默认目录：`_lastOutputDirectory` 存在且目录仍存在 → 用它（`372`-`373`）；否则 `<BaseDirectory>\Files`（`374`）；
2. 若默认目录不存在 → 回落 `Environment.SpecialFolder.MyDocuments`（`376`-`377`）；
3. `new OpenFolderDialog { Title="选择 JSON 保存目录", InitialDirectory=initial }` 并同步 `ShowDialog()`（`379`-`383`）；
4. 用户取消（返回值非 `true`）→ 返回 `null`（`385`）；确认 → 记录 `_lastOutputDirectory` 并返回所选目录（`387`-`388`）。

> 该方法内部直接 `new OpenFolderDialog` 并同步 `ShowDialog()`，**当前没有目录注入点**，纯 headless 单测无法走过该模态对话框（详见 6.3）。

#### 3.2.7 `ConfirmOverwriteExisting` 与 `ResetStatistics`

**`ConfirmOverwriteExisting(string dir)`（VM `395`-`420`）**——保存前的覆盖保护，返回 `bool`（`true` 允许保存）：

1. 按静态数组 `JsonFileNames`（`input.json` / `output.json` / `analog.json`，VM `64`）逐个 `File.Exists(Path.Combine(dir, name))`，收集已存在的文件名（`397`-`402`）；
2. `existing.Count == 0` → 直接返回 `true`，**不弹任何框**，不打扰无冲突的常规保存（`404`）；
3. 有冲突 → 文案 `"目标目录已存在 X、Y，继续保存将覆盖。是否覆盖？"`（`406`），弹 `MessageBox`：标题「确认覆盖」，`YesNo` + `MessageBoxImage.Warning`，默认按钮 `MessageBoxResult.No`；Owner 优先传 `Application.Current?.MainWindow`，为空时退化为无 Owner 重载（`407`-`412`）；
4. 非 `Yes` → Info 日志 `"[SettingsViewModel] 用户放弃覆盖已有 JSON"` 并返回 `false`（`414`-`418`）；`Yes` → 返回 `true`（`419`）。

> 该方法在 `ExecuteSaveAsync` 中位于目录选择之后、CTS 换代与 `IsBusy` 之前（VM `303`），因此「用户放弃覆盖」不会进入忙态，也不会改动任何状态文本。

**`ResetStatistics()`（VM `424`-`433`）**——把 `InputFrameCount` / `InputSignalCount` / `OutputFrameCount` / `OutputTestFrameCount` / `OutputSignalCount` / `AdcFrameCount` / `AdcSignalCount` 共 7 个计数全部置 0。两个调用点：

| 调用点 | 时机 | 代码 |
|---|---|---|
| `LoadFile` 成功路径 | 换文件即清零，避免卡片残留上一文件数值 | VM `222` |
| `ExecuteParseAsync` 异常分支 | 仅 `session.IsCurrent` 时，与 `HasResult=false` 同步清零 | VM `283` |

> 解析成功不走清零，而由 `UpdateStatistics(result)` 直接覆盖 7 个计数（VM `266`）。

### 3.3 模块依赖图

```
HwaJsonGenerationView.xaml
   ├─ UserControl.ContextMenu ─→ ParseCommand / SaveCommand
   ├─ DropZoneFileDropBehavior(".c") ─→ DropFilesCommand
   ├─ MouseLeftButtonDownCommandBehavior ─→ BrowseFileCommand
   └─(Binding)→ HwaJsonGenerationViewModel
                     ├─→ IIoSourceParser ─→ (纯正则解析) ─→ ParsedIoResult
                     ├─→ ILogService
                     ├─→ Microsoft.Win32.OpenFolderDialog（模态目录选择）
                     ├─→ System.Windows.MessageBox（模态覆盖确认）
                     └─→ System.IO / System.Text.Json
                              ├─ File.ReadAllText(UTF8)
                              └─ WriteJsonAsync → *.tmp → File.Replace/Move
                                        ↑ 数据模型：InputFrameConfig / OutputFrameConfig / AnalogFrameConfig
```

### 3.4 线程模型

| 环节 | 线程 | 依据 |
|---|---|---|
| 命令回调入口 | UI 线程（`DelegateCommand(async () => await ...)`） | VM `97`、`100` |
| 文件读取 | 线程池（`Task.Run(..., ct)`） | VM `253`-`254` |
| 正则解析 | 线程池 | VM `257`-`258` |
| 统计写入 | 解析续体（UI 上下文，`SetProperty` 安全） | VM `266`、`437`-`443`；清零 `222`、`283`、`426`-`432` |
| 目录选择对话框 | UI 线程，模态同步阻塞（`ShowDialog`） | VM `379`-`385` |
| 覆盖确认对话框 | UI 线程，模态同步阻塞（`MessageBox.Show`） | VM `408`-`412` |
| 输出目录创建 | UI 线程（未包进 `Task.Run`） | VM `319` |
| JSON 序列化与写盘 | 线程池（外层 `Task.Run` + 内层 `await`） | VM `327`-`340`、`581`-`592` |
| 取消传播 | `OnNavigatedFrom` / `Destroy()` → `CancelInFlightWork` → `_cts.Cancel()` | VM `616`-`631`、`637`-`646` |
| 并发约束 | 解析与保存通过 `IsBusy` 命令谓词互斥；共用 `_cts`，后启动者取消前者 | VM `93`-`102`、`240`、`307` |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 类型/签名 | 说明 | 位置 |
|---|---|---|---|
| `DropHintText` | `string`（读写） | 拖拽区主提示 | VM `110` |
| `LoadedFilePath` | `string`（读写） | 已加载文件完整路径 | VM `117` |
| `LoadedFileName` | `string`（读写） | 文件名，写入 JSON 的 `SourceFiles` | VM `124` |
| `StatusText` | `string`（读写） | 右上状态文本（右对齐，`*` 列内截断 + ToolTip） | VM `131` |
| `HasFile` | `bool`（读写） | 是否已加载文件 | VM `138` |
| `HasResult` | `bool`（读写） | 是否已成功解析 | VM `145` |
| `IsBusy` | `bool`（读写） | 解析/保存进行中 | VM `152` |
| `InputFrameCount` / `InputSignalCount` | `int`（读写） | 输入监控帧数 / 输入信号数 | VM `158`-`159` |
| `OutputFrameCount` / `OutputTestFrameCount` / `OutputSignalCount` | `int`（读写） | 输出监控帧 / 测试帧 / 输出信号 | VM `160`-`162` |
| `AdcFrameCount` / `AdcSignalCount` | `int`（读写） | ADC 帧数 / ADC 信号数 | VM `163`-`164` |
| `BrowseFileCommand` | `DelegateCommand` | 浏览选择 `.c` | VM `168` |
| `DropFilesCommand` | `DelegateCommand<string[]>` | 拖拽入参路径数组 | VM `169` |
| `ParseCommand` | `DelegateCommand` | 解析 | VM `170` |
| `SaveCommand` | `DelegateCommand` | 选择目录、按需确认覆盖并保存 3 个 JSON | VM `171` |
| `KeepAlive` | `bool` → `false` | 非持久化 | VM `614` |
| `OnNavigatedTo` / `OnNavigatedFrom` / `IsNavigationTarget` / `Destroy` | Prism 生命周期 | 见 2.4 | VM `606`-`631` |

### 4.2 依赖服务调用

| 服务 | 方法 | 入参 | 返回/异常 | 调用点 |
|---|---|---|---|---|
| `IIoSourceParser` | `Parse(string source, CancellationToken ct)` | `.c` 全文 | `ParsedIoResult`（永不返回 null；未知异常转 `Warnings`）；`OperationCanceledException` 向上传播 | VM `257`-`258`；`IoSourceParser.cs:137`-`156` |
| `ILogService` | `Debug/Info/Warn/Error` | — | 统一门面，VM 内无条件编译分支；`Error(Exception, string)` 用于异常日志；覆盖确认放弃时以 Info 记录 | VM `47`-`51`、`416` |
| `System.IO.File` | `ReadAllText(path, Encoding.UTF8)` | 已加载路径 | 可抛 `IOException` / `UnauthorizedAccessException` | VM `254` |
| `System.IO.File` | `WriteAllTextAsync` / `Replace` / `Move` | `.tmp` 与目标 | 可抛 `IOException`（文件被占用/跨卷） | VM `586`-`592` |
| `Microsoft.Win32.OpenFolderDialog` | `ShowDialog()` / `FolderName` | 标题、初始目录 | 模态；取消返回非 `true`；`FolderName` 为用户所选目录 | VM `379`-`388` |
| `System.Windows.MessageBox` | `Show(...)` | Owner、文案、标题「确认覆盖」、`YesNo` + `Warning`、默认 `No` | 模态；返回用户选择（非 `Yes` 视为放弃覆盖；Owner 为空时用无 Owner 重载） | VM `407`-`412` |

### 4.3 数据模型契约

**`ParsedIoResult`**（`Models/Hwa/ParsedIoResult.cs:9`-`34`）：`InputFrames`、`InputSignals`、`OutputMonitorFrames`、`OutputTestFrames`、`OutputSignals`、`AdcFrames`、`AdcSignals`、`Warnings`（全部只读 `List<T>`，初始化为空；其中 `Warnings` 本页不再消费）。

| 类型 | 字段 | 语义 | 位置 |
|---|---|---|---|
| `ParsedFrameInfo` | `FrameIndex` / `CanId` / `CanIdHex` / `IsCanFd` / `DataLength` / `ArrayName` | `CanId` 已剥离 `CANIF_FD_FLAG` | `Models/Hwa/ParsedFrameInfo.cs:6`-`14` |
| `ParsedTestFrameInfo` | 继承 + `TestFrameIndex` | 测试帧序号 | `Models/Hwa/ParsedTestFrameInfo.cs:6`-`9` |
| `ParsedSignalInfo` | `EnumId` / `FrameIndex` / `ByteIdx` / `BitOffset` | 输入与 ADC 共用 | `Models/Hwa/ParsedSignalInfo.cs:6`-`12` |
| `ParsedOutputSignal` | + `IsPwm` / `TestFrameIndex` / `TestByteIdx` / `TestBitOffset` / `MonitorByteIdx` / `MonitorBitOffset` | PWM 时 `TestBitOffset` 恒 0；缺失位置为 `-1` | `Models/Hwa/ParsedOutputSignal.cs:6`-`14` |
| `ParsedAdcSignal` | + `AdcType`（`"MCU"` / `"MUX"`） | MUX 的 `EnumId` 为 `"AN_MUX_x,MUX_CHy"` | `Models/Hwa/ParsedAdcSignal.cs:6`-`10` |

**JSON 根模型**：`InputFrameConfig`（`GeneratedAt` / `SourceFiles` / `Frames` / `SignalCount` / `Signals`，`Models/Input/InputFrameConfig.cs:9`-`25`）、`OutputFrameConfig`（额外含 `TestFrames`，`Models/Output/OutputFrameConfig.cs:10`-`31`）、`AnalogFrameConfig`（`Frames` 复用 `InputFrameInfo`，`Models/Analog/AnalogFrameConfig.cs:11`-`27`）。所有属性均带 `[JsonPropertyName]`，序列化时属性名保持原样（`PropertyNamingPolicy = null`，VM `57`）。

---

## 5. 文件交互格式

### 5.1 输入：`hwa_Io_test.c`

| 项 | 规则 | 位置 |
|---|---|---|
| 扩展名 | 拖拽层仅接受 `.c`（`AllowedExtensions=".c"`）；VM 内再按 `.c` 后缀筛选并只取第一个 | `xaml:202`；VM `196`-`204` |
| 对话框过滤 | `C 源文件 (*.c)\|*.c\|所有文件 (*.*)\|*.*`；标题「选择 hwa_Io_test.c 源文件」；初始目录为上次文件目录，缺失回落桌面 | VM `183`-`186` |
| 编码 | 按 `Encoding.UTF8` 读取全文 | VM `254` |
| 大小上限 | 10 MB（`MaxFileSizeBytes`），超限消息：`文件大小 {X.X} MB 超过限制 10 MB` | VM `54`、`601` |
| 必需锚点 | `s_pduInfo.sdu = <数组>;` 与 `s_pduInfo.id = 0xXXX \| CANIF_FD_FLAG;` 提供 CanId；`UINT8 name[N]` 提供 `DataLength`；`CanRxPduId == (0xXXX \| CANIF_FD_FLAG)` + `memcpy(g_u8_hwa_test_msgN,` 提供测试帧 | `IoSourceParser.cs:97`-`132` |
| 函数入口 | `void InputMonitor(void) {` / `OutputMonitor` / `HWA_vTestOutput` / `AdcMonitor` | `IoSourceParser.cs:127`-`129`、`184`-`203` |
| 注释处理 | 解析前剥离 `//`、`/* */` 与 `#if 0 ... #endif` 块，注释/条件排除中的代码不会被匹配 | `IoSourceParser.cs:687`-`700`、`702`-`748` |
| 缺 CanId 兜底 | 数组存在但无 `s_pduInfo.id` 关联 → `CanId=0` 并追加告警 | `IoSourceParser.cs:388`、`476`、`657` |

### 5.2 输出目录与文件名

保存目录由用户在 `OpenFolderDialog` 中选择（不写固定目录），默认定位优先级：上次选择目录 `_lastOutputDirectory` → `<AppDomain.CurrentDomain.BaseDirectory>\Files` → 「我的文档」（VM `372`-`377`）。用户取消对话框则直接返回、不写盘（VM `299`-`300`、`385`）。**目录选定后、写盘前还有一次覆盖确认**：`ConfirmOverwriteExisting` 按 `JsonFileNames`（`input.json` / `output.json` / `analog.json`，VM `64`）检查目标目录，存在任一同名文件即弹「确认覆盖」（VM `391`-`420`）；无冲突不弹框，有冲突且用户选「否」则不写盘、不进入忙态（VM `303`）。确认后在该目录下写出 `input.json`、`output.json`、`analog.json`（VM `331`、`335`、`339`）；写入过程产生同名 `.tmp` 中间文件（VM `585`）。

**消费侧（闭环已改为手动）**：生成的 3 个 JSON **默认不再被三个数据页（Input/Output/Analog）自动读取**（原先「运行目录 `Files\` 固定路径外部文件优先」的自动加载已删除）；如需让数据页使用本次产物，须在对应数据页空白区右键菜单「外部加载input/output/analog_json文件」手动选定该目录下的文件加载（失败回退内嵌资源）。

### 5.3 `input.json` 字段表与示例

| 字段 | 类型 | 来源 | 位置 |
|---|---|---|---|
| `GeneratedAt` | string `yyyy-MM-dd HH:mm:ss` | `DateTime.Now` | VM `322`、`452` |
| `SourceFiles` | string[]（单元素） | `LoadedFileName`（仅文件名） | VM `453` |
| `Frames[].FrameIndex/CanId/CanIdHex/IsCanFd/DataLength/ArrayName` | int/int/string/bool/int/string | `ParsedIoResult.InputFrames` | VM `457`-`467` |
| `SignalCount` | int | `InputSignals.Count` | VM `454` |
| `Signals[].EnumId/FrameIndex/ByteIdx/BitOffset` | string/int/int/int | `InputSignals` | VM `470`-`480` |
| `Signals[].Description` | string | 恒为 `""`（预留人工补充） | VM `478` |

```json
{
  "GeneratedAt": "2025-01-20 14:32:05",
  "SourceFiles": [ "hwa_Io_test.c" ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 1535, "CanIdHex": "0x5FF", "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_inputData0" }
  ],
  "SignalCount": 1,
  "Signals": [
    { "FrameIndex": 0, "ByteIdx": 0, "BitOffset": 0, "EnumId": "SI_BRAKE_PEDAL_SIG1_IN", "Description": "" }
  ]
}
```

### 5.4 `output.json` 字段表与示例

| 字段 | 类型 | 来源 | 位置 |
|---|---|---|---|
| `TestFrames[].TestFrameIndex/CanId/CanIdHex/IsCanFd/DataLength/ArrayName` | — | `OutputTestFrames`（`HWA_vTestOutput` 下发帧） | VM `494`-`504` |
| `Frames[]` | — | `OutputMonitorFrames`（上报帧） | VM `507`-`517` |
| `SignalCount` | int | `OutputSignals.Count` | VM `491` |
| `Signals[].EnumId` | string | 枚举名 | VM `524` |
| `Signals[].IsPwm` | bool | PWM 通道标记 | VM `525` |
| `Signals[].TestFrameIndex/TestByteIdx/TestBitOffset` | int | 测试帧位置；负值钳制为 0 | VM `526`-`528` |
| `Signals[].TestDutyByteIdx` | int | SA5290x 内部 PWM H 桥的**正/反转共用占空比字节**；-1 表示不适用（普通数字量 / 通用 H 桥 / PWM 通道） | `IoSourceParser.ParseHwaTestOutput`；VM `BuildOutputConfig` |
| `Signals[].FrameIndex/MonitorByteIdx/MonitorBitOffset` | int | 监控帧位置；负值钳制为 0 | VM `529`-`531` |
| `Signals[].Description` | string | 恒 `""` | VM `532` |

> **H 桥成员约定**：H 桥三态组（如 `SO_LR_STIFFNESS_VALVE_OUT` / `SO_RR_STIFFNESS_VALVE_OUT`）的成员在测试帧中各占 1 bit（`TestBitOffset` 为 0/1），与普通数字量同构，故其 `IsPwm` 写为 `false`——保证消费端按位写不会覆盖同组另一 bit。JSON 字段集不区分 H 桥与普通数字量，`TestByteIdx` 相同而 `TestBitOffset` 相邻（0/1）是唯一线索。
>
> **SA5290x 内部 PWM H 桥扩展**：该形态在方向 2 bit 之外另有 1 字节共用占空比，故 `Signals[]` 增加 `TestDutyByteIdx`（组内两成员同值）。消费端点击时需「置本方向位 + 清同组另一方向位 + 写该字节 0-100 占空比」，不能只写位（会导致占空比 0 无输出）或只写字节（方向未置）——见 `OutputDataViewModel` 的 `isDutyHBridge` 分支。未识别该字段的旧消费端仍按位写，行为退化为通用 H 桥（可接受）。
>
> **`EnumId` 的取值规则**：`EnumId` 直接取自代码中 `HWA_SetOutput(<枚举名>, ...)` 的**第一个实参**，解析器不做 P/N 推断。SA5290x 组内 `TestBitOffset` 按「谁是本方向被驱动的一端」归属：`if`（bit0）分支中**整字节传值（占空比）**的成员 → bit0，同分支里被 `TLE9210X_LOW` 拉低的成员 → bit1（它在 `else if` 分支中才是被驱动端）。因此模板 bit0 分支写 `P=LOW / N=占空比` 时，JSON 得到 `SO_HB_RES5_N_OUT` 的 `TestBitOffset=3`、`SO_HB_RES5_P_OUT` 的 `TestBitOffset=4`。若手工改写生成代码，`EnumId` 会随代码里的实际枚举名变化。

```json
{
  "GeneratedAt": "2025-01-20 14:32:05",
  "SourceFiles": [ "hwa_Io_test.c" ],
  "TestFrames": [
    { "TestFrameIndex": 0, "CanId": 1520, "CanIdHex": "0x5F0", "IsCanFd": true, "DataLength": 64, "ArrayName": "g_u8_hwa_test_msg0" }
  ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 1534, "CanIdHex": "0x5FE", "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_outputData0" }
  ],
  "SignalCount": 3,
  "Signals": [
    {
      "EnumId": "SO_LF_POS_LAMP_EN_OUT", "IsPwm": false,
      "TestFrameIndex": 0, "TestByteIdx": 30, "TestBitOffset": 0, "TestDutyByteIdx": -1,
      "FrameIndex": 0, "MonitorByteIdx": 0, "MonitorBitOffset": 0,
      "Description": ""
    },
    {
      "EnumId": "SO_HB_RES5_P_OUT", "IsPwm": false,
      "TestFrameIndex": 0, "TestByteIdx": 12, "TestBitOffset": 4, "TestDutyByteIdx": 13,
      "FrameIndex": 0, "MonitorByteIdx": 6, "MonitorBitOffset": 0,
      "Description": "J6-10"
    },
    {
      "EnumId": "SO_HB_RES5_N_OUT", "IsPwm": false,
      "TestFrameIndex": 0, "TestByteIdx": 12, "TestBitOffset": 3, "TestDutyByteIdx": 13,
      "FrameIndex": 0, "MonitorByteIdx": 6, "MonitorBitOffset": 1,
      "Description": "J6-9"
    }
  ]
}
```

### 5.5 `analog.json` 字段表与示例

| 字段 | 类型 | 来源 | 位置 |
|---|---|---|---|
| `Frames[]` | `InputFrameInfo` 结构 | `AdcFrames` | VM `548`-`558` |
| `SignalCount` | int | `AdcSignals.Count` | VM `545` |
| `Signals[].EnumId` | string | MCU 为枚举名；MUX 为 `"AN_MUX_x,MUX_CHy"` | VM `565`；`IoSourceParser.ParseAdcMonitor`（`589`-`662`） |
| `Signals[].AdcType` | string | `"MCU"` / `"MUX"` | VM `566` |
| `Signals[].FrameIndex/ByteIdx/BitOffset` | int | ADC 占整字节，`BitOffset` 恒 0 | VM `567`-`569`；`ParseAdcMonitor` |
| `Signals[].Description` | string | 恒 `""` | VM `570` |

```json
{
  "GeneratedAt": "2025-01-20 14:32:05",
  "SourceFiles": [ "hwa_Io_test.c" ],
  "Frames": [
    { "FrameIndex": 0, "CanId": 1533, "CanIdHex": "0x5FD", "IsCanFd": true, "DataLength": 64, "ArrayName": "s_au8_AdcData0" }
  ],
  "SignalCount": 2,
  "Signals": [
    { "EnumId": "AIN_VBAT_B_EN", "AdcType": "MCU", "FrameIndex": 0, "ByteIdx": 0, "BitOffset": 0, "Description": "" },
    { "EnumId": "AN_MUX_1,MUX_CH0", "AdcType": "MUX", "FrameIndex": 0, "ByteIdx": 23, "BitOffset": 0, "Description": "" }
  ]
}
```

### 5.6 编码、上限与校验汇总

| 项 | 规则 | 位置 |
|---|---|---|
| JSON 编码 | UTF-8 **无 BOM**（`new UTF8Encoding(false)`） | VM `586` |
| JSON 格式 | 缩进输出（`WriteIndented = true`）；属性名原样；中文与符号不转义（`UnsafeRelaxedJsonEscaping`） | VM `56`-`61` |
| 源文件编码 | 读取时显式 `Encoding.UTF8`（AGENTS §1.2 要求显式指定） | VM `254` |
| 输入上限 | 10 MB，加载阶段拦截 | VM `54`、`600`-`601` |
| 写盘原子性 | `.tmp` → `File.Replace`（目标存在）/ `File.Move`（首次） | VM `585`-`592` |
| 目录保障 | 用户确认目录后写前创建 | VM `319` |
| 目录选择 | 模态 `OpenFolderDialog`；取消不写盘 | VM `366`-`389` |
| 覆盖确认 | 目标目录存在 `input.json`/`output.json`/`analog.json` 任一 → 弹「确认覆盖」（YesNo + Warning，默认「否」）；无冲突不弹框；选「否」不写盘、不进入忙态；选「是」时才由 `File.Replace` 替换 | VM `64`、`303`、`395`-`420` |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-01 | 新建 VM（mock 两个依赖） | 读初始属性 | `DropHintText=="将 .c 源文件拖拽到此区域"`；`StatusText=="就绪 — 请拖入 .c 源文件"`；`HasFile==HasResult==IsBusy==false`；7 个计数为 0（VM `67`-`81`） |
| AC-02 | 同上 | `ParseCommand.CanExecute()` / `SaveCommand.CanExecute()` | 均为 `false`（无文件、无结果，VM `97`、`100`） |
| AC-03 | 同上 | `BrowseFileCommand.CanExecute()` / `DropFilesCommand.CanExecute(Array.Empty<string>())` | 均为 `true`（既有测试 `HwaCommandGuardTests.cs:86`-`95`、`98`-`107`） |
| AC-04 | `IsBusy=true` | 同 AC-03 | 均为 `false`（既有测试 `:93`-`94`、`:105`-`106`） |
| AC-05 | 存在 1 KB 的 `x.c` | `DropFilesCommand.Execute(new[]{"a.txt","x.c"})` | `LoadedFilePath=="x.c"`；`LoadedFileName=="x.c"`；`HasFile==true`；`HasResult==false`；`DropHintText=="已加载：x.c"`；`StatusText` 含 `"文件已加载"`（VM `196`-`204`、`217`-`224`） |
| AC-06 | 同上 | `DropFilesCommand.Execute(new[]{"a.txt"})` | `StatusText=="仅支持 .c 源文件"`；`HasFile` 保持 `false`（VM `206`-`209`） |
| AC-07 | 同上 | `DropFilesCommand.Execute(null)` / `Execute(Array.Empty<string>())` | 无异常，状态不变（VM `193`） |
| AC-08 | 已加载文件，mock `Parse` 返回含 2 input / 1 output / 1 adc 的结果（该结果内可含 warning，但不影响断言） | 执行 `ParseCommand` 并等待 | `InputSignalCount==2`；`OutputSignalCount==1`；`AdcSignalCount==1`；`HasResult==true`；`StatusText` 形如 `"解析完成 — Input 2 项 / Output 1 项 / ADC 1 项"`（VM `263`-`269`、`435`-`444`） |
| AC-09 | 已加载文件且 7 个计数已被前一次解析填为数 1，mock `Parse` 抛 `InvalidOperationException("boom")` | 执行解析 | `StatusText=="解析失败：boom"`；`HasResult==false`；`IsBusy==false`；**7 个计数全部为 0**（`ResetStatistics`，VM `276`-`291`、`283`） |
| AC-10 | 已加载文件，mock `Parse` 抛 `OperationCanceledException` | 执行解析 | `StatusText` **保持进入解析前的值（不再写「已取消解析」）**；`HasResult` 保持 `false`；`IsBusy` 复位；日志含 `"解析已取消"`（VM `271`-`275`、`287`-`291`） |
| AC-11 | 解析成功 | `SaveCommand.CanExecute()` | `true`（VM `100`） |
| AC-12 | 解析成功后加载另一个 `.c` | 读 `HasResult`、保存命令与 7 个计数 | `HasResult==false`；`SaveCommand.CanExecute()==false`；7 个计数全部为 0（VM `220`-`222`） |
| AC-13 | 解析成功（含 1 input / 1 output / 1 adc）；需人工/UI 自动化在 `OpenFolderDialog` 确认目标目录，且目标目录无同名 JSON | 执行 `SaveCommand` 并等待 | 目标目录下存在 `input.json`、`output.json`、`analog.json`；`StatusText` 为 `"已保存 3 个 JSON 至 {所选目录}"`（VM `327`-`346`） |
| AC-14 | 承接 AC-13 | 读取 `input.json` | UTF-8 无 BOM；含 `GeneratedAt`、`SourceFiles`（单元素等于文件名）、`Frames`、`SignalCount`、`Signals`；`Signals[].Description == ""`（VM `452`-`480`、`586`） |
| AC-15 | 承接 AC-13 | 读取 `output.json` | 含 `TestFrames` 与 `Frames` 两个数组；`Signals[]` 含 `IsPwm`、`TestFrameIndex`、`TestByteIdx`、`TestBitOffset`、`MonitorByteIdx`、`MonitorBitOffset`（VM `488`-`536`） |
| AC-16 | 解析结果中某输出信号 `MonitorByteIdx=-1`、`MonitorBitOffset=-1` | 保存 | `output.json` 中该信号两字段均为 `0`（钳制，VM `530`-`531`） |
| AC-17 | 解析结果含 MUX ADC 信号 | 保存 | `analog.json` 中 `AdcType=="MUX"`，`EnumId` 形如 `"AN_MUX_1,MUX_CH0"`，`BitOffset==0`（VM `565`-`569`） |
| AC-18 | 未解析（`_lastResult == null`） | 反射调用 `ExecuteSaveAsync` | 立即返回（早于目录对话框与覆盖确认，VM `296`）；不进入 `IsBusy`；不写任何文件 |
| AC-19 | 解析/保存进行中 | 读 4 个命令 `CanExecute` | 全部为 `false`（VM `93`-`102`） |
| AC-20 | 任务进行中 | 调用 `Destroy()` | 任务收到取消；`_lastResult` 置 null；无告警集合需要清理；不抛异常（VM `624`-`631`、`637`-`646`） |
| AC-21 | 任一构造参数为 null | `new HwaJsonGenerationViewModel(...)` | 抛 `ArgumentNullException`，`ParamName` 为 `log` / `ioSourceParser`（VM `88`-`89`；既有测试 `HwaCommandGuardTests.cs:60`-`64` 覆盖 `ioSourceParser`） |
| AC-22 | — | 读 `KeepAlive` | `false`（VM `614`） |
| AC-23 | 任务进行中 | 调用 `OnNavigatedFrom(null)` | 在途任务**被取消**（`CancelInFlightWork`），代际失效，后续续体不再写 VM 状态；不抛异常（VM `616`-`622`；旧版本「仅写日志不取消」的行为已变更） |
| AC-24 | 已加载文件且已解析 | 连续两次执行 `ParseCommand`（绕过 UI 使能，反射直调） | 第二次的新 CTS 取消第一次；过期会话的续体被 `IsCurrent` 拦截；最终状态由后一次决定，无异常（VM `239`-`245`、`261`、`290`） |
| AC-25 | 用户通过对话框确认一个已存在的目标目录，且目录内无同名 JSON | 执行保存 | `Directory.CreateDirectory` 对已存在目录幂等，3 个文件正常写出（VM `319`、`331`-`339`） |
| AC-26 | 目标目录下 `input.json` 已存在旧内容，覆盖确认框选「是」 | 再次保存 | 文件被完整替换（`File.Replace`），无残留 `.tmp`（VM `414`-`419`、`589`-`592`） |
| AC-27 | 解析成功，目录选择框点「取消」 | 执行 `SaveCommand` 后取消对话框 | 不写任何文件；不弹覆盖确认；`IsBusy` 保持 `false`；`StatusText` 不变（VM `299`-`300`、`385`） |
| AC-28 | 已选择过目录 `D1`，且 `D1` 仍存在 | 再次打开目录选择框 | 初始目录应为 `D1`（上次选择优先，VM `372`-`373`）；**需人工/UI 自动化验证**（无注入点，见 6.3） |
| AC-29 | 目标目录已存在 `input.json`（或任一 JSON） | 执行保存，覆盖确认框选「否」 | 不写任何文件（原文件内容不变）；`IsBusy==false`；`StatusText` 与保存前一致；日志含 `"用户放弃覆盖已有 JSON"`（VM `303`、`414`-`418`） |
| AC-30 | 目标目录为空或其中没有任何同名 JSON | 执行保存 | 不弹覆盖确认框，直接进入保存并写出 3 个文件（`existing.Count==0 → true`，VM `404`） |
| AC-31 | 目标目录已存在 `output.json`，覆盖确认框选「是」 | 执行保存 | 3 个文件均写出，旧 `output.json` 被替换为本次内容（VM `414`、`419`、`589`-`592`） |
| AC-32 | 已解析出 3 类计数（非 0），再加载另一个 `.c` 且尚未解析 | 读 7 个计数 | 全部为 `0`（`ResetStatistics()`，VM `222`、`424`-`433`） |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-01 | 文件超过 10 MB | 生成 10.5 MB 的 `.c` 后拖入 | `StatusText` 形如 `"加载失败：文件大小 10.5 MB 超过限制 10 MB"`；`HasFile` 保持原值；不进入解析（VM `216`、`229`、`601`） |
| EX-02 | 文件恰好 10 MB | 精确 `10*1024*1024` 字节 | 通过校验（判定为 `>` 而非 `>=`），加载成功（VM `600`） |
| EX-03 | 文件在加载后被删除 | 加载后删除再解析 | `File.ReadAllText` 抛 `FileNotFoundException` → `StatusText` 以 `"解析失败："` 开头；`HasResult==false`；7 个计数清零（VM `254`、`276`-`286`） |
| EX-04 | 空文件 | 0 字节 `.c` | 解析器返回空结果（`IoSourceParser.cs:140`）；所有计数为 0；`HasResult==true`；`StatusText=="解析完成 — Input 0 项 / Output 0 项 / ADC 0 项"` |
| EX-05 | 垃圾内容 | 随机文本 `.c` | 不抛异常，可能带告警；`HasResult==true`（服务侧既有测试 `IoSourceParserTests.cs:70`） |
| EX-06 | 函数未闭合 | 缺 `}` 的 `InputMonitor` | 告警含 `"个函数未闭合，已按文件尾截取"`（`IoSourceParser.cs:178`-`179`；测试 `IoSourceParserTests.cs:19`） |
| EX-07 | 数组尺寸溢出 | `UINT8 arr[4294967295]` | 跳过该项并告警，解析继续（`IoSourceParser.cs:219`-`221`；测试 `:35`） |
| EX-08 | CanId 十六进制溢出 | `s_pduInfo.id = 0xFFFFFFFFFF` | 跳过并告警 `"跳过无效匹配"`（`IoSourceParser.cs:776`、`827`；测试 `:48`） |
| EX-09 | 数组无 PDU 关联 | 有 `s_au8_inputData0[64]` 但无 `s_pduInfo.id` | 帧 `CanId=0`、`CanIdHex="0x0"`，告警 `"未找到 s_pduInfo.id 关联，CanId=0"`（`IoSourceParser.cs:388`、`476`、`657`） |
| EX-10 | 信号只在测试帧出现 | 仅 `HWA_SetOutput` 无 `HWA_GetOutputStatus` | 生成信号但 `MonitorByteIdx=-1`，告警 `"在 OutputMonitor 中未找到对应 Monitor 位置"`（`IoSourceParser.cs:563`-`566`）；JSON 中被钳制为 0 |
| EX-11 | 信号只在监控帧出现 | 仅 `HWA_GetOutputStatus` | 该信号被移除并告警 `"已移除信号 ...：在 HWA_vTestOutput 中未找到对应 Test 位置"`（`IoSourceParser.cs:664`-`675`、`672`） |
| EX-12 | 解析中换文件 | `IsBusy=true` 时触发拖拽/浏览 | 命令谓词拦截，不改变 `LoadedFilePath`（VM `93`-`96`；既有测试 `HwaCommandGuardTests.cs:98`-`107`） |
| EX-13 | 保存时目标文件被占用 | 目标目录中的 `output.json` 以独占方式打开后保存（覆盖确认选「是」） | `File.Replace` 抛 `IOException` → `StatusText` 以 `"保存失败："` 开头；`IsBusy` 复位；`input.json` 可能已写出（部分完成，VM `353`-`363`） |
| EX-14 | 保存中被取消 | 保存期间 `Destroy()` / `OnNavigatedFrom` | `StatusText` 保持原值（不再写「已取消保存」）；可能残留 `*.json.tmp`（无清理逻辑，VM `348`-`352`、`585`-`587`） |
| EX-15 | 输出目录不可写 | 用户选择一个只读目录，覆盖确认按实际冲突情况处理 | `Directory.CreateDirectory` 或写盘抛异常 → `"保存失败：..."`（VM `319`、`353`-`358`） |
| EX-16 | 解析后未换文件重复保存 | 连续两次保存（每次确认目录与覆盖） | 第二次的新 CTS 取消第一次；文件最终一致，无异常（VM `306`-`310`） |
| EX-17 | 拖入多个 `.c` | 传入两个 `.c` 路径 | 只加载第一个（`break`，VM `202`-`203`） |
| EX-18 | 注释中含匹配模式 | 把 `HWA_GetInput(...)` 行整行注释 | 该信号不被解析（注释先剥离，`IoSourceParser.cs:687`-`700`） |
| EX-19 | H 桥组内成员被注释（未勾选） | 组内仅剩 1 个 `HWA_SetOutput(E, TLE9210X_LOW/HIGH)` 行 | 按电平落位（`LOW→bit0`/`HIGH→bit1`），并告警 `"HWA_vTestOutput(H桥): 组成员不足 2 个"`；组内成员全部缺失则整块跳过并告警（`IoSourceParser.cs:521`、`526`；测试 `IoSourceParserTests.cs:200`） |
| EX-19a | SA5290x 内部 PWM H 桥模板（方向 2 bit + 共用占空比） | `if` 分支体为 `TLE9210X_LOW` + `g_u8_hwa_test_msg0[17]` 的整字节传值 | 两成员映射方向位（`TestBitOffset` 0/1、`IsPwm=false`），并携带同一 `TestDutyByteIdx=17`；不误判为 PWM 通道、不告警「不足 2 个」（测试 `Parse_Sa5290xHBridge_MapsDirectionBits_AndSharedDutyByte`） |
| EX-20 | 目录选择框取消 | 解析成功后执行保存，在 `OpenFolderDialog` 点取消 | 无任何 `.json`/`.tmp` 写入；不弹出覆盖确认；`IsBusy==false`；`StatusText` 与保存前一致（VM `299`-`300`、`385`） |
| EX-21 | `#if 0` 排除块中的映射 | 将 `HWA_GetInput(...)` 行置于 `#if 0 ... #endif` 内 | 该信号不被解析（`IoSourceParser.cs:702`-`748`） |
| EX-22 | 目标目录已有 3 个同名 JSON | 保存，在覆盖确认框选「否」 | 三个文件内容均不变；不产生 `.tmp`；`IsBusy==false`；`StatusText` 不变；日志含 `"用户放弃覆盖已有 JSON"`（VM `303`、`414`-`418`） |
| EX-23 | 目标目录中只有 `analog.json` | 保存 | 确认框文案只列出 `analog.json`（`"目标目录已存在 analog.json，..."`）；选「是」后 3 个文件全部重写（VM `397`-`406`） |
| EX-24 | 已解析（计数非 0）后加载新文件 | 拖入另一个 `.c` | 7 个计数立即归零，`HasResult=false`，`StatusText` 为「文件已加载 — 右键选择「解析 .c 文件」开始解析」（VM `220`-`224`、`424`-`433`） |

### 6.3 可测性说明

| 项 | 说明 |
|---|---|
| Mock 点 | 构造函数仅两个接口依赖：`Mock<ILogService>`、`Mock<IIoSourceParser>`（`HwaCommandGuardTests.cs:21`、`24`），无需 UI 线程即可实例化（无 `CollectionViewSource`，与 EprmSignalMapping 页不同） |
| 命令使能可直接断言 | 4 个命令均带谓词 + `ObservesProperty`，`CanExecute()` 即规格；`IsBusy`/`HasFile`/`HasResult` 均为公共可写属性，便于构造状态（VM `138`-`156`） |
| 解析结果注入 | `Mock<IIoSourceParser>.Setup(p => p.Parse(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(构造的 ParsedIoResult)`，集合属性为只读 `List<T>`，可用集合初始化器填充（`ParsedIoResult.cs:12`-`33`） |
| 私有方法入口 | `ExecuteParseAsync` / `ExecuteSaveAsync` / `LoadFile` / `WriteJsonAsync` / `ValidateFileSize` / `PickOutputDirectory` / `ConfirmOverwriteExisting` / `ResetStatistics` / `UpdateStatistics` 均为私有，需反射调用（可复用 `Allinone.Tests/TestInfrastructure/PrivateMethodInvoker.cs`）；`ParseCommand.Execute()` / `SaveCommand.Execute()` 为 `async void` 路径，不可直接 await |
| 保存链路的自动化限制（新增） | `OpenFolderDialog` 是**模态 UI**，纯 headless 单测无法自动确认目录。`PickOutputDirectory` 内部直接 `new OpenFolderDialog` 并同步 `ShowDialog()`（VM `379`-`385`），**当前无目录注入点**；其后的 `ConfirmOverwriteExisting` 在冲突分支还会弹模态 `MessageBox`（VM `408`-`412`）。因此保存链路的 UI 部分不适合自动化：`ExecuteSaveAsync` 无法在无 UI 环境下走完写盘分支。可行的自动化替代：(a) 反射直接调用 `WriteJsonAsync` 到临时目录验证原子写；(b) 断言 `_lastResult==null` 时 `ExecuteSaveAsync` 在弹框前即返回（AC-18）；(c) 反射调用 `ConfirmOverwriteExisting` 传入**无同名文件**的临时目录，验证「无冲突返回 true 且不弹框」（AC-30 的可自动化部分）；(d) 断言命令谓词与 `PickOutputDirectory` 之外的纯映射（`Build*Config`）。默认目录优先级（AC-28）、目录取消（AC-27）以及覆盖确认的「否/是」分支（AC-29、AC-31）仅能人工/UI 自动化验证。 |
| 统计清零可直接断言 | `ResetStatistics()` 为私有但效果全在公共属性上；`LoadFile` 成功路径可用 `DropFilesCommand.Execute(...)` 触发，直接断言 7 个计数归零（AC-32）；解析异常清零需 mock `Parse` 抛异常（AC-09） |
| 输出路径隔离 | 保存目录由用户选择，不再固定为 `BaseDirectory\Files`；若要验证 `WriteJsonAsync`，可反射传入自建临时目录并清理 `input.json` / `output.json` / `analog.json` 及 `.tmp` |
| 不可直接自动化的部分 | `ExecuteBrowseFile` 内含 `OpenFileDialog`（VM `181`-`187`），同样需 UI 自动化或抽出对话框接口；`DropFilesCommand` 路径可完全单测（不依赖真实拖拽） |
| 既有测试基线 | `Allinone.Tests/ViewModels/HwaCommandGuardTests.cs`（本页 3 个用例：构造非空校验 `60`-`64`、Browse 忙态禁用 `86`-`95`、Drop 忙态禁用 `98`-`107`）；解析器侧 `Allinone.Tests/Services/IoSourceParserTests.cs`（9 个用例：未闭合函数、超长数组、溢出 CanId、空源、垃圾源、四模式正常解析、H 桥三态组正常 2 成员、H 桥单成员降级、SA5290x 共用占空比组） |
| 覆盖缺口提示 | 当前无用例覆盖 `ExecuteParseAsync` 状态机、`UpdateStatistics` 映射、`ResetStatistics` 清零、`ConfirmOverwriteExisting` 无冲突分支、3 个 `Build*Config` 映射与 `WriteJsonAsync` 原子写；本章 AC-08~AC-17、AC-29~AC-32、EX-13~EX-16、EX-22~EX-24 为建议新增的优先用例 |
