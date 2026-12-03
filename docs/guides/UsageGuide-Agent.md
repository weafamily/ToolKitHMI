# Allinone Agent 开发使用指南

在仓库根打开 Devin。共同入口是 [AGENTS.md](../../AGENTS.md)；模块规则由入口按行为路由，不要求开发者在每次对话粘贴项目规范。

| 想做什么 | 可以直接输入 |
|---|---|
| 修复一个问题 | `修复 CAN 页面重连后的刷新问题；不改驱动关闭策略。验收：取消旧批次后新帧仍可显示。` |
| 只评审，不改代码 | `/allinone-can-review 评审当前差异中的关闭与恢复路径，区分源码与台架证据。` |
| 只改测试 | `给 Kvaser 关闭补一个阻塞读取的回归用例；先在不放行读取时断言，再验证最终关闭。` |
| 开发 UI | `按项目页面流程新增一个只读状态页；先给出文件清单与导航入口。` |
| 分批执行 | `先只修第一项，跑定向测试，报告未验证边界后停下，不提交。` |

技能入口在 [SKILL.md](../../.devin/skills/allinone-can-review/SKILL.md)。若当前会话的技能列表未刷新，在仓库根新开会话；也可直接要求“按该文件的步骤只读评审”。普通开发不需要先调用技能。

## 验证与交付

从仓库根运行。构建和测试顺序执行，避免并行编译同一个 WPF 临时工程：

```powershell
dotnet build Allinone.Tests/Allinone.Tests.csproj -c Release
dotnet test Allinone.Tests/Allinone.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~KvaserCanServiceTests"
dotnet test Allinone.Tests/Allinone.Tests.csproj -c Release --no-build
```

按修改对象替换过滤器。CAN 分析器使用 [现有门禁](../../scripts/ci/verify-can-analyzers.ps1)，台架另有 [HIL 入口](../../scripts/hil/Invoke-HilTests.ps1)；不要在普通软件回归中自动启用原生硬件测试。报告实际运行的命令和结果；文档改动可验证链接、章节路由和技能发现，不冒充运行过应用测试。

## 维护

每条规则保留一份正文。全项目共同约束及路由放根入口；模块行为和反例放 `docs/agent/`；重复执行的任务才建 Skill；能由分析器或回归测试验证的要求优先复用 CI。更新规则时沿用已有章节号，旧注释中的 `AGENTS §x.y` 通过根索引定位。

清理前区分生成物、用户资料、验收记录和运行时资源。文件同名或内容相同不是删除依据；优先列明消费者、可再生来源及回退方法，未经确认不永久删除。
