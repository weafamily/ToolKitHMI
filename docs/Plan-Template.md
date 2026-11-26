# 实施计划模板（Plan Template）

> 用途：给 `writing-plans` / `executing-plans` / `subagent-driven-development` 这套流程提供统一骨架。
> 归位：`docs/Plan-Template.md`（跨域流程文档，见 `docs/Directory-Structure.md` 第四章）；具体计划命名 `Xxx-Plan.md`，同样放 `docs/` 根。
> 复制本文件 → 改名 → 填内容。删除本说明块。

---

## 〇、计划元信息

| 项 | 内容 |
|---|---|
| 目标 | 一句话说明要交付什么能力 |
| 关联 Spec | `docs/...`（无则写「无，约束以此计划为准」） |
| 影响域 | 例如 `Services/Uds`、`Views/UdsToolView` |
| 前置依赖 | 必须先完成的事项；无则写「无」 |

### 前置约束（每条任务都受其约束，不要逐条复述到任务里）

- 🔴 新增文件必须先查 `docs/Directory-Structure.md` 第四章归位映射表；表未覆盖的类型先在表内补行，禁止顺手新建目录
- 🔴 全仓 UTF-8（`.editorconfig`）；新增文件禁止带 BOM
- 🔴 `build` 与 `test` 分离：`dotnet build` 只编译，`dotnet test` 才执行
- 🔴 提交遵循 `AGENTS.md` §20：单主题单提交、显式 `git add <path>`、主题行为中文「模块 + 动作」、≤72 字符、不加句末句号
- 🔴 Prism 约定：VM 走 Region 导航与 `EventAggregator`，禁止 VM 构造函数中启动长耗时任务

---

## 一、任务清单

> 标题格式是硬约束：`## Task <ID>: <中文标题>`。
> - `Task` 必须是英文单词，后面跟空白；写成 `## 任务 1` 会导致 `task-brief.ps1` 抽不到（exit 3）
> - ID 允许字母数字与 `.` 分段，且至少含一个数字：`1`、`2.1`、`6b`
> - ID 为整串比较：`Task 2` 不会命中 `Task 2b`，`Task 1` 不会命中 `Task 1.1`
> - 更深的子任务（`### Task 2a`）会被包含在 `Task 2` 的 brief 中
> - 代码围栏内的 `## Task ...` 不算任务；围栏必须闭合，否则脚本 exit 4

### Task 1: <中文标题>

**要改的文件**（确切路径，新增文件需注明归位依据）

- `Allinone/Services/Uds/.../IXxx.cs` — 新增接口
- `Allinone.Tests/Services/.../XxxTests.cs` — 新增测试

**接口与签名**（计划里定死，执行时不再自由发挥）

```csharp
public interface IXxxService
{
    Task<XxxResult> DoAsync(XxxRequest request, CancellationToken cancellationToken);
}
```

**关键取值**（来自 spec 的常量、超时、默认值）

- 超时：`3000` ms，理由：……
- 默认值：……

**验证**（先写失败测试，再实现）

```powershell
dotnet build Allinone.Tests/Allinone.Tests.csproj
dotnet test Allinone.Tests/Allinone.Tests.csproj --filter "FullyQualifiedName~XxxTests"
```

断言要点：……（列出测试名与期望行为，不写「测试通过」这种空判据）

**提交**（每个任务一次提交，主题行按 §20.2）

```text
<模块> <动作>，例如：UDS 0x27 安全访问新增种子请求流程
```

**完成判据**（可观察，不含主观描述）

- [ ] 新增测试在实现前失败，实现后通过
- [ ] `dotnet build` 0 警告 0 错误
- [ ] 无新增未使用成员、无 `TODO` 预留

### Task 2: <中文标题>

（同上结构；可独立并行执行的任务请显式标注「可并行」，供 `subagent-driven-development` 派发）

---

## 二、整体验证清单

- [ ] 全量测试通过：`dotnet test Allinone.Tests/Allinone.Tests.csproj`
- [ ] 主应用构建通过：`dotnet build Allinone/Allinone.csproj`
- [ ] `git status` 无无关文件混入
- [ ] 新增 `.md` 全部落在 `docs/` 下，未进代码目录
- [ ] 每个提交主题行 ≤72 字符、中文、无句末句号

---

## 三、收尾

- 评审：用 `requesting-code-review` 对 `BASE..HEAD` 发起评审，BASE 取第一个任务的起始提交
- 合并：用 `finishing-a-development-branch` 决策（合并 / PR / 丢弃），不可逆操作必须先询问
- 产物：`<repo>/.superpowers/sdd/<plan>/` 下的 brief、报告、review 包均为 scratch，已在 `.gitignore` 忽略，不要提交
