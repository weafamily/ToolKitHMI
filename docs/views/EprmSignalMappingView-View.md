# EprmSignalMappingView 规格文档（EPRM 读写信号提取 / Excel→NVM 信号转换页）

> 视图：`Allinone/Views/EprmSignalMappingView.xaml`（295 行）
> ViewModel：`Allinone/ViewModels/EprmSignalMappingViewModel.cs`（828 行）
> 导航注册：`App.xaml.cs:434` `containerRegistry.RegisterForNavigation<EprmSignalMappingView, EprmSignalMappingViewModel>()`
> 本文档把该 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据；所有结论均标注代码出处（`文件:行号`）。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

把 `Model_SignalList` Excel 中带 `#CDD_E2# / #CDD_IO# / #CDD_BSW#` 标记的读写信号提取、按上次导出表顺序重排并导出为仅有 `EPRM` 单 Sheet 的 `CDD_E2_yyyyMMddHHmmss.xlsx`，再由该 Excel 生成 `CDD_E2_yyyyMMddHHmmss.c` 源码。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 交互入口 | 代码位置 |
|---|---|---|---|
| UC-01 | 拖拽 `.xlsx` 输入表（Model_SignalList）到左侧蓝色拖拽区 | `DropFilesCommand` | `EprmSignalMappingView.xaml:125`、`EprmSignalMappingViewModel.cs:271` |
| UC-02 | 点击左侧拖拽区，用文件对话框选择输入表 | `SelectFileCommand` | `EprmSignalMappingView.xaml:127`、`EprmSignalMappingViewModel.cs:256` |
| UC-03 | 拖拽/点击选择“上次导出表”（可选，排序与占位基准） | `DropExportedFilesCommand` / `SelectExportedFileCommand` | `EprmSignalMappingView.xaml:164`、`166`；VM `300`、`285` |
| UC-04 | 拖拽/点击选择 `Rte_Type.h`（可选，结构体定义来源） | `DropRteTypeFilesCommand` / `SelectRteTypeFileCommand` | `EprmSignalMappingView.xaml:203`、`205`；VM `329`、`314` |
| UC-05 | 页面任意位置（含空白区）右键 → 菜单「筛选 EPRM 读写信号」执行五阶段管道并刷新右下角状态 | `FilterEprmSignalsCommand` | `EprmSignalMappingView.xaml:14`、VM `474`/`486` |
| UC-06 | 右键 → 菜单「导出 Cdd_E2.xlsx 文件」，另存为 `CDD_E2_yyyyMMddHHmmss.xlsx`（仅 EPRM 单 Sheet） | `ExportCommand` | `EprmSignalMappingView.xaml:22`、VM `598`/`610` |
| UC-07 | 拖拽/点击选择 `CDD_E2_Generated.xlsx` 作为代码生成输入 | `DropCddE2ExcelCommand` / `SelectCddE2ExcelCommand` | `EprmSignalMappingView.xaml:253`、`255`；VM `361`、`346` |
| UC-08 | 右键 → 菜单「生成 .c 代码」在内存中生成 UTF-8 无 BOM 字节 | `GenerateCCodeCommand` | `EprmSignalMappingView.xaml:31`、VM `376`/`388` |
| UC-09 | 右键 → 菜单「保存 .c 文件」写出 `CDD_E2_yyyyMMddHHmmss.c` | `SaveCCodeCommand` | `EprmSignalMappingView.xaml:39`、VM `438` |
| UC-10 | 解析进行中导航离开页面，解析被取消且不再写状态 | `OnNavigatedFrom` / `Destroy` | VM `811`、`819` |

### 1.3 功能清单

| # | 功能 | 触发 | 前置条件 | 结果（可观测） | 代码位置 |
|---|---|---|---|---|---|
| F-01 | 输入表选择 | 拖拽/点击 | 文件扩展名 `.xlsx` | `FilePath` 更新；`DropHintText` 显示文件名；旧管道结果失效 | VM `52`-`67`、`275`-`282` |
| F-02 | 上次导出表选择 | 拖拽/点击 | 可选 | `ExportedFilePath` 更新；`_pipelineResult=null` | VM `73`-`86` |
| F-03 | Rte_Type.h 选择 | 拖拽/点击 | 可选，仅 `.h` | `RteTypeFilePath` 更新；`_pipelineResult=null` | VM `92`-`105`、`333` |
| F-04 | 解析管道 | 「筛选 EPRM 读写信号」 | `FilePath` 非空且文件存在 | `SignalRecords` 批量填充；`StatusText` 输出分组/占位/分类统计 | VM `486`-`595` |
| F-05 | 单 Sheet 导出 | 「导出 Cdd_E2.xlsx 文件」 | `_pipelineResult != null` 且（`SignalRecords.Count>0` 或 `E2PortRows` 非空，仅剩占位行也可导出） | 生成仅含 `EPRM` Sheet 的工作簿 | VM `610`-`689` |
| F-06 | C 代码生成 | 「生成 .c 代码」 | `CddE2ExcelPath` 非空且文件存在 | `_generatedCCodeBytes` 非空；`GenerateStatusText` 报告行数/占位/字节数 | VM `388`-`436` |
| F-07 | C 代码保存 | 「保存 .c 文件」 | `_generatedCCodeBytes.Length>0` | 目标路径写出字节；状态显示路径与字节数 | VM `438`-`471` |
| F-08 | 结果失效联动 | 三个输入路径任一变更 | — | `IsExportEnabled` 变为 false，必须重新解析 | VM `61`、`81`、`100` |
| F-09 | 数据源变更失效 | `CddE2ExcelPath` 变更 | — | `_generatedCCodeBytes` 清空，保存菜单项禁用 | VM `158` |
| F-10 | 忙状态联动 | `IsBusy` 变更 | — | 四个使能属性同时刷新通知 | VM `107`-`120` |

### 1.4 非功能需求

| 类别 | 要求 | 实现事实 |
|---|---|---|
| 文件上限 | Excel 解析文件不超过 10 MB（AGENTS §9.1） | `ExcelFileGuard.MaxExcelFileBytes = 10*1024*1024`（`ExcelFileGuard.cs:15`）；调用点：`EPRMSignalParserService.cs:236`、`CddE2CodeGeneratorService.cs:106`、`ClosedXmlExcelService.cs:38/63/96` |
| 超限行为 | 抛 `InvalidOperationException`，含实际大小与上限 | `ExcelFileGuard.cs:35`-`40`；VM 捕获后 `StatusText = "Parse failed: ..."`（VM `582`） |
| 取消 | 解析可中断：Sheet 间 + 每 256 行检查一次取消 | `EPRMSignalParserService.cs:251`、`462`-`464`；管道阶段间 `token.ThrowIfCancellationRequested()`（`E2SignalPipelineService.cs:51/61/70`） |
| UI 不阻塞 | 解析与代码生成在线程池执行 | `EPRMSignalParserService.cs:218`（`Task.Run` + token）、`CddE2CodeGeneratorService.cs:74/80` |
| 集合性能 | 批量填充，避免逐条 `Add` 造成 O(n²) 计数重算 | `BatchObservableCollection`（VM `187`）、`AddRange`（VM `544`） |
| 排序性能 | 上次导出顺序索引 O(1) 查找（原 `FindIndex` 为 O(n×m)） | `E2SignalSorter.cs:23`-`30` |
| 解析性能 | 仅在类别命中后访问 ClosedXML `Style`（删除线判定） | `EPRMSignalParserService.cs:484`-`493` |
| 日志 | 条件编译符号 `ENABLE_LOG_EXCEL2NVMSIGNAL`；Error 级别不条件编译 | VM `43`-`50`；`Allinone.csproj:8` |
| 异常隔离 | 命令入口 `async void` 包装器捕获全部异常，避免进程崩溃 | VM `376`-`386`、`474`-`484`、`598`-`608` |

---

## 2. 设计

### 2.1 MVVM 结构

```
EprmSignalMappingView.xaml  (纯声明式；AutoWireViewModel=True，xaml:7)
    │  右键菜单：UserControl.ContextMenu（xaml:12），解析/导出/生成/保存四项，均带图标，
    │            使能绑定 IsFilterEprmSignalsEnabled / IsExportEnabled / IsGenerateEnabled / IsSaveCCodeEnabled
    │  Behaviors：DropZoneFileDropBehavior（拖拽→命令）/ MouseLeftButtonDownCommandBehavior（点击→命令）
    │  绑定：DropHintText / ExportedDropHintText / RteTypeDropHintText / CddE2ExcelHintText
    │        StatusText / GenerateStatusText（合并为 FooterStatusText 在右下角展示）/ IsFilterEprmSignalsEnabled / IsExportEnabled / IsGenerateEnabled / IsSaveCCodeEnabled
    ▼
EprmSignalMappingViewModel  (BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime — VM:19)
    ├── IE2SignalPipelineService   解析→读基准→读 Rte_Type→重排→构行（五阶段）
    ├── IExcelService              单 Sheet 导出（EPRM）
    ├── ICddE2CodeGeneratorService Excel → C 源码字节
    └── ILogService                分级日志
```

**View 层事实**：XAML 中不存在任何数据网格；`SignalRecordsView`（VM `189`、`240`-`246`）与 `RecordCountText`（VM `183`）当前**未被任何绑定消费**，`GroupHeaderTemplate`（xaml:67-77）资源已声明但未引用。自动化测试只能通过 ViewModel 属性验证解析结果，不能通过 UI 列表断言。

### 2.2 状态管理

| 类型 | 成员 | 通知联动 | 位置 |
|---|---|---|---|
| 输入路径 | `FilePath` | `IsFilterEprmSignalsEnabled`、`DropHintText`、`IsExportEnabled`；置 `_pipelineResult=null` | VM `52`-`67` |
| 输入路径 | `ExportedFilePath` | `ExportedDropHintText`、`IsExportEnabled`；置 `_pipelineResult=null` | VM `73`-`86` |
| 输入路径 | `RteTypeFilePath` | `RteTypeDropHintText`、`IsExportEnabled`；置 `_pipelineResult=null` | VM `92`-`105` |
| 输入路径 | `CddE2ExcelPath` | `CddE2ExcelHintText`、`IsGenerateEnabled`、`IsSaveCCodeEnabled`；清空生成字节 | VM `148`-`162` |
| 忙标志 | `IsBusy` | 一次性刷新四个使能属性 | VM `107`-`120` |
| 派生使能 | `IsFilterEprmSignalsEnabled = !IsBusy && FilePath 非空` | — | VM `191` |
| 派生使能 | `IsExportEnabled = !IsBusy && _pipelineResult != null && (SignalRecords.Count>0 || E2PortRows.Count>0)` | 集合变更时也刷新 | VM `189`-`190`、`250`-`254` |
| 派生使能 | `IsGenerateEnabled = !IsBusy && CddE2ExcelPath 非空` | — | VM `178` |
| 派生使能 | `IsSaveCCodeEnabled = !IsBusy && _generatedCCodeBytes.Length>0` | 生成成功/失败后显式 `RaisePropertyChanged` | VM `181`、`415`、`422`、`430` |
| 状态文本 | `StatusText` / `GenerateStatusText` 合并展示为 `FooterStatusText`（页面右下角，取最近一次操作的状态） | 两者 setter 内 `RaisePropertyChanged(FooterStatusText)` | VM `128`、`188`、`142` |

**命令 CanExecute 策略（两种，测试须区分）**：

- `GenerateCCodeCommand` / `SaveCCodeCommand` 使用 `DelegateCommand(..., 谓词).ObservesProperty(...)`，`CanExecute()` 真实反映使能（VM `231`-`238`）。
- `FilterEprmSignalsCommand` / `ExportCommand` / 四组选择与拖拽命令均为**无谓词** `DelegateCommand`（VM `220`-`227`），使能仅由 XAML `IsEnabled` 绑定实现（`xaml:16`、`24`、`33`、`41` 四个右键菜单项）。因此在自动化测试里直接 `FilterEprmSignalsCommand.Execute()` **不会被忙状态拦截**，并发解析由代际身份校验兜底（见 2.5）。

### 2.3 依赖注入

| 注入接口 | 实现 | 注册位置 | 生命周期 |
|---|---|---|---|
| `IE2SignalPipelineService` | `E2SignalPipelineService` | `App.xaml.cs:375` | Singleton |
| `IExcelService` | `ClosedXmlExcelService` | `App.xaml.cs:363` | Singleton |
| `ICddE2CodeGeneratorService` | `CddE2CodeGeneratorService` | `App.xaml.cs:369` | Singleton |
| `ILogService` | `LogService` | `App.xaml.cs:360` | Singleton |
| 管道内部依赖 | `IEPRMSignalParserService` / `IRteTypeParserService` / `IE2PreviousExportReader` / `IE2SignalSorter` / `IE2PortRowBuilder` | `App.xaml.cs:365`-`373` | Singleton |

构造函数四参数全部 `?? throw new ArgumentNullException`（VM `215`-`218`），构造体内只做字段赋值、命令初始化、`CollectionView` 配置与集合事件订阅（VM `220`-`247`），符合 AGENTS §2.4。

### 2.4 生命周期

| 阶段 | 行为 | 位置 |
|---|---|---|
| `OnNavigatedTo` | 仅记录 Info 日志 | VM `801`-`804` |
| `IsNavigationTarget` | 恒 `true` | VM `806` |
| `KeepAlive` | `false` —— 工具页，离开即销毁（AGENTS §2.5） | VM `809` |
| `OnNavigatedFrom` | `_parseCts?.Cancel()`（try/catch 包裹），立刻中断进行中的解析 | VM `811`-`817` |
| `Destroy` | 再次 `Cancel` + `Dispose`，置空 CTS，退订 `CollectionChanged` | VM `819`-`826` |

### 2.5 关键 OOP 设计决策

| 决策 | 语义 | 代码依据 |
|---|---|---|
| **管道结果失效语义（P1-8）** | 任一输入路径 setter 内将 `_pipelineResult` 置 null；导出前显式判空并拒绝，提示重新解析 | VM `61`/`81`/`100`、`639`-`645` |
| **代际身份校验（P0-8）** | 用局部 `cts` + `ReferenceEquals(_parseCts, cts)` 判定“本次解析是否已被取代”；被取代的续体在成功/取消/异常三条路径上一律静默 return，不写 `StatusText`、不清空集合、不复位 `IsBusy` | VM `496`-`497`、`516`-`517`、`568`-`569`、`577`-`578`、`589`-`593` |
| **路径快照一致性校验** | 解析前快照三路径，异步完成后逐一比对，不一致即丢弃结果并给出“请重新解析”提示 | VM `507`-`509`、`520`-`540` |
| **批量化（P2-15）** | `BatchObservableCollection.AddRange` 单次 `CollectionChanged`，`RecordCountText` 单次重算 | VM `187`、`543`-`544` |
| **命令谓词读属性而非字段（P2-15）** | `SaveCCodeCommand` 谓词读 `IsSaveCCodeEnabled` 属性，可 `ObservesProperty` 刷新（原读私有字节字段无法通知） | VM `234`-`238` |
| **文件大小守卫下沉到服务** | 10 MB 上限由 `ExcelFileGuard` 横切封装，在打开流之前拦截，避免 ClosedXML 全量载入 OOM | `ExcelFileGuard.cs:12`-`41` |
| **C 代码字节级生成 + UTF-8 无 BOM** | 生成结果先以 `byte[]` 返回供预览，再由 UI 决定落盘路径 | `CddE2CodeGeneratorService.cs:69`-`91`、`329` |
| **写文件前建目录（P2-17）** | 生成服务写 `.c` 前自动创建输出目录 | `CddE2CodeGeneratorService.cs:52`-`54` |
| **视图预览顺序 = 导出顺序** | `CollectionView` 只按 `SignalType` 排序，组顺序取插入顺序，从而与“上次导出表顺序”一致 | VM `243`-`245` |

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图 | `Views/EprmSignalMappingView.xaml` | 两张无边框卡片：信号筛选（3 个拖拽区）、代码生成（1 个拖拽区），每块顶部为分区标题栏（浅色填充 + 左侧 4px 主色边）；4 个操作挂在页面级右键菜单；状态文本合并为一条，置于页面右下角 | `xaml:97`、`236`、`286` |
| ViewModel | `ViewModels/EprmSignalMappingViewModel.cs` | 状态机、命令编排、导出列映射、状态文本 | `486`、`610`、`388` |
| 管道门面 | `Services/Excel/E2SignalPipelineService.cs` | 五阶段串联为一次调用并计算统计 | `48`-`137` |
| 信号解析 | `Services/Excel/EPRMSignalParserService.cs` | 遍历全部 Sheet、列头识别、类别判定、删除线过滤、分组与配对 | `229`、`382`、`300` |
| 上次导出读取 | `Services/Excel/E2PreviousExportReader.cs` | 读 EPRM Sheet 全行，列名别名匹配；缺 `SWC_E2_WRITE_PORT` 列则返回空表 | `32`-`90` |
| 头文件解析 | `Services/Excel/RteTypeParserService.cs` | `Rte_Type.h` → `Dictionary<string, RteStructInfo>` | 由管道调用（`E2SignalPipelineService.cs:71`） |
| 排序器 | `Services/Excel/E2SignalSorter.cs` | 匹配组按上次 WRITE_PORT 顺序、新增组字母序追加、只读配置置尾 | `12`-`62` |
| 行构建器 | `Services/Excel/E2PortRowBuilder.cs` | 与上次导出表合并：已有组按最新输入刷新（Rte 未命中时沿用旧派生列）、缺失组转占位、新增组追加、统一重编号 | `11`-`77`、`147`-`179` |
| Excel 读写 | `Services/Excel/ClosedXmlExcelService.cs` | `ExportListToExcelAsync` / `AppendListToExcelAsync` 等 | 接口见 `Abstractions/IExcelService.cs` |
| C 生成 | `Services/Excel/CddE2CodeGeneratorService.cs` | 读 EPRM Sheet（B/C/D/F/G/H/I 列）→ 四段 C 源码字节 | `103`-`144`、`178`-`330` |
| 守卫 | `Services/Excel/Common/ExcelFileGuard.cs` | 10 MB 上限与存在性前置校验 | `27`-`41` |

### 3.2 关键方法流程

#### 3.2.1 `OnFilterEprmSignalsAsyncCore()` —— 六阶段（VM `486`-`595`）

| 阶段 | 步骤 | 代码 |
|---|---|---|
| ① 前置校验 | `ValidateFilePath()`：路径空 → “Please select an Excel file first”；文件不存在 → “File does not exist” | `488`、`784`-`799` |
| ② CTS 换代 | 取消并释放上次 CTS，新建局部 `cts` 并赋给 `_parseCts`（防双击并发） | `491`-`497` |
| ③ 进入忙态 | `IsBusy=true`；`StatusText="Parsing Excel data..."`；快照三路径 | `501`-`509` |
| ④ 管道调用 | `await _pipelineService.ProcessAsync(signalListPath, prevExportPath, rteTypePath, token)` | `511`-`512` |
| ⑤ 有效性校验 | 代际身份/取消判定 → 静默 return；三路径快照比对 → 丢弃并提示重解析（`_pipelineResult=null`） | `516`-`540` |
| ⑥ 应用结果 | `SignalRecords.Clear()` + `AddRange`；刷新 `IsExportEnabled`；按是否有上次导出表生成两类 `StatusText` | `543`-`562` |
| 异常/收尾 | `OperationCanceledException` → “Parse cancelled”；其他异常 → 清空集合 + “Parse failed: {msg}”；`finally` 只销毁本代 CTS，且只有本代才复位 `IsBusy` | `564`-`594` |

管道内部（`E2SignalPipelineService.cs:48`-`137`）：

1. 阶段 1 解析 SignalList → `List<SignalRecord>`（`54`）；
2. 阶段 2 若上次导出表存在则读取全行并抽取 `SwcE2WritePort` 顺序（`59`-`64`）；
3. 阶段 3 若 `Rte_Type.h` 存在则解析结构体字典（`68`-`72`）；
4. 阶段 4 `_sorter.Reorder(records, prevWritePorts)`（`75`）；
5. 阶段 5 `_rowBuilder.BuildWithPreviousExport(...)` 输出 `placeholderCount` / `newCount`（`78`-`79`）；
6. 统计：`MatchedGroupCount`（配对组按组名去重）、`ExistingCount`（当前 WRITE_PORT ∩ 上次 WRITE_PORT）（`68`-`97`）。

解析细则（`EPRMSignalParserService.cs`）：文件校验与 10 MB 守卫（`231`-`236`）→ 遍历全部 Sheet（`249`-`257`）→ 前 20 行内定位列头（`405`）→ 白名单精确匹配列（`416`-`429`）→ 至少一个信号列且至少一个 Remark 列否则跳过（`436`-`448`）→ 逐行取 Input/Output 两侧，类别优先级 `CDD_E2 > CDD_IO > CDD_BSW`（`487`-`489`、`530`-`532`，判定见 `833`/`851`/`869`，兼容 `=` 公式前缀与丢失下划线写法）→ Remark 单元格带删除线则丢弃（`493`、`536`）→ 分组名提取（正则 → 下划线第 3 段 → 原名，`355`-`373`）→ 配对判定：仅 `CDD_E2` 且同组恰好 2 条才 `IsPaired=true` 并校验数据类型一致性；`CDD_IO`/`CDD_BSW` 恒 `IsPaired=false`（`300`-`342`）。

#### 3.2.2 `OnExportAsyncCore()` —— 单 Sheet 导出（VM `610`-`689`）

1. `SignalRecords.Count == 0` 且 `E2PortRows` 为空 → Warn 后直接返回（仅剩占位行时仍继续导出，`607`-`612`）；
2. **Rte_Type.h 时效校验**：已选头文件且文件存在时，若其 `LastWriteTimeUtc` 晚于上次解析记录的时间戳（`_rteTypeParsedWriteTimeUtc`），说明解析结果已过期（会沿用上次导出的旧派生列）→ Warn 并置 `StatusText="Export aborted: Rte_Type.h changed since last parse, please re-parse"` 后返回（`614`-`633`）；
3. `SaveFileDialog`：仅过滤 `.xlsx`（导出始终写 OpenXML，避免 `.xls/.csv` 扩展名与实际格式不符），默认名 `CDD_E2_yyyyMMddHHmmss.xlsx`；选中后统一 `Path.ChangeExtension(..., ".xlsx")`；取消即返回（`635`-`651`）；
4. `IsBusy=true`；**显式校验 `_pipelineResult != null`**，失效则 “Export aborted: input changed, please re-parse”（`655`-`666`）；
5. 仅导出 `EPRM` Sheet：`pr.E2PortRows` + 11 列映射（含 `IsStrikethroughRow = x => x.IsPlaceholder` 对占位行加删除线），`ExportListToExcelAsync`（`667`-`684`）；
6. `StatusText` 报告 EPRM 行数（有上次导出表时额外报告 new/placeholder）；异常 → “Export failed: {msg}”；`finally` 复位 `IsBusy`（`686`-`702`）。

> 说明：导出工作簿**只包含 `EPRM` 一个 Sheet**；CFG / CDD_IO_INPUT / CDD_IO_OUTPUT / CDD_BSW 已随需求下线（`AppendListToExcelAsync` 不再被本页调用，`CfgRow` 模型已删除）。

#### 3.2.3 `OnGenerateCCodeAsyncCore()`（VM `388`-`436`）

1. `CddE2ExcelPath` 空 → “Please select CDD_E2_Generated.xlsx first”（`390`-`395`）；
2. 文件不存在 → “Excel file does not exist”（`396`-`401`）；
3. `IsBusy=true`；`GenerateStatusText="Generating C code..."`；
4. `await _cddE2CodeGeneratorService.GenerateBytesAsync(path)`（`408`）——服务内 10 MB 守卫（`CddE2CodeGeneratorService.cs:106`）、`Task.Run` 读 Excel 与生成（`74`、`80`）；
5. 成功：保存字节 + 状态串 `rows / BaseType / StructType / placeholder / bytes` + `RaisePropertyChanged(IsSaveCCodeEnabled)`（`410`-`416`）；
6. 失败或异常：清空字节、状态显示错误、仍刷新使能（`417`-`431`）；`finally` 复位 `IsBusy`（`432`-`435`）。

#### 3.2.4 `OnSaveCCode()`（VM `438`-`471`）

字节为空 → Warn 返回；`SaveFileDialog` 默认名 `CDD_E2_yyyyMMddHHmmss.c`；用户取消 → Info 日志返回；`File.WriteAllBytes` 成功 → 状态含路径与字节数；异常 → “Save failed: {msg}”。

### 3.3 模块依赖图

```
EprmSignalMappingView.xaml
   └─(Binding/Behaviors)→ EprmSignalMappingViewModel
                              ├─→ IE2SignalPipelineService ─┬─→ IEPRMSignalParserService ─→ IExcelService + ClosedXML(Style)
                              │                             ├─→ IE2PreviousExportReader ─→ IExcelService
                              │                             ├─→ IRteTypeParserService
                              │                             ├─→ IE2SignalSorter
                              │                             └─→ IE2PortRowBuilder
                              ├─→ IExcelService (Export EPRM)
                              ├─→ ICddE2CodeGeneratorService ─→ ClosedXML + ExcelFileGuard
                              └─→ ILogService
```

### 3.4 线程模型

| 环节 | 线程 | 依据 |
|---|---|---|
| 命令回调入口 | UI 线程（`async void` 包装器） | VM `376`、`474`、`598` |
| EPRM 解析 | 线程池（`Task.Run(..., token)`） | `EPRMSignalParserService.cs:218` |
| 上次导出表读取 / Rte_Type.h 解析 | 各自服务的异步实现 | `E2SignalPipelineService.cs:62`、`71` |
| 排序 / 行构建 | 调用线程（`Reorder`、`BuildWithPreviousExport` 为同步方法，运行在管道 `await` 之后的续体上） | `E2SignalPipelineService.cs:75`、`78` |
| Excel 导出 | `IExcelService` 异步方法（线程池） | `IExcelService.cs:116`、`131` |
| C 代码生成 | 线程池（读 Excel、生成字节两次 `Task.Run`） | `CddE2CodeGeneratorService.cs:74`、`80` |
| 集合与属性写入 | 续体回到 UI 线程（`CollectionView` 有线程亲和性；测试须用 `DispatcherHelper.InvokeAsync` 启动） | VM `240`、`543`；`EprmSignalMappingViewModelTests.cs:79`-`87` |
| 取消传播 | `OnNavigatedFrom` / `Destroy` → `_parseCts.Cancel()` → 管道 token | VM `815`、`822` |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 类型/签名 | 说明 | 位置 |
|---|---|---|---|
| `FilePath` | `string`（读写） | SignalList 路径；setter 使管道结果失效 | VM `52` |
| `ExportedFilePath` | `string`（读写） | 上次导出表路径（可选） | VM `73` |
| `RteTypeFilePath` | `string`（读写） | `Rte_Type.h` 路径（可选） | VM `92` |
| `CddE2ExcelPath` | `string`（读写） | 代码生成输入 Excel | VM `148` |
| `IsBusy` | `bool`（读写） | 忙标志，联动 4 个使能属性 | VM `107` |
| `StatusText` | `string`（读写） | 解析/导出状态 | VM `128` |
| `GenerateStatusText` | `string`（读写） | 生成/保存状态 | VM `188` |
| `FooterStatusText` | `string`（只读派生） | 页面右下角合并提示：未操作时为两条默认提示合并文案，操作后为最近一次状态 | VM `142` |
| `DropHintText` / `ExportedDropHintText` / `RteTypeDropHintText` / `CddE2ExcelHintText` | `string`（只读派生） | 未选择时提示语，已选择时文件名 | VM `128`、`134`、`140`、`165` |
| `IsFilterEprmSignalsEnabled` / `IsExportEnabled` / `IsGenerateEnabled` / `IsSaveCCodeEnabled` | `bool`（只读派生） | 四个右键菜单项使能 | VM `191`、`192`、`178`、`181` |
| `RecordCountText` | `string`（只读派生） | `n paired / n cfg / n io / n bsw`（当前未被 XAML 消费） | VM `183` |
| `SignalRecords` | `BatchObservableCollection<SignalRecord>` | 解析结果集合 | VM `187` |
| `SignalRecordsView` | `ICollectionView` | 过滤 `IsPaired`、按 `GroupName` 分组、按 `SignalType` 升序 | VM `189`、`240`-`245` |
| `SelectFileCommand` / `SelectExportedFileCommand` / `SelectRteTypeFileCommand` / `SelectCddE2ExcelCommand` | `DelegateCommand` | 打开文件对话框 | VM `194`、`196`、`198`、`204` |
| `DropFilesCommand` / `DropExportedFilesCommand` / `DropRteTypeFilesCommand` / `DropCddE2ExcelCommand` | `DelegateCommand<string[]>` | 拖拽入参为路径数组 | VM `195`、`197`、`199`、`205` |
| `FilterEprmSignalsCommand` / `ExportCommand` | `DelegateCommand`（无谓词） | 筛选 / 导出 | VM `200`、`201` |
| `GenerateCCodeCommand` / `SaveCCodeCommand` | `DelegateCommand`（含谓词 + `ObservesProperty`） | 生成 / 保存 C 代码 | VM `206`、`207`、`231`-`238` |
| `KeepAlive` | `bool` → `false` | 非持久化页面 | VM `809` |
| `OnNavigatedTo` / `OnNavigatedFrom` / `IsNavigationTarget` / `Destroy` | Prism 生命周期 | 见 2.4 | VM `801`-`826` |

### 4.2 依赖服务调用

| 服务 | 方法 | 入参 | 返回/异常 | 调用点 |
|---|---|---|---|---|
| `IE2SignalPipelineService` | `ProcessAsync(signalListPath, prevExportPath, rteTypePath, token)` | 主表必填，其余可 null | `Task<E2PipelineResult>`；可抛 `OperationCanceledException`、`FileNotFoundException`、`InvalidOperationException`（超 10 MB） | VM `511` |
| `IExcelService` | `ExportListToExcelAsync<E2PortRow>(rows, path, columns, "EPRM")` | 11 列映射 | 新建工作簿（唯一 Sheet） | VM `684` |
| `ICddE2CodeGeneratorService` | `GenerateBytesAsync(excelFilePath)` | EPRM Sheet Excel | `CddE2CodeGenBytes`（失败以 `Success=false` + `ErrorMessage` 返回，不抛） | VM `408`；`CddE2CodeGeneratorService.cs:69` |
| `ILogService` | `Debug/Info/Warn/Error` | — | Debug/Info/Warn 受 `ENABLE_LOG_EXCEL2NVMSIGNAL` 条件编译 | VM `43`-`50` |

### 4.3 数据模型契约

**`SignalRecord`**（`Services/Excel/Common/SignalRecord.cs`）

| 字段 | 类型 | 语义 | 行 |
|---|---|---|---|
| `SignalType` | `SignalType{Input=0,Output=1}` | 输入/输出侧 | `23`；枚举 `SignalType.cs:3` |
| `InterfaceName` | `string` | 接口全名（如 `VtOUT_DLK_...ToEE_struct`） | `26` |
| `DataType` | `string` | Input 取「数据类型」列，Output 取「ENUM/STRUCT」列 | `29`；来源 `EPRMSignalParserService.cs:501`、`544` |
| `SpecialProcessing` | `string` | 特殊接口处理说明 | `32` |
| `DataTypeConsistent` | `DataTypeConsistency` | 组内类型一致性判定 | `35` |
| `GroupName` | `string` | 分组名（正则/下划线兜底提取） | `37` |
| `IsPaired` | `bool` | 仅 CDD_E2 且同组 2 条为 true | `40` |
| `Description` / `DetailDescription` | `string` | 说明 / 详细说明 | `43`、`46` |
| `Category` | `SignalCategory{CddE2,CddIo,CddBsw}` | Remark 标记类别，默认 `CddE2` | `52`；枚举 `8`-`18` |

**`E2PipelineResult`**（`Common/E2PipelineResult.cs`）：`SignalRecords`(13)、`E2PortRows`(16)、`PrevExportRows`(19)、`MatchedGroupCount`(22)、`ExistingCount`(25)、`NewCount`(28)、`PlaceholderCount`(31)、`TotalRecordCount`(34)。

**`E2PortRow`**（`Common/E2PortRow.cs:8`-`27`）：`No`、`SwcE2PortDataType`、`SwcE2ValueMember`、`SwcE2ValueMemberDataType`、`Block`、`NvDataTypeClass`、`SwcE2WritePort`、`SwcE2ReadPort`、`NvDataPort`、`SwcE2InitValue`、`Remark`、`IsPlaceholder`（不导出为列，仅用于删除线样式）。
`Rte_Type.h` 命中时按结构体类别填充：`BaseType` → ValueMember=首字段名、`NvDataTypeClass="BaseType"`、`NvDataPort="None"`、`Block="Block1"`、初值 `0`；`StructType` → 单数据成员时 ValueMember/DataType 填该成员名与声明类型、多成员填 `"None"`，`NvDataPort="NV_SWC_{GroupName}"`、`Block="None"`、初值 `0`（`E2PortRowBuilder.cs:127`-`148`）。

**`CfgRow`**：已删除（随 CFG / CDD_IO / CDD_BSW Sheet 下线）。

**`PreviousE2Row`**（`Common/PreviousE2Row.cs:8`-`20`）：与 `E2PortRow` 同列但无 `No`。

**`CddE2CodeGenBytes`**（`Abstractions/ICddE2CodeGeneratorService.cs:36`-`58`）：`Success`、`ErrorMessage`、`Content(byte[])`、`TotalRows`、`BaseTypeCount`、`StructTypeCount`、`PlaceholderCount`。

---

## 5. 文件交互格式

### 5.1 输入 1：SignalList Excel（`Model_SignalList*.xlsx`）

固定 17 列布局，列头在第 1 行（可在前 20 行内自动搜索），解析 12 列（`EPRMSignalParserService.cs:34`-`60`）：

| Col | 表头原文 | 是否解析 | 落到 |
|---|---|---|---|
| 1 | No. | ❌ | — |
| 2 | INPUT 输入信号 | ✅ | `InterfaceName`（Input） |
| 3 | 输入模块 | ❌ | — |
| 4 | 数据类型 | ✅ | `DataType`（Input） |
| 5 | 输入说明 | ✅ | `Description` |
| 6 | 输入详细说明 | ✅ | `DetailDescription` |
| 7 | Input Remark | ✅ | 类别判定 + 删除线判定 |
| 8 | 对应信号应用场景 | ❌ | — |
| 9 | 特殊接口（CAN/E2）信号处理方式 | ✅ | `SpecialProcessing`（Input） |
| 10 | OUTPUT 输出信号 | ✅ | `InterfaceName`（Output） |
| 11 | 输出模块 | ❌ | — |
| 12 | ENUM/STRUCT | ✅ | `DataType`（Output） |
| 13 | 输出说明 | ✅ | `Description` |
| 14 | 输出详细说明 | ✅ | `DetailDescription` |
| 15 | Output Remark | ✅ | 类别判定 + 删除线判定 |
| 16 | 对应信号应用场景 | ❌ | — |
| 17 | 特殊接口（CAN/E2）信号处理方式 | ✅ | `SpecialProcessing`（Output） |

- 列名匹配为**白名单精确匹配（忽略大小写）**，含大量别名变体（`EPRMSignalParserService.cs:95`-`192`）；
- 遍历工作簿**全部 Sheet**（`249`）；空 Sheet、无列头 Sheet、缺信号列或缺 Remark 列的 Sheet 均跳过并记 Warn（`392`、`408`、`438`、`445`）；
- Remark 支持 `=CDD_E2...` 公式写法与 `CDDE2` 无下划线写法（`833`-`842`）；
- Remark 单元格字体删除线 → 该信号视为废弃并丢弃（`493`、`536`）。

### 5.2 输入 2：上次导出表（上一轮生成的 `CDD_E2_Generated.xlsx`）

读取 `EPRM` Sheet，按列名别名匹配 10 列：`SWC_E2_PORT_DATA_TYPE`、`SWC_E2_VALUE_MEMBER`、`SWC_E2_VALUE_MEMBER_DATA_TYPE`、`BLOCK`、`NV_DATA_TYPE_CALSS`、`SWC_E2_WRITE_PORT`、`SWC_E2_READ_PORT`、`NV_DATA_PORT`、`SWC_E2_INIT_VALUE`、`Remark`（别名 `接口初始值备注`）（`E2PreviousExportReader.cs:54`-`63`）。
缺 `SWC_E2_WRITE_PORT` 列 → 记 Warn 并返回空列表（等同于“无排序基准”）（`65`-`69`）。

### 5.3 输入 3：`Rte_Type.h`

由 `IRteTypeParserService` 解析为 `Dictionary<string, RteStructInfo>`，键为数据类型名；命中后按 `RteStructCategory.BaseType/StructType` 填充导出列（`E2PortRowBuilder.cs:122`-`148`）。未提供或未命中时上述列留空。

结构体分类规则（`RteTypeParserService.cs:196`-`241`）：必须含 `UInt8 Cnt`；去掉 `Cnt` 后数据字段数为 1 且字段类型能沿 typedef 链解析到基础类型 → `BaseType`；字段数 ≥ 2，或字段类型无法解析（元素仍为结构体）→ `StructType`；无 `Cnt` → `None`（派生列留空）。

数组形式 typedef **不登记**（`RteTypeParserService.cs:161`-`183`）：`typedef UInt8 rt_Array_UInt8_10[10];` 无法解析为标量基础类型，因此 `Cnt + rt_Array_UInt8_10 MovHistSrcArray` 这类结构体判定为 `StructType`；但单数据成员结构体仍按头文件填写 `SWC_E2_VALUE_MEMBER` / `SWC_E2_VALUE_MEMBER_DATA_TYPE`（`MovHistSrcArray` / `rt_Array_UInt8_10`），存储相关列保持 `BLOCK="None"`、`NV_DATA_TYPE_CALSS="StructType"`、`NV_DATA_PORT="NV_SWC_{GroupName}"`、初值 `0`（`E2PortRowBuilder.cs:121`-`132`）。原因：数组/结构体成员不能作为 `NVM_Block1` 的标量字段，必须走整结构体 NVM 存储；而成员名/类型仅作说明用途（C 代码生成不读取 StructType 行的 C/D 列）。

查表所用的数据类型取值优先级为「组内输出信号的 `ENUM/STRUCT`（第 12 列）→ 输入信号的 `数据类型`（第 4 列）」，取**首个非空白**值（`E2PortRowBuilder.cs:89`-`93`）。注意：不能用 `??` 回退——`SignalRecord.DataType` 空值是 `""` 而非 `null`，否则输出列留空时会跳过查表，`SWC_E2_VALUE_MEMBER_DATA_TYPE` 等派生列将落空并回退为上次导出的旧值。

### 5.4 输入 4：`CDD_E2_Generated.xlsx`（代码生成输入）

按 1-based 列号硬编码读取 `EPRM` Sheet（找不到该 Sheet 时回退第 1 个 Sheet），从第 2 行开始：B=`StructName`、C=`ValueMember`、D=`ValueMemberDt`、F=`NvClass`、G=`WritePort`、H=`ReadPort`、I=`NvDataPort`（`CddE2CodeGeneratorService.cs:111`-`127`）。
规则：`WritePort` 为空的行跳过（`129`）；G 列字体删除线 → `IsPlaceholder=true`（`133`）；仅 `NvClass=="BaseType"` 或 `"StructType"` 的行有效（`348`-`350`）。

### 5.5 输出 1：`CDD_E2_yyyyMMddHHmmss.xlsx`

| Sheet | 数据源 | 列（顺序即导出顺序） | 位置 |
|---|---|---|---|
| `EPRM` | `E2PipelineResult.E2PortRows` | No(6) / SWC_E2_PORT_DATA_TYPE(35) / SWC_E2_VALUE_MEMBER(30) / SWC_E2_VALUE_MEMBER_DATA_TYPE(45) / BLOCK(20) / NV_DATA_TYPE_CALSS(25) / SWC_E2_WRITE_PORT(45) / SWC_E2_READ_PORT(45) / NV_DATA_PORT(25) / SWC_E2_INIT_VALUE(25) / Remark(30)；占位行整行删除线 | VM `648`-`684` |

工作簿只有该一个 Sheet，不再追加 CFG / CDD_IO_INPUT / CDD_IO_OUTPUT / CDD_BSW。

行序规则：上次导出表存在时，先按上次每行顺序输出（当前仍存在 → 正常行；当前已删除 → 占位行并计入 `PlaceholderCount`），随后追加新增组（组名字母序），最后统一重编号 `No=1..n`（`E2PortRowBuilder.cs:58`-`93`）。

已有组刷新规则（`BuildRefreshedRow`，`E2PortRowBuilder.cs:152`-`179`）：

- 端口名、数据类型、Remark 以**最新输入**为准，输入为空时才回退上次导出值；
- Rte 查表命中时，`SWC_E2_VALUE_MEMBER` / `SWC_E2_VALUE_MEMBER_DATA_TYPE` / `BLOCK` / `NV_DATA_TYPE_CALSS` / `NV_DATA_PORT` / `SWC_E2_INIT_VALUE` **一律取头文件派生值**，不再沿用上次导出；
- 仅当 `SWC_E2_PORT_DATA_TYPE` 为空或 Rte 未提供/未命中（派生列为空），且类型名未变化时，才逐列沿用上次导出值；
- `SWC_E2_PORT_DATA_TYPE` 变化（`typeChanged`）时不再沿用旧派生列——旧 `VALUE_MEMBER` 对应的是旧类型。

### 5.6 输出 2：`CDD_E2_yyyyMMddHHmmss.c`

- 编码：**UTF-8 无 BOM**（`CddE2CodeGeneratorService.cs:329`）；
- 四段结构：`Struct Defined` → `Function Declaration` → `ReadNvm` → `Call Function`（`193`、`215`、`301`、`305`）；
- 顶部 `#include "Rte_CDD_E2.h"` / `"system.h"` + `#define CDD_E2_START_SEC_CODE`，底部 `#define CDD_E2_STOP_SEC_CODE`（`185`-`190`、`325`-`326`）；
- 换行为 CRLF，结构体字段与函数调用之间使用**裸 `\r`** 分隔（字节级对齐原始文件，`182`、`199`、`316`）；
- `NVM_Block1` 结构体仅含 `BaseType` 行；`Block1_U` 联合体 `UINT8 buff[128]`；初值列表按 BaseType 行数补 `0`（`195`-`209`）；
- 占位行：`ReadNvm` 3 行、整个 `CDD_E2_Write_*` 函数、`CDD_E2_Step` 内调用语句均以 `//` 前缀屏蔽（`227`、`313`-`314`）；
- 函数名/字段名由 `WritePort` 提取的 `GroupName` 决定（`136`、`155`-`169`）。

### 5.7 编码、上限与校验汇总

| 项 | 规则 | 位置 |
|---|---|---|
| 文本编码 | 生成 `.c` 为 UTF-8 无 BOM | `CddE2CodeGeneratorService.cs:329` |
| Excel 大小上限 | 10 MB，超限抛 `InvalidOperationException`（消息含 MB 数与上限） | `ExcelFileGuard.cs:15`、`35`-`40` |
| 文件存在性 | 解析前 `File.Exists`（VM）+ 服务内 `FileNotFoundException` | VM `792`；`EPRMSignalParserService.cs:233`；`ExcelFileGuard.cs:33` |
| 扩展名过滤 | 拖拽层 `.xlsx`（三个 Excel 区）与 `.h`；VM 内再次按后缀筛选 | `xaml:126`、`165`、`204`、`254`；VM `275`、`304`、`333`、`365` |
| 输出目录 | `GenerateAsync` 写文件前自动建目录；`SaveCCodeCommand` 走 `SaveFileDialog`（目录必然存在） | `CddE2CodeGeneratorService.cs:52`-`54`；VM `446`-`462` |
| 解析结果时效 | 解析成功时记录 `Rte_Type.h` 的 `LastWriteTimeUtc`；导出前比对，文件更新则拒绝导出并提示重新解析（`RteTypeFilePath` 变更时清空该时间戳） | VM `43`-`44`、`101`、`541`-`544`、`623`-`633` |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-01 | 新建 VM（UI 线程），`FilePath` 为空 | 读 `DropHintText`、`IsFilterEprmSignalsEnabled`、`IsExportEnabled` | 提示 `"Select The Model SignalList Excel File"`；两个使能均为 `false`；`StatusText == "Please select excel files for parsing"`（VM `30`、`130`） |
| AC-02 | 同上 | `DropFilesCommand.Execute(new[]{"a.txt","b.xlsx"})` | `FilePath == "b.xlsx"`（只取首个 Excel 后缀项，VM `275`-`282`） |
| AC-03 | 同上 | `DropFilesCommand.Execute(new[]{"a.txt"})` 或 `Execute(null)` | `FilePath` 不变，无异常（VM `273`、`279`） |
| AC-04 | `FilePath` 指向存在文件 | 读 `IsFilterEprmSignalsEnabled` | `true`（VM `191`） |
| AC-05 | mock 管道返回 1 条记录 | UI 线程调用 `OnFilterEprmSignalsAsyncCore` 并等待 | `SignalRecords.Count==1`；`IsExportEnabled==true`；`StatusText` 含 `"Parse complete"`；`IsBusy==false`（既有测试 `EprmSignalMappingViewModelTests.cs:144`-`173`） |
| AC-06 | 解析已成功 | 将 `FilePath` 改为另一存在文件 | `IsExportEnabled==false`（管道结果失效，测试 `:170`-`172`） |
| AC-07 | AC-06 之后 | 再次解析 | `IsExportEnabled==true`，集合含新结果（测试 `:204`-`207`） |
| AC-08 | 解析已成功 | 修改 `ExportedFilePath` 或 `RteTypeFilePath` | `IsExportEnabled==false`（VM `81`、`100`） |
| AC-09 | 管道 mock 返回 1 paired + 1 cfg(CddE2) + 1 io | 解析完成后读 `RecordCountText` | 含 `"1 paired"`、`"1 cfg"`、`"1 io"`（测试 `:239`-`271`） |
| AC-10 | 两个解析先后启动（门闩挂起），先放行旧解析 | 观察集合与状态 | 旧结果被丢弃（集合为空）；`StatusText != "Parse cancelled"`；`IsBusy` 仍为 `true`（测试 `:60`-`98`） |
| AC-11 | 承接 AC-10，放行新解析 | 观察集合与状态 | 集合含新结果、不含旧结果；`StatusText` 含 `"Parse complete"`；`IsBusy==false`（测试 `:100`-`111`） |
| AC-12 | 解析进行中 | 调用 `Destroy()` 后放行管道 | 不抛异常，`Task` 正常结束（测试 `:114`-`137`） |
| AC-13 | 解析进行中 | 调用 `OnNavigatedFrom(null)` | `_parseCts` 被 Cancel；管道收到取消 → `StatusText == "Parse cancelled"`（VM `815`、`571`） |
| AC-14 | 管道 mock 返回 `PrevExportRows` 非空且 `MatchedGroupCount>0` | 解析 | `StatusText` 含 `"existing"`、`"new"`、`"placeholder(s) retained"`（VM `551`-`552`） |
| AC-15 | 管道 mock 返回 `MatchedGroupCount==0`、无 `PrevExportRows` | 解析 | `StatusText` 含 `"no signal matching group generated"`（VM `560`） |
| AC-16 | `SignalRecords` 为空 | `ExportCommand.Execute()` | 不弹保存对话框、无异常，仅 Warn 日志（VM `612`-`616`） |
| AC-17 | 解析成功后把 `FilePath` 改掉（结果失效），集合仍有数据 | 执行导出并在对话框中确认 | `StatusText == "Export aborted: input changed, please re-parse"`，不调用 `IExcelService`（VM `639`-`645`） |
| AC-18 | 解析成功 | 导出并确认路径 | `ExportListToExcelAsync` 被调用 1 次（Sheet `EPRM`），`AppendListToExcelAsync` 不再被调用，工作簿只有 1 个 Sheet（VM `684`） |
| AC-19 | 记录中含未配对的 CddE2 信号 | 导出 | 该信号不进入 `EPRM`（EPRM 只含已配对组与占位行），工作簿仍只有 `EPRM` 一个 Sheet |
| AC-20 | `E2PortRows` 中含 `IsPlaceholder=true` 行 | 导出 | 该行应用删除线（列映射 `IsStrikethroughRow`，VM `650`） |
| AC-21 | `CddE2ExcelPath` 为空 | `GenerateCCodeCommand.CanExecute()` | `false`（VM `178`、`231`） |
| AC-22 | `CddE2ExcelPath` 指向不存在文件 | 执行生成 | `GenerateStatusText == "Excel file does not exist"`，不调用生成服务（VM `396`-`401`） |
| AC-23 | mock `GenerateBytesAsync` 返回 `Success=true, Content=2 bytes` | 执行生成 | `GenerateStatusText` 含 `"Generate complete"` 与 `bytes`；`SaveCCodeCommand.CanExecute()==true`（既有测试 `:214`-`237`） |
| AC-24 | mock 返回 `Success=false, ErrorMessage="X"` | 执行生成 | `GenerateStatusText` 含 `"Generate failed: X"`；`IsSaveCCodeEnabled==false`（VM `417`-`423`） |
| AC-25 | 生成成功后 | 修改 `CddE2ExcelPath` | `_generatedCCodeBytes` 清空 → `SaveCCodeCommand.CanExecute()==false`（VM `153`-`160`） |
| AC-26 | 未生成代码 | `SaveCCodeCommand.Execute()`（绕过谓词） | 直接返回，无文件写入、无异常（VM `440`-`444`） |
| AC-27 | `IsBusy=true` | 读四个使能属性 | 全为 `false`（VM `107`-`120`、`178`、`181`、`191`、`192`） |
| AC-28 | 任一构造参数传 `null` | `new EprmSignalMappingViewModel(...)` | 抛 `ArgumentNullException`，`ParamName` 对应参数名（VM `215`-`218`） |
| AC-29 | 解析成功且存在 paired 与非 paired 记录 | 检查 `SignalRecordsView` | 仅保留 `IsPaired==true`，按 `GroupName` 分组、`SignalType` 升序（VM `241`-`245`） |
| AC-30 | 页面导航离开后再进入 | 观察实例 | `KeepAlive==false`，新实例状态为初始值（VM `809`） |
| AC-31 | 解析成功后修改 `Rte_Type.h`（`LastWriteTimeUtc` 更新），不重新解析 | 执行导出 | `StatusText == "Export aborted: Rte_Type.h changed since last parse, please re-parse"`，不弹出保存对话框、不调用 `IExcelService`（VM `623`-`633`） |
| AC-32 | 组内输出 `ENUM/STRUCT` 为空、输入 `数据类型` = 头文件中的结构体名，且 `Rte_Type.h` 已提供 | 解析并导出 | 该组 `SWC_E2_PORT_DATA_TYPE` = 输入类型名，`SWC_E2_VALUE_MEMBER_DATA_TYPE` = 头文件声明的成员类型（如 `LEARNSTS_E`），不沿用上次导出旧值（`E2PortRowBuilder.cs:89`-`93`、`152`-`179`） |
| AC-33 | `Rte_Type.h` 含 `typedef UInt8 rt_Array_UInt8_10[10];` 与 `{ rt_Array_UInt8_10 MovHistSrcArray; UInt8 Cnt; } SRLU_MOVHISTSRC_STRUCT;` | 解析并导出 | 该组判为 `StructType`：`SWC_E2_VALUE_MEMBER="MovHistSrcArray"`、`SWC_E2_VALUE_MEMBER_DATA_TYPE="rt_Array_UInt8_10"`、`BLOCK="None"`、`NV_DATA_TYPE_CALSS="StructType"`、`NV_DATA_PORT="NV_SWC_{GroupName}"`（`RteTypeParserService.cs:161`-`183`、`E2PortRowBuilder.cs:121`-`132`） |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-01 | 输入表超过 10 MB | 生成 >10 MB 的 xlsx 交给真实 `EPRMSignalParserService` | 抛 `InvalidOperationException`；VM 捕获 → `StatusText` 以 `"Parse failed: "` 开头且含 `"超过上限"`；`SignalRecords` 被清空（`ExcelFileGuard.cs:35`；VM `579`-`582`） |
| EX-02 | 代码生成输入超过 10 MB | 真实生成服务 | `CddE2CodeGenBytes.Success=false`，`ErrorMessage` 含大小信息 → `GenerateStatusText` 以 `"Generate failed: "` 开头（`CddE2CodeGeneratorService.cs:84`-`89`） |
| EX-03 | 解析中换文件 | 管道门闩挂起时修改 `FilePath` 再放行 | `StatusText == "Parse discarded: Input file changed during processing, please re-parse"`，`_pipelineResult=null`（VM `520`-`526`） |
| EX-04 | 解析中换上次导出表 | 同上，改 `ExportedFilePath` | `"Parse discarded: Previous export file changed during processing, please re-parse"`（VM `527`-`533`） |
| EX-05 | 解析中换 `Rte_Type.h` | 同上，改 `RteTypeFilePath` | `"Parse discarded: Rte_Type.h changed during processing, please re-parse"`（VM `534`-`540`） |
| EX-06 | 快速重触发解析 | 连续两次 `OnFilterEprmSignalsAsyncCore` | 旧代静默退出（不写状态、不清集合、不复位 `IsBusy`），仅新代生效（VM `516`、`568`、`577`、`589`） |
| EX-07 | 导出结果失效 | 解析成功后改任一路径再导出 | 拒绝导出并提示重新解析（AC-17） |
| EX-08 | 上次导出表缺 `SWC_E2_WRITE_PORT` 列 | 构造缺列 xlsx | `E2PreviousExportReader` 返回空表并记 Warn；解析仍成功，排序退化为组名字母序（`E2PreviousExportReader.cs:65`-`69`；`E2SignalSorter.cs:51`） |
| EX-09 | 输入表所有 Remark 无 CDD 关键字 | 构造无标记 xlsx | 解析成功但记录为 0；`StatusText` 含 `"no signal matching group"`；服务侧写出诊断 Warn（`EPRMSignalParserService.cs:566`-`570`） |
| EX-10 | Sheet 缺 Remark 列 | 构造缺列 Sheet | 该 Sheet 跳过并 Warn，不影响其他 Sheet（`EPRMSignalParserService.cs:443`-`448`） |
| EX-11 | 导出目标文件被 Excel 占用 | 打开目标文件后导出 | 捕获 `IOException` → `StatusText` 以 `"Export failed: "` 开头，`IsBusy` 复位（VM `773`-`781`） |
| EX-12 | 保存 `.c` 目标目录不可写 | 选择只读目录 | `GenerateStatusText` 以 `"Save failed: "` 开头（VM `466`-`470`） |
| EX-13 | 生成服务写文件时目录缺失 | 调用 `GenerateAsync` 指定不存在的目录 | 目录被自动创建，写入成功（`CddE2CodeGeneratorService.cs:52`-`56`） |
| EX-14 | 用户取消保存/导出对话框 | 对话框返回 false | 仅 Info 日志，状态文本不变，`IsBusy` 不置位（VM `454`-`458`、`626`-`630`） |
| EX-15 | 拖拽多个 `.h` 文件到 Rte_Type 区 | 传入多个路径 | 只取第一个 `.h`（VM `333`-`339`） |
| EX-16 | 占位行与新增组同时存在 | 上次导出表 3 行、当前删 1 组增 1 组 | EPRM 行序为“上次 3 行（其中 1 行删除线占位）+ 新增 1 行”，`No` 重编号 1..4（`E2PortRowBuilder.cs:58`-`93`） |
| EX-17 | 同组信号数据类型不一致 | 同组 Input/Output 类型不同 | `IsPaired=true` 但 `DataTypeConsistent=No`（`EPRMSignalParserService.cs:330`-`340`） |
| EX-18 | 同组 CDD_E2 记录数 ≠ 2 | 单侧信号 | `IsPaired=false`，不生成 EPRM 行（`EPRMSignalParserService.cs:320`-`327`） |

### 6.3 可测性说明

| 项 | 说明 |
|---|---|
| Mock 点 | 四个构造参数全部为接口：`IE2SignalPipelineService`（`MockBehavior.Strict` 可用）、`IExcelService`、`ICddE2CodeGeneratorService`、`ILogService`（`EprmSignalMappingViewModelTests.cs:28`-`31`） |
| UI 线程 | 必须在 `[Collection("WpfDispatcher")]` + `DispatcherHelper.InvokeAsync` 中创建 VM 与启动解析，因 `CollectionViewSource.GetDefaultView` 具线程亲和性（测试 `:25`、`:71`-`87`） |
| 私有方法入口 | 用反射调用 `OnFilterEprmSignalsAsyncCore`（返回 `Task`，可等待）与 `OnGenerateCCodeAsync`（`async void` 包装器），避免依赖文件对话框（测试 `:52`-`58`、`:231`-`233`） |
| 竞态构造 | 用 `TaskCompletionSource<E2PipelineResult>(RunContinuationsAsynchronously)` 作门闩精确控制解析完成时机（测试 `:64`-`69`） |
| 不可直接自动化的部分 | `OnSelectFile` / `OnSelectExportedFile` / `OnSelectRteTypeFile` / `OnSelectCddE2Excel` / `OnSaveCCode` / `OnExportAsyncCore` 内含 `OpenFileDialog`/`SaveFileDialog`（VM `258`、`446`、`618`），需 UI 自动化或抽出对话框接口后才能纯单测；当前可测到“对话框前的守卫分支”（空集合、空路径、结果失效） |
| 既有测试基线 | `Allinone.Tests/ViewModels/EprmSignalMappingViewModelTests.cs`（5 个用例：竞态丢弃、Destroy 取消、失效/恢复导出、保存命令使能、批量填充计数）；服务侧另有 `EPRMSignalParserServiceTests`、`E2SignalSorterTests`、`ClosedXmlExcelServiceTests`、`ExcelFileGuardTests`、`RteTypeParserServiceTests` |
| 断言盲区提示 | `SignalRecordsView`、`RecordCountText`、`GroupHeaderTemplate` 未被 XAML 消费，UI 层不可断言解析明细；如需 UI 级验收需先补充列表控件绑定 |
