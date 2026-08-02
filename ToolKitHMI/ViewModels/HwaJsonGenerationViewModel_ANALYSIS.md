# HwaJsonGenerationViewModel 架构分析

> 生成日期：2026-08-01
> 分析对象：`ToolKitHMI/ViewModels/HwaJsonGenerationViewModel.cs`
> 配套视图：`ToolKitHMI/Views/HwaJsonGenerationView.xaml`
> 依赖服务：`ILogService`、`IIoSourceParser`

---

## 一、功能总览

`HwaJsonGenerationViewModel` 是参数设置页面的 ViewModel，定位为 IO 配置生成工具。它实现"拖拽加载 `hwa_Io_test.c` 源文件 → 异步解析信号映射 → 生成 `input/output/analog.json` 配置文件"的完整链路。属于非持久化页面，切换视图时销毁，下次进入重新加载。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **文件加载** | 拖拽或浏览选择 `.c` 源文件，含大小校验 | `BrowseFileCommand`、`DropFilesCommand`、`LoadedFilePath`、`HasFile` |
| **异步解析** | 后台线程解析 C 源码，提取 Input/Output/ADC 信号映射 | `ParseCommand`、`HasResult`、`IsBusy` |
| **JSON 生成** | 生成 `input.json`/`output.json`/`analog.json` 三个配置文件 | `GenerateCommand` |
| **统计展示** | 信号数/帧数统计卡片 + 告警明细列表 | `InputSignalCount`、`OutputSignalCount`、`AdcSignalCount`、`WarningCount`、`Warnings` |
| **状态反馈** | 拖拽区提示与底部操作状态文字 | `DropHintText`、`StatusText` |

### 1.2 依赖注入关系

```
HwaJsonGenerationViewModel
├── ILogService        ← 日志服务（条件编译 ENABLE_LOG_SETTINGS 控制级别）
└── IIoSourceParser    ← IO 源码解析器（提取 Input/Output/ADC 信号映射）
```

---

## 二、生命周期与资源管理

### 2.1 持久化策略
- KeepAlive: `false`（非持久化页面）
- 生命周期: 导航期间
- 清理机制: `OnNavigatedFrom`（仅日志记录）+ `Destroy`（CTS 取消与释放、清理结果与告警）

### 2.2 资源释放

`Destroy()` 方法按 AGENTS.md §4.1 顺序释放：

1. 取消 CTS：`cts.Cancel()`，防御 `ObjectDisposedException`（M-20 修复）
2. 置空 `_cts` 引用
3. 释放 CTS：`cts.Dispose()`，防御 `ObjectDisposedException`
4. 清空 `_lastResult`（解除大对象引用）
5. 清空 `Warnings` 集合（try/catch 兜底）

释放顺序符合规范：先取消 → 再释放 CTS → 最后清理状态。无 Timer / Task 引用 / 观察者订阅需要释放。

---

## 三、核心命令与属性

### 3.1 命令列表

| 命令 | 功能 | CanExecute 条件 |
|------|------|----------------|
| `BrowseFileCommand` | 打开文件对话框选择 `.c` 文件 | 无（始终可用） |
| `DropFilesCommand<string[]>` | 处理拖拽文件数组，筛选首个 `.c` 文件 | 无（始终可用） |
| `ParseCommand` | 异步解析 `.c` 源文件 | `HasFile && !IsBusy`（ObservesProperty） |
| `GenerateCommand` | 生成三个 JSON 配置文件 | `HasResult && !IsBusy`（ObservesProperty） |

### 3.2 关键属性

| 属性 | 类型 | 用途 |
|------|------|------|
| `LoadedFilePath` | `string` | 已加载文件完整路径 |
| `LoadedFileName` | `string` | 已加载文件名（仅文件名） |
| `DropHintText` | `string` | 拖拽区提示文字 |
| `StatusText` | `string` | 底部状态文字 |
| `HasFile` | `bool` | 是否已加载文件 |
| `HasResult` | `bool` | 是否已成功解析 |
| `IsBusy` | `bool` | 解析/生成进行中 |
| `InputFrameCount` | `int` | 输入监控帧数 |
| `InputSignalCount` | `int` | 输入信号数 |
| `OutputFrameCount` | `int` | 输出监控帧数 |
| `OutputTestFrameCount` | `int` | 输出测试帧数 |
| `OutputSignalCount` | `int` | 输出信号数 |
| `AdcFrameCount` | `int` | ADC 监控帧数 |
| `AdcSignalCount` | `int` | ADC 信号数 |
| `WarningCount` | `int` | 告警数 |
| `Warnings` | `ObservableCollection<string>` | 告警明细列表 |

---

## 四、工作流详解

### 4.1 文件加载流程

```
用户拖拽 .c 文件 / 点击浏览
    │
    ▼
ExecuteDropFiles / ExecuteBrowseFile
    ├── 拖拽：遍历文件数组，取首个 .c 文件
    └── 浏览：OpenFileDialog（初始目录优先 LoadedFilePath 所在目录）
    │
    ▼
LoadFile(path)
    ├── ValidateFileSize → 超 10MB 抛 InvalidOperationException
    ├── 设置 LoadedFilePath / LoadedFileName
    ├── HasFile = true / HasResult = false
    ├── 更新 DropHintText（"已加载：xxx"）
    └── LogInfo 记录加载
    │
    └── 异常 → StatusText 显示错误 + LogError
```

**设计亮点**：10MB 文件大小上限（`MaxFileSizeBytes`）防止 OOM；拖拽与浏览复用同一 `LoadFile` 入口，逻辑统一。

### 4.2 异步解析流程

```
用户点击"解析 .c 文件"
    │
    ▼
ExecuteParseAsync()
    ├── 取消上一次未完成解析（_cts?.Cancel()）
    ├── 新建 CTS + 获取 Token
    ├── IsBusy = true / 清空 Warnings / StatusText = "解析中…"
    │
    ├── Task.Run 读取文件（File.ReadAllText, UTF8）
    ├── Task.Run 调用 _ioSourceParser.Parse(source, ct)
    │
    ├── 成功 → UpdateStatistics 更新统计 + HasResult = true
    ├── OperationCanceledException → "已取消解析" + LogInfo
    └── 其他异常 → "解析失败" + LogError + HasResult = false
    │
    └── finally: IsBusy = false
```

**设计亮点**：后台线程读取与解析避免阻塞 UI；取消上一次未完成解析实现竞态保护；`OperationCanceledException` 单独处理并向上传播符合规范。

### 4.3 JSON 生成流程

```
用户点击"生成 JSON"
    │
    ▼
ExecuteGenerateAsync()
    ├── 取消上一次未完成生成（_cts?.Cancel()）
    ├── 创建输出目录 {BaseDirectory}/Files
    │
    ├── Task.Run 后台执行
    │   ├── BuildInputConfig  → input.json
    │   ├── BuildOutputConfig → output.json
    │   └── BuildAnalogConfig → analog.json
    │   每个文件经 WriteJson 原子写盘：
    │     ├── JsonSerializer.Serialize（缩进 + 不转义中文）
    │     ├── 写入 .tmp 临时文件（UTF8 无 BOM）
    │     ├── ct.ThrowIfCancellationRequested()
    │     └── File.Replace / File.Move 原子替换
    │
    ├── 成功 → "已生成 3 个 JSON 至 {outputDir}"
    ├── OperationCanceledException → "已取消生成"
    └── 异常 → "生成失败" + LogError
    │
    └── finally: IsBusy = false
```

**设计亮点**：临时文件 + `File.Replace`/`File.Move` 原子写盘，避免写一半被中断造成损坏；`UTF8Encoding(false)` 无 BOM 编码；`UnsafeRelaxedJsonEscaping` 保留中文不转义；序列化前后各检查一次取消令牌。

---

## 五、线程安全与并发控制

| 场景 | 机制 | 说明 |
|------|------|------|
| 快速重复点击解析/生成 | `CTS.Cancel()` 取消上一次 | `_cts?.Cancel()` 后新建 CTS，避免并发执行 |
| 文件读取与解析 | `Task.Run` + `CancellationToken` | 后台线程执行，不阻塞 UI |
| JSON 序列化与写盘 | `Task.Run` + `CancellationToken` | 后台线程执行，序列化前后检查取消 |
| 命令可用性 | `ObservesProperty` | `ParseCommand` 观察 `HasFile`/`IsBusy`，`GenerateCommand` 观察 `HasResult`/`IsBusy` |
| UI 属性更新 | UI 线程上下文 | `await Task.Run(...)` 返回后在 UI 线程更新统计与状态 |
| 日志级别控制 | `[Conditional("ENABLE_LOG_SETTINGS")]` | `LogDebug`/`LogInfo`/`LogWarn` 受条件编译控制，`LogError` 始终生效 |

**UI 线程封送**：`Task.Run` 后的 `await` 回到 UI 上下文，`UpdateStatistics` 等在 UI 线程执行，无需手动 `Dispatcher.Invoke`。`OperationCanceledException` 按规范向上传播并由调用方捕获处理，未吞没。

---

## 六、与其他模块的交互

| 交互对象 | 方式 | 说明 |
|---------|------|------|
| `IIoSourceParser` | 服务调用 | 调用 `Parse(source, ct)` 解析 C 源码，返回 `ParsedIoResult` |
| `ILogService` | 日志输出 | 条件编译 `ENABLE_LOG_SETTINGS` 控制 Debug/Info/Warn 级别 |
| `DropZoneFileDropBehavior` | XAML Behavior 绑定 | 拖拽文件触发 `DropFilesCommand`，过滤 `.c` 扩展名 |
| `MouseLeftButtonDownCommandBehavior` | XAML Behavior 绑定 | 点击拖拽区触发 `BrowseFileCommand` |
| `Models`（`ParsedIoResult`/`InputFrameConfig` 等） | 数据传递 | 解析结果与 JSON 配置模型 |
| Prism 导航 | `INavigationAware` | `OnNavigatedTo`/`OnNavigatedFrom` 生命周期回调（当前仅日志） |
| `SettingsView.xaml` | 数据绑定 | `prism:ViewModelLocator.AutoWireViewModel="True"` 自动装配 |

**绑定完整性**：View 中绑定的所有属性（`ParseCommand`、`GenerateCommand`、`DropFilesCommand`、`BrowseFileCommand`、`StatusText`、`DropHintText`、`InputSignalCount`/`InputFrameCount`/`OutputSignalCount`/`OutputFrameCount`/`OutputTestFrameCount`/`AdcSignalCount`/`AdcFrameCount`/`WarningCount`、`Warnings`）在 ViewModel 中均有完整实现，无缺失。
