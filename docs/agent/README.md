# Agent 规则

本目录存放由 [AGENTS.md](../../AGENTS.md) §3 行为路由加载的领域细则。根文件只保留执行契约与路由，规则正文以本目录为准。

## 一、文件

| 文件 | 职责 |
|------|------|
| `Project-Rules.md` | 项目结构、技术栈与常用命令 |
| `Coding-Rules.md` | 编码、命名与不可信输入边界 |
| `Engineering-Rules.md` | 分层、并发、资源、异常与日志 |
| `Quality-Rules.md` | 评审、测试、文档、提交与发布检查 |
| `Can-Rules.md` | CAN 发送队列、驱动与关闭语义 |
| `Uds-Rules.md` | UDS 协议栈、安全访问与 ISO-TP |
| `Ui-Rules.md` | WPF/Prism 导航、页面与生命周期 |

## 二、约定

1. 命名统一为 `Xxx-Rules.md`。
2. 同一要求只保留一处正文；其他文档引用章节号，不复制规则文本。
3. 新增或修改规则按 [AGENTS.md](../../AGENTS.md) §6 的规则维护约定执行。
