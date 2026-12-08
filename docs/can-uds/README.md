# CAN/UDS 架构文档

本目录存放 **CAN 驱动层**与 **UDS 协议栈**的架构设计、接口设计与关键运行机制说明，供开发、评审与测试对照。

## 一、文档职责

| 文件 | 职责 |
|------|------|
| `CAN_DRIVER_ARCHITECTURE.md` | CAN 驱动层分层、核心接口、连接/发送/接收/关闭机制、并发约束与扩展点 |
| `Can-Driver-Acceptance-Plan.md` | CAN 驱动层长期稳定运行验收方案：参数核对、风险清单、L0-L5 测试矩阵与跟踪表 |
| `UDS_PROTOCOL_STACK_ARCHITECTURE.md` | UDS 协议栈分层、服务处理器、责任链、ISO-TP、会话/安全、DI 与扩展点 |
| `iso14229-clause-map.json` | ISO 14229 条款与测试名匹配数据，供 `run-uds-compliance.ps1` 与 `tools/UdsComplianceReport` 生成合规报告 |

## 二、维护约定

1. **功能变更**：修改 CAN 连接、收发、周期、关闭语义，或 UDS 的 SID、请求流程、ISO-TP 时序、会话/安全语义时，必须在本目录对应架构文档中同步更新。
2. **新增能力**：新增驱动、发送策略、观察者、UDS 服务处理器、安全算法、配置提供者或呈现策略时，同步更新架构文档的“核心接口/扩展点”章节。
3. **维护清理**：删除类型、目录或接口时，同步删除文档中的相关描述，禁止保留“声明但未接入”的内容。
4. **接口契约**：`Abstractions/` 下接口签名变化必须同步调用方、测试替身与文档示例。
5. **单一正文源**：本目录只描述架构与接口；CAN/UDS 的编码、测试和提交规则见 `docs/agent/Can-Rules.md`、`docs/agent/Uds-Rules.md`，不在此重复。
6. **命名与归位**：架构文档使用 `XXX_ARCHITECTURE.md`；新增文档归位以 [Directory-Structure.md](../Directory-Structure.md) 第四章为准。

## 三、相关文档

- [CAN 驱动层架构设计](CAN_DRIVER_ARCHITECTURE.md)
- [UDS 协议栈架构设计](UDS_PROTOCOL_STACK_ARCHITECTURE.md)
- [Can 规则](../agent/Can-Rules.md)
- [Uds 规则](../agent/Uds-Rules.md)
- [目录结构规范](../Directory-Structure.md)
- [UdsToolView 页面规格](../views/UdsToolView-View.md)
