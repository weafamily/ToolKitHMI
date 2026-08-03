# Excel2NvmSignalViewModel 架构分析

> 生成日期：2026-08-02
> 分析对象：`ToolKitHMI/ViewModels/Excel2NvmSignalViewModel.cs`
> 配套视图：`ToolKitHMI/Views/Excel2NvmSignalView.xaml`
> 依赖服务：`IEPRMSignalParserService`、`IExcelService`、`ILogService`

---

## 一、功能总览

`Excel2NvmSignalViewModel` 是 EPRM 信号 Excel 解析工具页的 ViewModel，负责将特定格式的 EPRM 信号定义表解析为 `SignalRecord` 列表，并按 `GroupName` 聚合导出为符合 E2 端口配置规范的 Excel 文件。该 ViewModel 仅依赖业务服务接口，不直接持有 ClosedXML 等底层 Excel 库，遵循 MVVM 分层与 DI 解耦原则。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **文件选择** | OpenFileDialog 选择 .xlsx/.xls 文件 | `FilePath`、`SelectFileCommand` |
| **拖放接收** | 拖拽文件到 DropZone 并按扩展名过滤 | `DropFilesCommand`、`DropHintText` |
| **Excel 解析** | 调用解析服务提取 INPUT/OUTPUT 信号 | `ParseCommand`、`IsParseEnabled`、`IsBusy` |
| **结果展示** | 分组、排序、DataGrid 展示信号记录 | `SignalRecords`、`SignalRecordsView`、`RecordCountText` |
| **Excel 导出** | 按 GroupName 聚合为 E2PortRow 后导出 | `ExportCommand`、`IsExportEnabled` |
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
| `SelectFileCommand` | 弹出 OpenFileDialog 选择 Excel 文件 | 始终可执行（无 CanExecute 约束） |
| `DropFilesCommand<string[]>` | 接收拖放文件数组，筛选首个 .xlsx/.xls | 始终可执行（由 Behavior 决定是否触发） |
| `ParseCommand` | 异步解析当前 FilePath 对应的 Excel | `IsParseEnabled = !IsBusy && FilePath 非空` |
| `ExportCommand` | 异步导出当前 SignalRecords 为 E2 配置 Excel | `IsExportEnabled = !IsBusy && SignalRecords.Count > 0` |

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `FilePath` | `string` | 当前待解析 Excel 绝对路径，变更时联动刷新 `IsParseEnabled`、`DropHintText` |
| `IsBusy` | `bool` | 解析/导出进行中标志，联动 `IsParseEnabled`、`IsExportEnabled` 防止重入 |
| `StatusText` | `string` | 状态栏文本，反映解析/导出进度与结果 |
| `DropHintText` | `string` | 拖放区提示文本（无文件时 "Select Excel File"，有文件时显示文件名） |
| `RecordCountText` | `string` | 记录计数文本（"{Count} records"），随集合变更刷新 |
| `SignalRecords` | `ObservableCollection<SignalRecord>` | 解析结果源集合 |
| `SignalRecordsView` | `ICollectionView` | 默认视图，含按 `GroupName` 分组 + 按 `GroupName`/`SignalType` 排序 |
| `IsParseEnabled` | `bool` | 解析按钮可用性计算属性 |
| `IsExportEnabled` | `bool` | 导出按钮可用性计算属性 |

---

## 四、工作流详解

### 4.1 文件选择流程

```
用户操作（两种入口）
    │
    ├── 点击 DropZone ──→ SelectFileCommand
    │       └── OpenFileDialog.ShowDialog()
    │           └── 确认 → FilePath = 选定文件名
    │
    └── 拖放文件到 DropZone ──→ DropFilesCommand<string[]>
            └── OnDropFiles(files)
                ├── 空数组直接 return
                └── 首个 .xlsx/.xls 匹配项 → FilePath = excelFile
```

**设计亮点**：View 侧通过 `DropZoneFileDropBehavior`（AllowedExtensions=".xlsx;.xls"）在 Behavior 层完成扩展名过滤与 `CanExecute` 判断，ViewModel 只接收已过滤的 `string[]`；点击入口由 `MouseLeftButtonDownCommandBehavior` 把 `MouseLeftButtonDown` 转为命令调用，使整个 DropZone 同时支持"点击打开"和"拖放"两种交互，且 UI 元素 `IsHitTestVisible=False` 让命中测试穿透到外层 Border。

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
    ├── SignalRecords.Clear()
    ├── foreach record → SignalRecords.Add(record)   // 触发 CollectionChanged
    │       └── OnSignalRecordsCollectionChanged → 刷新 IsExportEnabled / RecordCountText
    │
    ├── 成功 → StatusText = "Parse complete, {n} records found"
    │
    └── finally: IsBusy = false
```

**设计亮点**：
- **async void 包装器模式**：`OnParseAsync` 用 try/catch 包裹 `OnParseAsyncCore`，确保 `Task` 内未捕获异常不会导致进程崩溃（符合 AGENTS.md §5 异常隔离理念）
- **IsBusy 重入保护**：解析期间通过 `IsParseEnabled` / `IsExportEnabled` 联动禁用按钮，避免并发触发
- **CollectionChanged 联动**：集合增删自动触发 `IsExportEnabled` 和 `RecordCountText` 通知，无需在每处手动 `RaisePropertyChanged`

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
    ├── 数据聚合（按 GroupName 分组）
    │   groups = SignalRecords.GroupBy(GroupName).OrderBy(Key)
    │   │
    │   └── 每组生成 E2PortRow：
    │       ├── outputs = g.Where(SignalType == Output)
    │       ├── inputs  = g.Where(SignalType == Input)
    │       ├── SwcE2WritePort = outputs.FirstOrDefault()?.InterfaceName
    │       ├── SwcE2ReadPort  = inputs.FirstOrDefault()?.InterfaceName
    │       ├── SwcE2PortDataType = outputs.DataType ?? inputs.DataType
    │       ├── SwcE2ValueMember = writePort != "" ? writePort : readPort
    │       ├── Remark = inputSpecial ?? outputSpecial
    │       └── No = 自增序号
    │
    ├── 构造列映射 ExcelColumnMapping<E2PortRow>（11 列）
    │   └── No / SWC_E2_PORT_DATA_TYPE / SWC_E2_VALUE_MEMBER / ... / Remark
    │
    ├── await _excelService.ExportListToExcelAsync(rows, path, columns, "E2 Ports")
    │   └── 服务内部：列头加粗+蓝底白字 → 写入数据 → 设置列宽 → 冻结首行
    │
    ├── 成功 → StatusText = "Export complete ({n} groups)"
    │
    └── finally: IsBusy = false
```

**设计亮点**：
- **聚合在 ViewModel 内完成**：导出前的 `SignalRecord → E2PortRow` 映射是纯 UI 层业务编排，未污染 `IEPRMSignalParserService`（解析服务只负责解析，不负责导出格式化）
- **自定义列映射**：使用 `ExcelColumnMapping<T>` 声明列顺序与值提取委托，避免在 `E2PortRow` 上散落 `[DisplayName]` 特性，导出列布局与实体解耦
- **缺失字段就地标注**：`NvDataTypeClass`、`NvDataPort`、`SwcE2InitValue` 在 EPRM 源数据中无对应项，以注释明确标记并填空字符串，避免误读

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
| `DropHintText` | `DropHintText` | ✅ |
| `DropFilesCommand`（Behavior） | `DropFilesCommand` | ✅ |
| `SelectFileCommand`（Behavior） | `SelectFileCommand` | ✅ |
| `SignalRecordsView` | `SignalRecordsView` | ✅ |
| `RecordCountText` | `RecordCountText` | ✅ |
| DataGrid 列 `SignalType` | `SignalRecord.SignalType` | ✅ |
| DataGrid 列 `InterfaceName` | `SignalRecord.InterfaceName` | ✅ |
| DataGrid 列 `DataType` | `SignalRecord.DataType` | ✅ |
| DataGrid 列 `SpecialProcessing` | `SignalRecord.SpecialProcessing` | ✅ |
| DataGrid 列 `DataTypeConsistent` | `SignalRecord.DataTypeConsistent` | ✅ |

**结论**：XAML 中的所有属性绑定与命令绑定在 ViewModel 中均有完整实现，无缺失。
