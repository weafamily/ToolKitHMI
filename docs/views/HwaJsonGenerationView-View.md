# HwaJsonGenerationView 规格文档（测试 JSON 文件生成 / IO 源→JSON 配置生成页）

> 视图：`Allinone/Views/HwaJsonGenerationView.xaml`（245 行）
> ViewModel：`Allinone/ViewModels/HwaJsonGenerationViewModel.cs`（539 行）
> 导航注册：`App.xaml.cs:433` `containerRegistry.RegisterForNavigation<HwaJsonGenerationView, HwaJsonGenerationViewModel>()`
> 本文档把该 View + ViewModel 视为一个独立应用，作为全功能自动化测试的规格依据；所有结论均标注代码出处（`文件:行号`）。

---

## 1. 需求规格

### 1.1 视图职责（一句话）

加载 `hwa_Io_test.c` 源文件，用正则解析 4 类 IO 映射模式（InputMonitor / OutputMonitor / HWA_vTestOutput / AdcMonitor），展示统计与告警，并原子写出 `input.json` / `output.json` / `analog.json` 三份测试配置。

### 1.2 用户场景（Use Case）

| 编号 | 场景 | 交互入口 | 代码位置 |
|---|---|---|---|
| UC-01 | 拖拽 `.c` 源文件到蓝色拖拽区 | `DropFilesCommand`（`AllowedExtensions=".c"`） | `HwaJsonGenerationView.xaml:141`、`HwaJsonGenerationViewModel.cs:182` |
| UC-02 | 点击拖拽区，用文件对话框浏览选择 `.c` | `BrowseFileCommand` | `HwaJsonGenerationView.xaml:143`、VM `166` |
| UC-03 | 点击「解析 .c 文件」后台读文件 + 后台解析，刷新 4 张统计卡片与告警列表 | `ParseCommand` | `HwaJsonGenerationView.xaml:120`、VM `223` |
| UC-04 | 点击「生成 JSON」在 `<BaseDirectory>\Files` 下原子写出 3 个 JSON | `GenerateCommand` | `HwaJsonGenerationView.xaml:121`、VM `273` |
| UC-05 | 查看解析告警明细（Consolas 等宽列表，红色文本） | `Warnings` 绑定 | `HwaJsonGenerationView.xaml:230`-`241`、VM `155` |
| UC-06 | 加载超过 10 MB 的 `.c` 文件被拒绝并提示 | `ValidateFileSize` | VM `207`、`500`-`505` |
| UC-07 | 解析/生成进行中，浏览与拖拽换文件被禁用 | 命令谓词 `!IsBusy` | VM `80`-`83` |
| UC-08 | 导航离开页面后 ViewModel 被销毁并取消进行中的任务 | `Destroy` | VM `517`、`524`-`537` |

### 1.3 功能清单

| # | 功能 | 触发 | 前置条件 | 结果（可观测） | 代码位置 |
|---|---|---|---|---|---|
| F-01 | 拖拽加载 | 拖入文件 | `!IsBusy`，含 `.c` 后缀项 | 取第一个 `.c`；`DropHintText="已加载：{文件名}"`；`StatusText="文件已加载 — 点击「解析 .c 文件」开始解析"` | VM `182`-`201`、`212`-`213` |
| F-02 | 拖拽非 `.c` | 拖入无 `.c` 的文件 | `!IsBusy` | `StatusText="仅支持 .c 源文件"`；`HasFile` 不变 | VM `197`-`200` |
| F-03 | 浏览加载 | 点击拖拽区 | `!IsBusy` | 对话框初始目录为上次文件所在目录，缺失时回落桌面 | VM `166`-`180` |
| F-04 | 大小校验 | 加载任意文件 | — | >10 MB 抛异常并被捕获 → `StatusText="加载失败：文件大小 X.X MB 超过限制 10 MB"`；`HasFile` 保持原值 | VM `207`、`500`-`505`、`216`-`220` |
| F-05 | 解析 | 「解析 .c 文件」 | `HasFile && !IsBusy` | 4 张卡片数值刷新、告警列表填充、`HasResult=true`、`StatusText="解析完成 — Input n 项 / Output n 项 / ADC n 项"` | VM `223`-`271` |
| F-06 | 生成 JSON | 「生成 JSON」 | `HasResult && !IsBusy` | `Files` 目录下写出 3 个 JSON；`StatusText="已生成 3 个 JSON 至 {outputDir}"` | VM `273`-`329` |
| F-07 | 忙态互斥 | 解析/生成期间 | — | 4 个命令 `CanExecute` 均为 false | VM `80`-`89` |
| F-08 | 换文件失效结果 | 加载新文件 | 已解析过 | `HasResult=false` → 生成按钮禁用（`_lastResult` 保留但不可用） | VM `211` |
| F-09 | 取消 | 导航离开/销毁 | 任务进行中 | CTS Cancel + Dispose，`_lastResult=null`，`Warnings` 清空 | VM `524`-`537` |
| F-10 | 统计展示 | 解析完成 | — | Input/Output/ADC/告警 4 张卡片 + 帧数副标题 | `HwaJsonGenerationView.xaml:169`-`216` |

### 1.4 非功能需求

| 类别 | 要求 | 实现事实 |
|---|---|---|
| 文件上限 | 单文件 10 MB，防 OOM | `MaxFileSizeBytes = 10*1024*1024`（VM `43`）；`ValidateFileSize` 在**加载时**校验（VM `500`-`505`），而非解析时 |
| 取消 | 解析读文件、解析计算、生成写盘均可取消 | `Task.Run(..., ct)`（VM `241`、`245`、`298`）；`ct.ThrowIfCancellationRequested()`（VM `485`、`490`）；解析器内每个函数前检查（`IoSourceParser.cs:157`） |
| 性能 | UI 线程不做文件 IO 与正则解析 | 读文件与解析都在 `Task.Run` 内（VM `241`-`246`）；全部正则 `RegexOptions.Compiled`（`IoSourceParser.cs:25`-`103`） |
| 写盘安全 | 临时文件 + 原子替换，避免半写损坏 | `WriteJsonAsync`：写 `path + ".tmp"` → `File.Replace` 或 `File.Move`（VM `482`-`496`） |
| 编码 | JSON 以 UTF-8 无 BOM 写出，中文不转义 | `new UTF8Encoding(false)`（VM `489`）、`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`（VM `49`）；源文件按 `Encoding.UTF8` 读取（VM `242`） |
| 容错 | 解析异常不清空已解析部分（部分成功语义） | `IoSourceParser.Parse` 末端防线把未知异常转告警（`IoSourceParser.cs:121`-`126`） |
| 日志 | 独立条件编译符号 `ENABLE_LOG_HWAJSON` | VM `33`-`38`；`Allinone.csproj:8` |
| 异常处理 | 命令内 `try/catch`，`OperationCanceledException` 单独分支 | VM `256`-`266`、`316`-`324` |

---

## 2. 设计

### 2.1 MVVM 结构

```
HwaJsonGenerationView.xaml (AutoWireViewModel=True, xaml:7)
    │  Row0 标题 + 「解析 .c 文件」「生成 JSON」按钮 + StatusText
    │  Row1 拖拽区（DropZoneFileDropBehavior .c / MouseLeftButtonDownCommandBehavior）
    │  Row2 UniformGrid 4 张统计卡片（Input / Output / ADC / 告警）
    │  Row3 告警明细 ListBox（ItemsSource=Warnings）
    ▼
HwaJsonGenerationViewModel (BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime — VM:25)
    ├── IIoSourceParser  纯函数式解析（string source → ParsedIoResult）
    └── ILogService      分级日志
```

**View 层事实**：两个按钮**未绑定 `IsEnabled`**（`xaml:120`-`121`），使能完全由命令谓词 + `ObservesProperty` 驱动（VM `84`-`89`），与 Excel2Nvm 页的 `IsEnabled` 绑定风格相反——自动化测试应直接断言 `ParseCommand.CanExecute()` / `GenerateCommand.CanExecute()`。

**View 层事实：`Run.Text` 的绑定须显式 `Mode=OneWay`**——统计卡片内的 `<Run Text="{Binding InputFrameCount, Mode=OneWay}" />`（`xaml:178`、`:190`、`:192`、`:204`）。依据：`Run.Text` 的依赖属性元数据 `BindsTwoWayByDefault=True`（`TextBlock.Text` 为 `False`），省略 Mode 时默认按 TwoWay 建立绑定；绑到只读属性会在 XAML 加载阶段抛 `InvalidOperationException`（输入数据页悬浮徽标即因此报错），绑到可写属性虽不报错但语义错误——`Run` 不可编辑，不存在写回。故按 AGENTS 绑定模式优先级（`OneTime` > `OneWay` > `TwoWay`）显式声明 `OneWay`。此处不用 `OneTime`：统计值在重新解析/生成后会变化，需持续同步。

### 2.2 状态管理

| 类型 | 成员 | 初值 | 位置 |
|---|---|---|---|
| 文件状态 | `LoadedFilePath` / `LoadedFileName` | `string.Empty` | VM `54`-`55`、`104`、`111` |
| 文件状态 | `HasFile` | `false`；`LoadFile` 成功置 true | VM `57`、`125`、`210` |
| 结果状态 | `HasResult` | `false`；解析成功置 true，`LoadFile` 置 false，解析异常置 false | VM `58`、`132`、`211`、`252`、`265` |
| 忙状态 | `IsBusy` | `false`；解析/生成入口置 true，`finally` 复位 | VM `59`、`139`、`234`、`269`、`284`、`327` |
| 提示 | `DropHintText` | `"将 .c 源文件拖拽到此区域"` | VM `53`、`97` |
| 状态 | `StatusText` | `"就绪 — 请拖入 .c 源文件"` | VM `56`、`118` |
| 统计 | `InputFrameCount` / `InputSignalCount` / `OutputFrameCount` / `OutputTestFrameCount` / `OutputSignalCount` / `AdcFrameCount` / `AdcSignalCount` / `WarningCount` | 0 | VM `61`-`68`、`145`-`152` |
| 集合 | `Warnings` | 空 `ObservableCollection<string>` | VM `155` |

**命令 CanExecute 矩阵**（VM `80`-`89`）：

| 命令 | 谓词 | ObservesProperty |
|---|---|---|
| `BrowseFileCommand` | `!IsBusy` | `IsBusy` |
| `DropFilesCommand` | `_ => !IsBusy` | `IsBusy` |
| `ParseCommand` | `HasFile && !IsBusy` | `HasFile`、`IsBusy` |
| `GenerateCommand` | `HasResult && !IsBusy` | `HasResult`、`IsBusy` |

### 2.3 依赖注入

| 注入接口 | 实现 | 注册位置 | 生命周期 |
|---|---|---|---|
| `ILogService` | `LogService` | `App.xaml.cs:360` | Singleton |
| `IIoSourceParser` | `IoSourceParser` | `App.xaml.cs:381` | Singleton |

两个参数均 `?? throw new ArgumentNullException`（VM `75`-`76`）；构造体内仅做字段赋值、4 个命令初始化与一条 Debug 日志（VM `78`-`91`），无业务逻辑、无后台任务，符合 AGENTS §2.4。

### 2.4 生命周期

| 阶段 | 行为 | 位置 |
|---|---|---|
| `OnNavigatedTo` | 仅 Info 日志“页面激活” | VM `509`-`512` |
| `IsNavigationTarget` | 恒 `true` | VM `514` |
| `KeepAlive` | `false` —— 工具页，切换视图即销毁 | VM `517` |
| `OnNavigatedFrom` | **仅记录 Info 日志，不取消任务** | VM `519`-`522` |
| `Destroy` | 先 `Cancel` 再 `Dispose`（各自防御 `ObjectDisposedException`）→ `_lastResult=null` → `Warnings.Clear()` | VM `524`-`537` |

> 差异说明：Excel2Nvm 页在 `OnNavigatedFrom` 即 `Cancel`（`Excel2NvmSignalViewModel.cs:815`），本页把取消集中在 `Destroy`。由于 `KeepAlive=false`，导航离开会触发 Region 成员移除并调用 `Destroy`，最终仍能取消；但在 `OnNavigatedFrom` 与 `Destroy` 之间存在短暂窗口，任务仍在运行。测试需以 `Destroy()` 作为取消触发点。

### 2.5 关键 OOP 设计决策

| 决策 | 语义 | 代码依据 |
|---|---|---|
| **纯函数式解析器** | `IIoSourceParser.Parse(string source, ct)` 只吃字符串、不碰文件系统，文件读取留在 ViewModel | `IIoSourceParser.cs:18`、VM `241`-`246` |
| **解析中禁用换文件（P1-9）** | Browse/Drop 命令谓词含 `!IsBusy`，防止解析续体把旧文件结果灌入新文件 UI | VM `78`-`83` |
| **CTS 替换先取消后释放（P2-16）** | 新建 CTS → 赋值字段 → `Cancel` 旧实例 → `Dispose` 旧实例（各自 try/catch） | VM `227`-`232`、`277`-`282` |
| **单一 CTS 服务两条流水线** | 解析与生成共用 `_cts`，后启动者取消前者；命令互斥（`!IsBusy`）使 UI 路径不会真正重叠 | VM `29`、`228`、`278` |
| **原子文件写** | 先写 `.tmp`，存在目标则 `File.Replace`，否则 `File.Move`；序列化后与写盘后各检查一次取消 | VM `482`-`496` |
| **静态构建函数** | `BuildInputConfig` / `BuildOutputConfig` / `BuildAnalogConfig` 为 `private static`，无实例状态依赖，纯映射 | VM `351`、`388`、`442` |
| **负索引归零** | 输出信号缺失位置（`-1`）在序列化时钳制为 0，保证 JSON 消费端不必处理负值 | VM `430`-`434` |
| **部分成功语义** | 解析器内层异常转 `Warnings` 并返回已解析部分，UI 仍显示统计 | `IoSourceParser.cs:121`-`126`、`149`-`150` |
| **加载即校验大小** | 10 MB 判定在 `LoadFile` 阶段拦截，解析阶段不再重复校验 | VM `207`、`500`-`505` |
| **日志符号独立（P2-16）** | 从复用 `ENABLE_LOG_SETTINGS` 改为独立 `ENABLE_LOG_HWAJSON` | VM `32`-`38` |

> 遗留事实：日志消息前缀仍为 `[SettingsViewModel]`（VM `214`、`219`、`254`、`259`、`264`、`314`、`323`），该页由旧 SettingsView 演化而来；日志断言用例需按此前缀匹配。

---

## 3. 详细设计与模块划分

### 3.1 模块清单

| 模块 | 文件 | 职责 | 关键成员 |
|---|---|---|---|
| 视图 | `Views/HwaJsonGenerationView.xaml` | 标题/按钮/拖拽区/统计卡片/告警列表 4 行布局 | `xaml:107`、`130`、`169`、`219` |
| ViewModel | `ViewModels/HwaJsonGenerationViewModel.cs` | 文件加载、解析编排、统计映射、JSON 构建与原子写 | `223`、`273`、`333`、`482` |
| 解析器 | `Services/HwaIoGen/IoSourceParser.cs` | 注释剥离、数组声明、PDU 映射、函数切分、4 模式匹配、输出信号合并 | `108`、`133`、`603` |
| 解析契约 | `Services/HwaIoGen/IIoSourceParser.cs` | `Parse(source, ct)` 单方法接口 | `18` |
| 中间模型 | `Models/ParsedIoResultModel.cs` | `ParsedIoResult` + `ParsedFrameInfo` / `ParsedTestFrameInfo` / `ParsedSignalInfo` / `ParsedOutputSignal` / `ParsedAdcSignal` | `9`、`39`、`52`、`60`、`71`、`84` |
| JSON 模型 | `Models/InputSignalConfigModel.cs` | `InputFrameConfig` / `InputFrameInfo` / `InputSignalConfig` | `9`、`31`、`62` |
| JSON 模型 | `Models/OutputSignalConfigModel.cs` | `OutputFrameConfig` / `OutputTestFrameInfo` / `OutputFrameInfo` / `OutputSignalConfig` | `10`、`36`、`60`、`84` |
| JSON 模型 | `Models/AnalogSignalConfigModel.cs` | `AnalogFrameConfig` / `AnalogSignalConfig` | `10`、`32` |
| 拖拽行为 | `Behaviors/DropZoneFileDropBehavior.cs` | 按 `AllowedExtensions` 过滤后以 `string[]` 执行命令；`DragOver` 反馈 Copy/None | `88`-`131` |

### 3.2 关键方法流程

#### 3.2.1 `LoadFile(string path)`（VM `203`-`221`）

1. `ValidateFileSize(path)`：`FileInfo.Length > 10 MB` 抛 `InvalidOperationException`（VM `500`-`505`）；
2. 赋值 `LoadedFilePath` / `LoadedFileName`，`HasFile=true`，`HasResult=false`（旧结果不可再生成）；
3. `DropHintText="已加载：{名}"`，`StatusText="文件已加载 — 点击「解析 .c 文件」开始解析"`；
4. 异常路径：`StatusText="加载失败：{msg}"` + Error 日志，`HasFile`/`HasResult` 不被修改。

#### 3.2.2 `ExecuteParseAsync()`（VM `223`-`271`）

| 步骤 | 内容 | 代码 |
|---|---|---|
| ① 守卫 | `!HasFile \|\| LoadedFilePath` 空 → 直接返回 | `225` |
| ② CTS 换代 | 新建 CTS 赋值 → 取消旧 → 释放旧 → 取 token | `227`-`232` |
| ③ 进入忙态 | `IsBusy=true`；`StatusText="解析中…"`；`Warnings.Clear()` | `234`-`236` |
| ④ 后台读文件 | `await Task.Run(() => File.ReadAllText(LoadedFilePath, Encoding.UTF8), ct)` | `241`-`242` |
| ⑤ 后台解析 | `await Task.Run(() => _ioSourceParser.Parse(source, ct), ct)` | `245`-`246` |
| ⑥ 应用结果 | `_lastResult = result`；`UpdateStatistics(result)`；`HasResult=true`；`StatusText` 输出三类计数 | `248`-`254` |
| 取消 | `StatusText="已取消解析"` + Info 日志 | `256`-`260` |
| 异常 | `StatusText="解析失败：{msg}"`；`HasResult=false`；Error 日志 | `261`-`266` |
| 收尾 | `finally { IsBusy = false; }` | `267`-`270` |

解析器内部（`IoSourceParser.cs:108`-`180`）：剥离注释（`114`）→ 提取数组声明 `UINT8 name[N]`（`136`、`68`-`70`）→ 提取测试帧 CanId + 关联数组（`139`，`memcpy(g_u8_hwa_test_msgN,`）→ 全局 PDU 映射 `s_pduInfo.sdu/id`（`145`）→ 按 `void Name(void) {` 切分函数（`148`，未闭合按文件尾截取并告警 `150`）→ 按函数名分发 `InputMonitor` / `OutputMonitor` / `HWA_vTestOutput` / `AdcMonitor`（`159`-`173`，每个函数前检查取消 `157`）→ `MergeOutputSignals`（`177`，移除 `TestByteIdx==-1` 的信号并告警 `611`）。

四类模式的正则锚点（`IoSourceParser.cs:25`-`63`）：

| 模式 | 源码形态 | 落到 |
|---|---|---|
| InputMonitor | `s_au8_inputData{N}[b] \|= HWA_GetInput(ENUM) << bit;` | `InputSignals` + `InputFrames` |
| OutputMonitor（普通） | `s_au8_outputData{N}[b] \|= HWA_GetOutputStatus(ENUM) << bit;` | `OutputSignals`（Monitor 位置）；`IsPwm` 不由该形态决定 |
| OutputMonitor（三元归一化） | `s_au8_outputData{N}[b] \|= ((HWA_GetOutputStatus(ENUM)>0)?1:0) << bit;` | 同上——三元是「PWM 类 + `L9305_POINT_OUT`」的 getter 形态，**不代表 PWM**；`IsPwm` 由 `HWA_vTestOutput` 形态给出 |
| HWA_vTestOutput（PWM） | `HWA_SetOutput(ENUM, g_u8_hwa_test_msg{N}[b]);` | `OutputSignals`（Test 位置，`TestBitOffset=0`）；整字节传值 → `IsPwm=true` |
| HWA_vTestOutput（DIG） | `HWA_SetOutput(ENUM, (g_u8_hwa_test_msg{N}[b]&0xMM)>>bit);` | 同上（含位偏移）；掩码位解包 → `IsPwm=false` |
| HWA_vTestOutput（H 桥三态组） | `if((msg{N}[b]&0xMM)>>bit0){HWA_SetOutput(E0,TLE9210X_LOW);HWA_SetOutput(E1,TLE9210X_HIGH);} else if(...>>bit1){...} else {...TLE9210X_HIGHZ...}` | `OutputSignals`（Test 位置）：`if` 条件取 `frame/byte/bit0`、`else if` 条件取 `bit1`；`if` 分支体按电平落位（`TLE9210X_LOW→bit0`、`TLE9210X_HIGH→bit1`）；组内成员各占 1 bit → `IsPwm=false`；`TLE9210X_HIGHZ` 的 `else` 分支不参与位置推导（`IoSourceParser.cs:57`-`79`、`508`-`534`） |
| AdcMonitor（MCU） | `s_au8_AdcData{N}[b] = HWA_GetAnalogMcuData(ENUM);` | `AdcSignals`，`AdcType="MCU"` |
| AdcMonitor（MUX） | `s_au8_AdcData{N}[b] = HWA_GetAnalogMuxData(AN_MUX_x, MUX_CHy);` | `AdcSignals`，`EnumId="AN_MUX_x,MUX_CHy"`，`AdcType="MUX"` |

#### 3.2.3 `UpdateStatistics(ParsedIoResult r)`（VM `333`-`347`）

按序赋值 8 个计数（`InputFrames.Count`、`InputSignals.Count`、`OutputMonitorFrames.Count`、`OutputTestFrames.Count`、`OutputSignals.Count`、`AdcFrames.Count`、`AdcSignals.Count`、`Warnings.Count`），随后清空并逐条搬运告警到 `Warnings` 集合（运行在解析续体所在线程，UI 上下文）。

#### 3.2.4 `ExecuteGenerateAsync()`（VM `273`-`329`）

1. `_lastResult == null` → 直接返回（`275`）；
2. CTS 换代（与解析一致，`277`-`282`）；`IsBusy=true`；`StatusText="生成 JSON 中…"`；
3. `outputDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files")`，`Directory.CreateDirectory(outputDir)`（UI 线程执行，`289`-`290`）；
4. 取 `sourceFileName = LoadedFileName`、`now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")`（`292`-`293`）；
5. `await Task.Run(async () => { ... }, ct)` 内依次构建并写出 `input.json`、`output.json`、`analog.json`（`298`-`311`）；
6. 成功：`StatusText="已生成 3 个 JSON 至 {outputDir}"` + Info 日志（`313`-`314`）；
7. 取消：`StatusText="已取消生成"`（`316`-`319`）；其他异常：`StatusText="生成失败：{msg}"` + Error 日志（`320`-`324`）；`finally` 复位 `IsBusy`（`325`-`328`）。

#### 3.2.5 `WriteJsonAsync<T>(path, data, ct)` —— 原子写（VM `482`-`496`）

```
json = JsonSerializer.Serialize(data, _jsonWriteOptions)   // WriteIndented, 原样属性名, 宽松转义
ct.ThrowIfCancellationRequested()
tmp  = path + ".tmp"
await File.WriteAllTextAsync(tmp, json, new UTF8Encoding(false), ct)   // UTF-8 无 BOM
ct.ThrowIfCancellationRequested()
File.Exists(path) ? File.Replace(tmp, path, null) : File.Move(tmp, path)
```

注意：两处取消检查发生在替换之前，取消时 `.tmp` 文件可能残留（无清理逻辑），测试需覆盖该残留断言。

### 3.3 模块依赖图

```
HwaJsonGenerationView.xaml
   ├─ DropZoneFileDropBehavior(".c") ─→ DropFilesCommand
   ├─ MouseLeftButtonDownCommandBehavior ─→ BrowseFileCommand
   └─(Binding)→ HwaJsonGenerationViewModel
                     ├─→ IIoSourceParser ─→ (纯正则解析) ─→ ParsedIoResult
                     ├─→ ILogService
                     └─→ System.IO / System.Text.Json
                              ├─ File.ReadAllText(UTF8)
                              └─ WriteJsonAsync → *.tmp → File.Replace/Move
                                        ↑ 数据模型：InputFrameConfig / OutputFrameConfig / AnalogFrameConfig
```

### 3.4 线程模型

| 环节 | 线程 | 依据 |
|---|---|---|
| 命令回调入口 | UI 线程（`DelegateCommand(async () => await ...)`） | VM `84`、`87` |
| 文件读取 | 线程池（`Task.Run(..., ct)`） | VM `241`-`242` |
| 正则解析 | 线程池 | VM `245`-`246` |
| 统计与告警写入 | 解析续体（UI 上下文，`ObservableCollection` 安全） | VM `251`、`344`-`346` |
| 输出目录创建 | UI 线程（未包进 `Task.Run`） | VM `290` |
| JSON 序列化与写盘 | 线程池（外层 `Task.Run` + 内层 `await`） | VM `298`-`311`、`484`-`495` |
| 取消传播 | `Destroy()` → `_cts.Cancel()` → 两条流水线的 `ct` | VM `528`-`534` |
| 并发约束 | 解析与生成通过 `IsBusy` 命令谓词互斥；共用 `_cts`，后启动者取消前者 | VM `84`-`89`、`228`、`278` |

---

## 4. 数据接口

### 4.1 ViewModel 公共接口

| 成员 | 类型/签名 | 说明 | 位置 |
|---|---|---|---|
| `DropHintText` | `string`（读写） | 拖拽区主提示 | VM `97` |
| `LoadedFilePath` | `string`（读写） | 已加载文件完整路径 | VM `104` |
| `LoadedFileName` | `string`（读写） | 文件名，写入 JSON 的 `SourceFiles` | VM `111` |
| `StatusText` | `string`（读写） | 右上状态文本 | VM `118` |
| `HasFile` | `bool`（读写） | 是否已加载文件 | VM `125` |
| `HasResult` | `bool`（读写） | 是否已成功解析 | VM `132` |
| `IsBusy` | `bool`（读写） | 解析/生成进行中 | VM `139` |
| `InputFrameCount` / `InputSignalCount` | `int`（读写） | 输入监控帧数 / 输入信号数 | VM `145`-`146` |
| `OutputFrameCount` / `OutputTestFrameCount` / `OutputSignalCount` | `int`（读写） | 输出监控帧 / 测试帧 / 输出信号 | VM `147`-`149` |
| `AdcFrameCount` / `AdcSignalCount` | `int`（读写） | ADC 帧数 / ADC 信号数 | VM `150`-`151` |
| `WarningCount` | `int`（读写） | 告警条数 | VM `152` |
| `Warnings` | `ObservableCollection<string>` | 告警明细（绑定 ListBox） | VM `155` |
| `BrowseFileCommand` | `DelegateCommand` | 浏览选择 `.c` | VM `159` |
| `DropFilesCommand` | `DelegateCommand<string[]>` | 拖拽入参路径数组 | VM `160` |
| `ParseCommand` | `DelegateCommand` | 解析 | VM `161` |
| `GenerateCommand` | `DelegateCommand` | 生成 3 个 JSON | VM `162` |
| `KeepAlive` | `bool` → `false` | 非持久化 | VM `517` |
| `OnNavigatedTo` / `OnNavigatedFrom` / `IsNavigationTarget` / `Destroy` | Prism 生命周期 | 见 2.4 | VM `509`-`537` |

### 4.2 依赖服务调用

| 服务 | 方法 | 入参 | 返回/异常 | 调用点 |
|---|---|---|---|---|
| `IIoSourceParser` | `Parse(string source, CancellationToken ct)` | `.c` 全文 | `ParsedIoResult`（永不返回 null；未知异常转 `Warnings`）；`OperationCanceledException` 向上传播 | VM `246`；`IoSourceParser.cs:108`-`127` |
| `ILogService` | `Debug/Info/Warn/Error` | — | Debug/Info/Warn 受 `ENABLE_LOG_HWAJSON` 条件编译；Error 始终生效 | VM `33`-`40` |
| `System.IO.File` | `ReadAllText(path, Encoding.UTF8)` | 已加载路径 | 可抛 `IOException` / `UnauthorizedAccessException` | VM `242` |
| `System.IO.File` | `WriteAllTextAsync` / `Replace` / `Move` | `.tmp` 与目标 | 可抛 `IOException`（文件被占用/跨卷） | VM `489`-`495` |

### 4.3 数据模型契约

**`ParsedIoResult`**（`Models/ParsedIoResultModel.cs:9`-`34`）：`InputFrames`、`InputSignals`、`OutputMonitorFrames`、`OutputTestFrames`、`OutputSignals`、`AdcFrames`、`AdcSignals`、`Warnings`（全部只读 `List<T>`，初始化为空）。

| 类型 | 字段 | 语义 | 行 |
|---|---|---|---|
| `ParsedFrameInfo` | `FrameIndex` / `CanId` / `CanIdHex` / `IsCanFd` / `DataLength` / `ArrayName` | `CanId` 已剥离 `CANIF_FD_FLAG` | `39`-`47` |
| `ParsedTestFrameInfo` | 继承 + `TestFrameIndex` | 测试帧序号 | `52`-`55` |
| `ParsedSignalInfo` | `EnumId` / `FrameIndex` / `ByteIdx` / `BitOffset` | 输入与 ADC 共用 | `60`-`66` |
| `ParsedOutputSignal` | + `IsPwm` / `TestFrameIndex` / `TestByteIdx` / `TestBitOffset` / `MonitorByteIdx` / `MonitorBitOffset` | PWM 时 `TestBitOffset` 恒 0；缺失位置为 `-1` | `71`-`79` |
| `ParsedAdcSignal` | + `AdcType`（`"MCU"` / `"MUX"`） | MUX 的 `EnumId` 为 `"AN_MUX_x,MUX_CHy"` | `84`-`88`；`IoSourceParser.cs:557` |

**JSON 根模型**：`InputFrameConfig`（`GeneratedAt` / `SourceFiles` / `Frames` / `SignalCount` / `Signals`，`InputSignalConfigModel.cs:9`-`25`）、`OutputFrameConfig`（额外含 `TestFrames`，`OutputSignalConfigModel.cs:10`-`31`）、`AnalogFrameConfig`（`Frames` 复用 `InputFrameInfo`，`AnalogSignalConfigModel.cs:10`-`26`）。所有属性均带 `[JsonPropertyName]`，序列化时属性名保持原样（`PropertyNamingPolicy = null`，VM `48`）。

---

## 5. 文件交互格式

### 5.1 输入：`hwa_Io_test.c`

| 项 | 规则 | 位置 |
|---|---|---|
| 扩展名 | 拖拽层仅接受 `.c`（`AllowedExtensions=".c"`）；VM 内再按 `.c` 后缀筛选并只取第一个 | `xaml:141`；VM `190`-`195` |
| 对话框过滤 | `C 源文件 (*.c)\|*.c\|所有文件 (*.*)\|*.*`；初始目录为上次文件目录，缺失回落桌面 | VM `168`-`176` |
| 编码 | 按 `Encoding.UTF8` 读取全文 | VM `242` |
| 大小上限 | 10 MB（`MaxFileSizeBytes`），超限消息：`文件大小 {X.X} MB 超过限制 10 MB` | VM `43`、`504` |
| 必需锚点 | `s_pduInfo.sdu = <数组>;` 与 `s_pduInfo.id = 0xXXX \| CANIF_FD_FLAG;` 提供 CanId；`UINT8 name[N]` 提供 `DataLength`；`CanRxPduId == (0xXXX \| CANIF_FD_FLAG)` + `memcpy(g_u8_hwa_test_msgN,` 提供测试帧 | `IoSourceParser.cs:68`-`94` |
| 函数入口 | `void InputMonitor(void) {` / `OutputMonitor` / `HWA_vTestOutput` / `AdcMonitor` | `IoSourceParser.cs:98`-`100`、`159`-`173` |
| 注释处理 | 解析前剥离 `//` 与 `/* */`，注释中的代码不会被匹配 | `IoSourceParser.cs:113`-`114` |
| 缺 CanId 兜底 | 数组存在但无 `s_pduInfo.id` 关联 → `CanId=0` 并追加告警 | `IoSourceParser.cs:359`、`444`、`596` |

### 5.2 输出目录与文件名

固定输出到 `<AppDomain.CurrentDomain.BaseDirectory>\Files\`（不弹保存对话框），目录不存在时自动创建（VM `289`-`290`）：`input.json`、`output.json`、`analog.json`（VM `302`、`306`、`310`）；写入过程产生同名 `.tmp` 中间文件（VM `488`）。

**消费侧（闭环已改为手动）**：生成的 3 个 JSON **默认不再被三个数据页（Input/Output/Analog）自动读取**（原先「运行目录 `Files\` 固定路径外部文件优先」的自动加载已删除）；如需让数据页使用本次产物，须在对应数据页空白区右键菜单「加载外部 JSON 配置文件」手动选定该目录下的文件加载（失败回退内嵌资源）。

### 5.3 `input.json` 字段表与示例

| 字段 | 类型 | 来源 | 位置 |
|---|---|---|---|
| `GeneratedAt` | string `yyyy-MM-dd HH:mm:ss` | `DateTime.Now` | VM `293`、`355` |
| `SourceFiles` | string[]（单元素） | `LoadedFileName`（仅文件名） | VM `356` |
| `Frames[].FrameIndex/CanId/CanIdHex/IsCanFd/DataLength/ArrayName` | int/int/string/bool/int/string | `ParsedIoResult.InputFrames` | VM `360`-`371` |
| `SignalCount` | int | `InputSignals.Count` | VM `357` |
| `Signals[].EnumId/FrameIndex/ByteIdx/BitOffset` | string/int/int/int | `InputSignals` | VM `373`-`383` |
| `Signals[].Description` | string | 恒为 `""`（预留人工补充） | VM `381` |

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
| `TestFrames[].TestFrameIndex/CanId/CanIdHex/IsCanFd/DataLength/ArrayName` | — | `OutputTestFrames`（`HWA_vTestOutput` 下发帧） | VM `397`-`408` |
| `Frames[]` | — | `OutputMonitorFrames`（上报帧） | VM `410`-`421` |
| `SignalCount` | int | `OutputSignals.Count` | VM `394` |
| `Signals[].EnumId` | string | 枚举名 | VM `427` |
| `Signals[].IsPwm` | bool | PWM 通道标记 | VM `428` |
| `Signals[].TestFrameIndex/TestByteIdx/TestBitOffset` | int | 测试帧位置；负值钳制为 0 | VM `429`-`431` |
| `Signals[].FrameIndex/MonitorByteIdx/MonitorBitOffset` | int | 监控帧位置；负值钳制为 0 | VM `432`-`434` |
| `Signals[].Description` | string | 恒 `""` | VM `435` |

> **H 桥成员约定**：H 桥三态组（如 `SO_LR_STIFFNESS_VALVE_OUT` / `SO_RR_STIFFNESS_VALVE_OUT`）的成员在测试帧中各占 1 bit（`TestBitOffset` 为 0/1），与普通数字量同构，故其 `IsPwm` 写为 `false`——保证消费端按位写不会覆盖同组另一 bit。JSON 字段集不区分 H 桥与普通数字量，`TestByteIdx` 相同而 `TestBitOffset` 相邻（0/1）是唯一线索。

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
  "SignalCount": 1,
  "Signals": [
    {
      "EnumId": "SO_LF_POS_LAMP_EN_OUT", "IsPwm": false,
      "TestFrameIndex": 0, "TestByteIdx": 30, "TestBitOffset": 0,
      "FrameIndex": 0, "MonitorByteIdx": 0, "MonitorBitOffset": 0,
      "Description": ""
    }
  ]
}
```

### 5.5 `analog.json` 字段表与示例

| 字段 | 类型 | 来源 | 位置 |
|---|---|---|---|
| `Frames[]` | `InputFrameInfo` 结构 | `AdcFrames` | VM `451`-`462` |
| `SignalCount` | int | `AdcSignals.Count` | VM `448` |
| `Signals[].EnumId` | string | MCU 为枚举名；MUX 为 `"AN_MUX_x,MUX_CHy"` | VM `468`；`IoSourceParser.cs:557` |
| `Signals[].AdcType` | string | `"MCU"` / `"MUX"` | VM `469` |
| `Signals[].FrameIndex/ByteIdx/BitOffset` | int | ADC 占整字节，`BitOffset` 恒 0 | VM `470`-`472`；`IoSourceParser.cs:543`、`560` |
| `Signals[].Description` | string | 恒 `""` | VM `473` |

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
| JSON 编码 | UTF-8 **无 BOM**（`new UTF8Encoding(false)`） | VM `489` |
| JSON 格式 | 缩进输出（`WriteIndented = true`）；属性名原样；中文与符号不转义（`UnsafeRelaxedJsonEscaping`） | VM `45`-`50` |
| 源文件编码 | 读取时显式 `Encoding.UTF8`（AGENTS §1.2 要求显式指定） | VM `242` |
| 输入上限 | 10 MB，加载阶段拦截 | VM `43`、`503` |
| 写盘原子性 | `.tmp` → `File.Replace`（目标存在）/ `File.Move`（首次） | VM `492`-`495` |
| 目录保障 | 输出目录写前创建 | VM `290` |
| 无覆盖确认 | 同名 JSON 直接被替换，无二次确认弹窗 | VM `492`-`493` |

---

## 6. 测试规格

### 6.1 验收点清单

| 编号 | 前置条件 | 操作 | 期望结果 |
|---|---|---|---|
| AC-01 | 新建 VM（mock 两个依赖） | 读初始属性 | `DropHintText=="将 .c 源文件拖拽到此区域"`；`StatusText=="就绪 — 请拖入 .c 源文件"`；`HasFile==HasResult==IsBusy==false`；8 个计数为 0；`Warnings` 为空（VM `53`-`68`） |
| AC-02 | 同上 | `ParseCommand.CanExecute()` / `GenerateCommand.CanExecute()` | 均为 `false`（无文件、无结果，VM `84`、`87`） |
| AC-03 | 同上 | `BrowseFileCommand.CanExecute()` / `DropFilesCommand.CanExecute(Array.Empty<string>())` | 均为 `true`（既有测试 `HwaCommandGuardTests.cs:61`-`70`、`73`-`82`） |
| AC-04 | `IsBusy=true` | 同 AC-03 | 均为 `false`（既有测试 `:68`-`69`、`:80`-`81`） |
| AC-05 | 存在 1 KB 的 `x.c` | `DropFilesCommand.Execute(new[]{"a.txt","x.c"})` | `LoadedFilePath=="x.c"`；`LoadedFileName=="x.c"`；`HasFile==true`；`HasResult==false`；`DropHintText=="已加载：x.c"`；`StatusText` 含 `"文件已加载"`（VM `188`-`195`、`208`-`213`） |
| AC-06 | 同上 | `DropFilesCommand.Execute(new[]{"a.txt"})` | `StatusText=="仅支持 .c 源文件"`；`HasFile` 保持 `false`（VM `197`-`200`） |
| AC-07 | 同上 | `DropFilesCommand.Execute(null)` / `Execute(Array.Empty<string>())` | 无异常，状态不变（VM `184`） |
| AC-08 | 已加载文件，mock `Parse` 返回含 2 input / 1 output / 1 adc / 1 warning 的结果 | 执行 `ParseCommand` 并等待 | `InputSignalCount==2`；`OutputSignalCount==1`；`AdcSignalCount==1`；`WarningCount==1`；`Warnings.Count==1`；`HasResult==true`；`StatusText` 形如 `"解析完成 — Input 2 项 / Output 1 项 / ADC 1 项"`（VM `251`-`253`、`333`-`346`） |
| AC-09 | 已加载文件，mock `Parse` 抛 `InvalidOperationException("boom")` | 执行解析 | `StatusText=="解析失败：boom"`；`HasResult==false`；`IsBusy==false`（VM `261`-`269`） |
| AC-10 | 已加载文件，mock `Parse` 抛 `OperationCanceledException` | 执行解析 | `StatusText=="已取消解析"`；`HasResult` 保持 `false`（VM `256`-`260`） |
| AC-11 | 解析成功 | `GenerateCommand.CanExecute()` | `true`（VM `87`） |
| AC-12 | 解析成功后加载另一个 `.c` | 读 `HasResult` 与生成命令 | `HasResult==false`；`GenerateCommand.CanExecute()==false`（VM `211`） |
| AC-13 | 解析成功（含 1 input / 1 output / 1 adc） | 执行 `GenerateCommand` 并等待 | `<BaseDirectory>\Files` 下存在 `input.json`、`output.json`、`analog.json`；`StatusText` 以 `"已生成 3 个 JSON 至 "` 开头（VM `302`-`313`） |
| AC-14 | 承接 AC-13 | 读取 `input.json` | UTF-8 无 BOM；含 `GeneratedAt`、`SourceFiles`（单元素等于文件名）、`Frames`、`SignalCount`、`Signals`；`Signals[].Description == ""`（VM `355`-`382`、`489`） |
| AC-15 | 承接 AC-13 | 读取 `output.json` | 含 `TestFrames` 与 `Frames` 两个数组；`Signals[]` 含 `IsPwm`、`TestFrameIndex`、`TestByteIdx`、`TestBitOffset`、`MonitorByteIdx`、`MonitorBitOffset`（VM `397`-`436`） |
| AC-16 | 解析结果中某输出信号 `MonitorByteIdx=-1`、`MonitorBitOffset=-1` | 生成 | `output.json` 中该信号两字段均为 `0`（钳制，VM `433`-`434`） |
| AC-17 | 解析结果含 MUX ADC 信号 | 生成 | `analog.json` 中 `AdcType=="MUX"`，`EnumId` 形如 `"AN_MUX_1,MUX_CH0"`，`BitOffset==0`（VM `468`-`472`） |
| AC-18 | 未解析（`_lastResult == null`） | 反射调用 `ExecuteGenerateAsync` | 立即返回；不创建 `Files` 目录内文件；`IsBusy` 不置位（VM `275`） |
| AC-19 | 解析/生成进行中 | 读 4 个命令 `CanExecute` | 全部为 `false`（VM `80`-`89`） |
| AC-20 | 任务进行中 | 调用 `Destroy()` | 任务收到取消；`_lastResult` 置 null；`Warnings` 清空；不抛异常（VM `524`-`537`） |
| AC-21 | 任一构造参数为 null | `new HwaJsonGenerationViewModel(...)` | 抛 `ArgumentNullException`，`ParamName` 为 `log` / `ioSourceParser`（VM `75`-`76`；既有测试 `HwaCommandGuardTests.cs:34`-`39`） |
| AC-22 | — | 读 `KeepAlive` | `false`（VM `517`） |
| AC-23 | 任务进行中 | 调用 `OnNavigatedFrom(null)` | 仅写日志，任务**不被取消**（与 Excel2Nvm 页行为不同，VM `519`-`522`） |
| AC-24 | 已加载文件且已解析 | 连续两次执行 `ParseCommand`（绕过 UI 使能，反射直调） | 第二次的新 CTS 取消第一次；最终状态由后一次决定，无异常（VM `227`-`232`） |
| AC-25 | `Files` 目录不存在 | 执行生成 | 目录被自动创建后写出 3 个文件（VM `290`） |
| AC-26 | `Files\input.json` 已存在旧内容 | 再次生成 | 文件被完整替换（`File.Replace`），无残留 `.tmp`（VM `492`-`493`） |

### 6.2 边界与异常场景

| 编号 | 场景 | 构造方式 | 期望 |
|---|---|---|---|
| EX-01 | 文件超过 10 MB | 生成 10.5 MB 的 `.c` 后拖入 | `StatusText` 形如 `"加载失败：文件大小 10.5 MB 超过限制 10 MB"`；`HasFile` 保持原值；不进入解析（VM `207`、`218`、`504`） |
| EX-02 | 文件恰好 10 MB | 精确 `10*1024*1024` 字节 | 通过校验（判定为 `>` 而非 `>=`），加载成功（VM `503`） |
| EX-03 | 文件在加载后被删除 | 加载后删除再解析 | `File.ReadAllText` 抛 `FileNotFoundException` → `StatusText` 以 `"解析失败："` 开头；`HasResult==false`（VM `242`、`261`-`266`） |
| EX-04 | 空文件 | 0 字节 `.c` | 解析器返回空结果（`IoSourceParser.cs:111`）；所有计数为 0；`HasResult==true`；`StatusText=="解析完成 — Input 0 项 / Output 0 项 / ADC 0 项"` |
| EX-05 | 垃圾内容 | 随机文本 `.c` | 不抛异常，可能带告警；`HasResult==true`（服务侧既有测试 `IoSourceParserTests.cs:70`） |
| EX-06 | 函数未闭合 | 缺 `}` 的 `InputMonitor` | 告警含 `"个函数未闭合，已按文件尾截取"`（`IoSourceParser.cs:149`-`150`；测试 `IoSourceParserTests.cs:19`） |
| EX-07 | 数组尺寸溢出 | `UINT8 arr[4294967295]` | 跳过该项并告警，解析继续（`IoSourceParser.cs:190`；测试 `:35`） |
| EX-08 | CanId 十六进制溢出 | `s_pduInfo.id = 0xFFFFFFFFFF` | 跳过并告警 `"跳过无效匹配"`（`IoSourceParser.cs:715`；测试 `:48`） |
| EX-09 | 数组无 PDU 关联 | 有 `s_au8_inputData0[64]` 但无 `s_pduInfo.id` | 帧 `CanId=0`、`CanIdHex="0x0"`，告警 `"未找到 s_pduInfo.id 关联，CanId=0"`（`IoSourceParser.cs:359`） |
| EX-10 | 信号只在测试帧出现 | 仅 `HWA_SetOutput` 无 `HWA_GetOutputStatus` | 生成信号但 `MonitorByteIdx=-1`，告警 `"在 OutputMonitor 中未找到对应 Monitor 位置"`（`IoSourceParser.cs:494`-`505`）；JSON 中被钳制为 0 |
| EX-11 | 信号只在监控帧出现 | 仅 `HWA_GetOutputStatus` | 该信号被移除并告警 `"已移除信号 ...：在 HWA_vTestOutput 中未找到对应 Test 位置"`（`IoSourceParser.cs:606`-`611`） |
| EX-12 | 解析中换文件 | `IsBusy=true` 时触发拖拽/浏览 | 命令谓词拦截，不改变 `LoadedFilePath`（VM `80`-`83`；既有测试 `HwaCommandGuardTests.cs:73`-`82`） |
| EX-13 | 生成时目标文件被占用 | 以独占方式打开 `Files\output.json` 后生成 | `File.Replace` 抛 `IOException` → `StatusText` 以 `"生成失败："` 开头；`IsBusy` 复位；`input.json` 已写出（部分完成，VM `320`-`328`） |
| EX-14 | 生成中被取消 | 生成期间 `Destroy()` | `StatusText=="已取消生成"`；可能残留 `*.json.tmp`（无清理逻辑，VM `316`-`318`、`488`-`495`） |
| EX-15 | 输出目录不可写 | 将 `Files` 设为只读 | `Directory.CreateDirectory` 或写盘抛异常 → `"生成失败：..."`（VM `290`、`320`-`324`） |
| EX-16 | 解析后未换文件重复生成 | 连续两次生成 | 第二次的新 CTS 取消第一次；文件最终一致，无异常（VM `277`-`282`） |
| EX-17 | 拖入多个 `.c` | 传入两个 `.c` 路径 | 只加载第一个（`break`，VM `194`） |
| EX-18 | 注释中含匹配模式 | 把 `HWA_GetInput(...)` 行整行注释 | 该信号不被解析（注释先剥离，`IoSourceParser.cs:114`） |
| EX-19 | H 桥组内成员被注释（未勾选） | 组内仅剩 1 个 `HWA_SetOutput(E, TLE9210X_LOW/HIGH)` 行 | 按电平落位（`LOW→bit0`/`HIGH→bit1`），并告警 `"HWA_vTestOutput(H桥): 组成员不足 2 个"`；组内成员全部缺失则整块跳过并告警（`IoSourceParser.cs:518`-`526`；测试 `IoSourceParserTests.cs:200`） |

### 6.3 可测性说明

| 项 | 说明 |
|---|---|
| Mock 点 | 构造函数仅两个接口依赖：`Mock<ILogService>`、`Mock<IIoSourceParser>`（`HwaCommandGuardTests.cs:17`、`20`），无需 UI 线程即可实例化（无 `CollectionViewSource`，与 Excel2Nvm 页不同） |
| 命令使能可直接断言 | 4 个命令均带谓词 + `ObservesProperty`，`CanExecute()` 即规格；`IsBusy`/`HasFile`/`HasResult` 均为公共可写属性，便于构造状态（VM `125`-`143`） |
| 解析结果注入 | `Mock<IIoSourceParser>.Setup(p => p.Parse(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(构造的 ParsedIoResult)`，集合属性为只读 `List<T>`，用集合初始化器填充（`ParsedIoResultModel.cs:12`-`33`） |
| 私有方法入口 | `ExecuteParseAsync` / `ExecuteGenerateAsync` / `LoadFile` / `WriteJsonAsync` / `ValidateFileSize` 均为私有，需反射调用（可复用 `Allinone.Tests/TestInfrastructure/PrivateMethodInvoker.cs`）；`ParseCommand.Execute()` 为 `async void` 路径，不可直接 await |
| 输出路径隔离 | 输出目录固定为 `AppDomain.CurrentDomain.BaseDirectory\Files`，测试进程即测试宿主目录；用例需在断言后清理 `input.json` / `output.json` / `analog.json` 及 `.tmp` |
| 不可直接自动化的部分 | `ExecuteBrowseFile` 内含 `OpenFileDialog`（VM `172`），需 UI 自动化或抽出对话框接口；`DropFilesCommand` 路径可完全单测（不依赖真实拖拽） |
| 既有测试基线 | `Allinone.Tests/ViewModels/HwaCommandGuardTests.cs`（构造非空校验、Browse/Drop 忙态禁用共 3 个用例覆盖本页）；解析器侧 `Allinone.Tests/Services/IoSourceParserTests.cs`（8 个用例：未闭合函数、超长数组、溢出 CanId、空源、垃圾源、四模式正常解析、H 桥三态组正常 2 成员、H 桥单成员降级） |
| 覆盖缺口提示 | 当前无用例覆盖 `ExecuteParseAsync` 状态机、`UpdateStatistics` 映射、3 个 `Build*Config` 映射与 `WriteJsonAsync` 原子写；本章 AC-08~AC-17、EX-13~EX-16 为建议新增的优先用例 |
