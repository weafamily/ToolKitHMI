# Allinone 目录结构规范

> **版本**: 1.2
> **生效日期**: 2026-12-05
> **效力**: P1——本规范由 Project-Rules §0.3 与 AGENTS.md AGT-05 引用，对所有新增文件强制执行；存量文件保持现状，不要求一次性迁移。
> **变更流程**: 修改本规范须经用户确认，并同步更新 AGENTS.md 引用处。

---

## 一、设计原则

1. **增量收敛，存量不动**：新增文件按本规范归位；存量文件保持现状，确需迁移时独立提交，禁止与功能提交混合。
2. **按层分目录，按域分子目录**：Views/ViewModels/Models/Services 为第一级；Services 与 Models 按业务域细分第二级。
3. **单一职责目录**：每个目录只承载一类资产；代码目录不放文档，文档目录不放代码。
4. **粒度下限**：禁止新建单文件目录，不足以独立成目录的内容归入现有目录。

---

## 二、标准目录树

```
Allinone.sln
├── AGENTS.md                        # Agent 规则入口
├── .gitignore / .gitattributes
├── publish.ps1 / run-uds-compliance.ps1
│
├── Allinone/                        # 主应用（WPF WinExe）
│   ├── App.xaml(.cs)                # 入口：DI / 全局异常 / OnExit
│   ├── NLog.config / Allinone.csproj / app.manifest / AssemblyInfo.cs
│   ├── Views/                       # 页面视图（平铺，禁止子目录）
│   ├── ViewModels/                  # 页面 VM（平铺，禁止子目录）
│   ├── Models/                      # 数据模型（按域分子目录）
│   │   ├── Analog/ Can/ Hwa/ Input/ Output/ Uds/
│   │   └── XxxModel.cs              # 通用模型平铺
│   ├── Services/                    # 业务服务（按域分子目录）
│   │   ├── Logging/ Abstractions/
│   │   ├── Can/       Abstractions/ Common/ Dbc/ Factory/ Hardware/ J1939/ Manager/ Observer/ Strategy/ Trace/
│   │   ├── Uds/       Abstractions/ Core/ Adapter/ Common/ Factory/ Pipeline/ Presentation/ Security/ Services/
│   │   ├── HwaIoGen/  Abstractions/ Common/ Generators/ Parsers/ Strategy/
│   │   └── Excel/     Abstractions/ Common/
│   ├── Globals/                     # 跨模块通用设施（无业务语义）
│   ├── Constants/                   # 全局常量
│   ├── Behaviors/ Converters/ Controls/ Modules/
│   ├── Styles/                      # 样式资源字典（仅 .xaml）
│   ├── Assets/                      # 图标/图片（小写文件名）
│   └── Files/                       # 嵌入配置 JSON
│
├── Allinone.Tests/                  # 单元测试（Services/ ViewModels/ Globals/ Behaviors/ Converters/ Styles/ TestInfrastructure/）
├── docs/                            # 唯一文档根（agent/ views/ can-uds/ guides/ history/ todo/）
├── tools/UdsComplianceReport/       # UDS 合规报告工具
├── TestResources/                   # 外部参考文件（gitignored）
└── publish/                         # 发布产物（gitignored）
```

---

## 三、目录职责

### 3.1 主应用（Allinone/）

| 目录 | 职责 | 禁止内容 |
|------|------|---------|
| `Views/` | Prism 页面视图 | 子目录、控件、转换器 |
| `ViewModels/` | 页面 ViewModel | 模型类、服务类、子目录 |
| `Models/` | 数据模型（POCO / BindableBase） | 业务逻辑、服务 |
| `Services/{域}/Abstractions/` | 域接口 + 接口配套值对象 | 实现类 |
| `Services/{域}/` | 域实现，按职责子目录 | 与本域无关的实现 |
| `Globals/` | 跨模块通用设施（UiDispatcher、ActivationScope、AsyncCommandGuard 等） | 业务逻辑、UI 控件 |
| `Constants/` | 全局常量 | 任何非常量 |
| `Behaviors/` | XAML 行为/附加属性 | 业务逻辑 |
| `Converters/` | 无状态值转换器 | 有状态转换、业务逻辑 |
| `Controls/` | 自定义控件 | 页面 |
| `Modules/` | Prism 模块注册 | 其他 |
| `Styles/` | 样式资源字典 | `.md` / `.cs` / 图标 |
| `Assets/` | 图标/图片 | 文档 |
| `Files/` | 嵌入配置 JSON | 代码 |

### 3.2 测试项目（Allinone.Tests/）

| 目录 | 职责 |
|------|------|
| `Services/` | Service 与 Models 层被测类的测试 |
| `ViewModels/` | VM 层测试 |
| `Globals/` / `Behaviors/` / `Converters/` / `Styles/` | 对应层测试 |
| `TestInfrastructure/` | 测试基建（DispatcherHelper、Fixture 等，非测试类） |

### 3.3 文档（docs/）

| 目录 | 职责 |
|------|------|
| `docs/agent/` | Agent 规则 |
| `docs/views/` | 页面规格文档 + README 索引 |
| `docs/can-uds/` | CAN/UDS 架构、接口设计与条款映射 |
| `docs/guides/` | 使用指南 |
| `docs/history/` | 历史迁移记录 |
| `docs/todo/` | 实施计划 |

### 3.4 独立工具（tools/）

| 目录 | 职责 |
|------|------|
| `tools/UdsComplianceReport/` | 读取 TRX + `docs/can-uds/iso14229-clause-map.json`，输出 Excel |

---

## 四、新增文件归位映射（P1）

新增文件前按下表确定唯一归属；表未覆盖的类型提交前先补表：

| 新增文件类型 | 归属目录 | 命名规则 |
|--------------|---------|---------|
| 页面视图 | `Views/` | `XxxView.xaml(.cs)` |
| 页面 VM | `ViewModels/` | `XxxViewModel.cs` |
| 页面/域专属模型 | `Models/{域}/`（无对应域时 `Models/` 平铺） | `XxxModel.cs` |
| 跨 VM/模块事件类 | `Models/{域}/` 或 `Models/` 平铺 | `XxxEvent.cs` |
| 服务接口 | `Services/{域}/Abstractions/` | `IXxx.cs` |
| 服务实现 | `Services/{域}/{职责子目录}/` | `XxxService.cs` |
| 实现层内部 DTO | `Services/{域}/{职责子目录}/`（与使用它的实现同目录） | `XxxEntry.cs` / `XxxItem.cs` |
| 跨模块通用设施 | `Globals/` | 名词 PascalCase |
| 全局常量 | `Constants/` | `XxxNames.cs` / `XxxConstants.cs` |
| XAML 行为/附加属性 | `Behaviors/` | `XxxBehavior.cs` / `XxxHelper.cs` |
| 域级协议枚举/常量 | `Services/{域}/Common/` | `XxxType.cs` / `XxxStatus.cs` |
| 值转换器 | `Converters/` | `XxxConverter.cs` |
| 自定义控件 | `Controls/` | `XxxControl.cs` |
| Prism 模块 | `Modules/` | `XxxModule.cs` |
| 样式资源字典 | `Styles/` | `XxxStyles.xaml` |
| 图标/图片 | `Assets/` | 小写 + 下划线 |
| 嵌入配置 JSON | `Files/` | 小写下划线 |
| 单元测试 | `Allinone.Tests/{层}/` | `{被测类名}Tests.cs` |
| 页面规格文档 | `docs/views/` | `XxxView-View.md` |
| 架构/域文档 | `docs/{域}/` 或 `docs/` 根 | 架构总览 `XXX_ARCHITECTURE.md`；其他 `Xxx-Yyy.md` |
| 使用指南 | `docs/guides/` | `UsageGuide-Xxx.md` |
| Agent 规则 | `docs/agent/` | `Xxx-Rules.md` |
| 实施计划 | `docs/todo/` | `Xxx-Plan.md` |
| 外部参考文件 | `TestResources/{用途}/` | 按来源分子目录 |

**注**：

1. 代码目录内禁止新增 `.md` 文档，一律进 `docs/`。
2. `Models` 被测类的测试放 `Allinone.Tests/Services/`（既有约定）。
3. 接口签名引用的 record/struct 允许随接口放 `Abstractions/`；仅被实现层使用的类型归实现层目录。

---

## 五、子目录准入与退出

### 5.1 Services 新业务域（P1）

新建 `Services/{新域}/` 时必须同时创建 `Abstractions/` 子目录；实现按需建职责子目录（Core/Factory/Common 等）。

### 5.2 Models 域子目录（P3）

单一业务域模型 ≥5 个文件时可建 `Models/{域}/`；不足 5 个时平铺并以域前缀命名（如 `AnalogXxxModel`）。

### 5.3 禁止单文件目录（P1）

新建目录须能预见 ≥3 个文件落位；仅 1–2 个文件的内容归入语义最近的现有目录。

### 5.4 Views/ViewModels 永不分域（P1）

页面数量增长也不建子目录（Prism `ViewModelLocator` 命名配对依赖平铺命名空间）。

### 5.5 目录退出（P2）

域被废弃时，目录、文件、csproj 登记与 docs 文档同提交删除（联动 Quality §11.2）。

---

## 六、存量迁移

存量迁移已于 2026-09-13 全部完成，不再保留 backlog。

---

## 七、违规判定（P1）

- [ ] 新增 `.md` 出现在代码目录。
- [ ] 新增代码/资源文件出现在 `docs/`。
- [ ] 新增接口未落在所属域的 `Abstractions/`。
- [ ] 新增页面未与 VM 满足 `XxxView` ↔ `XxxViewModel` 平铺配对。
- [ ] 新建了可预见文件数 <3 的目录。
- [ ] 新增文件类型不在第四章映射表且未先补表。
- [ ] 生成物/临时文件未确认 gitignore 而出现在 `git status`。

---

## 八、与 AGENTS.md 的联动

- AGENTS.md AGT-05（新增文件先归位）引用本规范作为目录约束源。
- 本规范修订时同步更新 AGENTS.md 的 AGT-05 与路由表引用（联动 Quality §11.1）。
