# Excel2NvmSignalViewModel 架构分析

> 生成日期：2026-08-02
> 最近更新：2026-08-06（新增"上次导出表加载 + 已删除信号占位保留"功能）
> 分析对象：`ToolKitHMI/ViewModels/Excel2NvmSignalViewModel.cs`
> 配套视图：`ToolKitHMI/Views/Excel2NvmSignalView.xaml`
> 依赖服务：`IEPRMSignalParserService`、`IExcelService`、`ILogService`

---

## 更新记录

| 日期 | 变更摘要 |
|------|---------|
| 2026-08-02 | 初版：文件选择/拖放、Excel 解析、按 GroupName 聚合导出、状态反馈 |
| 2026-08-06 | 新增右栏"上次导出表"拖拽区（`ExportedFilePath`）；解析后按上次顺序重排（`ReorderRecords`）；导出时合并上次导出表，已删除信号保留为占位行（`BuildE2PortRowsWithPlaceholders`），新增组追加末尾；StatusText 反馈已有/新增/占位计数；导出行模型改 `internal` + `InternalsVisibleTo` 支持单测 |

---

## 一、功能总览

`Excel2NvmSignalViewModel` 是 EPRM 信号 Excel 解析工具页的 ViewModel，负责将特定格式的 EPRM 信号定义表解析为 `SignalRecord` 列表，并按 `GroupName` 聚合导出为符合 E2 端口配置规范的 Excel 文件。该 ViewModel 仅依赖业务服务接口，不直接持有 ClosedXML 等底层 Excel 库，遵循 MVVM 分层与 DI 解耦原则。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **文件选择** | OpenFileDialog 选择 .xlsx/.xls 输入表 | `FilePath`、`SelectFileCommand` |
| **拖放接收** | 拖拽输入表到左栏 DropZone 并按扩展名过滤 | `DropFilesCommand`、`DropHintText` |
| **上次导出表加载** | 拖拽/选择上次导出表到右栏，作为排序基准与占位保留数据源 | `ExportedFilePath`、`SelectExportedFileCommand`、`DropExportedFilesCommand`、`ExportedDropHintText` |
| **Excel 解析** | 调用解析服务提取 INPUT/OUTPUT 信号，按上次顺序重排 | `ParseCommand`、`IsParseEnabled`、`IsBusy` |
| **结果展示** | 分组、排序、DataGrid 展示信号记录 | `SignalRecords`、`SignalRecordsView`、`RecordCountText` |
| **Excel 导出** | 合并上次导出表生成 E2PortRow（占位保留 + 新增追加）后导出 | `ExportCommand`、`IsExportEnabled` |
| **状态反馈** | 进度文本 + Busy 状态控制按钮可用性 | `StatusText`、`IsBusy` |

### 1.2 依赖注入关系

```
Excel2NvmSignalViewModel
├── IEPRMSignalParserService  ← EPRM 信号解析（业务服务，复用 IExcelService + ClosedXML 样式读取）
│   └── ParseEprmSignalsAsync(filePath) → List<SignalRecord>
├── IExcelService             ← 通用 Excel 读写服务（基于 ClosedXML，屏蔽底层类型）
│   └── ExportListToExcelAsync<T>(data, path, columns, sheetName)
└── ILogService               ← 日志服务（Debug/Info/Warn 受条件编译控制）
```

---

## 二、生命周期与资源管理

### 2.1 持久化策略
- KeepAlive: `false`
- 生命周期: 导航期间
- 清理机制: `OnNavigatedFrom`（仅记录日志）+ `Destroy`（注销 `CollectionChanged` 订阅）

依据 AGENTS.md §2.5 持久化判定规则，本页属于"数据采集/工具页"，无需常驻，导航离开后由 Region 自动回收 ViewModel 实例。

### 2.2 资源释放

`Destroy()` 仅做轻量清理，因本 ViewModel 不持有 CTS、Timer、硬件句柄等非托管资源：

```
Destroy()
└── SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged  // 解除事件订阅
```

**符合 AGENTS.md §4.2 规则**：构造函数中注册的 `CollectionChanged` 订阅在 `Destroy` 中有对应的注销，无内存泄漏风险。`SignalRecords` / `SignalRecordsView` 为 UI 绑定集合，随 ViewModel 被 GC 回收。

---

## 三、核心命令与属性

### 3.1 命令列表

| 命令 | 功能 | CanExecute 条件 |
|------|------|----------------|
| `SelectFileCommand` | 弹出 OpenFileDialog 选择输入表 Excel | 始终可执行（无 CanExecute 约束） |
| `DropFilesCommand<string[]>` | 接收左栏拖放文件数组，筛选首个 .xlsx/.xls | 始终可执行（由 Behavior 决定是否触发） |
| `SelectExportedFileCommand` | 弹出 OpenFileDialog 选择上次导出表 Excel | 始终可执行 |
| `DropExportedFilesCommand<string[]>` | 接收右栏拖放的上次导出表，筛选首个 .xlsx/.xls | 始终可执行 |
| `ParseCommand` | 异步解析输入表，并按上次导出表顺序重排 | `IsParseEnabled = !IsBusy && FilePath 非空` |
| `ExportCommand` | 异步合并上次导出表后导出 E2 配置 Excel | `IsExportEnabled = !IsBusy && SignalRecords.Count > 0` |

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `FilePath` | `string` | 当前待解析输入表 Excel 绝对路径，变更时联动刷新 `IsParseEnabled`、`DropHintText` |
| `ExportedFilePath` | `string` | 上次导出表 Excel 路径，作为排序基准与占位保留数据源；变更时刷新 `ExportedDropHintText` |
| `IsBusy` | `bool` | 解析/导出进行中标志，联动 `IsParseEnabled`、`IsExportEnabled` 防止重入 |
| `StatusText` | `string` | 状态栏文本，反映解析/导出进度与结果（含已有/新增/占位计数） |
| `DropHintText` | `string` | 左栏拖放区提示文本（无文件时 "Select Excel File"，有文件时显示文件名） |
| `ExportedDropHintText` | `string` | 右栏拖放区提示文本（无文件时 "Drop previous export Excel"，有文件时显示文件名） |
| `RecordCountText` | `string` | 记录计数文本（"{Count} records"），随集合变更刷新 |
| `SignalRecords` | `ObservableCollection<SignalRecord>` | 解析结果源集合（已按上次顺序重排） |
| `SignalRecordsView` | `ICollectionView` | 默认视图，按 `GroupName` 分组 + 按 `SignalType` 排序（组顺序由插入顺序决定） |
| `IsParseEnabled` | `bool` | 解析按钮可用性计算属性 |
| `IsExportEnabled` | `bool` | 导出按钮可用性计算属性 |

---

## 四、工作流详解

### 4.1 文件选择流程

View 的拖拽区为双栏 Grid：左栏（蓝）绑定输入表，右栏（绿）绑定上次导出表，二者均支持"点击打开"和"拖放"两种交互。

```
用户操作（左栏：输入表 / 右栏：上次导出表）
    │
    ├── 点击 DropZone ──→ SelectFileCommand / SelectExportedFileCommand
    │       └── OpenFileDialog.ShowDialog()
    │           └── 确认 → FilePath / ExportedFilePath = 选定文件名
    │
    └── 拖放文件到 DropZone ──→ DropFilesCommand / DropExportedFilesCommand<string[]>
            └── OnDropFiles / OnDropExportedFiles(files)
                ├── 空数组直接 return
                └── 首个 .xlsx/.xls 匹配项 → FilePath / ExportedFilePath = excelFile
```

**设计亮点**：View 侧通过 `DropZoneFileDropBehavior`（AllowedExtensions=".xlsx;.xls"）在 Behavior 层完成扩展名过滤与 `CanExecute` 判断，ViewModel 只接收已过滤的 `string[]`；点击入口由 `MouseLeftButtonDownCommandBehavior` 把 `MouseLeftButtonDown` 转为命令调用，使整个 DropZone 同时支持"点击打开"和"拖放"两种交互，且 UI 元素 `IsHitTestVisible=False` 让命中测试穿透到外层 Border。两个 DropZone 各自独立绑定，互不干扰。

### 4.2 Excel 解析流程

```
用户点击 "Parse Excel"
    │
    ▼
OnParseAsync()  (async void 包装器，try/catch 兜底未捕获异常)
    │
    ▼
OnParseAsyncCore()
    │
    ├── ValidateFilePath()
    │   ├── FilePath 为空 → 状态提示 + 返回
    │   └── File.Exists 为 false → 状态提示 + 返回
    │
    ├── IsBusy = true / StatusText = "Parsing Excel data..."
    │   └── 联动：IsParseEnabled=false, IsExportEnabled=false
    │
    ├── await _parserService.ParseEprmSignalsAsync(FilePath)
    │   └── 服务内部：遍历 Sheet → 白名单识别列头 → 过滤 CDD_E2 + 非删除线
    │                → ExtractGroupName 分组 → CheckDataTypeConsistency 校验 → 过滤展示
    │
    ├── 若指定上次导出表（ExportedFilePath 非空且存在）
    │   └── _prevExportRows = await SafeReadPreviousExportRowsAsync(ExportedFilePath)
    │       └── 读取 EPRM sheet 全行（11 列，列名容错 + Remark 别名"接口初始值备注"）
    │           prevWritePorts = _prevExportRows.Select(r => r.SwcE2WritePort)
    │
    ├── records = ReorderRecords(records, prevWritePorts)
    │   └── 按"上次导出表顺序"重排：已有组按原序，新增同组信号追加到最后；未指定时按 GroupName 字母序
    │
    ├── SignalRecords.Clear()
    ├── foreach record → SignalRecords.Add(record)   // 触发 CollectionChanged
    │       └── OnSignalRecordsCollectionChanged → 刷新 IsExportEnabled / RecordCountText
    │
    ├── 比对上次导出表统计：existingCount / newCount / placeholderCount
    │
    ├── 成功 → StatusText =
    │   有上次导出表: "Parse complete, {N} group(s): {E} existing + {M} new, {P} placeholder(s) retained ({records} records, {cfg} cfg)"
    │   无上次导出表: "Parse complete, {N} signal matching group(s) generated ({records} records, {cfg} cfg)"
    │
    └── finally: IsBusy = false
```

**设计亮点**：
- **async void 包装器模式**：`OnParseAsync` 用 try/catch 包裹 `OnParseAsyncCore`，确保 `Task` 内未捕获异常不会导致进程崩溃（符合 AGENTS.md §5 异常隔离理念）
- **IsBusy 重入保护**：解析期间通过 `IsParseEnabled` / `IsExportEnabled` 联动禁用按钮，避免并发触发
- **CollectionChanged 联动**：集合增删自动触发 `IsExportEnabled` 和 `RecordCountText` 通知，无需在每处手动 `RaisePropertyChanged`
- **上次导出表仅作排序基准**：解析数量始终等于输入表配对组数，不因加载上次导出表而增减；上次导出表读取失败时降级为字母序、无占位

### 4.3 Excel 导出流程

```
用户点击 "Export Excel"
    │
    ▼
OnExportAsync()  (async void 包装器)
    │
    ▼
OnExportAsyncCore()
    │
    ├── SignalRecords.Count == 0 → Warn 日志 + 返回
    │
    ├── SaveFileDialog
    │   ├── 默认文件名: CDD_E2_Cfg_{yyyyMMddHHmmss}.xlsx
    │   └── 用户取消 → Info 日志 + 返回
    │
    ├── IsBusy = true / StatusText = "Exporting Excel file..."
    │
    ├── rows = BuildE2PortRowsWithPlaceholders(records, _prevExportRows, out placeholderCount, out newCount)
    │   │   // 核心合并逻辑（详见 §4.5 占位保留机制）
    │   │
    │   ├── 第一阶段：遍历上次导出表（按行序）
    │   │   ├── WRITE_PORT 在当前输入中存在 → BuildE2PortRowFromGroup（当前数据刷新，保持原位）
    │   │   └── WRITE_PORT 不在当前输入中     → BuildPlaceholderRow（原样保留上次行作为占位，保持原位）
    │   │
    │   ├── 第二阶段：新增组（不在上次导出表中）按 GroupName 字母序追加到最后
    │   │
    │   └── 重新编号 No = 1..N
    │
    ├── cfgRows = 只读配置信号（!IsPaired）按 InterfaceName 去重 → CFG sheet
    │
    ├── 构造列映射 ExcelColumnMapping<E2PortRow>（11 列）
    │   └── No / SWC_E2_PORT_DATA_TYPE / SWC_E2_VALUE_MEMBER / ... / Remark
    │
    ├── await _excelService.ExportListToExcelAsync(rows, path, columns, "EPRM")
    │   └── 服务内部：列头加粗+蓝底白字 → 写入数据 → 设置列宽 → 冻结首行
    │
    ├── 成功 → StatusText =
    │   有上次导出表: "Export complete ({N} EPRM: {M} new + {P} placeholder, {cfg} cfg)"
    │   无上次导出表: "Export complete ({N} EPRM + {cfg} cfg)"
    │
    └── finally: IsBusy = false
```

**设计亮点**：
- **合并逻辑抽为纯静态方法**：`BuildE2PortRowsWithPlaceholders` 不持有状态，便于单测直接调用；`E2PortRow`/`PreviousE2Row` 设为 `internal` + `InternalsVisibleTo` 支持测试工程
- **占位行原样保留**：已删除信号的上次导出行数据（全部 10 个字段）原样复制为占位行，不修改任何字段，保证 E2 端口配置完整性；占位行随导出表跨代持久保留
- **已有组刷新而非保留旧值**：仍存在的信号用当前输入数据重新生成，避免使用过期数据
- **自定义列映射**：使用 `ExcelColumnMapping<T>` 声明列顺序与值提取委托，避免在 `E2PortRow` 上散落 `[DisplayName]` 特性，导出列布局与实体解耦
- **缺失字段就地标注**：`SwcE2ValueMember`、`Block`、`NvDataTypeClass`、`NvDataPort`、`SwcE2InitValue` 在 EPRM 源数据中无对应项，以注释明确标记并填空字符串；占位行则保留上次导出值

### 4.4 导航生命周期

```
导航进入
    └── OnNavigatedTo() → Info 日志记录

IsNavigationTarget() → true   // 允许复用现有实例匹配导航

KeepAlive = false              // 不持久化，离开 Region 即可被回收

导航离开
    └── OnNavigatedFrom() → Info 日志记录

对象销毁
    └── Destroy() → Warn 日志 + 注销 CollectionChanged 订阅
```

### 4.5 占位保留与排序机制

加载上次导出表后，导出行为从"仅按当前输入聚合"升级为"与上次导出表合并"，保证 E2 端口表跨代稳定。

```
                    上次导出表（按行序）              当前输入表（解析后配对组）
                          │                                    │
                          └──────────────┬─────────────────────┘
                                         ▼
                         BuildE2PortRowsWithPlaceholders
                                         │
            ┌────────────────────────────┼────────────────────────────┐
            ▼                            ▼                            ▼
     WRITE_PORT 在当前输入          WRITE_PORT 不在当前输入       当前组不在上次导出表
            │                            │                            │
     BuildE2PortRowFromGroup     BuildPlaceholderRow          BuildE2PortRowFromGroup
     （当前数据刷新，原位）        （上次行原样保留，原位）      （追加到末尾，GroupName 字母序）
            │                            │                            │
            └──────────────┬─────────────┴────────────────────────────┘
                           ▼
                    重新编号 No = 1..N
```

| 信号类别 | 判定条件 | 导出处理 | 位置 |
|---------|---------|---------|------|
| **已有组** | 上次有、当前输入也有 | 用当前输入数据刷新（`BuildE2PortRowFromGroup`） | 保持上次顺序位置 |
| **已删除组（占位）** | 上次有、当前输入没有 | 原样保留上次导出行（`BuildPlaceholderRow`，10 字段全保留） | 保持上次顺序位置 |
| **新增组** | 上次没有、当前输入有 | 用当前输入数据生成 | 追加到末尾，按 GroupName 字母序 |

**关键性质**：
- **占位行持久保留**：下次以本次导出表为"上次导出表"时，占位行仍匹配不到当前输入，继续作为占位存在，跨代不丢失。
- **信号回归自动恢复**：若被删除的信号重新出现在输入表中，其 WRITE_PORT 重新匹配当前输入 → 用当前数据刷新，自动从占位恢复为正常行。
- **身份键 = SWC_E2_WRITE_PORT**：以每组 Output 信号的 `InterfaceName` 作为匹配键（即导出表的 `SWC_E2_WRITE_PORT` 列）。
- **降级**：未提供上次导出表、或读取失败、或缺失 `SWC_E2_WRITE_PORT` 列时，退化为按 `SignalRecords` 顺序输出当前组（无占位、无重排）。

**预览与导出的差异**：DataGrid 预览仅显示当前输入的真实信号（已按上次顺序重排），**不显示占位行**；占位行仅在导出 Excel 时合并写入。StatusText 中的 `placeholder(s) retained` 计数用于提示占位行数量。

**测试覆盖**（`ToolKitHMI.Tests/Services/Excel2NvmSignalReorderTests.cs`）：
- `Reorder_NewSignalsAppendedAtEnd_InMockOrder`：验证新增组追加末尾、已有组保持上次顺序
- `Export_DeletedSignalsRetainedAsPlaceholders`：验证已删除信号作为占位行保留在原位、数据原样保留、新增组追加末尾

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| **解析/导出重入保护** | `IsBusy` 标志 + `IsParseEnabled`/`IsExportEnabled` 计算属性 | 异步操作期间禁用按钮，避免并发触发同一资源 |
| **async void 异常兜底** | `OnParseAsync` / `OnExportAsync` 外层 try/catch | 防止 `Task` 内未捕获异常导致进程崩溃 |
| **UI 线程封送** | `async/await` 默认捕获 `SynchronizationContext` | `ParseEprmSignalsAsync` 内部 `Task.Run` 完成后自动回到 UI 线程更新 `SignalRecords` |
| **集合变更通知** | `CollectionChanged` 事件订阅 | 触发 `IsExportEnabled` / `RecordCountText` 联动刷新 |
| **导出对话框交互** | `SaveFileDialog.ShowDialog()` 同步阻塞 UI | 仅在用户主动点击导出时触发，可接受；解析/导出 IO 通过 `await` 在线程池执行 |

**说明**：本 ViewModel 不涉及 CAN/UDS 等高频并发场景，无显式锁原语（`SemaphoreSlim`/`lock`），其并发安全性主要依赖 `IsBusy` 标志与 WPF UI 单线程模型。`async/await` 默认在 UI 线程上继续执行，对 `ObservableCollection` 的 `Add`/`Clear` 操作天然线程安全。

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `IEPRMSignalParserService` | 构造注入 + 方法调用 | `ParseEprmSignalsAsync(FilePath)` 触发解析，返回已过滤的 `List<SignalRecord>` |
| `IExcelService` | 构造注入 + 方法调用 | `ExportListToExcelAsync<E2PortRow>(rows, path, columns, sheetName)` 导出 E2 配置表 |
| `ILogService` | 构造注入 + 条件编译方法 | `LogDebug`/`LogInfo`/`LogWarn` 受 `ENABLE_LOG_EXCEL2NVMSIGNAL` 符号控制，`LogError` 始终生效 |
| `SignalRecord` | 数据模型 | `SignalType`/`InterfaceName`/`DataType`/`SpecialProcessing`/`DataTypeConsistent`/`GroupName` |
| `DropZoneFileDropBehavior` | View Behavior 绑定 | DropZone Border 绑定 `DropFilesCommand` + `AllowedExtensions=".xlsx;.xls"` |
| `MouseLeftButtonDownCommandBehavior` | View Behavior 绑定 | DropZone Border 绑定 `SelectFileCommand`，将鼠标按下转为命令 |
| `ICollectionView` | CollectionViewSource | 按 `GroupName` 分组、按 `GroupName`+`SignalType` 升序排序，供 DataGrid 直接绑定 |
| `INavigationAware` / `IDestructible` / `IRegionMemberLifetime` | Prism 生命周期接口 | 导航事件回调 + 资源清理兜底 + KeepAlive=false 持久化策略 |

### 6.1 View 绑定完整性

| XAML 绑定 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `ParseCommand` | `ParseCommand` | ✅ |
| `IsParseEnabled` | `IsParseEnabled` | ✅ |
| `ExportCommand` | `ExportCommand` | ✅ |
| `IsExportEnabled` | `IsExportEnabled` | ✅ |
| `StatusText` | `StatusText` | ✅ |
| `DropHintText`（左栏） | `DropHintText` | ✅ |
| `ExportedDropHintText`（右栏） | `ExportedDropHintText` | ✅ |
| `DropFilesCommand`（左栏 Behavior） | `DropFilesCommand` | ✅ |
| `SelectFileCommand`（左栏 Behavior） | `SelectFileCommand` | ✅ |
| `DropExportedFilesCommand`（右栏 Behavior） | `DropExportedFilesCommand` | ✅ |
| `SelectExportedFileCommand`（右栏 Behavior） | `SelectExportedFileCommand` | ✅ |
| `SignalRecordsView` | `SignalRecordsView` | ✅ |
| `RecordCountText` | `RecordCountText` | ✅ |
| DataGrid 列 `SignalType` | `SignalRecord.SignalType` | ✅ |
| DataGrid 列 `InterfaceName` | `SignalRecord.InterfaceName` | ✅ |
| DataGrid 列 `DataType` | `SignalRecord.DataType` | ✅ |
| DataGrid 列 `SpecialProcessing` | `SignalRecord.SpecialProcessing` | ✅ |
| DataGrid 列 `DataTypeConsistent` | `SignalRecord.DataTypeConsistent` | ✅ |

**结论**：XAML 中的所有属性绑定与命令绑定在 ViewModel 中均有完整实现，无缺失。左栏（输入表）与右栏（上次导出表）的 DropZone 绑定相互独立、一一对应。
