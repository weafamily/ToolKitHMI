# TODO

## P0-6 密钥硬编码与诊断日志泄露（暂缓，车规阻断项）

状态：待修复（2026-12-02 全量评审再次确认为车规阻断项；用户决定第 1 项暂缓，先做协议正确性）  
优先级：P0（安全红线）  
来源：2026-12-02 CAN 驱动层车规级评审 / 全量车规评审

### 问题

1. OEM 主密钥以明文常量硬编码在源码中：
   - `Allinone/Services/Uds/Security/B70KSVIUSecurityAlgorithm.cs`（K_LV1 / K_LV61 / K_FBL）
   - `Allinone/Services/Uds/Security/B70KSVDCSecurityAlgorithm.cs`
   - `Allinone/Services/Uds/Security/AVATRSecurityAlgorithm.cs`
2. 0x27 SendKey 的原始帧会进入传输层帧记录（`IsoTpStateMachine.FrameLogs`）和 DEBUG 日志（`UdsTransportLayer`），NLog 当前为 `minlevel="Trace"`，密钥会被写入日志文件。
3. 日志目录无密钥脱敏、无大小上限。

### 修复要求

- 移除源码中的 OEM 主密钥，改为按项目/按机器外部注入（DPAPI、Windows Credential Manager 或 TPM），并加访问控制。
- 0x27 SendKey / Seed 在日志、Trace、UI 历史中脱敏（保留 SubFunction，不保留 payload）。
- Release 日志默认 `Info`，关闭原始帧 hex；NLog 增加滚动与总量上限。
- 按泄露事件处理并轮换已提交过的密钥。
- CI 增加 secret scanning（如 gitleaks），阻断密钥再次入库。

### 验收标准

- 源码与构建产物中搜索不到 OEM 主密钥常量。
- 发送 0x27 SendKey 后，日志/Trace 中不出现密钥字节。
- 密钥从外部安全存储读取，缺失时明确报错而不是回退到内置值。
- 安全访问功能在目标 ECU 上完成一次完整的 Seed/Key 解锁回归。
