# Allinone 目录结构规范

> **版本**: 1.1
> **生效日期**: 2026-12-05
> **效力**: 🔴 强制——本规范由 [Project-Rules.md](agent/Project-Rules.md) §0.3 与 AGENTS.md AGT-05 引用，对**所有新增文件**强制执行；存量文件按第六章 backlog 渐进收敛，**不要求一次性迁移**
> **变更流程**: 修改本规范须经用户确认，并同步更新 AGENTS.md 引用处

---

## 一、设计原则

1. **增量收敛，存量不动**：新增文件一律按本规范归位；存量错位文件列入 backlog 低风险时机迁移，禁止"顺手大迁移"混入功能提交
2. **按层分目录，按域分子目录**：MVVM 四层（Views/ViewModels/Models/Services）为第一级；Services 与 Models 按**业务域**（Can/Uds/HwaIoGen/Excel/Analog...）细分第二级
3. **单一职责目录**：每个目录只承载一类资产；代码目录内禁止放文档，文档目录内禁止放代码
4. **命名可预测**：看到文件名即知归属目录，看到目录即知内容类型（映射见第四章）
5. **粒度下限**：禁止新建单文件目录——不足以独立成目录的内容归入现有目录（见第五章准入规则）

---

## 二、标准目录树（新增文件以此为准）

```
Allinone.sln
├── AGENTS.md                        # 项目指南（强制规则源）
├── .gitignore / .gitattributes      # 仓库配置
├── publish.ps1                      # 发布脚本
├── run-uds-compliance.ps1           # UDS 合规测试 + Excel 报告生成脚本
│
├── Allinone/                        # 主应用（WPF WinExe）
│   ├── App.xaml(.cs)                # 应用入口：DI 注册 / 全局异常 / OnExit
│   ├── NLog.config                  # 日志配置（内嵌资源）
│   ├── Allinone.csproj / app.manifest / AssemblyInfo.cs
│   │
│   ├── Views/                       # 🔴 页面视图（平铺，禁止子目录）
│   │   └── XxxView.xaml + XxxView.xaml.cs
│   ├── ViewModels/                  # 🔴 页面 VM（平铺，禁止子目录）
│   │   └── XxxViewModel.cs
│   ├── Models/                      # 🔴 数据模型（按域分子目录）
│   │   ├── Analog/ Can/ Hwa/ Input/ Output/ Uds/   # 域子目录（域内模型/枚举/值对象）
│   │   └── XxxModel.cs              #   通用/未成域模型（平铺：EnumOption、MenuIconType、MenuItemModel）
│   ├── Services/                    # 🔴 业务服务（按域分子目录）
│   │   ├── Logging/                 #   日志域
│   │   │   ├── Abstractions/        #     🔴 接口（ILogService）
│   │   │   └── （域根实现：LogService / NullLogService，NLog 通道）
│   │   ├── Can/                     #   CAN 域
│   │   │   ├── Abstractions/        #     🔴 接口 + 接口配套值对象
│   │   │   ├── Common/ Dbc/ Factory/ Hardware/ J1939/ Manager/ Observer/ Strategy/ Trace/
│   │   ├── Uds/                     #   UDS 域
│   │   │   ├── Abstractions/       #     🔴 接口 + 接口配套值对象
│   │   │   ├── Core/ Adapter/ Common/ Factory/ Pipeline/ Presentation/ Security/ Services/
│   │   │   └── （域根：配置服务实现 + UI 预设/目录模型——UdsConfigService、AppConfigUds*Provider、UdsCmdPreset、UdsServiceDescriptor）
│   │   ├── HwaIoGen/                #   HWA IO 生成域
│   │   │   ├── Abstractions/ Common/ Generators/ Parsers/ Strategy/
│   │   │   └── （域根实现：HwaCanIdConfigProvider、HwaCodeGenService）
│   │   └── Excel/                    #   Excel 解析域
│   │       ├── Abstractions/ Common/
│   │       └── （域根实现：CddE2*/E2*/ClosedXml/EPRM/RteType/SourceSignalMapping 系列）
│   │
│   ├── Globals/                     # 🔴 跨模块通用设施（无业务语义）
│   ├── Constants/                   # 🔴 全局常量（RegionNames 等）
│   ├── Behaviors/                   # 🔴 XAML 行为 / 附加属性
│   ├── Converters/                  # 🔴 值转换器（无状态）
│   ├── Controls/                    # 🔴 自定义控件
│   ├── Modules/                     # 🔴 Prism IModule 注册
│   ├── Styles/                      # 🔴 XAML 样式资源字典（仅 .xaml）
│   ├── Assets/                      # 🔴 图标/图片（小写文件名）
│   └── Files/                       # 🔴 嵌入配置 JSON
│
├── Allinone.Tests/                  # 单元测试
│   ├── Services/                    #   Service 层测试（含 Models 测试，见 §4 注 2）
│   ├── ViewModels/                  #   VM 测试
│   ├── Globals/                     #   通用设施测试
│   ├── Behaviors/                   #   行为测试
│   ├── Converters/                  #   值转换器测试
│   ├── Styles/                      #   样式资源字典（XAML）测试
│   ├── TestInfrastructure/          #   测试基建（DispatcherHelper 等）
│   └── Allinone.Tests.csproj
│
├── docs/                            # 🔴 全部文档（唯一文档根）
│   ├── agent/                       #   Agent 规则（Xxx-Rules.md）
│   ├── views/                       #   页面规格文档（XxxView-View.md + README 索引）
│   ├── can-uds/                     #   CAN/UDS 架构、接口设计与条款映射
│   ├── guides/                      #   使用指南（UsageGuide-*.md）
│   ├── history/                     #   历史迁移记录（Rename-To-Allinone.md）
│   ├── todo/                        #   实施计划（Xxx-Plan.md）
│   └── Directory-Structure.md       #   本规范
│
├── tools/                           # 独立工具（不参与主应用运行时）
│   └── UdsComplianceReport/         #   UDS 合规报告生成器（TRX → Excel）
│
├── TestResources/                   # 外部参考文件（gitignored，不入库）
└── publish/                         # 发布产物（gitignored）
```

---

## 三、目录职责定义

### 3.1 主应用（Allinone/）

| 目录 | 职责 | 允许内容 | 禁止内容 |
|------|------|---------|---------|
| `Views/` | Prism 页面视图 | `XxxView.xaml` + `.xaml.cs`（code-behind 仅 `InitializeComponent` 等纯 UI） | 子目录、控件、转换器 |
| `ViewModels/` | 页面 ViewModel | `XxxViewModel.cs`（`View`↔`ViewModel` 命名配对） | 模型类、服务类、子目录 |
| `Models/` | 数据模型（POCO / BindableBase） | 域子目录、`XxxModel.cs`、域枚举/值对象 | 业务逻辑、服务 |
| `Models/{域}/` | 单业务域模型 | 域内模型、枚举、值对象 | 跨域引用的模型（上移平铺层） |
| `Services/{域}/Abstractions/` | 域接口 + 接口配套值对象 | `IXxx.cs`、接口签名引用的值对象/结果类型 | 实现类 |
| `Services/{域}/` | 域实现 | 按职责子目录（Core/Factory/...）或域根的实现类 | 与本域无关的实现 |
| `Globals/` | 跨模块通用设施 | `UiDispatcher`、`ActivationScope`、`AsyncCommandGuard`、`DiagnosticsMode`、`IClipboardService` 等无业务语义工具 | 业务逻辑、UI 控件 |
| `Constants/` | 全局常量 | `RegionNames` 等常量类 | 任何非常量 |
| `Behaviors/` | XAML 行为/附加属性 | `XxxBehavior.cs`、附加属性类 | 业务逻辑 |
| `Converters/` | 值转换器 | `XxxConverter.cs`（无状态） | 有状态转换、业务逻辑 |
| `Controls/` | 自定义控件 | `XxxControl.cs`（控件 + 模板） | 页面（页面归 Views/） |
| `Modules/` | Prism 模块注册 | `XxxModule.cs` | 其他 |
| `Styles/` | 样式资源字典 | `XxxStyles.xaml` | 🔴 `.md`/`.cs`/图标 |
| `Assets/` | 图标/图片 | 小写文件名图片，csproj 以 `<Resource>` 嵌入 | 文档 |
| `Files/` | 嵌入配置 JSON | `*.json`（`EmbeddedResource`，LogicalName=`Files.xxx.json`） | 代码 |
| `tools/{工具名}/` | 独立控制台工具/报告生成器 | `{工具名}.csproj` + 按职责拆分的 `.cs` | 主应用运行时逻辑、WPF 依赖 |

### 3.2 测试项目（Allinone.Tests/）

| 目录 | 职责 |
|------|------|
| `Services/` | Service 层与 Models 层被测类的测试（`{被测类}Tests.cs`） |
| `ViewModels/` | VM 层测试 |
| `Globals/` | 通用设施测试 |
| `Behaviors/` | 行为类测试 |
| `Converters/` | 值转换器测试（`{被测类}Tests.cs`） |
| `Styles/` | 样式资源字典（`.xaml`）内容测试（如 `DataCardStyleResourceTests.cs`） |
| `TestInfrastructure/` | 测试基建（`DispatcherHelper`、`WpfApplicationFixture` 等，非测试类） |

### 3.3 文档（docs/）

| 目录 | 职责 |
|------|------|
| `docs/` 根 | 跨页面架构级文档（本规范等） |
| `docs/agent/` | Agent 项目/编码/工程/质量/协议/UI 规则 |
| `docs/views/` | 页面规格文档 `XxxView-View.md` + `README.md` 索引 |
| `docs/can-uds/` | CAN/UDS 架构、接口设计与条款映射 |
| `docs/guides/` | 使用指南（`UsageGuide-Xxx.md`） |
| `docs/history/` | 历史迁移记录 |
| `docs/todo/` | 实施计划（`Xxx-Plan.md`） |

### 3.4 独立工具（tools/）

| 目录 | 职责 |
|------|------|
| `tools/UdsComplianceReport/` | UDS 合规报告生成器：读取 TRX + `docs/can-uds/iso14229-clause-map.json`，输出 Excel；由根目录 `run-uds-compliance.ps1` 调用 |

---

## 四、新增文件归位映射（🔴 强制执行核心）

新增任何文件前，按下表确定唯一归属目录；表未覆盖的类型提交前须先补充本表：

| 新增文件类型 | 归属目录 | 命名规则 |
|--------------|---------|---------|
| 页面视图 | `Views/` | `XxxView.xaml(.cs)` |
| 页面 VM | `ViewModels/` | `XxxViewModel.cs` |
| 页面/域专属模型 | `Models/{域}/`（无对应域目录时 `Models/` 平铺，见 §5.2） | `XxxModel.cs` |
| 跨 VM/模块 Pub/Sub 事件类（`IEventAggregator` 载体） | 有对应域时 `Models/{域}/`；无则 `Models/` 平铺；事件类达 3 个及以上时可建 `Models/Events/`（§5.3） | `XxxEvent.cs` |
| 服务接口（新域） | `Services/{域}/Abstractions/` | `IXxxService.cs` |
| 服务接口（新文件加入既有域） | 该域 `Abstractions/`（全部域统一） | `IXxx.cs` |
| 服务实现 | `Services/{域}/{职责子目录}/` | `XxxService.cs` |
| 实现层内部值对象/结构体（DTO，未被接口签名引用） | `Services/{域}/{职责子目录}/`（与使用它的实现同目录，见注 3） | `XxxEntry.cs` / `XxxItem.cs` |
| 跨模块通用设施 | `Globals/` | 名词 PascalCase |
| 全局常量 | `Constants/` | `XxxNames.cs` / `XxxConstants.cs` |
| XAML 行为/附加属性 | `Behaviors/` | 行为类 `XxxBehavior.cs`；附加属性类 `XxxHelper.cs`（WPF 惯例，如 `WatermarkHelper`） |
| 域级协议枚举/常量类型 | `Services/{域}/Common/`（域尚无 `Common/` 且文件 <3 时暂置域根，并遵循 §5.3 不新建单文件目录） | `XxxType.cs` / `XxxStatus.cs` / `XxxKind.cs`（协议语义枚举，如 `SessionType`、`EcuResetType`） |
| 值转换器 | `Converters/` | `XxxConverter.cs` |
| 自定义控件 | `Controls/` | `XxxControl.cs` |
| Prism 模块 | `Modules/` | `XxxModule.cs` |
| 样式资源字典 | `Styles/` | `XxxStyles.xaml` |
| 图标/图片 | `Assets/` | 小写 + 下划线 |
| 嵌入配置 JSON | `Files/` | 小写下划线 |
| 单元测试 | `Allinone.Tests/{层}/` | `{被测类名}Tests.cs` |
| 页面规格文档 | `docs/views/` | `XxxView-View.md` |
| 架构/域文档 | `docs/{域}/`（如 `docs/can-uds/`）或 `docs/` 根 | 域架构总览 `XXX_ARCHITECTURE.md`（UPPER_SNAKE）；其他设计/合规/记录 `Xxx-Yyy.md` |
| 使用指南 | `docs/guides/` | `UsageGuide-Xxx.md` |
| Agent 项目/编码/工程/质量/协议/UI 规则 | `docs/agent/` | `Xxx-Rules.md` |
| 实施计划 | `docs/todo/` | `Xxx-Plan.md` |
| 外部参考文件（DBC/PDF 等） | `TestResources/{用途}/` | 按来源分子目录 |

**注**：
1. 🔴 **代码目录内禁止新增任何 `.md` 文档**——一律进 `docs/`（含 README 性质文件）
2. `Models` 被测类的测试放 `Allinone.Tests/Services/`（既有约定，如 `UdsLogEntryTests.cs`）
3. 接口配套值对象（接口签名引用的 record/struct）允许随接口放 `Abstractions/`；仅被实现层使用的类型归实现层目录

---

## 五、子目录准入与退出规则

### 5.1 Services 新业务域 🔴

新建 `Services/{新域}/` 时**必须**同时创建 `Abstractions/` 子目录（接口落位）；域实现按需建职责子目录（Core/Factory/Common 等，命名参照既有域）。

### 5.2 Models 域子目录准入 🟡

- 单一业务域模型 ≥ 5 个文件时，允许建 `Models/{域}/` 子目录（既有 Analog/Can/Hwa/Input/Output/Uds 六域为先例，backlog 6.3 已完成）
- 不足 5 个时平铺于 `Models/`，以 PascalCase 域前缀命名（如 `AnalogXxxModel`）

### 5.3 禁止新建单文件目录 🔴

新建目录时须能预见到 ≥3 个文件落位；仅 1-2 个文件的内容归入语义最近的现有目录。

### 5.4 Views/ViewModels 永不分域 🔴

页面数量增长也不建子目录（Prism `ViewModelLocator` 命名配对依赖平铺命名空间）。

### 5.5 目录退出

域被废弃时，目录与其下文件、csproj 登记、docs 文档**同提交**一并删除（联动 Quality §11.2 死代码治理）。

---

## 六、存量迁移 backlog（🟡 低优先级，逐项独立提交，禁止与功能改动混合）

> **已全部处置完毕**：6.1–6.11 收敛完成（2026-09-13）。最后一批（6.4/6.6/6.7/6.8）处置方式：
> - 6.4：UDS `Interfaces/` 已重命名为 `Abstractions/`（命名空间同步 `Allinone.Services.Uds.Abstractions`，全量引用修补）
> - 6.6：`AppGlobalExceptionTests.cs` 独有用例并入 `Globals/FatalExceptionClassifierTests.cs` 后删除（被测对象 P0 提取后为 FatalExceptionClassifier，按命名空间镜像归位）
> - 6.7：`Rename-To-Allinone.md` 迁入 `docs/history/`
> - 6.8：`Librarys/` 重命名为 `Libraries/`（csproj 双登记 + 文档引用同步）

---

## 七、违规判定 Checklist（Code Review 必查 🔴）

- [ ] 新增 `.md` 出现在任何代码目录（Views/ViewModels/Models/Services/Globals/Styles/Assets/Files）
- [ ] 新增代码/资源文件出现在 `docs/`
- [ ] 新增接口未落在所属域的 `Abstractions/`
- [ ] 新增页面未与 VM 满足 `XxxView`↔`XxxViewModel` 平铺配对
- [ ] 新建了可预见文件数 <3 的目录
- [ ] 新增文件类型不在第四章映射表且未先补表
- [ ] 生成物/临时文件未确认 gitignore 而出现在 `git status`

---

## 八、与 AGENTS.md 的联动

- AGENTS.md AGT-05（新增文件先归位）引用本规范作为目录约束源
- AGENTS.md AGT-05 与 §3 行为路由不放松既有规则，仅补充**落位**维度；一类型一文件规则仍由 Coding §1.3 约束
- 本规范修订时同步更新 AGENTS.md 的 AGT-05 与路由表引用（联动 Quality §11.1 文档一致性）
