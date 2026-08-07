# Excel2NvmSignalViewModel 架构分析

> 生成日期：2026-08-02
> 最近更新：2026-08-07（新增"Rte_Type.h 加载 + 结构体分类填充 + 占位行红色删除线 + Dirty 标志禁用导出"功能）
> 分析对象：`ToolKitHMI/ViewModels/Excel2NvmSignalViewModel.cs`
> 配套视图：`ToolKitHMI/Views/Excel2NvmSignalView.xaml`
> 依赖服务：`IEPRMSignalParserService`、`IExcelService`、`IRteTypeParserService`、`ILogService`

---

## 更新记录

| 日期 | 变更摘要 |
|------|---------|
| 2026-08-02 | 初版：文件选择/拖放、Excel 解析、按 GroupName 聚合导出、状态反馈 |
| 2026-08-06 | 新增右栏"上次导出表"拖拽区（`ExportedFilePath`）；解析后按上次顺序重排（`ReorderRecords`）；导出时合并上次导出表，已删除信号保留为占位行（`BuildE2PortRowsWithPlaceholders`），新增组追加末尾；StatusText 反馈已有/新增/占位计数；导出行模型改 `internal` + `InternalsVisibleTo` 支持单测 |
| 2026-08-07 | 新增第三栏"Rte_Type.h"拖拽区（`RteTypeFilePath`）；新增 `IRteTypeParserService` 解析结构体定义并按类别（BaseType/StructType）填充 VALUE_MEMBER/VALUE_MEMBER_DATA_TYPE/NV_DATA_TYPE_CALSS/BLOCK/NV_DATA_PORT/INIT_VALUE 六列；新增 `_isExportedFileDirty`/`_isRteTypeFileDirty` Dirty 标志（任一文件变更后禁用导出按钮，需重新解析）；占位行 `IsPlaceholder` 标记 + 红色删除线样式（`#D0322D`）；已有组保留基准原值（不再用当前输入覆盖基准手工字段）；CFG Sheet 去重（按 InterfaceName）；按钮文案本地化（`解析 SignalList`/`导出 EPRM`） |

---

## 一、功能总览

`Excel2NvmSignalViewModel` 是 EPRM 信号 Excel 解析工具页的 ViewModel，负责将特定格式的 EPRM 信号定义表解析为 `SignalRecord` 列表，并按 `GroupName` 聚合导出为符合 E2 端口配置规范的 Excel 文件。该 ViewModel 仅依赖业务服务接口，不直接持有 ClosedXML 等底层 Excel 库，遵循 MVVM 分层与 DI 解耦原则。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **文件选择** | OpenFileDialog 选择 .xlsx/.xls 输入表 | `FilePath`、`SelectFileCommand` |
| **拖放接收** | 拖拽输入表到左栏 DropZone 并按扩展名过滤 | `DropFilesCommand`、`DropHintText` |
| **上次导出表加载** | 拖拽/选择上次导出表到右栏，作为排序基准与占位保留数据源 | `ExportedFilePath`、`SelectExportedFileCommand`、`DropExportedFilesCommand`、`ExportedDropHintText` |
| **Rte_Type.h 加载** | 拖拽/选择 Rte_Type.h 头文件，作为结构体定义来源（填充 VALUE_MEMBER 等列） | `RteTypeFilePath`、`SelectRteTypeFileCommand`、`DropRteTypeFilesCommand`、`RteTypeDropHintText` |
| **Excel 解析** | 调用解析服务提取 INPUT/OUTPUT 信号，按上次顺序重排；同时解析 Rte_Type.h 结构体定义 | `ParseCommand`、`IsParseEnabled`、`IsBusy` |
| **结果展示** | 分组、排序、DataGrid 展示信号记录（仅配对信号，CFG 信号隐藏） | `SignalRecords`、`SignalRecordsView`、`RecordCountText` |
| **Excel 导出** | 合并上次导出表（占位保留 + 新增追加），按结构体定义填充 6 列，占位行红色删除线 | `ExportCommand`、`IsExportEnabled` |
| **状态反馈** | 进度文本 + Busy 状态控制按钮可用性 + Dirty 标志联动 | `StatusText`、`IsBusy` |

### 1.2 依赖注入关系

```
Excel2NvmSignalViewModel
├── IEPRMSignalParserService  ← EPRM 信号解析（业务服务，复用 IExcelService + ClosedXML 样式读取）
│   └── ParseEprmSignalsAsync(filePath) → List<SignalRecord>
├── IExcelService             ← 通用 Excel 读写服务（基于 ClosedXML，屏蔽底层类型）
│   └── ExportListToExcelAsync<T>(data, path, columns, sheetName)
├── IRteTypeParserService     ← Rte_Type.h 头文件解析（提取结构体定义，分类 BaseType/StructType）
│   └── ParseRteTypeAsync(filePath) → Dictionary<string, RteStructInfo>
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
| `SelectRteTypeFileCommand` | 弹出 OpenFileDialog 选择 Rte_Type.h 头文件 | 始终可执行 |
| `DropRteTypeFilesCommand<string[]>` | 接收第三栏拖放的 Rte_Type.h | 始终可执行 |
| `ParseCommand` | 异步解析输入表，并按上次导出表顺序重排；同时解析 Rte_Type.h 结构体定义 | `IsParseEnabled = !IsBusy && FilePath 非空` |
| `ExportCommand` | 异步合并上次导出表后导出 E2 配置 Excel（含 CFG Sheet） | `IsExportEnabled = !IsBusy && !_isExportedFileDirty && !_isRteTypeFileDirty && SignalRecords.Count > 0` |

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `FilePath` | `string` | 当前待解析输入表 Excel 绝对路径，变更时联动刷新 `IsParseEnabled`、`DropHintText` |
| `ExportedFilePath` | `string` | 上次导出表 Excel 路径，作为排序基准与占位保留数据源；变更时清空 `_prevExportRows` 缓存、置 `_isExportedFileDirty=true`、刷新 `ExportedDropHintText` 与 `IsExportEnabled` |
| `RteTypeFilePath` | `string` | Rte_Type.h 头文件路径，作为结构体定义来源；变更时清空 `_rteTypeDict` 缓存、置 `_isRteTypeFileDirty=true`、刷新 `RteTypeDropHintText` 与 `IsExportEnabled` |
| `IsBusy` | `bool` | 解析/导出进行中标志，联动 `IsParseEnabled`、`IsExportEnabled` 防止重入 |
| `StatusText` | `string` | 状态栏文本，反映解析/导出进度与结果（含已有/新增/占位/cfg 计数） |
| `DropHintText` | `string` | 左栏拖放区提示文本（无文件时 "Select The Model SignalList Excel File"，有文件时显示文件名） |
| `ExportedDropHintText` | `string` | 右栏拖放区提示文本（无文件时 "Select Previous Exported Excel (optional)"，有文件时显示文件名） |
| `RteTypeDropHintText` | `string` | 第三栏拖放区提示文本（无文件时 "Select Rte_Type.h (optional)"，有文件时显示文件名） |
| `RecordCountText` | `string` | 记录计数文本（"{paired} paired \| {cfg} cfg"），随集合变更刷新 |
| `SignalRecords` | `ObservableCollection<SignalRecord>` | 解析结果源集合（已按上次顺序重排，含配对信号和只读配置信号） |
| `SignalRecordsView` | `ICollectionView` | 默认视图，Filter 仅显示 `IsPaired==true`；按 `GroupName` 分组 + 按 `SignalType` 排序（组顺序由插入顺序决定） |
| `IsParseEnabled` | `bool` | 解析按钮可用性：`!IsBusy && FilePath 非空` |
| `IsExportEnabled` | `bool` | 导出按钮可用性：`!IsBusy && !_isExportedFileDirty && !_isRteTypeFileDirty && SignalRecords.Count > 0` |

#### Dirty 标志机制

| 标志 | 触发时机 | 清除时机 | 作用 |
|------|---------|---------|------|
| `_isExportedFileDirty` | `ExportedFilePath` setter 中置 true | `OnParseAsyncCore` 解析成功后置 false | 防止使用过期的 `_prevExportRows` 缓存进行合并 |
| `_isRteTypeFileDirty` | `RteTypeFilePath` setter 中置 true | `OnParseAsyncCore` 解析成功后置 false | 防止使用过期的 `_rteTypeDict` 缓存进行列填充 |

任一标志为 true 时 `IsExportEnabled` 返回 false，禁用导出按钮，强制用户重新解析 SignalList。

---

## 四、工作流详解

### 4.1 文件选择流程

View 的拖拽区为三栏 Grid：
- **左栏（蓝）**：输入表（SignalList） - `FilePath`
- **中栏（绿）**：上次导出表（可选·排序基准） - `ExportedFilePath`
- **右栏（橙）**：Rte_Type.h（可选·结构体定义来源） - `RteTypeFilePath`

三栏均支持"点击打开"和"拖放"两种交互。

```
用户操作（左栏：输入表 / 中栏：上次导出表 / 右栏：Rte_Type.h）
    │
    ├── 点击 DropZone ──→ SelectFileCommand / SelectExportedFileCommand / SelectRteTypeFileCommand
    │       └── OpenFileDialog.ShowDialog()
    │           └── 确认 → FilePath / ExportedFilePath / RteTypeFilePath = 选定文件名
    │                  （ExportedFilePath/RteTypeFilePath 变更触发 dirty 标志 → 禁用导出按钮）
    │
    └── 拖放文件到 DropZone ──→ DropFilesCommand / DropExportedFilesCommand / DropRteTypeFilesCommand<string[]>
            └── OnDropFiles / OnDropExportedFiles / OnDropRteTypeFiles(files)
                ├── 空数组直接 return
                └── 首个 .xlsx/.xls 匹配项 → FilePath / ExportedFilePath / RteTypeFilePath
```

**设计亮点**：
- View 侧通过 `DropZoneFileDropBehavior`（AllowedExtensions=".xlsx;.xls" 或 ".h"）在 Behavior 层完成扩展名过滤
- 点击入口由 `MouseLeftButtonDownCommandBehavior` 把 `MouseLeftButtonDown` 转为命令调用
- UI 元素 `IsHitTestVisible=False` 让命中测试穿透到外层 Border
- 三个 DropZone 各自独立绑定，互不干扰
- **Dirty 联动**：ExportedFilePath / RteTypeFilePath 变更时清空对应缓存、置 dirty 标志、禁用导出按钮，强制重新解析

### 4.2 Excel 解析流程

```
用户点击 "解析 SignalList"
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
    │                → ExtractGroupName 分组 → CheckDataTypeConsistency（标记 IsPaired） → 返回全部记录
    │
    ├── 若指定上次导出表（ExportedFilePath 非空且存在）
    │   └── _prevExportRows = await SafeReadPreviousExportRowsAsync(ExportedFilePath)
    │       └── 读取 EPRM sheet 全行（11 列，列名容错 + Remark 别名"接口初始值备注"）
    │           prevWritePorts = _prevExportRows.Select(r => r.SwcE2WritePort)
    │
    ├── 若指定 Rte_Type.h（RteTypeFilePath 非空且存在）
    │   └── _rteTypeDict = await _rteTypeParserService.ParseRteTypeAsync(RteTypeFilePath)
    │       └── 服务内部：正则匹配 typedef struct + 字段定义 + typedef 别名
    │                    → IsBaseType 递归判定（数组 typedef 不入字典 → StructType）
    │                    → 返回 Dictionary<结构体名, RteStructInfo>
    │
    ├── records = ReorderRecords(records, prevWritePorts)
    │   └── 按"上次导出表顺序"重排：已有组按原序，新增同组信号追加到最后；未指定时按 GroupName 字母序
    │
    ├── SignalRecords.Clear()
    ├── foreach record → SignalRecords.Add(record)   // 触发 CollectionChanged
    │       └── OnSignalRecordsCollectionChanged → 刷新 IsExportEnabled / RecordCountText
    │
    ├── 清除 dirty 标志：_isExportedFileDirty=false, _isRteTypeFileDirty=false → 恢复导出按钮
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
- **Rte_Type.h 缓存**：解析时一次性加载到 `_rteTypeDict`，导出时直接查询，避免重复 IO；数组 typedef（如 `rt_Array_UInt8_10`）不入字典，递归失败 → StructType
- **Dirty 标志清除**：解析成功后两个 dirty 标志均清除，恢复导出按钮可用性；解析失败则保持禁用

### 4.3 Excel 导出流程

```
用户点击 "导出 EPRM"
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
    ├── === EPRM Sheet：配对信号（IsPaired == true）===
    ├── rows = BuildE2PortRowsWithPlaceholders(records, _prevExportRows, _rteTypeDict, out placeholderCount, out newCount)
    │   │   // 核心合并逻辑（详见 §4.5 占位保留机制）
    │   │
    │   ├── 第一阶段：遍历上次导出表（按行序）
    │   │   ├── WRITE_PORT 在当前输入中存在 → BuildPlaceholderRow(prev, isPlaceholder: false)
    │   │   │   └── 基准原样保留（含手工字段），IsPlaceholder=false → 无删除线
    │   │   └── WRITE_PORT 不在当前输入中 → BuildPlaceholderRow(prev, isPlaceholder: true)
    │   │       └── 基准原样保留（占位行），IsPlaceholder=true → 红色删除线
    │   │
    │   ├── 第二阶段：新增组（不在上次导出表中）按 GroupName 字母序追加到最后
    │   │   └── BuildE2PortRowFromGroup(group, _rteTypeDict)
    │   │       └── 按 Rte_Type.h 结构体分类填充 6 列（详见 §4.6）
    │   │
    │   └── 重新编号 No = 1..N
    │
    ├── 构造列映射 ExcelColumnMapping<E2PortRow>（11 列）
    │   ├── No 列配置 IsStrikethroughRow = x => x.IsPlaceholder
    │   └── No / SWC_E2_PORT_DATA_TYPE / SWC_E2_VALUE_MEMBER / ... / Remark
    │
    ├── await _excelService.ExportListToExcelAsync(rows, path, columns, "EPRM")
    │   └── 服务内部：列头加粗+蓝底白字 → 写入数据 → 占位行应用红色删除线 → 设置列宽 → 冻结首行
    │
    ├── === CFG Sheet：只读配置信号（IsPaired == false），同名信号去重 ===
    ├── cfgRows = SignalRecords.Where(!IsPaired)
    │           .OrderBy(GroupName).ThenBy(InterfaceName)
    │           .GroupBy(InterfaceName).Select(g.First())   // 去重
    │           .Select(r => new CfgRow {...})
    ├── 构造列映射 ExcelColumnMapping<CfgRow>（7 列：No/信号类型/接口名称/数据类型/信号说明/详细说明/特殊处理）
    ├── await _excelService.AppendListToExcelAsync(cfgRows, path, cfgColumns, "CFG")
    │   └── 追加到已存在的 Excel 文件的新 Sheet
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
- **已有组保留基准原值**：仍存在的信号直接用基准 Excel 的全部列内容（含手工维护的 VALUE_MEMBER/BLOCK/INIT_VALUE 等），不用当前输入覆盖，避免手工字段丢失
- **占位行红色删除线**：`IsPlaceholder=true` 的行在导出时应用红色字体（`#D0322D`）+ 删除线样式，通过 `ExcelColumnMapping<T>.IsStrikethroughRow` 委托实现，不破坏 IExcelService 接口解耦
- **新增组按 Rte_Type.h 填充**：新增组（基准无当前有）通过 `BuildE2PortRowFromGroup` + `_rteTypeDict` 自动填充 6 列
- **CFG Sheet 去重**：按 `InterfaceName` 去重（`GroupBy` + `Select(g.First())`），同名信号只保留一条
- **自定义列映射**：使用 `ExcelColumnMapping<T>` 声明列顺序与值提取委托，避免在 `E2PortRow` 上散落 `[DisplayName]` 特性，导出列布局与实体解耦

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

| 信号类别 | 判定条件 | 导出处理 | 位置 | 样式 |
|---------|---------|---------|------|------|
| **已有组** | 上次有、当前输入也有 | `BuildPlaceholderRow(prev, isPlaceholder: false)` 基准原样保留 | 保持上次顺序位置 | 正常（黑色） |
| **已删除组（占位）** | 上次有、当前输入没有 | `BuildPlaceholderRow(prev, isPlaceholder: true)` 基准原样保留 | 保持上次顺序位置 | **红色删除线** |
| **新增组** | 上次没有、当前输入有 | `BuildE2PortRowFromGroup(group, _rteTypeDict)` 按结构体定义填充 | 追加到末尾，按 GroupName 字母序 | 正常（黑色） |

**关键性质**：
- **占位行持久保留**：下次以本次导出表为"上次导出表"时，占位行仍匹配不到当前输入，继续作为占位存在，跨代不丢失。
- **信号回归自动恢复**：若被删除的信号重新出现在输入表中，其 WRITE_PORT 重新匹配当前输入 → 自动从占位（红色删除线）恢复为正常行（黑色，基准原值）。
- **已有组保留基准原值**：不用当前输入覆盖基准数据，避免手工维护字段（VALUE_MEMBER/BLOCK/INIT_VALUE 等）丢失。
- **身份键 = SWC_E2_WRITE_PORT**：以每组 Output 信号的 `InterfaceName` 作为匹配键（即导出表的 `SWC_E2_WRITE_PORT` 列）。
- **降级**：未提供上次导出表、或读取失败、或缺失 `SWC_E2_WRITE_PORT` 列时，退化为按 `SignalRecords` 顺序输出当前组（无占位、无重排，所有组按 Rte_Type.h 填充）。

### 4.6 Rte_Type.h 结构体分类与列填充

加载 Rte_Type.h 后，新增组（基准无当前有）的 6 列通过结构体定义自动填充：

```
SWC_E2_PORT_DATA_TYPE (如 DLK_LOCKSTS_STRUCT)
        │
        ▼
_rteTypeDict.TryGetValue(dataType, out structInfo)
        │
        ├── 命中 → 按 structInfo.Category 分类
        │   │
        │   ├── BaseType (类别 A)
        │   │   特征：UInt8 Cnt + 1 个数据字段，字段类型可递归解析到基础类型
        │   │   （typedef 形式 1 基础类型别名 / 2 枚举别名 / 5 复合类型引用别名）
        │   │   ├── SWC_E2_VALUE_MEMBER = 数据字段名 (如 WR_E2LockSts)
        │   │   ├── SWC_E2_VALUE_MEMBER_DATA_TYPE = 数据字段类型 (如 UInt8/LEARNSTS_E)
        │   │   ├── NV_DATA_TYPE_CALSS = "BaseType"
        │   │   ├── NV_DATA_PORT = "None"
        │   │   ├── SWC_E2_INIT_VALUE = "0"
        │   │   └── BLOCK = "Block1"
        │   │
        │   ├── StructType (类别 B)
        │   │   特征：UInt8 Cnt + ≥2 个数据字段，或单字段类型无法解析到基础类型
        │   │   （typedef 形式 3 数组别名 / 4 指针 / 6 C 类型别名 / 指向 struct）
        │   │   ├── SWC_E2_VALUE_MEMBER = "None"
        │   │   ├── SWC_E2_VALUE_MEMBER_DATA_TYPE = "None"
        │   │   ├── NV_DATA_TYPE_CALSS = "StructType"
        │   │   ├── NV_DATA_PORT = $"NV_SWC_{GroupName}" (如 NV_SWC_MovHistSrc)
        │   │   ├── SWC_E2_INIT_VALUE = "0"
        │   │   └── BLOCK = "None"
        │   │
        │   └── None (无 Cnt 或未识别)
        │       └── 6 列全填空字符串
        │
        └── 未命中 / 未加载 Rte_Type.h → 6 列全填空字符串
```

**typedef 6 种形式处理**：

| # | 形式 | 示例 | 加入 _typedefs？ | 最终类别 |
|---|------|------|----------------|---------|
| 1 | 基础类型别名 | `typedef boolean Boolean;` | ✅ | BaseType |
| 2 | 枚举别名 | `typedef uint8 A2LAMP_STS_E;` | ✅ | BaseType |
| 3 | 数组别名 | `typedef UInt8 rt_Array_UInt8_10[10];` | ❌（含 `[`） | StructType |
| 4 | 指针 | `typedef void * dtRef_VOID;` | ❌（正则不匹配 `*`） | StructType |
| 5 | 复合类型引用别名 | `typedef Dcm_..._PrimitiveType Dcm_..._Type;` | ✅ | BaseType（递归到底层） |
| 6 | C 类型别名 | `typedef unsigned int Rte_BitType;` | ❌（正则不匹配多词类型） | StructType |

**已有组与占位行不使用 Rte_Type.h**：这两类行的 6 列完全继承自基准 Excel，不查询结构体定义。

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
| `IEPRMSignalParserService` | 构造注入 + 方法调用 | `ParseEprmSignalsAsync(FilePath)` 触发解析，返回 `List<SignalRecord>`（含 IsPaired 标记） |
| `IExcelService` | 构造注入 + 方法调用 | `ExportListToExcelAsync<E2PortRow>(rows, path, columns, "EPRM")` 导出 EPRM Sheet；`AppendListToExcelAsync<CfgRow>(cfgRows, path, cfgColumns, "CFG")` 追加 CFG Sheet |
| `IRteTypeParserService` | 构造注入 + 方法调用 | `ParseRteTypeAsync(RteTypeFilePath)` 解析 Rte_Type.h，返回 `Dictionary<string, RteStructInfo>` |
| `ILogService` | 构造注入 + 条件编译方法 | `LogDebug`/`LogInfo`/`LogWarn` 受 `ENABLE_LOG_EXCEL2NVMSIGNAL` 符号控制，`LogError` 始终生效 |
| `SignalRecord` | 数据模型 | `SignalType`/`InterfaceName`/`DataType`/`SpecialProcessing`/`DataTypeConsistent`/`GroupName`/`IsPaired`/`Description`/`DetailDescription` |
| `RteStructInfo` | 数据模型（Rte_Type.h 解析结果） | `Name`/`HasCnt`/`DataFields`/`Category`（BaseType/StructType/None） |
| `DropZoneFileDropBehavior` | View Behavior 绑定 | DropZone Border 绑定 `DropFilesCommand` + `AllowedExtensions=".xlsx;.xls"`（输入表/上次导出表）或 `.h`（Rte_Type.h） |
| `MouseLeftButtonDownCommandBehavior` | View Behavior 绑定 | DropZone Border 绑定 `SelectFileCommand`/`SelectExportedFileCommand`/`SelectRteTypeFileCommand`，将鼠标按下转为命令 |
| `ICollectionView` | CollectionViewSource | Filter 仅显示 `IsPaired==true`；按 `GroupName` 分组、按 `SignalType` 升序排序，供 DataGrid 直接绑定 |
| `INavigationAware` / `IDestructible` / `IRegionMemberLifetime` | Prism 生命周期接口 | 导航事件回调 + 资源清理兜底 + KeepAlive=false 持久化策略 |

### 6.1 View 绑定完整性

| XAML 绑定 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `ParseCommand` | `ParseCommand` | ✅ |
| `IsParseEnabled` | `IsParseEnabled` | ✅ |
| `ExportCommand` | `ExportCommand` | ✅ |
| `IsExportEnabled` | `IsExportEnabled`（含 dirty 标志判断） | ✅ |
| `StatusText` | `StatusText` | ✅ |
| `DropHintText`（左栏·输入表） | `DropHintText` | ✅ |
| `ExportedDropHintText`（中栏·上次导出表） | `ExportedDropHintText` | ✅ |
| `RteTypeDropHintText`（右栏·Rte_Type.h） | `RteTypeDropHintText` | ✅ |
| `DropFilesCommand`（左栏 Behavior） | `DropFilesCommand` | ✅ |
| `SelectFileCommand`（左栏 Behavior） | `SelectFileCommand` | ✅ |
| `DropExportedFilesCommand`（中栏 Behavior） | `DropExportedFilesCommand` | ✅ |
| `SelectExportedFileCommand`（中栏 Behavior） | `SelectExportedFileCommand` | ✅ |
| `DropRteTypeFilesCommand`（右栏 Behavior） | `DropRteTypeFilesCommand` | ✅ |
| `SelectRteTypeFileCommand`（右栏 Behavior） | `SelectRteTypeFileCommand` | ✅ |
| `SignalRecordsView` | `SignalRecordsView` | ✅ |
| `RecordCountText` | `RecordCountText` | ✅ |
| DataGrid 列 `SignalType` | `SignalRecord.SignalType` | ✅ |
| DataGrid 列 `InterfaceName` | `SignalRecord.InterfaceName` | ✅ |
| DataGrid 列 `DataType` | `SignalRecord.DataType` | ✅ |
| DataGrid 列 `SpecialProcessing` | `SignalRecord.SpecialProcessing` | ✅ |
| DataGrid 列 `DataTypeConsistent` | `SignalRecord.DataTypeConsistent` | ✅ |

**结论**：XAML 中的所有属性绑定与命令绑定在 ViewModel 中均有完整实现，无缺失。三栏（输入表/上次导出表/Rte_Type.h）的 DropZone 绑定相互独立、一一对应。
