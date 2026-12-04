# 编码规则

## 一、代码风格与命名规范

### 1.1 通用命名规则 🔴

| 元素 | 规则 | 示例 |
|------|------|------|
| 类名 | PascalCase，名词 | `CanServiceManager`, `UdsProtocolStack` |
| 接口 | I 前缀 + PascalCase | `ICanService`, `IUdsProtocolStack` |
| 私有字段 | _camelCase | `_currentService`, `_executionLock` |
| 常量 | PascalCase | `MaxQueueSize`, `MaxMessages` |
| 静态只读 | `s_` + PascalCase | `s_Empty`, `s_options` |
| 方法 | PascalCase，动词开头 | `ConnectChannelAsync`, `ChangeSessionAsync` |
| 属性 | PascalCase | `IsAvailable`, `SessionInfo` |
| 事件 | PascalCase，动词/动词短语；`Changed`/`Changing`/`Starting`/`Started`/`Completed`/`Requested`/`Failed` | `ConfigChanged`, `PlaybackStopped` |
| 事件参数 | `XxxEventArgs` | `PropertyChangedEventArgs` |
| 事件委托 | `XxxEventHandler` | `PropertyChangedEventHandler` |
| 委托（非事件） | PascalCase；回调用 `XxxCallback` | `MessageReceivedCallback`, `FrameReaderDelegate` |
| 命令属性 | `XxxCommand` | `SendUdsCommand`, `LoadConfigCommand` |
| 枚举类型 | PascalCase | `CanHardwareType`, `SessionType` |
| 布尔属性 | is/has/can 前缀 | `IsConnected`, `HasError` |
| 异步方法 | Async 前缀 | `AsyncSend`, `AsyncOpen` |
| 扩展方法 | PascalCase | `CreateMessageObserver`, `Attach` |

**事件与委托补充约定**：

- 优先使用 `EventHandler` / `EventHandler<TEventArgs>`；自定义事件委托以 `EventHandler` 结尾，事件参数以 `EventArgs` 结尾。
- 事件名描述“发生了什么”，使用过去式/进行式/请求式：`Changed`、`Changing`、`Starting`、`Started`、`Completed`、`Requested`、`Failed`；避免 `Fire`、`Trigger`、`Do` 等实现动词，也不要在 .NET 事件名后重复加 `Event`。
- 受保护的触发方法用 `OnXxx`；公开 API 不暴露 `OnXxx`。
- MVVM 命令属性以 `Command` 结尾；异步命令仍用 `XxxCommand`，类型用 `AsyncRelayCommand`/`AsyncDelegateCommand`。
- EventAggregator 载荷类型以 `Event` 结尾（如 `SessionChangedEvent`）；若使用 `EventHandler` 模式，参数以 `EventArgs` 结尾。
- 互操作/私有回调委托可用 `XxxDelegate` 后缀（如 P/Invoke `FrameReaderDelegate`），不强制 `EventHandler`。

**异步方法迁移说明**：

- 新代码统一使用 `Async` 前缀：`AsyncSend`、`AsyncOpen`、`AsyncLoadConfig`。
- 存量 `XxxAsync` 方法按模块分批重命名，不一次性全局替换。
- 例外：BCL/框架固定名称（`DisposeAsync`、`MoveNextAsync`、`ReadAsync` 等重写/接口实现）、入口 `Main`、XAML 绑定的事件处理器不强制改名。

### 1.2 代码格式 🔴

- 缩进：4 空格，不使用 Tab
- 换行：新增/修改文件使用 CRLF；存量 LF 文件可渐进收敛，不强制一次性转换
- **文件编码：新增/修改文件统一 UTF-8 (无 BOM)** 🔴
  - 由 `.editorconfig` 中 `charset = utf-8`、`end_of_line = crlf` 强制约束（IDE 自动应用）
  - **所有新增/修改的文本文件**（`.cs`/`.xaml`/`.md`/`.json`/`.csproj`/`.editorconfig`/`.gitattributes` 等工程文件）一律以 UTF-8 保存，禁止使用 GBK/UTF-16 等其他编码；新建文件由 `.editorconfig` 自动落到 UTF-8
  - 存量文件存在 BOM/LF 差异，触碰时顺带修正，不强制一次性批量转换
  - **代码生成器输出文件**（HwaIoGen 生成的 `.c`/`.h`/`.json` 等）默认同样写 UTF-8 (无 BOM)；仅当下游 ECU 工具链有明确编码要求时可例外，须在生成器处注释说明
  - 新增/修改代码的文件 IO（`File.ReadAllText`/`File.WriteAllText`/`StreamReader`/`StreamWriter`/`File.AppendAllText`）必须显式指定 `Encoding.UTF8` 或 `new UTF8Encoding(false)`，禁止依赖 `Encoding.Default`
  - 运行时通过 `RuntimeHostConfigurationOption` 配置 `System.Text.Encoding.Default = true`，仅作为历史代码/第三方库的兜底，不作为新代码依赖；存量未显式指定编码的调用在触碰时补齐
  - **例外**：与硬件协议交互的字节流解码（如 TOSUN CAN 报文 ASCII 文本）可使用 `Encoding.ASCII`，需在调用处注释说明原因
- 大括号：Allman 风格（`{` 独占一行）
- 空行：逻辑块之间 1 空行，成员（方法/属性）之间 1 空行
- 行宽：建议不超过 120 字符
- 注释：XML 文档注释用于公共 API，`//` 用于行内说明

### 1.3 文件组织 🔴

- 🔴 **默认一类型一文件**：每个顶层类、接口、结构体、枚举、record（`record` 视同类）各占一个源文件；"一族相关小类"（如责任链的多个处理器、同一模式的一组实现）同样必须一类型一文件
- 🔴 文件名与类型名一致：`CanServiceManager.cs` → `CanServiceManager`、`ICanService.cs` → `ICanService`
- 🔴 **唯一例外——宿主私有实现细节**：与宿主强耦合、且**不构成对外 API** 的辅助类型可随宿主同文件，仅限以下两种语义等价的声明形式（可见性均收敛在宿主/文件内）：
  - **私有或内部可见的嵌套类型**（`private` / `internal` 的类、结构体、枚举、record）—— 首选写法，如 `CanMessageSubject.DispatchItem`（`private readonly record struct`）
  - **`file` 文件级类型**（C# 11+，宿主所在文件内可用）—— 仅当嵌套写法不便时使用
- 🔴 **提升判定线——对外可见即提升**：该类型一旦需要宿主之外的类型引用、或需要放宽为 `public`/跨程序集可见（即成为 API 面的一部分），必须立即提升为独立文件的顶层类型。依据 CA1034：嵌套类型只应用于封装宿主的**私有实现细节**，"若无意对外可见则降低可访问性，否则应移出父类型"；禁止用嵌套做逻辑归类或规避重名（后者用命名空间解决）
- 🟡 **保留嵌套的唯一放宽——宿主固有句柄类**：`public` 嵌套仅允许"由宿主产生、离开宿主即无意义"的句柄/枚举器/构建器类型（如 `AsyncExecutionGate.GateHandle`、`ActivationScope.ActivationHandle`）；BCL 先例为 `Dictionary<TKey,TValue>.Enumerator`（public 嵌套 struct），CA1034 亦显式豁免 builder pattern。DTO、结果类型、配置模型、分组用途的类型**不适用**本放宽，必须独立成文件
- 🔴 **不适用该例外的类型**：接口、`Manager`、对外暴露的值对象/结果/上下文类型永不与他类型同文件（如 `SecurityAlgorithmManager` 不得与工厂接口同文件、`IsoTpFrame` 不得与解析器/编码器 6 个类型同文件）
- 默认命名空间：`Allinone.{子目录名}`

### 1.4 注释规范 🔴

> **核心原则**：注释是代码契约的一部分——新增即注释、修改即同步。无注释的新增类型、与实现不符的过期注释均视为不合规提交。

- 🔴 **新增类型必须带注释**：新增类、接口、枚举、结构体、record 等类型时，必须携带正确的注释，缺一不合规：
  - **类型级**：XML 文档注释（`<summary>` 说明类型职责/设计意图；接口可补充所用设计模式与 DI 生命周期）
  - **成员级**：公共方法、属性、事件逐个 XML 注释，`<param>` / `<returns>` / `<exception>` 按需补全；**接口成员注释为强制**（联动 Engineering §1.2）
- 🔴 **代码修改必须同步注释**：修改已有成员的行为、签名、参数语义时，受影响的 XML 注释与行内注释必须**同一提交内**同步更新；注释只能描述"当前实际行为"，禁止描述"期望/规划行为"（联动 Quality §11.1）
- 🔴 **注释语言**：中文，与仓库文档、提交信息保持一致
- 🔴 **禁止三种坏注释**：
  - 无意义注释（仅复述代码，如 `// 设置 name`）
  - 过期注释（与实现不符的必须删除或修正，禁止"注释待更新"状态跨提交，联动 Quality §11.1）
  - 被注释掉的死代码（死代码直接删除，治理规则见 Quality §11.2）
- 🟡 私有方法与复杂逻辑（锁保护范围、算法分支、协议时序、魔法数字来源）建议 `//` 行内注释说明**为什么**而非**做了什么**（锁注释要求见 Engineering §2.2）
