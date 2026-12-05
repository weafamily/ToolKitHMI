# 交付与质量规则

## 十、代码审查检查清单

### 10.1 Bug 修复检查项 🔴

- [ ] 是否有回归测试覆盖修改点
- [ ] 是否检查了并发场景下的线程安全
- [ ] 是否有内存泄漏风险（新增的订阅是否有对应取消）
- [ ] 是否在异常路径上也能正确释放资源
- [ ] 是否影响其他模块的功能
- [ ] 是否需要更新相关文档
- [ ] 日志级别是否合理（Fatal 不滥用，Debug 不过度）

### 10.2 新增代码检查项 🔴

- [ ] 是否遵循命名规范
- [ ] 是否通过 DI 获取依赖（而非手动 new）
- [ ] 是否实现了 IDisposable（持有 IDisposable 字段时）
- [ ] 注释是否完整且与实现一致（新增类型/公共成员有 XML 注释、修改点注释已同步，见 1.4）
- [ ] 是否有单元测试覆盖
- [ ] 是否使用了 async/await + CancellationToken
- [ ] 是否在 UI 线程操作中正确使用 Dispatcher

### 10.3 高危操作检查项 🔴

涉及以下操作时必须 Code Review：

- [ ] 新增硬件驱动适配
- [ ] 修改 DI 注册逻辑
- [ ] 调整锁的获取顺序
- [ ] 修改全局异常处理策略
- [ ] 更改持久化页面的 KeepAlive 设置
- [ ] 修改 ISO-TP 传输层逻辑
- [ ] 调整安全算法实现

### 10.4 Bug 修复全链路检查强制规则 🔴

**适用范围**：所有 Bug 修复、Issue 处理、Hotfix 提交。

#### 修复前检查（修改代码前必须执行）

- [ ] **影响范围分析**：使用 Grep/Glob 等搜索工具，确认修改涉及的文件列表、方法签名变更、属性变更
- [ ] **调用方全链路扫描**：搜索所有调用被修改方法的代码位置，评估兼容性影响
- [ ] **并发场景评估**：评估修改是否影响多线程安全（锁竞争、竞态条件、死锁风险）
- [ ] **接口变更影响面**：本仓为单一应用、无外部消费者（不对外发布 API），内部接口签名可直接修改——但必须完成全链路调用方修补并复核无遗漏（见第 2 项）；仅当变更触及**外部契约**（嵌入资源 `LogicalName`、导出/生成物格式、配置文件结构）时才需要兼容层或迁移说明
- [ ] **对外格式迁移**：配置文件结构或生成物格式变更时，提供迁移说明与回滚方式（本仓无数据库）

#### 修复中检查（代码编写时必须执行）

- [ ] **最小化变更原则**：仅修改与 Bug 直接相关的代码，不做额外重构或优化
- [ ] **异常处理完整性**：新增的 catch 块必须捕获具体异常类型，不使用裸 catch
- [ ] **日志同步更新**：修改业务逻辑时同步更新对应的日志输出（级别、上下文信息）
- [ ] **注释同步更新**：被修改成员的 XML 注释/行内注释与实现保持一致，禁止过期注释跨提交（联动 1.4 / 11.1）
- [ ] **资源清理对称性**：新增的 IDisposable 对象必须在对应的 Dispose/finally 中释放

#### 修复后检查（提交代码前必须执行）

- [ ] **编译通过验证**：执行 `dotnet build` 确保无编译错误和警告
- [ ] **引用链完整性**：再次检查被修改方法的所有调用方，确保无遗漏的适配代码
- [ ] **回归测试覆盖**：执行现有测试套件，确保修复未引入新的回归 Bug
- [ ] **手工验证场景**：覆盖正常流程、异常流程、边界条件三类场景
- [ ] **审查记录**：在提交信息中附全链路分析摘要与验证结论（本仓单分支直接推 `main`，无 PR 流程，见 §20.4）

### 10.5 修复方案设计原则（OOP 优先）🔴

- 🔴 问题修复**优先选择满足 OOP 设计思想的方案**，而非过程式补丁：
  - **依赖注入优于内部获取**：新增依赖经构造函数/方法参数注入抽象接口（如 `ILogService`），禁止在类内部 `new` 实现、抓静态单例或 Service Locator（依赖倒置：高层依赖抽象，不依赖实现）
  - **多态优于类型分支**：同一行为的不同实现用策略/模板方法/虚方法分派，禁止在调用点散布 `if (type == X)` / `switch (枚举)` 分支
  - **封装优于外部判断**：状态判定与状态变更收进类型内部（方法/属性），禁止暴露内部字段由调用方读取后再决定行为
  - **在根因层次修复**：缺陷出在哪一层就在哪一层修正契约，禁止只在调用点绕过（补丁会随调用方增加而繁殖）
- 🔴 修复引入的新类型必须构造可注入、可替换，从而可单测（联动 12.1/12.2：不 Mock 被测类型的前提是依赖已抽象）
- 🔴 OOP 优先与最小化变更（10.4）并行不悖：**方案按 OOP 设计，改动范围按最小化控制**；确需结构性调整才能根治时，先打最小安全修复并标注 `// TODO` 说明根治方案，重构另行提交
- 🟡 参考：本仓日志通道治理（直打 `Debug.WriteLine` → 全链路构造注入 `ILogService`，基础设施类经 `LogService.DefaultInstance` 兜底）即"依赖注入优于内部获取"的范例
## 十一、工程治理与文档一致性规则

### 11.1 文档与实现一致性 🔴

- 🔴 修改行为时必须同步更新对应注释、XML 文档与架构 MD，注释只能描述"当前实际行为"，禁止描述"期望/规划行为"
- 🔴 架构文档中的设计模式、流程阶段、DI 生命周期需与代码逐一核对；删除或废弃的功能必须同步删除文档描述
- 🔴 指南文件（含本文件）中的行为描述必须与代码实现保持一致，实现变更时同步修订

### 11.2 死代码治理 🟡

- 🟡 未使用/未被调用的成员必须删除；确需预留的必须标注 `// TODO 预留` 并说明接入计划
- 🟡 禁止"声明了设计模式但从未接入"的代码以完整实现形式存在，避免误导维护者与测试覆盖假象

### 11.3 异步生命周期守卫 🔴

- 🔴 所有 `KeepAlive=false` 页面中跨越 `await` 的异步方法，续体在写 VM 状态或订阅事件前，必须用 `ActivationScope.IsCurrent` 或 `CTS + ReferenceEquals 代际` 校验，防止 zombie 续体写已销毁 ViewModel
- 🔴 异步解析/生成必须传递 `CancellationToken`，`OnNavigatedFrom`/`Destroy` 取消令牌

### 11.4 安全算法测试向量隔离 🔴

- 🔴 加密/安全算法实现的测试向量必须隔离到测试项目，生产路径禁止硬编码"已知种子 → 密钥"短路逻辑

### 11.5 重复代码治理 🟡

- 🟡 同一业务逻辑在**第三处**出现时抽取到 `Common/` 共享工具（Rule of Three：仅两处先各自保留，过早抽象的成本常高于重复）；抽取前确认语义差异（如 OR vs XOR）需保留
- 🟡 路径校验逻辑必须统一（含长路径 `\\?\` 前缀行为），禁止同一类文件在不同服务中可处理路径长度不一致
## 十二、单元测试规范

### 12.1 命名与结构 🔴

- 测试类命名 `{被测类名}Tests`，放 `Allinone.Tests` 下**按层平铺**（`Services/`、`ViewModels/`、`Globals/`、`Behaviors/`、`Converters/`、`Styles/`、`TestInfrastructure/`），不镜像源码子目录——如 `Allinone/Services/Can/Observer/CanMessageSubject.cs` → `Allinone.Tests/Services/CanMessageSubjectTests.cs`；目录清单以 `docs/Directory-Structure.md` §2 / §3.2 为准
- 测试方法三段式命名：`{方法}_{场景}_{预期结果}`，如 `Attach_NullObserver_ThrowsArgumentNullException`、`AsyncSend_QueueFull_OldestQueuedEntryCompletesFalse_WithoutHang`
- 方法体按 AAA 分段：Arrange（构造）/ Act（执行）/ Assert（断言）
- 断言统一使用 FluentAssertions；依赖替身使用 Moq

### 12.2 测试隔离与 Mock 边界 🔴

- 只 Mock 接口与外部依赖（`ILogService`、`ICanServiceFactory`、硬件适配器）；**禁止 Mock 被测类型本身**
- 每个测试独立构造被测对象（SUT），测试之间无共享可变状态、无执行顺序依赖
- 异步通知类验证使用带超时的轮询等待辅助方法（参考 `WaitForAsyncCall` 模式），**禁止**固定 `Task.Delay` 假设时序
- 观察者/回调类测试必须覆盖异常隔离场景（单个观察者抛异常不影响其他观察者）

### 12.3 构建集成 🔴

- **构建与测试严格分离**：`dotnet build` 只做编译，不触发测试；测试由 `dotnet test` 显式执行（CI 中作为独立门禁阶段，见 `.github/workflows/ci.yml`）
- 🔴 **禁止在 MSBuild 目标内嵌 `dotnet test`**：嵌套调用会与外层构建**并发**触碰同一 WPF 项目，导致 `MarkupCompilePass` 临时工程（`*_wpftmp.csproj`）竞争覆盖，表现为 `.xaml.cs` 找不到 `InitializeComponent`；同时 `Exec` 的 `IgnoreExitCode` 会让测试失败被静默吞掉，形成"构建绿灯 ≠ 测试通过"的假安全网
- 提交前运行全量测试：`dotnet test Allinone.Tests/Allinone.Tests.csproj`

### 12.4 覆盖要求 🔴

- 🔴 Bug 修复必须附带回归测试（联动 10.1 / 10.4）
- 🔴 新增 Service 公共方法必须提供正/反两类用例（正常流程 + 异常/边界条件）
- 🟡 覆盖率由 `coverlet.collector` 采集；CI 当前对 CAN 目录执行 58% 行覆盖门禁（`.github/workflows/ci.yml`），其余关键路径（协议栈、安全算法、发送队列）作为项目门禁建议行覆盖 ≥ 80%。这是项目质量门禁，不替代分支/变异覆盖，也不代表行业通用标准。
## 十五、资源文件与资产管理

### 15.1 图标与图片 🔴

- 图标/图片统一放 `Allinone/Assets/`，文件名小写；csproj 中以 `<Resource>` 嵌入
- XAML 引用格式 `pack://application:,,,/Allinone;component/Assets/xxx.png`

### 15.2 嵌入配置 JSON 🔴

- 随应用分发的配置放 `Allinone/Files/*.json`，csproj 以 `EmbeddedResource` 嵌入，`LogicalName` 命名为 `Files.xxx.json`
- 读取必须走程序集资源流（`Assembly.GetManifestResourceStream`），**禁止**依赖安装目录文件存在

### 15.3 硬件驱动依赖 🔴

- CAN 硬件驱动的托管封装统一经 NuGet 引用，仓库不保存本地 interop DLL：
  - TOSUN：`TSMaster.API`（官方 TOSUNTechnology 包，`lib/net40/Interop.TSMasterAPI.dll`）
  - Kvaser：`Kvaser.CanLib`（原生 `canlib32.dll` 仍由已安装的 Kvaser 驱动提供）
- `TSMaster.API` 版本必须与目标机器安装的 TSMaster 一致（包内 DLL 与安装目录同名文件逐字节相同），避免 P/Invoke 入口缺失
- `TSMaster.API` 仅提供 .NET Framework 4.0 资产，项目以 `<NoWarn>NU1701</NoWarn>` 显式接受该兼容告警
- 禁止回退为 `Libraries/` 本地 DLL + `HintPath` + `EmbeddedResource`：单文件发布会自动打包 NuGet 托管程序集，无需自解压

### 15.4 变更验证 🔴

- 新增或调整任何嵌入资源后，必须执行一次 Release 单文件发布并在干净目录启动验证资源可加载

### 15.5 外部参考文件目录 🔴

- 🔴 项目根目录下 `TestResources/` 为外部原始参考文件的统一存放点（如 ECU 通信矩阵、DBC 文件、规格书 PDF、参考代码片段等）
- 🔴 `TestResources/` 已在 `.gitignore` 中忽略，**不纳入版本控制**——仅为本地工作辅助，禁止将其中文件作为编译依赖或运行时资源引用
- 🔴 需要查找或阅读某个外部参考文件时，**优先从 `TestResources/` 目录下查找**；该目录不存在所需文件时，再向用户索取并放入该目录后续统一查找
- 🟡 文件按来源/用途分子目录组织（如 `TestResources/DBC/`、`TestResources/Specs/`），避免散堆
## 十六、文档体系维护

### 16.1 何时必须写文档 🔴

- 🔴 文档统一放 `docs/`；落位目录与文件命名以 `docs/Directory-Structure.md` 第四章映射表为唯一依据，本节只规定"什么情况下必须写"，不重复目录细节
- 🔴 新增页面：必须创建 `docs/views/{PageName}-View.md`；页面交互、绑定属性、命令发生变更时同步更新该文档
- 🔴 新增、重命名或删除页面文档：必须同步更新 `docs/views/README.md` 的视图清单，保持索引与文件一一对应
- 🔴 架构级变更（协议栈、服务分层、DI 生命周期、线程模型）：必须同步更新 `docs/{域}/` 下对应架构文档
- 🟡 面向使用者的操作流程变化：更新 `docs/guides/UsageGuide-Xxx.md`
- 🟡 跨多个文件的功能开发：在 `docs/todo/` 写实施计划（`Xxx-Plan.md`）

### 16.2 页面规格文档的结构 🔴

- 🔴 固定六大章节：需求规格 / 设计 / 详细设计与模块划分 / 数据接口 / 文件交互格式 / 测试规格（与 `docs/views/README.md` 声明一致，供自动化测试取用）
- 🔴 其中必须显式呈现四要素：功能说明、交互流程、绑定属性清单、命令清单；四要素不得只隐含在章节叙述里
- 🟡 文档不得与同目录既有文档结构分叉：新增页面文档先对齐 `docs/views/README.md` 的约定，再补充个性化章节

### 16.3 文档头部基线 🔴

- 🔴 架构文档与页面规格文档开头必须写明：核对依据（被核对的源码文件路径）、最后核对日期
- 🔴 无法从代码确认的内容显式标注"未确认"，禁止用推测或"规划中的设计"填充
- 🔴 文档只描述当前实际行为；设计意图仅在代码注释已有明确说明时引用

### 16.4 一致性维护 🔴

- 🔴 本节与 11.1 同源：行为变更必须同步注释、XML 文档与架构 MD；删除或废弃功能必须同步删除对应文档描述
- 🔴 文档与实现不一致时以实现为准并**立即修正文档**，不留"文档待更新"状态跨提交
- 🔴 文档中出现的类名、方法名、属性名必须能在代码中检索到；代码重命名时同批次修订文档

### 16.5 编码 🔴

- 🔴 `docs/` 下文档同样适用 §1.2 编码规则（UTF-8 无 BOM，全仓强制，此处不降级）
## 十七、版本与发布

### 17.1 版本号 🟡

- `Allinone.csproj` 中 `Version` / `FileVersion` / `AssemblyVersion` 三处同步修改
- 语义化版本：主版本（架构/协议不兼容变更）. 次版本（功能新增）. 修订号（Bug 修复）

### 17.2 发布配置 🔴

- Release 发布即 win-x64 自包含单文件（`SelfContained` + `PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`，csproj 已固定，**禁止**改为框架依赖或裁剪模式）
- 发布命令：`dotnet publish Allinone/Allinone.csproj -c Release`，产物在 `publish` 目录

### 17.3 发布前检查清单 🔴

- [ ] 全量单元测试通过（`dotnet test`）
- [ ] Release 构建零警告零错误
- [ ] 发布产物在干净目录冒烟验证：应用启动、各页面导航、无硬件环境下降级提示正常
- [ ] 日志行为符合 Engineering §5.2：Release 产物**默认**不生成 `Logs/` 目录、默认无日志输出；启用 opt-in 诊断开关时按 §5.2 落盘
- [ ] 新增嵌入资源已按 15.4 验证
- [ ] csproj 版本号三处已更新
## 十八、新功能开发流程（端到端 checklist）

> 新增页面 / 服务 / 模块时按序执行，完成后逐项勾选。

**Service 层**：
- [ ] 接口定义放 `Abstractions/`，方法数 ≤ 8 且带 XML 注释（1.2）
- [ ] 实现类遵循 IDisposable 规范（3.1）、异常分层策略（4.1）
- [ ] `App.xaml.cs.RegisterTypes` 完成 DI 注册（1.3）

**ViewModel 层**：
- [ ] 继承 `BindableBase`，实现 `INavigationAware` / `IDestructible` / `IRegionMemberLifetime`（1.4）
- [ ] 按 1.5 判定 KeepAlive；`KeepAlive=false` 页面补齐异步代际守卫（11.3）
- [ ] 异步方法遵循 2.4；UI 更新走 UiDispatcher（2.3）
- [ ] 命令遵循 14.3；EventAggregator 订阅/退订配对（14.2）

**View 层**：
- [ ] XAML 遵循十三章（绑定模式、样式资源、code-behind 约束）
- [ ] 新增页面按十九章固定流程完成 View/VM 配对、DI 注册、日志注入与菜单接入

**收尾**：
- [ ] 新增公共方法有正/反测试用例（12.4）
- [ ] 创建/更新 `docs/views/{PageName}-View.md`（十六章）
- [ ] 新增资产按十五章嵌入并验证
- [ ] 新增解析/导出/原生库加载已按 Coding §1.5 覆盖不可信输入（大小/格式、DTD/外部实体、公式注入、路径边界）
- [ ] 破坏性 UDS 服务已按 Uds §8.11 二次确认（如适用）
- [ ] 编译零警告 + 全量测试通过 + 本清单逐项复核
## 二十、版本控制与提交规范

> 🔴 **前置条件（适用范围）**：本章全部条款仅当项目目录处于 Git 仓库内（项目根目录存在 `.git/`）时生效。执行任何 `git commit` / `git push` 前先确认：`Test-Path .git` 为 `True`（或 `git rev-parse --is-inside-work-tree` 返回 `true`）。若不存在 `.git/`（如解压得到的源码副本、发布产物目录、被剔除版本库的交付目录），禁止执行任何提交/推送操作，应停止并提示用户确认当前工作目录。

### 20.1 提交粒度 🔴

- 🔴 **单主题单提交**：一次提交只承载一个 Bug 修复 / 一个功能 / 一类重构；禁止在同一提交中混合语义无关的改动（依据：可独立回滚、可 `git bisect` 二分定位、可 cherry-pick）
- 🔴 修复与"顺手重构"分离提交；同一变更语义的测试适配（如因默认值变更导致的断言更新）随主提交一起提交，不留独立尾巴
- 🟡 提交前运行 `git status` / `git diff --stat` 复核暂存内容，确认无无关文件混入；暂存使用显式路径（`git add <path>`），避免 `git add .` / `git add -A` 误收无关文件与生成物

### 20.2 Commit Message 规范

- 🔴 **主题行（必填，本节唯一强制项）**：一句话概括"模块 + 动作"，中文，如 `UDS 0x78 等待策略重构为 ISO 14229-2 标准语义`；建议 ≤50 字符、**硬上限 72 字符**（`git log --oneline` 与 GitHub 提交列表均按此长度截断），超出的理由与细节一律移入正文；不加句末句号
- 🟡 **正文（可选；存在"为什么"需要交代时建议补全）**：说明**为什么改**与**关键设计取舍**，而非代码流水账；可按逻辑域分节（`小标题：`）；单行宽度建议 ≤72 字符
- 🟡 **验证结论（可选，推荐）**：结尾单独一行记录**实际执行过**的检查结果（如 `验证：dotnet build 0 警告 0 错误；全量测试通过`）；未执行的检查禁止写入；避免写死会随迭代漂移的统计数字（如测试总数），必要时以"全量测试通过"表述
- 🟡 多行消息提交方式（PowerShell 环境禁止 bash heredoc 语法）：
  ```powershell
  # 消息写入临时文件 → git commit -F → 用后删除
  git commit -F .git/COMMIT_MSG_TMP
  Remove-Item .git/COMMIT_MSG_TMP
  ```

### 20.3 提交前置检查 🔴

执行 `git commit` 前必须逐项确认：

- [ ] 处于 Git 仓库内（项目根存在 `.git/`，见本章前置条件；不存在时禁止提交）
- [ ] `dotnet build Allinone/Allinone.csproj` 零警告零错误
- [ ] `dotnet test Allinone.Tests/Allinone.Tests.csproj` 全量通过（联动 §10.4 / §12.3）
- [ ] 文档已同步（架构 MD / `docs/views/*.md`，联动 §11.1 / §16）
- [ ] 回归测试已覆盖修改点（联动 §10.1 / §12.4）
- [ ] 新增/修改的文本文件均为 UTF-8 无 BOM 编码（联动 §1.2；`.editorconfig` 生效范围外的手工创建文件需逐一确认）
- [ ] 工作区无未暂存的遗漏文件（`git status` 干净后再提交）

### 20.4 Push 审批 🔴

- 🔴 **本地 commit 完成后不得自动 push**：必须先向用户展示提交摘要（commit 主题、文件数、增删行数、验证结论），经用户明确 review / approval 后方可执行 `git push`
- 🔴 本仓为单分支模型（直接推 `main`，无 PR 流程）：用户的 push 批准即等价于 Code Review 通过
- 🔴 push 失败（网络 / 凭据问题）重试不超过 1 次，仍失败则如实报告并等待用户处理；禁止静默反复重试或使用 `--force` / `reset --hard` 类破坏性操作
- 🟡 push 成功后向用户回报推送区间（如 `aae559e..f7307a6 main -> main`）

### 20.5 HIL 与自动化发送 🔴

- HIL 默认手动触发；自动运行必须显式启用（仓库变量 `HIL_AUTORUN_ENABLED=true` 或环境审批）并确认台架隔离，禁止连接车辆或在用车。
- 自动化任务不得包含破坏性 UDS 服务（`0x11`/`0x14`/`0x2E`/`0x31`/`0x85`）或刷写；此类操作只能由人工在交互界面执行，并按 Uds §8.11 二次确认。
