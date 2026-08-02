# HwaCodeGeneration 视图与 ViewModel 完整分析

---

## 1. 需求分析

### 1.1 核心功能需求

| 需求编号 | 需求描述 | 来源依据 |
|---------|---------|---------|
| REQ-001 | 支持拖拽加载多个 .h 头文件和 .c 源文件 | XAML 拖拽区 + DropZoneFileDropBehavior |
| REQ-002 | 支持点击浏览选择文件（OpenFileDialog） | BrowseFileCommand + MouseLeftButtonDownCommandBehavior |
| REQ-003 | 解析 C 头文件中的枚举类型（typedef enum） | ExecuteParseAsync + IHeaderParser |
| REQ-004 | 从 .c/.h 文件解析 DOUT_CONFIG 配置（判定 PWM 类型） | IDoutConfigParser + DoutConfigModel |
| REQ-005 | 按类别（Input/Output/AdcMcu/AdcMux）分类显示枚举成员 | DataGrid 类别列 + Category 属性 |
| REQ-006 | 支持搜索过滤枚举成员（按成员名模糊匹配） | SearchText + CollectionViewSource.Filter |
| REQ-007 | 支持类别筛选（Input/Output/Adc 复选框） | ShowInput/ShowOutput/ShowAdc + ApplyCategoryFilter |
| REQ-008 | 支持 CAN/CANFD 模式切换（影响代码生成格式） | IsCanFd + IBusStrategy |
| REQ-009 | 实时预览生成的代码行（与最终生成格式一致） | CodePreview 属性 + UpdateCodePreviews |
| REQ-010 | 根据勾选状态生成完整的 .c 测试代码文件 | ExecuteGenerate + IFunctionGenerator 链 |
| REQ-011 | 支持保存生成的代码到 .c 文件 | ExecuteSave + SaveFileDialog |

### 1.2 非功能需求

| 需求编号 | 需求描述 | 实现方式 |
|---------|---------|---------|
| NFR-001 | 大文件保护（防止 OOM） | MaxFileSizeBytes = 10MB + ValidateFileSize |
| NFR-002 | 解析过程不阻塞 UI | ExecuteParseAsync + Task.Run |
| NFR-003 | 命令按钮状态自动管理 | DelegateCommand.ObservesProperty |
| NFR-004 | 资源释放与内存泄漏防护 | Destroy() + 事件退订 |
| NFR-005 | 多文件拖拽支持（.h 和 .c 混合） | _loadedFiles + _loadedCFiles 分离存储 |

---

## 2. 功能设计

### 2.1 整体架构

```
┌─────────────────────────────────────────────────────────────────┐
│                      HwaCodeGenerationView.xaml                 │
│  ┌──────────────┐ ┌──────────────┐ ┌─────────────────────────┐  │
│  │ 拖拽区/Browse │ │ 筛选/搜索栏  │ │      DataGrid 成员列表   │  │
│  └──────┬───────┘ └──────┬───────┘ └────────────┬────────────┘  │
│         │                │                       │               │
│         ▼                ▼                       ▼               │
│  DropFilesCommand   SearchText          EnumMembers (OC)         │
│  BrowseFileCommand  ShowInput/Output/Adc   CategoryFilter        │
└──────────────────────────┬──────────────────────────────────────┘
                           │ DataContext
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│                  HwaCodeGenerationViewModel                     │
│  ┌──────────────────────────────────────────────────────────┐   │
│  │ 命令层: ParseCommand / GenerateCommand / SaveCommand      │   │
│  │        BrowseFileCommand / DropFilesCommand               │   │
│  └──────────────────────┬───────────────────────────────────┘   │
│                         ▼                                        │
│  ┌──────────────────────────────────────────────────────────┐   │
│  │ 业务逻辑层: LoadFiles / ExecuteParseAsync /              │   │
│  │             ExecuteGenerate / ExecuteSave                 │   │
│  └──────────────────────┬───────────────────────────────────┘   │
│                         ▼                                        │
│  ┌──────────────────────────────────────────────────────────┐   │
│  │ 服务层: IHeaderParser / IDoutConfigParser / ILogService  │   │
│  │         IFunctionGenerator[] (7个生成器)                  │   │
│  │         IBusStrategy (CanStrategy/CanFdStrategy)         │   │
│  └──────────────────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────────────────┘
```

### 2.2 代码生成器链（IFunctionGenerator）

| 生成器 | 功能 | 生成的 C 函数 | 触发条件 |
|-------|------|--------------|---------|
| GlobalDeclarationsGenerator | 全局声明（数组定义等） | - | 始终生成 |
| BitPackMonitorGenerator(Input) | Input 位打包监控函数 | InputMonitor() | 有 Input 成员勾选 |
| HwaTestInputGenerator | Input 测试函数 | HwaTestInput() | 有 Input 成员勾选 |
| BitPackMonitorGenerator(Output) | Output 位打包监控函数 | OutputMonitor() | 有 Output 成员勾选 |
| HwaTestOutputGenerator | Output 测试函数 | HwaTestOutput() | 有 Output 成员勾选 |
| HwaRxCalloutGenerator | 接收回调函数 | HwaRxCallout() | 有成员勾选 |
| AdcMonitorGenerator | ADC 监控函数 | AdcMonitor() | 有 AdcMcu/AdcMux 成员勾选 |

### 2.3 总线策略（IBusStrategy）

| 属性 | CAN 模式 | CANFD 模式 |
|-----|---------|-----------|
| BytesPerFrame | 8 | 64 |
| CanIdFlagSuffix | "" | " \| CANIF_FD_FLAG" |
| TypeName | "CAN" | "CANFD" |
| FrameLengthLabel | "CAN 8B" | "CANFD 64B" |

### 2.4 数据模型（EnumMemberModel）

| 属性 | 类型 | 说明 |
|-----|------|------|
| EnumTypeName | string | 所属枚举类型名称 |
| MemberName | string | 枚举成员名（C 标识符） |
| ExplicitValue | string? | 显式值（若有） |
| Category | MemberCategory? | 分类：Input/Output/AdcMcu/AdcMux |
| GlobalIndex | int | 同类内索引（用于位打包计算） |
| IsPwm | bool | 是否 PWM 类型输出（仅 Output） |
| DisplayIndex | int | UI 显示序号（GlobalIndex + 1） |
| IsSelected | bool | 是否选中生成代码 |
| CodePreview | string | 代码预览行 |

### 2.5 数据模型（DoutConfigModel）

| 属性 | 类型 | 说明 |
|-----|------|------|
| OutputIndex | string | 输出成员名（对应 OUTPUTS_ENUM 枚举成员） |
| OutputType | string | 输出类型宏（如 PWM_OUT / DIA5810x_OUT） |
| GrpName | string | 分组名（如 SA52106HHP_PWM1 / DIA5810x_PWM_OUT） |
| PortName | string | 端口名（芯片实例选择器） |
| PinIndex | string | 引脚索引（通道号） |
| ActiveLevel | string | 有效电平（H/L） |
| IsPwmType | bool | **判定是否 PWM 输出**：OutputType 或 GrpName 包含 "PWM" |
| IsPwmGroup | bool | GrpName 是否包含 "PWM"（用于 H-bridge 分组匹配） |

### 2.6 PWM 判断逻辑

**核心判定规则**：

| 判定条件 | 属性 | 用途 |
|---------|------|------|
| `IsPwmType` | `OutputType.Contains("PWM") \|\| GrpName.Contains("PWM")` | 判定 EnumMemberModel.IsPwm，影响代码生成格式 |
| `IsPwmGroup` | `GrpName.Contains("PWM")` | 用于 H-bridge 分组匹配（grpName 含 PWM 的成员为方向引脚） |

**新格式兼容说明**（支持 DIA5810x / DRV780X 等驱动芯片）：

```c
// 旧格式：OutputType 包含 PWM
{ SO_LED_PWM_OUT, PWM_OUT, SA52106HHP_PWM1, SA52106HHP_SEL_1, PwmConf_PwmChannel_0, H }

// 新格式：GrpName 包含 PWM，OutputType 不包含 PWM
{ SO_FR_WINDOW_UP_OUT, DIA5810x_OUT, DIA5810x_PWM_OUT, DIA5810xA_SEL_1, DIA5810xA_CHANNEL_1, H }
{ SO_DRIVER_DOOR_OPEN_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_1, H }
```

**H-bridge 分组逻辑**（HwaTestOutputGenerator）：

1. **方向引脚（H-bridge 组）**：`IsPwmGroup=true`（grpName 含 PWM），同一 grpName 下每 2 个成员组成一个独立的 H-bridge 组
2. **PWM 通道成员**：`IsPwm=true` 但不在 H-bridge 组中（扁平格式，每通道 1 字节）
3. **普通非 PWM**：`IsPwm=false` 且不在 H-bridge 组中（位打包格式）

**分组示例**（DRV780X 配置）：

```c
// 配置数据（grpName=DRV780X_PWM_OUT）
{SO_DRIVER_DOOR_OPEN_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_1, H},
{SO_DRIVER_DOOR_CLOSE_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_2, H},
{SO_PASSENGER_DOOR_CLOSE_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_3, H},
{SO_PASSENGER_DOOR_OPEN_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_4, H},
{SO_ELE_LOCK_DRIVE_N_OUT, DRV780X_OUT, 0, DR780X_SEL_1, DR780X_CHANNEL_5, H},  // grpName=0，不在 H-bridge 组
{SO_ELE_LOCK_DRIVE_P_OUT, DRV780X_OUT, 0, DR780X_SEL_1, DR780X_CHANNEL_6, H},  // grpName=0，不在 H-bridge 组
{SO_DRIVER_WIN_DOWN_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_7, H},
{SO_DRIVER_WIN_UP_OUT, DRV780X_OUT, DRV780X_PWM_OUT, DR780X_SEL_1, DR780X_CHANNEL_8, H},

// 生成 3 个独立的 H-bridge 组
组1: SO_DRIVER_DOOR_OPEN_OUT, SO_DRIVER_DOOR_CLOSE_OUT
组2: SO_PASSENGER_DOOR_CLOSE_OUT, SO_PASSENGER_DOOR_OPEN_OUT  
组3: SO_DRIVER_WIN_DOWN_OUT, SO_DRIVER_WIN_UP_OUT
```

**生成代码格式**（标准 H-bridge 分支）：

```c
if((g_u8_hwa_test_msg0[13]&0x02)>>1)
{
    HWA_SetOutput(SO_DRIVER_DOOR_OPEN_OUT, TLE9210X_LOW);
    HWA_SetOutput(SO_DRIVER_DOOR_CLOSE_OUT, TLE9210X_HIGH);
}
else if((g_u8_hwa_test_msg0[13]&0x04)>>2)  // 同字节，不跨字节！
{
    HWA_SetOutput(SO_DRIVER_DOOR_OPEN_OUT, TLE9210X_LOW);
    HWA_SetOutput(SO_DRIVER_DOOR_CLOSE_OUT, TLE9210X_HIGH);
}
else
{
    HWA_SetOutput(SO_DRIVER_DOOR_OPEN_OUT, TLE9210X_HIGHZ);
    HWA_SetOutput(SO_DRIVER_DOOR_CLOSE_OUT, TLE9210X_HIGHZ);
}
```

### 2.7 HwaTestOutputGenerator 内存布局（连续布局）

**设计原则**：按枚举声明顺序依次分配字节，PWM 输出独占完整字节，H-bridge 控制位不跨字节。

**内存布局示意**：

```
g_u8_hwa_test_msg0[0]&0x01   → 普通非 PWM 1
g_u8_hwa_test_msg0[0]&0x02   → 普通非 PWM 2
...
g_u8_hwa_test_msg0[0]&0x80   → 普通非 PWM 8
g_u8_hwa_test_msg0[1]        → PWM 通道 1（独占完整字节）
g_u8_hwa_test_msg0[2]&0x01   → 普通非 PWM 9（接着下一字节）
g_u8_hwa_test_msg0[2]&0x02   → 普通非 PWM 10
...
g_u8_hwa_test_msg0[6]&0x01   → 普通非 PWM N
g_u8_hwa_test_msg0[6]&0x02   → 普通非 PWM N+1
g_u8_hwa_test_msg0[7]        → PWM 通道 2（跳过剩余位，从完整字节开始）
g_u8_hwa_test_msg0[8]&0x01   → 普通非 PWM N+2
g_u8_hwa_test_msg0[8]&0x02   → H-bridge bit0（同字节，不跨字节）
g_u8_hwa_test_msg0[8]&0x04   → H-bridge bit1（同字节）
...
```

**分配规则**：

| 成员类型 | 分配方式 | 说明 |
|---------|---------|------|
| 普通非 PWM | 位打包 | 从当前位开始，位索引+1，满8位字节+1 |
| PWM 通道 | 整字节 | 先对齐到完整字节，然后占用1字节 |
| H-bridge | 2位 | 先对齐到完整字节或剩余位≥2位，占用2位，位索引+2 |

---

## 3. 调用关系

### 3.1 命令调用链

```
BrowseFileCommand
    └── ExecuteBrowseFile()
            └── LoadFiles(dlg.FileNames)
                    ├── _loadedFiles/_loadedCFiles 填充
                    ├── LoadedFilePath/LoadedFileName/DropHintText 更新
                    ├── EnumMembers.Clear() + 事件退订
                    └── HasFile = true

DropFilesCommand
    └── ExecuteDropFiles(string[] files)
            └── LoadFiles(files)  // 同上

ParseCommand
    └── ExecuteParseAsync()
            ├── IsBusy = true
            ├── 退订旧成员事件 + EnumMembers.Clear()
            ├── 预读 .h 文件内容（headerSources）
            ├── _doutConfigParser.Parse() → _doutConfigs/_doutConfigByName
            ├── Task.Run() 后台解析枚举
            │       └── _headerParser.ParseEnums() → allMembers
            ├── UI线程：Add allMembers + 订阅事件
            ├── UpdateCodePreviews() → 更新每行预览
            ├── ApplyCategoryFilter() → 应用筛选
            ├── RefreshCategoryCounts() → 更新计数
            └── IsBusy = false

GenerateCommand
    └── ExecuteGenerate()
            ├── EnumMembers.Where(m => m.IsSelected) → selected
            ├── GenerationContext 构建（成员快照 + 配置 + 总线策略）
            ├── foreach(_generators) → sb.Append(gen.Generate(ctx))
            └── GeneratedCode = sb.ToString()

SaveCommand
    └── ExecuteSave()
            ├── SaveFileDialog
            └── File.WriteAllText(dlg.FileName, GeneratedCode, UTF8)
```

### 3.2 属性变更触发链

```
IsCanFd 属性变更
    ├── _bus = new CanFdStrategy() / new CanStrategy()
    ├── GeneratedCode = string.Empty
    └── UpdateCodePreviews() → 更新所有成员的 CodePreview

ShowInput/ShowOutput/ShowAdc 属性变更
    ├── ToggleCategorySelection(category, value) → 同步成员 IsSelected
    └── ApplyCategoryFilter() → CollectionViewSource.Filter 更新

SearchText 属性变更
    └── ApplyCategoryFilter() → CollectionViewSource.Filter 更新

EnumMemberModel.IsSelected 属性变更
    ├── PropertyChanged 事件触发
    └── Member_PropertyChanged() → RefreshCategoryCounts()
            ├── 遍历 EnumMembers 统计计数
            ├── SelectedCount 更新
            └── 搜索框后提示实时更新
```

---

## 4. XAML 样式检查结果

### 4.1 样式定义概览（已优化）

| 样式 Key | TargetType | 使用位置 | 状态 |
|---------|-----------|---------|------|
| CardBorder | Border | DataGrid 外层容器 | ✅ 已使用 |
| PrimaryButton | Button | 解析枚举按钮 | ✅ 已使用 |
| GenerateButton | Button | 生成代码按钮 | ✅ 已使用（新增命名样式） |
| SuccessButton | Button | 保存 .c 文件按钮 | ✅ 已使用 |

### 4.2 已修复的冗余样式问题

| 问题 | 修复方式 | 状态 |
|-----|---------|------|
| `SecondaryButton` 未使用 | 已删除（原第52-82行） | ✅ 已修复 |
| `EnumRowHeaderStyle` 未使用 | 已删除（原第97-111行） | ✅ 已修复 |
| `EnumRowStyle` 未使用 | 已删除（原第113-146行） | ✅ 已修复 |
| `EnumCellStyle` 未使用 | 已删除（原第148-172行） | ✅ 已修复 |
| `EnumHeaderStyle` 未使用 | 已删除（原第174-206行） | ✅ 已修复 |
| 生成代码按钮内联样式 | 提取为 `GenerateButton` 命名样式 | ✅ 已修复 |

### 4.3 绑定关系验证

| XAML 绑定表达式 | ViewModel 属性/命令 | 状态 |
|----------------|-------------------|------|
| `{Binding ParseCommand}` | ParseCommand | ✅ 存在 |
| `{Binding GenerateCommand}` | GenerateCommand | ✅ 存在 |
| `{Binding SaveCommand}` | SaveCommand | ✅ 存在 |
| `{Binding DropFilesCommand}` | DropFilesCommand | ✅ 存在 |
| `{Binding BrowseFileCommand}` | BrowseFileCommand | ✅ 存在 |
| `{Binding StatusText}` | StatusText | ✅ 存在 |
| `{Binding DropHintText}` | DropHintText | ✅ 存在 |
| `{Binding ShowInput}` | ShowInput | ✅ 存在 |
| `{Binding ShowOutput}` | ShowOutput | ✅ 存在 |
| `{Binding ShowAdc}` | ShowAdc | ✅ 存在 |
| `{Binding IsCanFd}` | IsCanFd | ✅ 存在 |
| `{Binding SearchText}` | SearchText | ✅ 存在 |
| `{Binding SelectedCount}` | SelectedCount | ✅ 存在 |
| `{Binding EnumMembers.Count}` | EnumMembers.Count | ✅ 存在 |
| `{Binding EnumMembers}` | EnumMembers | ✅ 存在 |
| `{Binding IsSelected}` (DataGrid) | EnumMemberModel.IsSelected | ✅ 存在 |
| `{Binding DisplayIndex}` | EnumMemberModel.DisplayIndex | ✅ 存在 |
| `{Binding Category}` | EnumMemberModel.Category | ✅ 存在 |
| `{Binding EnumTypeName}` | EnumMemberModel.EnumTypeName | ✅ 存在 |
| `{Binding MemberName}` | EnumMemberModel.MemberName | ✅ 存在 |
| `{Binding IsPwm}` | EnumMemberModel.IsPwm | ✅ 存在 |
| `{Binding CodePreview}` | EnumMemberModel.CodePreview | ✅ 存在 |

---

## 5. ViewModel 分析结果

### 5.1 资源释放

| 释放点 | 实现 | 状态 |
|-------|------|------|
| Destroy() | 退订成员事件 + 清空集合 + 清空文件列表 | ✅ 完整 |
| LoadFiles() | 退订旧成员事件 + 清空 EnumMembers | ✅ 完整 |
| ExecuteParseAsync() | 退订旧成员事件 + 清空 EnumMembers | ✅ 完整 |
| _generators | List<IFunctionGenerator>，无需 Dispose | ✅ 无资源泄漏 |
| _bus | IBusStrategy 实现为 sealed class，无资源 | ✅ 无资源泄漏 |

**问题**: 无明显资源泄漏问题，Destroy() 实现完整。

### 5.2 边界处理

| 边界场景 | 处理方式 | 状态 |
|---------|---------|------|
| 空文件列表拖拽 | ExecuteDropFiles 检查 files == null \|\| Length == 0 | ✅ |
| 无效文件（非 .h/.c） | LoadFiles 中 Where 过滤 | ✅ |
| 文件不存在 | LoadFiles 中 File.Exists 检查 | ✅ |
| 大文件（>10MB） | ValidateFileSize 抛出异常 | ✅ |
| 无目标枚举 | HasEnums = false，命令自动禁用 | ✅ |
| 无勾选成员生成 | ExecuteGenerate 检查 selected.Count == 0 | ✅ |
| 无生成代码保存 | SaveCommand CanExecute 检查 GeneratedCode | ✅ |
| 解析异常 | try-catch 捕获，StatusText 显示错误 | ✅ |
| 单文件推断 TargetEnumName | InferTargetAndCategory 处理 | ✅ |
| H-bridge 控制位跨字节 | 检查 currentBitIdx > 6，跳到下一字节 | ✅ |
| PWM 与普通输出共用字节 | PWM 使用前检查 currentBitIdx > 0，跳到下一字节 | ✅ |

**问题**: 无明显边界处理缺陷。

### 5.3 硬编码与宏展开兼容性

| 格式 | 解析方式 | 状态 |
|------|---------|------|
| 硬编码格式 | DoutConfigParser.ParseHardcoded() — 正则匹配 c_s_DOUT_CONFIG 数组 | ✅ 兼容 |
| OUTPUTS_TABLE 宏格式 | DoutConfigParser.ParseOutputsTable() — 从 .h 文件提取 OUTPUTS_DEFINE() | ✅ 兼容 |
| 枚举 OUTPUTS_TABLE 占位符 | HeaderParser.ExpandOutputTablePlaceholder() — 在枚举定义中展开 | ✅ 兼容 |

**解析流程**：

```
DoutConfigParser.Parse(source, headerSources)
    │
    ├─[1] ParseHardcoded(source)
    │      → 正则匹配 c_s_DOUT_CONFIG[NUM_OF_OUTPUTS] = { {MEMBER, TYPE, ...}, ... }
    │      → 匹配成功则返回
    │
    └─[2] source.Contains("OUTPUTS_TABLE")
           └─ ParseOutputsTable(headerSources)
                  → 遍历所有 .h 文件
                  → 正则匹配 OUTPUTS_DEFINE(X, TYPE, GRP, PORT, PIN, LEVEL)
                  → 跳过 #define 声明行
                  → 去重（首次出现为准）

HeaderParser.ParseEnums(source, target, category, startIndex)
    │
    └─ ExpandOutputTablePlaceholder(source)
           → 扫描 OUTPUTS_DEFINE(X, ...) 调用
           → 在 enum { ... } 块内将 OUTPUTS_TABLE 替换为成员名列表
```

### 5.4 逻辑 Bug 分析（已修复）

| 检查项 | 分析结果 | 状态 |
|-------|---------|------|
| **CategoryToMode null 处理** | 当 category 为 null 时抛出 ArgumentException。已修复：增加 `null => GenMode.Input` 分支 | ✅ 已修复 |
| **BuildMemberLine 方法** | 该方法定义但未被调用。已修复：已删除此冗余方法 | ✅ 已修复 |
| **ExecuteGenerate 状态更新** | 显示的是 `selected.Count`（勾选数量）。已修复：状态文本同时显示勾选数量和代码行数 | ✅ 已修复 |
| **状态文本实时更新** | StatusText 未随 checkbox 勾选实时变化。已修复：新增 `SelectedCount` 属性，搜索框后提示实时更新 | ✅ 已修复 |
| **类别筛选同步选中状态** | ShowInput/ShowOutput/ShowAdc 切换时未同步成员 IsSelected。已修复：新增 `ToggleCategorySelection()` | ✅ 已修复 |
| **H-bridge 控制位跨字节** | bit0 和 bit1 可能跨不同字节，导致调试控制时输出不符合预期。已修复：检查 currentBitIdx > 6 时跳到下一字节 | ✅ 已修复 |
| **PWM 与普通输出共用字节** | PWM 输出直接使用当前字节，可能与普通输出共用。已修复：PWM 使用前检查并对齐到完整字节 | ✅ 已修复 |
| **H-bridge 组顺序** | hBridgeGroups 未按枚举声明顺序排序。已修复：按组第一个成员的 GlobalIndex 排序 | ✅ 已修复 |
| **代码生成顺序** | 按组类型分块生成，而非按枚举声明顺序。已修复：重构为按枚举声明顺序遍历成员 | ✅ 已修复 |
| **else if 分支顺序** | TLE9210X_HIGH 在 TLE9210X_LOW 之前。已修复：倒序遍历 dirMembers | ✅ 已修复 |
| **控制位起始位置错误** | ctrlBitPos 从 plainNonPwmMembers.Count 开始，导致索引过大。已修复：从 0 开始 | ✅ 已修复 |

---

## 6. 总结

### 6.1 功能完整性

HwaCodeGeneration 模块实现了完整的头文件枚举解析和代码生成功能：

- ✅ 文件加载（拖拽 + 浏览）
- ✅ 多文件支持（.h + .c 混合）
- ✅ 枚举解析（按类别分类）
- ✅ DOUT_CONFIG 解析（PWM 判定，兼容硬编码和宏展开格式）
- ✅ 搜索过滤 + 类别筛选
- ✅ CAN/CANFD 模式切换
- ✅ 代码预览（实时同步）
- ✅ 代码生成（7个生成器链式调用）
- ✅ 文件保存

### 6.2 架构设计评价

- **MVVM 模式**：ViewModel 与 View 完全分离，无代码隐藏
- **策略模式**：IBusStrategy 封装 CAN/CANFD 差异，符合开闭原则
- **生成器模式**：IFunctionGenerator 链编排代码生成，易于扩展
- **依赖注入**：服务通过构造函数注入，便于测试和替换

### 6.3 已完成优化项

| 优化项 | 修复方式 | 状态 |
|-------|---------|------|
| 删除未使用的 XAML 样式 | 删除 `SecondaryButton`、`EnumRowHeaderStyle`、`EnumRowStyle`、`EnumCellStyle`、`EnumHeaderStyle` | ✅ 已完成 |
| 删除未使用的 ViewModel 方法 | 删除 `BuildMemberLine` 方法 | ✅ 已完成 |
| CategoryToMode null 处理 | 增加 `null => GenMode.Input` 分支 | ✅ 已完成 |
| ExecuteGenerate 状态文本 | 显示勾选数量和代码行数 | ✅ 已完成 |
| 样式规范化 | 将生成代码按钮内联样式提取为 `GenerateButton` 命名样式 | ✅ 已完成 |
| 类别筛选同步选中状态 | 新增 `ToggleCategorySelection()` 方法 | ✅ 已完成 |
| 搜索框后提示实时更新 | 新增 `SelectedCount` 属性 | ✅ 已完成 |
| H-bridge 控制位不跨字节 | 检查 currentBitIdx > 6 时跳到下一字节 | ✅ 已完成 |
| PWM 与普通输出不共用字节 | PWM 使用前检查并对齐到完整字节 | ✅ 已完成 |
| 代码生成顺序按枚举声明顺序 | 重构为按枚举声明顺序遍历成员 | ✅ 已完成 |
| else if 分支顺序调整 | 倒序遍历 dirMembers，TLE9210X_HIGH 在 TLE9210X_LOW 之后 | ✅ 已完成 |
| 控制位起始位置修正 | ctrlBitPos 从 0 开始 | ✅ 已完成 |

### 6.4 剩余待优化项

1. **Category 排序**：DataGrid 类别列的 `SortMemberPath="Category"` 使用的是 `MemberCategory?` 枚举类型，排序可能不符合预期，建议使用字符串形式的 Category。

---

## 7. HwaTestOutputGenerator 关键修复汇总

| 修复项 | 问题描述 | 修复方案 |
|-------|---------|---------|
| 内存布局 | 分段式布局，PWM 在开头，普通输出在末尾 | 重构为连续布局，按枚举顺序依次分配 |
| PWM 与普通输出冲突 | PWM 输出与普通输出共用字节 | PWM 使用前检查并对齐到完整字节 |
| H-bridge 控制位跨字节 | bit0 和 bit1 可能跨不同字节 | 检查 currentBitIdx > 6 时跳到下一字节 |
| H-bridge 组顺序 | 组顺序不是按枚举声明顺序 | 按组第一个成员的 GlobalIndex 排序 |
| else if 分支顺序 | TLE9210X_HIGH 在 TLE9210X_LOW 之前 | 倒序遍历 dirMembers |
| 控制位起始位置 | ctrlBitPos 从 plainNonPwmMembers.Count 开始 | 从 0 开始 |
| CANFD 切换不清空代码 | 切换 CANFD 时旧代码仍显示 | IsCanFd setter 中清空 GeneratedCode |