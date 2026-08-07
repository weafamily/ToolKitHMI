# Excel2NvmSignalViewModel 架构分析

> 生成日期：2026-08-02
> 最近更新：2026-08-07（重构：引入 E2SignalPipelineService 管道模式，拆出 E2PortRowBuilder / E2SignalSorter / E2PreviousExportReader 三个子服务；数据模型全部迁移到 Services/Excel/Common/；ViewModel 从 1190 行缩减到 738 行）
> 分析对象：`ToolKitHMI/ViewModels/Excel2NvmSignalViewModel.cs`
> 配套视图：`ToolKitHMI/Views/Excel2NvmSignalView.xaml`
> 核心管道：`IE2SignalPipelineService`

---

## 更新记录

| 日期 | 变更摘要 |
|------|---------|
| 2026-08-02 | 初版：文件选择/拖放、Excel 解析、按 GroupName 聚合导出、状态反馈 |
| 2026-08-06 | 新增右栏"上次导出表"拖拽区；解析后按上次顺序重排；导出时合并上次导出表，已删除信号保留为占位行，新增组追加末尾；StatusText 反馈已有/新增/占位计数 |
| 2026-08-07 | 新增第三栏"Rte_Type.h"拖拽区；解析结构体定义填充 VALUE_MEMBER 等六列；占位行红色删除线；Dirty 标志禁用导出 |
| 2026-08-07（重构） | **引入管道模式**：新增 `E2SignalPipelineService` + `E2PortRowBuilder` + `E2SignalSorter` + `E2PreviousExportReader` + `E2PipelineResult`；数据模型移至 `Services/Excel/Common/`；ViewModel 从 1190 → 738 行，仅保留 UI 状态管理与命令委托 |

---

## 一、类图与数据流转

```
┌─────────────────────────────────────────────────────────────────────────────────────┐
│                              View Layer (XAML)                                       │
│                         Excel2NvmSignalView.xaml                                     │
│  三栏 DropZone（蓝=SignalList / 绿=上次导出表 / 橙=Rte_Type.h）+ DataGrid + C代码生成区 │
└──────────────────────────────┬──────────────────────────────────────────────────────┘
                               │ Binding + Commands
                               ▼
┌─────────────────────────────────────────────────────────────────────────────────────┐
│                         Excel2NvmSignalViewModel  (738 lines)                        │
│                                                                                     │
│  属性: FilePath / ExportedFilePath / RteTypeFilePath / CddE2ExcelPath               │
│  状态: IsBusy / StatusText / _pipelineResult (E2PipelineResult?)                    │
│  命令: SelectFile / DropFiles / Parse / Export / GenerateCCode / SaveCCode ...      │
│                                                                                     │
│  OnParseAsyncCore():                                                                 │
│    _pipelineResult = await _pipelineService.ProcessAsync(FilePath,                   │
│                              ExportedFilePath, RteTypeFilePath)                      │
│    → 填充 SignalRecords  → 更新 StatusText + IsExportEnabled                         │
│                                                                                     │
│  OnExportAsyncCore():                                                                │
│    rows = _pipelineResult.E2PortRows  → _excelService.ExportAsync(...)              │
└──────────────┬──────────────────────────────────────────────────────────────────────┘
               │ IE2SignalPipelineService (DI 注入)
               ▼
┌─────────────────────────────────────────────────────────────────────────────────────┐
│                      E2SignalPipelineService  (管道编排，纯业务)                       │
│                                                                                     │
│  ProcessAsync(signalListPath, prevExportPath?, rteTypePath?)                         │
│    │                                                                                │
│    ├── 阶段 1 ──→ IEPRMSignalParserService.ParseEprmSignalsAsync(path)              │
│    │               │ 遍历 Sheet → 列头白名单 → 过滤 #CDD_E2# → 分组配对              │
│    │               │ Input:  .xlsx                   Output: List<SignalRecord>      │
│    │               ▼                                                                │
│    │              SignalRecord { SignalType, InterfaceName, DataType, GroupName,     │
│    │                             Category(CddE2/CddIo/CddBsw), IsPaired, ... }      │
│    │                                                                                │
│    ├── 阶段 2 ──→ IE2PreviousExportReader.ReadAsync(prevExportPath?)                │
│    │               │ 读取 EPRM sheet 全行 → PreviousE2Row 列表                       │
│    │               │ Input:  .xlsx                   Output: List<PreviousE2Row>?    │
│    │               ▼                                                                │
│    │              PreviousE2Row { SwcE2WritePort, SwcE2ReadPort, Block, NvDataPort, │
│    │                              SwcE2ValueMember, SwcE2InitValue, Remark, ... }   │
│    │                                                                                │
│    ├── 阶段 3 ──→ IRteTypeParserService.ParseRteTypeAsync(rteTypePath?)             │
│    │               │ 解析 typedef struct → 分类 BaseType/StructType                  │
│    │               │ Input:  .h 文件                  Output: Dict<string,RteStructInfo>?│
│    │               ▼                                                                │
│    │              RteStructInfo { Name, HasCnt, Category(BaseType/StructType/None), │
│    │                              DataFields: List<RteFieldInfo> }                   │
│    │                                                                                │
│    ├── 阶段 4 ──→ IE2SignalSorter.Reorder(records, prevWritePorts)                  │
│    │               │ 按上次 WRITE_PORT 顺序重排 → 已有组原位 + 新增组追加末尾         │
│    │               │ Input:  List<SignalRecord>       Output: List<SignalRecord>     │
│    │                                                                                │
│    ├── 阶段 5 ──→ IE2PortRowBuilder.BuildWithPreviousExport(records, prevRows,      │
│    │                                           rteTypeDict, out ph, out new)         │
│    │               │ 合并上次导出表 + RteType 富化 → E2PortRow 列表                  │
│    │               │ 已有组: BuildPlaceholderRow(prev, false) 保留基准值             │
│    │               │ 占位组: BuildPlaceholderRow(prev, true)  保留基准值 + 标记      │
│    │               │ 新增组: BuildE2PortRowFromGroup(group, rteTypeDict) 按RteType填 │
│    │               │ Input:  SignalRecords + RteDict     Output: List<E2PortRow>     │
│    │               ▼                                                                │
│    │              E2PortRow { No, SwcE2PortDataType, SwcE2ValueMember,               │
│    │                          SwcE2ValueMemberDataType, Block, NvDataTypeClass,      │
│    │                          SwcE2WritePort, SwcE2ReadPort, NvDataPort,            │
│    │                          SwcE2InitValue, Remark, IsPlaceholder }                │
│    │                                                                                │
│    └── 阶段 6 ──→ 统计计数（MatchedGroupCount/ExistingCount/NewCount/Placeholder/   │
│                              CfgCount/IoInputCount/IoOutputCount/BswCount）          │
│                   │                                                                │
│                   ▼                                                                │
│              return E2PipelineResult { SignalRecords, E2PortRows, 8种计数, ... }    │
│                                                                                     │
└─────────────────────────────────────────────────────────────────────────────────────┘
               │
               │  导出阶段（ViewModel 直接调用 IExcelService，不再经管道）
               ▼
┌─────────────────────────────────────────────────────────────────────────────────────┐
│                              IExcelService                                           │
│   ExportListToExcelAsync<E2PortRow>(rows, path, columns, "EPRM")                     │
│   AppendListToExcelAsync<CfgRow>(cfgRows, path, columns, "CFG")                     │
│   AppendListToExcelAsync<CfgRow>(ioInRows, path, columns, "CDD_IO_INPUT")           │
│   AppendListToExcelAsync<CfgRow>(ioOutRows, path, columns, "CDD_IO_OUTPUT")         │
│   AppendListToExcelAsync<CfgRow>(bswRows, path, columns, "CDD_BSW")                 │
│                                                                                     │
│   输出:  CDD_E2_Cfg_{timestamp}.xlsx  (5 个 Sheet)                                  │
└─────────────────────────────────────────────────────────────────────────────────────┘
               │
               │  代码生成阶段（独立子功能，从导出的 Excel 生成 .c 源码）
               ▼
┌─────────────────────────────────────────────────────────────────────────────────────┐
│                        ICddE2CodeGeneratorService                                    │
│   GenerateBytesAsync(excelPath) → CddE2CodeGenBytes { Content(byte[]), ... }        │
│                                                                                     │
│   输出:  CDD_E2_Cfg.c (Struct Defined / ReadNvm / Function Declaration / Call Func) │
│         占位行对应的代码以 // 注释屏蔽                                                │
└─────────────────────────────────────────────────────────────────────────────────────┘
```

### 类关系总结

| 层 | 类 | 接口 | 职责 |
|----|-----|------|------|
| ViewModel | `Excel2NvmSignalViewModel` | — | UI 状态管理 + 命令委托 |
| Pipeline | `E2SignalPipelineService` | `IE2SignalPipelineService` | 5 阶段管道编排 |
| Parser | `EPRMSignalParserService` | `IEPRMSignalParserService` | SignalList 解析 |
| Parser | `RteTypeParserService` | `IRteTypeParserService` | Rte_Type.h 结构体解析 |
| Builder | `E2PortRowBuilder` | `IE2PortRowBuilder` | E2PortRow 构建 + 占位合并 |
| Sorter | `E2SignalSorter` | `IE2SignalSorter` | 信号记录排序 |
| Reader | `E2PreviousExportReader` | `IE2PreviousExportReader` | 上次导出表读取 |
| Export | `ClosedXmlExcelService` | `IExcelService` | 通用 Excel 导出 |
| CodeGen | `CddE2CodeGeneratorService` | `ICddE2CodeGeneratorService` | .c 源码生成 |
| Model | `SignalRecord` | — | 解析输出行 |
| Model | `E2PortRow` | — | 导出用 E2 端口行 |
| Model | `PreviousE2Row` | — | 上次导出表行 |
| Model | `CfgRow` | — | 只读配置行（CFG/IO/BSW） |
| Model | `RteStructInfo` / `RteFieldInfo` / `RteStructCategory` | — | Rte_Type.h 结构体元数据 |
| Model | `E2PipelineResult` | — | 管道结果 DTO |
| Model | `CddE2CodeResult` / `CddE2CodeGenBytes` | — | C 代码生成结果 |

---

## 二、功能总览

`Excel2NvmSignalViewModel` 是 EPRM 信号 Excel 解析工具页的 ViewModel。完整功能链路为：

```
B70KS_Model_SignalList_R.xlsx ──┐
                                ├──→ Parse → E2PipelineResult ──→ Export → CDD_E2_Cfg.xlsx ──→ CodeGen → .c
   Rte_Type.h ──────────────────┘          ↑
                                   上次导出表（排序+占位）
```

### 2.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **文件选择** | OpenFileDialog 选择 .xlsx/.xls 输入表 | `FilePath`、`SelectFileCommand` |
| **上次导出表加载** | 拖拽/选择上次导出表到右栏，作为排序基准与占位保留数据源 | `ExportedFilePath`、`DropExportedFilesCommand` |
| **Rte_Type.h 加载** | 拖拽/选择 Rte_Type.h 头文件，作为结构体定义来源 | `RteTypeFilePath`、`DropRteTypeFilesCommand` |
| **Excel 解析（管道）** | `_pipelineService.ProcessAsync()` 一次调用完成 5 阶段解析 | `ParseCommand`、`IsParseEnabled` |
| **结果展示** | DataGrid 展示配对信号（CFG 信号隐藏），组顺序由插入顺序决定 | `SignalRecords`、`SignalRecordsView`、`RecordCountText` |
| **Excel 导出** | 从 `_pipelineResult.E2PortRows` 取数据 + CFG/IO/BSW sheet | `ExportCommand`、`IsExportEnabled` |
| **C 代码生成** | 独立子功能：载入导出表 → 生成 CDD_E2_Cfg.c | `GenerateCCodeCommand`、`SaveCCodeCommand` |
| **状态反馈** | StatusText 反馈解析/导出进度 + 已有/新增/占位计数 | `StatusText`、`IsBusy` |

### 2.2 依赖注入关系

```
Excel2NvmSignalViewModel
├── IE2SignalPipelineService  ← 管道编排（内部串联 5 个子服务）
│   ├── IEPRMSignalParserService    ← 阶段 1: SignalList 解析
│   ├── IE2PreviousExportReader     ← 阶段 2: 上次导出表读取
│   ├── IRteTypeParserService       ← 阶段 3: Rte_Type.h 解析
│   ├── IE2SignalSorter              ← 阶段 4: 信号排序
│   └── IE2PortRowBuilder            ← 阶段 5: E2PortRow 构建 + 占位合并
├── IExcelService             ← 通用 Excel 读写服务
├── ICddE2CodeGeneratorService ← C 代码生成服务
└── ILogService               ← 日志服务（条件编译控制）
```

### 2.3 关键模型定义

| 模型 | 位置 | 描述 |
|------|------|------|
| `SignalRecord` | `Services/Excel/Common/SignalRecord.cs` | 解析出的单条信号记录 |
| `E2PortRow` | `Services/Excel/Common/E2PortRow.cs` | E2 端口导出行（11 列，含 IsPlaceholder） |
| `PreviousE2Row` | `Services/Excel/Common/PreviousE2Row.cs` | 上次导出表一行（10 字段，无 No） |
| `CfgRow` | `Services/Excel/Common/CfgRow.cs` | 只读配置行（CFG / CDD_IO / CDD_BSW Sheet） |
| `E2PipelineResult` | `Services/Excel/Common/E2PipelineResult.cs` | 管道结果 DTO（SignalRecords + E2PortRows + 8 计数） |
| `RteStructInfo` | `Services/Excel/IRteTypeParserService.cs` | Rte_Type.h 结构体元数据 |
| `CddE2CodeGenBytes` | `Services/Excel/ICddE2CodeGeneratorService.cs` | C 代码生成字节结果 |

---

## 三、生命周期与资源管理

### 3.1 持久化策略
- KeepAlive: `false`
- 生命周期: 导航期间
- 清理机制: `OnNavigatedFrom`（仅记录日志）+ `Destroy`（注销 `CollectionChanged` 订阅）

依据 AGENTS.md §2.5 持久化判定规则，本页属于"数据采集/工具页"，无需常驻。

### 3.2 资源释放

```
Destroy()
└── SignalRecords.CollectionChanged -= OnSignalRecordsCollectionChanged
```

`_pipelineResult` 为托管对象，随 ViewModel 被 GC 回收。无 CTS / Timer / 硬件句柄需要释放。

---

## 四、核心命令与属性

### 4.1 命令列表

| 命令 | 功能 | CanExecute 条件 |
|------|------|----------------|
| `SelectFileCommand` | 选择 SignalList 输入表 .xlsx | 始终可执行 |
| `DropFilesCommand<string[]>` | 左栏拖放 SignalList | 始终可执行 |
| `SelectExportedFileCommand` | 选择上次导出表 .xlsx | 始终可执行 |
| `DropExportedFilesCommand<string[]>` | 中栏拖放上次导出表 | 始终可执行 |
| `SelectRteTypeFileCommand` | 选择 Rte_Type.h | 始终可执行 |
| `DropRteTypeFilesCommand<string[]>` | 右栏拖放 Rte_Type.h | 始终可执行 |
| `ParseCommand` | 调用 `_pipelineService.ProcessAsync()` 执行 5 阶段管道 | `!IsBusy && FilePath 非空` |
| `ExportCommand` | 从 `_pipelineResult.E2PortRows` 取数据导出 Excel | `!IsBusy && _pipelineResult != null && SignalRecords.Count > 0` |
| `SelectCddE2ExcelCommand` | 选择 CDD_E2_Cfg_Generated.xlsx | 始终可执行 |
| `DropCddE2ExcelCommand<string[]>` | 拖放 C 代码生成输入 Excel | 始终可执行 |
| `GenerateCCodeCommand` | 调用 `_cddE2CodeGeneratorService.GenerateBytesAsync()` | `!IsBusy && CddE2ExcelPath 非空` |
| `SaveCCodeCommand` | 保存生成的 .c 源码 | `!IsBusy && _generatedCCodeBytes.Length > 0` |

### 4.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `FilePath` | `string` | SignalList 输入表路径 |
| `ExportedFilePath` | `string` | 上次导出表路径；变更时 `_pipelineResult = null` → 禁用导出 |
| `RteTypeFilePath` | `string` | Rte_Type.h 路径；变更时 `_pipelineResult = null` → 禁用导出 |
| `IsBusy` | `bool` | 全局忙标志，联动 `IsParseEnabled` / `IsExportEnabled` / `IsGenerateEnabled` |
| `StatusText` | `string` | 解析/导出状态（含已有/新增/占位/cfg/io/bsw 计数） |
| `RecordCountText` | `string` | 配对+cfg+io+bsw 计数 |
| `SignalRecords` | `ObservableCollection<SignalRecord>` | 解析结果集合（UI 绑定源） |
| `SignalRecordsView` | `ICollectionView` | Filter=IsPaired，GroupDescription=GroupName，Sort=SignalType |
| `IsParseEnabled` | `bool` | `!IsBusy && FilePath 非空` |
| `IsExportEnabled` | `bool` | `!IsBusy && _pipelineResult != null && SignalRecords.Count > 0` |
| `CddE2ExcelPath` | `string` | C 代码生成输入 Excel 路径 |
| `GenerateStatusText` | `string` | C 代码生成状态文本 |
| `IsGenerateEnabled` | `bool` | `!IsBusy && CddE2ExcelPath 非空` |
| `IsSaveCCodeEnabled` | `bool` | `!IsBusy && _generatedCCodeBytes.Length > 0` |

### 4.3 导出保护机制

ViewModel 不再使用独立的 Dirty 标志。改用更简洁的 `_pipelineResult`：

| 事件 | 效果 |
|------|------|
| `ExportedFilePath` / `RteTypeFilePath` 变更 | `_pipelineResult = null` → `IsExportEnabled = false` |
| 解析成功 | `_pipelineResult = E2PipelineResult` → `IsExportEnabled = true` |
| 解析失败 | `_pipelineResult = null` → `IsExportEnabled = false` |

---

## 五、工作流详解

### 5.1 文件选择流程

View 的拖拽区为三栏 Grid：
- **左栏（蓝）**：输入表（SignalList） - `FilePath`
- **中栏（绿）**：上次导出表（可选） - `ExportedFilePath`
- **右栏（橙）**：Rte_Type.h（可选） - `RteTypeFilePath`

三栏均支持"点击打开"和"拖放"两种交互，通过 `DropZoneFileDropBehavior` + `MouseLeftButtonDownCommandBehavior` 实现。

### 5.2 Excel 解析流程（核心变更）

```
用户点击 "解析 SignalList"
    │
    ▼
OnParseAsync() → OnParseAsyncCore()
    │
    ├── ValidateFilePath()
    │
    ├── IsBusy = true / StatusText = "Parsing Excel data..."
    │
    ├── _pipelineResult = await _pipelineService.ProcessAsync(FilePath, ExportedFilePath, RteTypeFilePath)
    │   │
    │   │  【管道内部 5 阶段，详见 §一 类图】
    │   │  阶段 1: IEPRMSignalParserService → List<SignalRecord>
    │   │  阶段 2: IE2PreviousExportReader → List<PreviousE2Row>?
    │   │  阶段 3: IRteTypeParserService     → Dict<string,RteStructInfo>?
    │   │  阶段 4: IE2SignalSorter            → List<SignalRecord> (重排后)
    │   │  阶段 5: IE2PortRowBuilder          → List<E2PortRow> (含占位)
    │   │  阶段 6: 统计计数                   → 8 个计数
    │   │
    │   └── return E2PipelineResult
    │
    ├── SignalRecords.Clear()
    ├── foreach record in _pipelineResult.SignalRecords → SignalRecords.Add(record)
    │
    ├── RaisePropertyChanged(nameof(IsExportEnabled))
    │
    ├── StatusText = 根据 _pipelineResult.PrevExportRows 选择文本模板
    │   （有上次导出表: "N existing + M new, P placeholder"; 无: "N groups generated"）
    │
    └── finally: IsBusy = false
```

**设计亮点**：
- 管道调用从 ViewModel 的 ~120 行缩减为 1 行 `_pipelineService.ProcessAsync()`
- 解析失败时 `_pipelineResult = null`，自动禁用导出按钮
- `IE2SignalPipelineService` 可独立单测（无 UI 依赖）

### 5.3 Excel 导出流程

```
用户点击 "导出 EPRM"
    │
    ▼
OnExportAsyncCore()
    │
    ├── SaveFileDialog → 默认文件名 CDD_E2_Cfg_{timestamp}.xlsx
    │
    ├── pr = _pipelineResult!
    ├── rows = pr.E2PortRows  ← 管道已构建好，直接取用
    │
    ├── _excelService.ExportListToExcelAsync(rows, path, columns, "EPRM")
    │   └── IsPlaceholder=true 的行应用删除线样式
    │
    ├── _excelService.AppendListToExcelAsync(cfgRows, path, ..., "CFG")
    ├── _excelService.AppendListToExcelAsync(ioInRows, path, ..., "CDD_IO_INPUT")
    ├── _excelService.AppendListToExcelAsync(ioOutRows, path, ..., "CDD_IO_OUTPUT")
    ├── _excelService.AppendListToExcelAsync(bswRows, path, ..., "CDD_BSW")
    │
    └── StatusText = "Export complete (N EPRM: M new + P placeholder, ...)"
```

### 5.4 C 代码生成流程（独立子功能）

与信号处理管道解耦，仅共享同一个 View（底部的代码生成区域）：
- `CddE2ExcelPath` 载入导出表 → `GenerateCCodeCommand` → `ICddE2CodeGeneratorService.GenerateBytesAsync()` → 缓存 `_generatedCCodeBytes`
- `SaveCCodeCommand` → `File.WriteAllBytes()` 保存为 .c 文件

### 5.5 占位保留机制

展开见 [§一 类图 阶段 5]，核心逻辑：

| 信号类别 | 判定 | 处理 | 位置 |
|---------|------|------|------|
| 已有组 | WRITE_PORT 在上次导出表 + 当前输入 | 保留基准行（BuildPlaceholderRow, false） | 原位 |
| 已删除（占位） | WRITE_PORT 在上次导出表 + 当前无 | 保留基准行 + IsPlaceholder=true | 原位 |
| 新增组 | WRITE_PORT 不在上次导出表 | BuildE2PortRowFromGroup(当前输入 + RteType) | 末尾（GroupName 字母序） |

占位行持久保留：下次导出时占位行写入 EPRM sheet → 再下次导入时仍匹配不到 → 继续作为占位。

---

## 六、线程安全与并发控制

| 场景 | 机制 |
|------|------|
| 解析/导出重入保护 | `IsBusy` 标志 + `IsParseEnabled`/`IsExportEnabled` 联动 |
| async void 异常兜底 | `OnParseAsync` / `OnExportAsync` 外层 try/catch |
| UI 线程封送 | `async/await` 默认捕获 `SynchronizationContext` |
| 集合变更通知 | `CollectionChanged` → 刷新 `IsExportEnabled` / `RecordCountText` |
| 管道内部 | `E2SignalPipelineService` 无状态，纯函数式编排，线程安全 |

---

## 七、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `IE2SignalPipelineService` | 构造注入 | 管道编排（串联内部 5 子服务） |
| `IExcelService` | 构造注入 | 导出 EPRM/CFG/CDD_IO/CDD_BSW Sheet |
| `ICddE2CodeGeneratorService` | 构造注入 | C 代码生成 |
| `ILogService` | 构造注入 | 条件编译日志（ENABLE_LOG_EXCEL2NVMSIGNAL） |
| `DropZoneFileDropBehavior` | View Behavior | 拖拽扩展名过滤 |
| `MouseLeftButtonDownCommandBehavior` | View Behavior | 点击 → 命令转换 |
| `ICollectionView` | CollectionViewSource | 分组 + 排序 + 过滤 |
| Prism 生命周期接口 | `INavigationAware` / `IDestructible` / `IRegionMemberLifetime` | 导航回调 + 清理 + KeepAlive=false |

### 7.1 View 绑定完整性

| XAML 绑定 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `ParseCommand` | `ParseCommand` | ✅ |
| `IsParseEnabled` | `IsParseEnabled` | ✅ |
| `ExportCommand` | `ExportCommand` | ✅ |
| `IsExportEnabled` | `IsExportEnabled` | ✅ |
| `StatusText` | `StatusText` | ✅ |
| `DropHintText`（左栏） | `DropHintText` | ✅ |
| `ExportedDropHintText`（中栏） | `ExportedDropHintText` | ✅ |
| `RteTypeDropHintText`（右栏） | `RteTypeDropHintText` | ✅ |
| `CddE2ExcelHintText`（代码生成栏） | `CddE2ExcelHintText` | ✅ |
| `DropFilesCommand`（左栏 Behavior） | `DropFilesCommand` | ✅ |
| `DropExportedFilesCommand`（中栏 Behavior） | `DropExportedFilesCommand` | ✅ |
| `DropRteTypeFilesCommand`（右栏 Behavior） | `DropRteTypeFilesCommand` | ✅ |
| `DropCddE2ExcelCommand`（代码生成） | `DropCddE2ExcelCommand` | ✅ |
| `GenerateCCodeCommand` | `GenerateCCodeCommand` | ✅ |
| `SaveCCodeCommand` | `SaveCCodeCommand` | ✅ |
| `IsGenerateEnabled` | `IsGenerateEnabled` | ✅ |
| `IsSaveCCodeEnabled` | `IsSaveCCodeEnabled` | ✅ |
| `GenerateStatusText` | `GenerateStatusText` | ✅ |
| `SignalRecordsView` | `SignalRecordsView` | ✅ |
| `RecordCountText` | `RecordCountText` | ✅ |
| DataGrid 列 `SignalType` / `InterfaceName` / `DataType` / `SpecialProcessing` / `DataTypeConsistent` | `SignalRecord.*` | ✅ |

---

## 八、文件清单

| 文件 | 行数 | 职责 |
|------|------|------|
| `ViewModels/Excel2NvmSignalViewModel.cs` | 738 | UI 状态管理 + 命令委托 |
| `Services/Excel/E2SignalPipelineService.cs` | ~140 | 管道编排 |
| `Services/Excel/E2PortRowBuilder.cs` | ~180 | E2PortRow 构建 + 占位合并 |
| `Services/Excel/E2SignalSorter.cs` | ~65 | 信号排序 |
| `Services/Excel/E2PreviousExportReader.cs` | ~110 | 上次导出表读取 |
| `Services/Excel/EPRMSignalParserService.cs` | ~600 | SignalList 解析 |
| `Services/Excel/RteTypeParserService.cs` | ~200 | Rte_Type.h 解析 |
| `Services/Excel/CddE2CodeGeneratorService.cs` | ~350 | .c 源码生成 |
| `Services/Excel/ClosedXmlExcelService.cs` | ~100 | 通用 Excel 导出 |
| `Services/Excel/Common/SignalRecord.cs` | ~55 | 解析信号模型 |
| `Services/Excel/Common/E2PortRow.cs` | ~25 | 导出行模型 |
| `Services/Excel/Common/PreviousE2Row.cs` | ~18 | 上次导出表行模型 |
| `Services/Excel/Common/CfgRow.cs` | ~16 | 只读配置行模型 |
| `Services/Excel/Common/E2PipelineResult.cs` | ~35 | 管道结果 DTO |
