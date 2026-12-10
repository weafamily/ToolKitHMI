# 交付与质量规则

## 十、代码审查

### 10.1 修复检查项（P1）

- 有回归测试覆盖修改点；并发路径已评估线程安全。
- 新增订阅有对应取消，异常路径也能释放资源。
- 受影响的调用方、文档与测试已同步；日志级别合理。

### 10.2 新增代码检查项（P2）

- 遵循命名与分层；依赖经 DI 获取，不手动 `new` 服务。
- 持有 `IDisposable` 字段时实现释放；注释要求见 Coding §1.4。
- 有单元测试；异步操作带 `CancellationToken`；UI 更新走 Dispatcher。

### 10.3 高危操作（P1）

以下变更必须 Code Review：新增硬件驱动适配、修改 DI 注册、调整锁顺序、修改全局异常策略、修改 KeepAlive、修改 ISO-TP 传输层、调整安全算法。

### 10.4 修复全链路要求（P1）

- **修复前**：用 Grep/Glob 确认影响文件与调用方；评估并发与接口变更影响。本仓为单一应用，内部接口可直接修改，但必须完成全链路调用方修补；触及外部契约（嵌入资源 `LogicalName`、导出/生成物格式、配置文件结构）时提供迁移与回滚说明。
- **修复中**：只改与缺陷直接相关的代码；catch 捕获具体异常；同步更新日志、注释与资源释放。
- **修复后**：`dotnet build` 零警告零错误；全量测试通过；覆盖正常、异常、边界场景；提交信息附分析摘要与验证结论。

### 10.5 修复方案原则（P2）

- 在根因所在层修正契约，禁止只在调用点打补丁。
- 新增依赖经构造函数注入抽象接口；同一行为的不同实现用多态/策略，避免调用点散布类型分支。
- 方案按可测试、可替换设计，改动范围按 §10.4 最小化；需结构性重构时先做最小安全修复并标注 `// TODO`。

## 十一、工程治理

### 11.1 文档与实现一致性（P1）

- 修改行为时同步更新注释、XML 文档与架构 MD；注释只描述当前实际行为。
- 删除或废弃功能时同步删除对应文档描述；文档与实现不一致时以实现为准并立即修正文档。

### 11.2 死代码治理（P2）

- 未使用/未被调用的成员必须删除；确需预留的标注 `// TODO` 并说明接入计划。
- 禁止“声明了设计模式但从未接入”的完整实现长期存在。

### 11.3 异步生命周期守卫（P1）

- `KeepAlive=false` 页面中跨越 `await` 的续体，在写 VM 状态或订阅事件前必须用 `ActivationScope.IsCurrent` 或 `CTS + ReferenceEquals` 代际校验，防止 zombie 续体写已销毁 ViewModel。
- 异步解析/生成必须传递 `CancellationToken`，并在 `OnNavigatedFrom`/`Destroy` 取消。

### 11.4 安全算法测试向量（P1）

- 加密/安全算法的测试向量必须隔离在测试项目；生产路径禁止硬编码“已知种子 → 密钥”的短路逻辑。

## 十二、单元测试

### 12.1 命名与结构（P2）

- 测试类命名 `{被测类名}Tests`，放 `Allinone.Tests` 下按层平铺（`Services/`、`ViewModels/`、`Globals/`、`Behaviors/`、`Converters/`、`Styles/`、`TestInfrastructure/`），目录清单以 Directory-Structure §2 / §3.2 为准。
- 测试方法命名 `{方法}_{场景}_{预期结果}`；方法体按 Arrange/Act/Assert 分段。
- 断言使用 FluentAssertions；依赖替身使用 Moq。

### 12.2 隔离与 Mock 边界（P1）

- 只 Mock 接口与外部依赖；禁止 Mock 被测类型本身。
- 每个测试独立构造 SUT，测试之间无共享可变状态、无顺序依赖。
- 异步通知使用带超时的轮询等待辅助方法，禁止固定 `Task.Delay` 假设时序。
- 观察者/回调测试必须覆盖异常隔离场景。

### 12.3 构建集成（P1）

- 构建与测试严格分离：`dotnet build` 只编译，测试由 `dotnet test` 显式执行。
- 禁止在 MSBuild 目标内嵌 `dotnet test`，避免 WPF 临时工程竞争与测试失败被吞。
- 提交前运行全量测试：`dotnet test Allinone.Tests/Allinone.Tests.csproj`。

### 12.4 覆盖要求（P2）

- Bug 修复必须附带回归测试；新增 Service 公共方法必须提供正常与异常/边界用例。
- 覆盖率由 `coverlet.collector` 采集，具体门禁以 `.github/workflows/ci.yml` 为准；覆盖率数字不作为唯一质量依据。

## 十五、资源文件与资产

### 15.1 图标与图片（P2）

- 图标/图片放 `Allinone/Assets/`，文件名小写，csproj 以 `<Resource>` 嵌入。
- XAML 引用格式：`pack://application:,,,/Allinone;component/Assets/xxx.png`。

### 15.2 嵌入配置 JSON（P1）

- 配置放 `Allinone/Files/*.json`，csproj 以 `EmbeddedResource` 嵌入，`LogicalName` 命名 `Files.xxx.json`。
- 读取必须走程序集资源流，禁止依赖安装目录文件存在。

### 15.3 硬件驱动依赖（P1）

- CAN 硬件驱动托管封装统一经 NuGet 引用，仓库不保存本地 interop DLL：TOSUN 使用 `TSMaster.API`，Kvaser 使用 `Kvaser.CanLib`。
- `TSMaster.API` 版本必须与目标机器安装的 TSMaster 一致。
- 禁止回退为本地 DLL + `HintPath` + `EmbeddedResource`。

### 15.4 变更验证（P1）

- 新增或调整嵌入资源后，必须执行一次 Release 单文件发布并在干净目录启动验证资源可加载。

## 十六、文档维护

### 16.1 何时必须写文档（P1）

- 文档统一放 `docs/`，落位以 Directory-Structure §4 为准。
- 新增页面必须创建 `docs/views/{PageName}-View.md`，并同步更新 `docs/views/README.md` 索引。
- 架构级变更（协议栈、服务分层、DI 生命周期、线程模型）必须更新 `docs/{域}/` 对应文档。
- 面向使用者的流程变化更新 `docs/guides/`；跨文件功能开发在 `docs/todo/` 写实施计划。

### 16.2 页面规格文档（P2）

- 固定章节：需求规格 / 设计 / 详细设计与模块划分 / 数据接口 / 文件交互格式 / 测试规格。
- 必须显式呈现：功能说明、交互流程、绑定属性清单、命令清单。

### 16.3 一致性与基线（P1）

- 架构文档与页面文档开头写明核对依据（源码路径）与最后核对日期；无法确认的内容标注“未确认”。
- 文档只描述当前实际行为；类名、方法名、属性名必须能在代码中检索到，代码重命名时同批次修订文档。

## 十七、版本与发布

### 17.1 版本号（P2）

- `Allinone.csproj` 中 `Version` / `FileVersion` / `AssemblyVersion` 三处同步修改。
- 语义化版本：主版本（不兼容变更）、次版本（功能新增）、修订号（Bug 修复）。

### 17.2 发布配置（P1）

- Release 发布即 win-x64 自包含单文件，csproj 已固定，禁止改为框架依赖或裁剪模式。
- 发布命令：`dotnet publish Allinone/Allinone.csproj -c Release`。

### 17.3 发布前检查（P1）

- [ ] 全量单元测试通过。
- [ ] Release 构建零警告零错误。
- [ ] 干净目录冒烟：应用启动、页面导航、无硬件环境下降级提示正常。
- [ ] 日志行为符合 Engineering §5.2：Release 默认不生成 `Logs/`。
- [ ] 新增嵌入资源已按 §15.4 验证；版本号三处已更新。

## 十八、新功能开发清单（P2）

- [ ] 接口放 `Abstractions/` 并有 XML 注释；实现遵循 Dispose 规范（Engineering §3.1）与异常分层（Engineering §4.1）。
- [ ] `RegisterTypes` 完成 DI 注册（Engineering §1.3）。
- [ ] VM 实现导航契约并按 Engineering §1.5 判定 KeepAlive；异步遵循 Engineering §2.4。
- [ ] View 遵循 Ui §13；新增页面按 Ui §19 完成注册与接入。
- [ ] 新增公共方法有正/反测试用例（§12.4）；新增解析/导出/原生库加载覆盖 Coding §1.5。
- [ ] 破坏性 UDS 服务按 Uds §8.11 二次确认（如适用）。
- [ ] 编译零警告 + 全量测试通过。

## 二十、版本控制与提交规范

> 本章仅在项目处于 Git 仓库内时生效；执行 `git commit` / `git push` 前先确认 `.git` 存在。

### 20.1 提交粒度（P1）

- 单主题单提交：一次提交只承载一个 Bug 修复、功能或一类重构；修复与顺手重构分离。
- 提交前用 `git status` / `git diff --stat` 复核，使用显式路径暂存，避免 `git add .` 误收无关文件。

### 20.2 提交信息（P2）

- 主题行必填：一句话概括“模块 + 动作”，中文，硬上限 72 字符，不加句末句号。
- 正文可选，说明为什么改与关键取舍；验证结论只写实际执行过的检查。
- 多行消息使用 `git commit -F <文件>`（PowerShell 禁止 bash heredoc），用后删除临时文件。

### 20.3 提交前置检查（P1）

纯文档/注释改动可跳过构建与测试，改为核对内容、链接与章节号。

- [ ] `dotnet build Allinone/Allinone.csproj` 零警告零错误。
- [ ] `dotnet test Allinone.Tests/Allinone.Tests.csproj` 全量通过。
- [ ] 文档已同步；回归测试已覆盖修改点。
- [ ] 新增/修改文本文件为 UTF-8 无 BOM。
- [ ] `git status` 无遗漏或无关文件。

### 20.4 分支、PR 与自动合并（P1）

- `main` 为受保护主干：改动一律在短生命周期分支上进行，分支名统一使用 `feature/` 前缀（如 `feature/can-bus-error-observability`）；不得直接 push `main`。
- 未经用户触发不得自动 push；用户明确要求推送后，按以下流程自动执行到合并，无需逐步确认：
  1. 从最新 `main` 创建短生命周期分支（当前已在合适分支时复用）；
  2. 提交并 push 分支，创建以 `main` 为目标的 PR；PR 标题与正文使用与提交一致的 UTF-8 文本；
  3. 轮询 CI，等待必需检查 `Build / Analyzer / Test / Coverage`（`quality-gate`）全部通过；
  4. 全部通过后合并 PR，并同步本地 `main`；
  5. 删除已合并的源分支（远端与本地），并清理其它已合入 `main` 的旧分支（排除 `main` 与当前分支）。
- 清理旧分支前必须确认其提交已包含在 `main` 历史中（`git branch --merged main` 或 API 祖先校验）；未合并分支不得删除，疑似未合并时保留并报告。
- 任一必需检查失败、超时、合并被分支保护拒绝时：不合并，报告失败检查、日志链接与本地状态，等待指示；修复后重新执行同一流程。
- 禁止绕过分支保护、关闭必需检查或强制合并；push/网络失败重试不超过 1 次且仅限幂等操作；禁止 `--force` / `reset --hard`。
- push 成功后回报推送区间（如 `aae559e..f7307a6 feature/xxx -> feature/xxx`）、PR 链接与 CI 结果。

### 20.5 HIL 与自动化发送（P0）

- HIL 默认手动触发；自动运行必须显式启用（仓库变量 `HIL_AUTORUN_ENABLED=true` 或环境审批）并确认台架隔离，禁止连接车辆或在用车。
- 自动化任务不得包含破坏性 UDS 服务（`0x11`/`0x14`/`0x2E`/`0x28`/`0x31`/`0x85`）或刷写；此类操作只能由人工在交互界面执行，并按 Uds §8.11 二次确认。
