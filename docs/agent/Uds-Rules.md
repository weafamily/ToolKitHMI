# UDS 开发规则

## 八、UDS 协议规则

### 8.1 诊断服务执行规范 🔴

- 所有 UDS 请求必须通过 `UdsProtocolStack.ExecuteAsync` 执行
- **禁止** 绕过协议栈直接构造 ISO-TP 帧发送
- 并发请求通过 `_executionLock` 串行化
- 会话切换自动处理（Phase 2 自动切换到所需会话）

### 8.2 安全访问规范 🔴

- 安全访问必须使用 `RequestSecurityAccessAsync`（自动请求种子→计算密钥→发送密钥）
- 安全算法选择由 OEM 类型决定
- 收到全 0 种子视为 ECU 已解锁，跳过密钥验证
- 安全访问失败后必须调用 `_sessionState.LockSecurity()`

### 8.3 TesterPresent 规范 🔴

- TesterPresent 使用功能寻址 (0x7DF) + SuppressPositiveResponse
- **禁止** TesterPresent 与诊断请求共用物理寻址 CAN ID
- TesterPresent 必须通过 `StartTesterPresentAsync` / `StopTesterPresentAsync` 管理
- 关闭协议栈前必须先停止 TesterPresent

### 8.4 ISO-TP 传输规范 🔴

- 单帧（SF）≤ 7 字节净荷（经典 CAN）或 ≤ 62 字节净荷（CAN FD）
- 多帧（FF+CF）> 7 字节（经典 CAN）或 > 62 字节（CAN FD）
- 流控帧（FC）必须正确设置 BS/STmin 参数
- **禁止** 手动构建 ISO-TP 帧（由 `UdsTransportLayer` 自动处理）
