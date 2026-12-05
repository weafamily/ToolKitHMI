# UDS 协议栈架构设计

> 范围：`Allinone/Services/Uds/**` 协议栈、ISO-TP 传输层与 CAN 适配层。
> 维护约定：SID 集合、接口、时序、会话/安全语义任一变更，必须在同一提交内同步更新本文与 [README](README.md)。
> 最后核对：2026-12-05（依据当前源码静态核对，未做 ECU/台架验证）。

---

## 一、定位与分层

UDS 协议栈对上层提供唯一的诊断门面，向下通过适配器复用 CAN 驱动层，不直接依赖具体硬件实现。

```
ViewModel（UdsToolViewModel）
        │  只依赖 IUdsProtocolStack
        ▼
UdsProtocolStack（单例门面）
  ├─ UdsRequestPipeline        责任链：参数 → 定时 → 会话
  ├─ UdsSessionStateMachine    会话/安全状态与 S3 超时
  ├─ IUdsServiceFactory        SID → Handler（策略/工厂）
  ├─ SecurityAlgorithmManager  OEM 安全算法
  └─ DiagnosticEvent / SessionChanged / StackError
        │
        ▼
IUdsServiceHandler（13 个标准服务，模板方法基类）
  └─ BuildRequest / ParseResponse
        │
        ▼
UdsTransportLayer（ISO 15765-2）
  └─ IsoTpStateMachine → IsoTpFrameParser / IsoTpFrameEncoder
        │
        ▼
ICanControllerAdapter（适配器）
  └─ CanControllerAdapter → ICanServiceManager（CAN 驱动层）
```

| 层 | 职责 | 不负责 |
|----|------|--------|
| `UdsProtocolStack` | 请求编排、执行门、0x78 等待、事件发布、TesterPresent | 帧级组包/拆包 |
| `UdsRequestPipeline` | 参数、定时参数、会话三项前置校验 | 具体服务语义 |
| `UdsServiceFactory` | SID 到 Handler 的映射与创建 | 请求收发 |
| `UdsServiceHandler` | 单个服务的请求构建与响应解析、NRC 声明 | 传输层时序 |
| `UdsTransportLayer` / `IsoTpStateMachine` | ISO-TP 收发、流控、超时、重试 | UDS 业务语义 |
| `CanControllerAdapter` | 把 CAN 门面适配为按 ID 收发的异步接口 | 协议栈状态 |
| `Presentation` | 错误/NRC 状态文案呈现 | 协议执行 |

---

## 二、目录职责

| 目录 | 职责 |
|------|------|
| `Services/Uds/Abstractions/` | 协议栈、服务处理器、适配器、配置、结果与错误类型 |
| `Services/Uds/Adapter/` | `CanControllerAdapter`：CAN 门面适配、接收队列与帧缓存 |
| `Services/Uds/Core/` | `UdsProtocolStack`、ISO-TP 传输层与状态机、会话状态机、0x78 策略 |
| `Services/Uds/Factory/` | `UdsServiceFactory` 与 SID 映射表 |
| `Services/Uds/Pipeline/` | 责任链基类与参数/定时/会话校验处理器 |
| `Services/Uds/Services/` | 13 个标准服务处理器与模板方法基类 |
| `Services/Uds/Security/` | `ISecurityAlgorithm`、算法工厂与管理器、OEM 算法实现 |
| `Services/Uds/Presentation/` | `IUdsErrorPresenter` 与正/负/超时/异常等呈现策略 |
| `Services/Uds/Common/` | 会话、NRC、定时、DTC、配置等协议枚举与值对象 |
| `Services/Uds/` 根 | 配置服务实现、内置 CAN ID/服务目录提供者、命令预设模型 |

---

## 三、核心接口设计

### 3.1 `IUdsProtocolStack`

```csharp
Task<bool> AsyncOpen(int channelIndex, uint txId, uint rxId,
    bool useCanFd = false, bool bitRateSwitch = false,
    uint functionCanId = 0x7DF, CancellationToken ct = default);
Task AsyncClose(CancellationToken ct = default);
void UpdateAddresses(uint txId, uint rxId, uint functionCanId);
bool IsOpen { get; }

Task<UdsServiceResult> AsyncExecute(byte sid, byte? subFunction = null,
    byte[]? dataIdentifier = null, byte[]? dataPayload = null,
    CancellationToken ct = default, bool suppressDiagnosticEvent = false);
Task<UdsServiceResult> AsyncExecuteRaw(byte[] requestData, byte expectedSid, CancellationToken ct = default);

Task<UdsServiceResult> AsyncChangeSession(SessionType session, CancellationToken ct = default);
Task<UdsServiceResult> AsyncRequestSecurityAccess(
    SecurityAccessLevelType level, OemType oem, CancellationToken ct = default);
```

事件：`DiagnosticEvent`（诊断日志/报文行）、`SessionChanged`、`StackError`。

约定：

- `IUdsProtocolStack` 注册为单例，全应用唯一实例，内部持有当前通道与 CAN ID。
- `AsyncOpen` 配置 CAN ID、CAN FD 与定时参数；`UpdateAddresses` 只热更新 ID，不重置会话。
- 同一时刻只允许一个请求占用传输层，由内部执行门串行化。

### 3.2 `IUdsServiceHandler`（策略）

```csharp
byte SupportedSid { get; }
string ServiceName { get; }
byte[] BuildRequest(UdsServiceContext context);
UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context);
```

具体处理器继承 `UdsServiceHandlerBase`，只需实现请求构建与正响应解析，并按 ISO 14229-1 Annex A.1 声明服务特有 NRC。

### 3.3 `IUdsServiceFactory`

```csharp
IUdsServiceHandler Create(byte sid);
bool IsSupported(byte sid);
```

映射表为静态字典，支持运行时通过 `RegisterHandler(sid, type)` 扩展；优先从 `IContainerProvider` 解析 Handler，失败时经 `FatalExceptionClassifier` 过滤并记录 Debug，再回退 `Activator.CreateInstance`。

当前注册的 13 个 SID：

| SID | Handler | SID | Handler |
|-----|---------|-----|---------|
| `0x10` | `SessionControlHandler` | `0x14` | `ClearDiagnosticInfoHandler` |
| `0x11` | `EcuResetHandler` | `0x19` | `ReadDtcInfoHandler` |
| `0x22` | `ReadDataByIdentifierHandler` | `0x23` | `ReadMemoryAddressHandler` |
| `0x27` | `SecurityAccessHandler` | `0x28` | `CommunicationControlHandler` |
| `0x2E` | `WriteDataByIdentifierHandler` | `0x31` | `RoutineControlHandler` |
| `0x2F` | `InputOutputControlHandler` | `0x3E` | `TesterPresentHandler` |
| `0x85` | `ControlDtcSettingHandler` |  |  |

### 3.4 `ICanControllerAdapter`

```csharp
void Open(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false);
Task AsyncSend(uint canId, byte[] data, bool isExtended,
    bool isCanFd = false, bool bitRateSwitch = false, CancellationToken ct = default);
Task<byte[]> AsyncReceive(uint canId, int timeoutMs, CancellationToken ct = default);
ICanReceiveHandle BeginReceive(uint canId, CancellationToken ct = default);
void ClearFrameBuffer(uint canId);
void ClearPendingReceivers(uint canId);
event Action<string, Exception?, UdsErrorKind>? ErrorOccurred;
```

- `BeginReceive` 只注册等待者、不启动计时；调用方在发送前注册，发送完成后再 `AsyncWait(timeoutMs)`，消除响应早到丢帧。
- 适配器内部按 CAN ID 维护待接收队列与帧缓存（每 ID 最近 16 帧、2 秒过期）。

### 3.5 安全与配置接口

| 接口 | 职责 |
|------|------|
| `ISecurityAlgorithm` / `ISecurityAlgorithmFactory` | OEM 安全算法与创建入口 |
| `SecurityAlgorithmManager` | 计算密钥，不维护“当前算法”状态 |
| `IUdsConfigService` | UDS 配置加载/保存/模板导出 |
| `IUdsCanIdConfigProvider` | 内置/外部 CAN ID 预设 |
| `IUdsStandardServiceConfigProvider` | 内置标准服务目录 |
| `IUdsErrorPresenter` | 结果状态与错误文案呈现 |

---

## 四、请求执行流程

### 4.1 打开与关闭

1. `AsyncOpen` 校验参数，打开 `ICanControllerAdapter`，配置 CAN FD、CAN ID、P2/P2* 与 S3 超时。
2. 协议栈持有 `UdsTransportLayer`、`UdsSessionStateMachine`、`UdsRequestPipeline`、`IUdsServiceFactory`、`SecurityAlgorithmManager`。
3. `AsyncClose` 停止 TesterPresent、关闭适配器、复位会话；`Dispose` 幂等（`Interlocked` 标志）。

### 4.2 `AsyncExecute` 主链路

```
AsyncExecute
  → 获取执行门（同一时刻仅一个请求）
  → 构建 UdsServiceContext（SID/子功能/DID/负载）
  → UdsRequestPipeline.Execute：参数 → 定时 → 会话
  → IUdsServiceFactory.Create(sid)
  → Handler.BuildRequest(context)
  → UdsTransportLayer.AsyncSendAndWait（ISO-TP 发送 + 等待响应）
  → Handler.ParseResponse（正响应或 NRC）
  → 发布 DiagnosticEvent / SessionChanged
  → 释放执行门后返回 UdsServiceResult
```

- 预处理被拦截时直接返回失败结果，不进入服务处理。
- 0x27 安全访问的外层事务先取得执行门，内部嵌套的 `AsyncExecute` 复用同一执行权，避免自死锁。
- 会话变更在门内只记录，放门后统一发布，订阅者不会在持门期间被调用。

### 4.3 0x78 响应挂起

- 收到 NRC `0x78` 后按 ISO 14229-2 语义切换 P2* 继续等待，**不重发请求**。
- 每次 0x78 重启 P2* 窗口；次数与总时长由每请求独立的 `ResponsePendingBudget` 约束（默认 `0` = 不限制，遵循 ISO 14229-2；可选护栏启用后任一达到即失败，首个 P2* 窗口无条件放行）。
- P2* 窗口内无任何响应时结束本次请求；正响应中的 `P2*ServerMax` 用于重建窗口。

### 4.4 会话与安全

- 会话状态由 `UdsSessionStateMachine` 集中管理，S3 默认 5 秒，后台每 500 ms 检查一次并自动回退 Default。
- 离开非 Default 会话时重置安全状态；会话/安全状态通过原子快照对外读取。
- 0x27 流程为 Seed → Key：Seed 请求不可重发（`allowRetry=false`），握手期间 TesterPresent 跳过本拍。
- 安全算法通过 `ISecurityAlgorithmFactory.Create(OemType)` 选择，算法异常转换为 `SecurityKeyResult` 业务结果，不向协议栈逃逸。

### 4.5 TesterPresent 与功能寻址

- TesterPresent 由 `PeriodicLoopRunner` 管理周期、取消与退出等待，启停幂等。
- `IsFunctionalAddressing` 决定功能寻址 ID 的使用；物理/功能寻址均通过适配器统一下发。

---

## 五、ISO-TP 传输层设计

| 能力 | 实现 |
|------|------|
| 单帧 / 首帧 / 连续帧 / 流控帧 | `IsoTpFrameEncoder` / `IsoTpFrameParser` / `IsoTpStateMachine` |
| 帧格式 | 由 `UdsConnectionConfig.FdFrame` 决定：经典 CAN ≤ 8 字节，CAN FD ≤ 64 字节 |
| 发送路径 | `AsyncSend` → 数据长度 ≤ 单帧上限走 SF，否则走 FF/CF + 等待 FC |
| 接收路径 | `AsyncReceive` / `BeginReceive` → 解析 SF/FF/CF |
| 超时 | `N_As`、`N_Bs`、`N_Cr` 可配置；未配置 `N_Cr` 时回退调用方超时 |
| 重试 | `UdsTiming.MaxRetries` / `RetryDelayMs`；安全访问 Seed 等握手步骤禁用重试 |
| 帧日志 | 每次事务返回实测 `IsoTpFrameLog`，供 UI 渲染请求/响应列 |

关键竞态处理：

1. **单帧响应早到**：发送前 `BeginReceive` 预注册，发送完成后再开始超时计时。
2. **多帧 FC 冲突**：FC 与响应共用 RxId，多帧路径不预注册响应等待者，依赖适配器帧缓存兜底。
3. **接收注册临界区**：适配器用 `_rxSync` 使“查缓存 + 入队”与“取等待者 + 写缓存”原子化。
4. **发送前清理**：每轮请求前清空旧帧缓存与超时接收器，避免旧帧被新请求消费。

---

## 六、依赖注入注册

`App.xaml.cs` 中的 UDS 相关注册：

| 注册项 | 生命周期 | 说明 |
|--------|----------|------|
| `UdsServiceFactory` / `IUdsServiceFactory` | Singleton | SID → Handler 映射 |
| `ICanControllerAdapter` → `CanControllerAdapter` | Singleton | 复用 `ICanServiceManager` |
| `ISecurityAlgorithmFactory` / `SecurityAlgorithmManager` | Singleton | 安全算法 |
| `IUdsProtocolStack` → `UdsProtocolStack` | Singleton | 协议栈门面 |
| `UdsErrorPresenterRegistry` | Singleton | 内置呈现策略在无参构造中注册 |
| `IUdsCanIdConfigProvider` | Singleton | 内嵌 `Files.Uds_BuiltinCanIdPresets.json` |
| `IUdsStandardServiceConfigProvider` | Singleton | 内嵌 `Files.Uds_BuiltinStandardServices.json` |

---

## 七、并发、生命周期与可观测性

1. `AsyncExecutionGate` 串行化请求；关闭前排空在途请求，`Release` 幂等。
2. 会话变更使用 `SessionChangeCollector`，放门后统一发布，避免持门调用订阅者。
3. Pending 行使用单调递增 ID 两阶段发布：发送即出行，最终结果补全同一行，0x78 长等待期间 UI 可见。
4. `Dispose` 使用 `Interlocked` 保证幂等；TesterPresent 由 `PeriodicLoopRunner` 取消并等待退出。
5. `CanControllerAdapter` 按 CAN ID 支持并发接收（如 TesterPresent 与诊断请求并行）。
6. 错误经 `StackError` 与呈现注册表输出；通道生命周期错误与诊断执行错误按 `UdsErrorKind` 路由。

---

## 八、扩展点

### 8.1 新增 UDS 服务处理器

1. 新建 `XxxHandler`，继承 `UdsServiceHandlerBase`，实现 `SupportedSid`、`ServiceName`、`BuildRequest`、`ParsePositiveResponse`。
2. 按需覆写 `GetSupportedNrcs` 与 `GetServiceSpecificNrcDescription`。
3. 在 `UdsServiceFactory.HandlerRegistry` 增加 SID 映射；有依赖注入需求时在容器中注册 Handler。
4. 补充请求构建、正响应、NRC 与超时测试。
5. 同步更新本文“13 个 SID”表与 [README](README.md)。

### 8.2 新增安全算法

实现 `ISecurityAlgorithm`，在 `SecurityAlgorithmFactory` 注册对应 `OemType`，补充已知向量测试；若调整 Seed 长度或异常语义，同步更新 `SecurityAlgorithmManager` 的边界转换说明。

### 8.3 调整 ISO-TP 时序

修改 `UdsTiming`、`UdsConnectionConfig` 或状态机超时分支时，必须同步更新：
- 本文“ISO-TP 传输层设计”；
- 相关单元测试（发送/接收/超时/0x78）；
- 若影响用户可见行为，更新 `docs/views/UdsToolView-View.md`。

---

## 九、历史治理与设计约束

### 9.1 已移除的设计模式

2026-08 死代码治理移除了以下“声明但未接入调用链”的实现：

- 建造者模式：`IsoTpFrameBuilder`（组帧已统一由 `UdsTransportLayer` / 编码器负责）。
- 装饰器模式：`UdsDecorators`（Handler 无包装层）。
- 命令模式：`Command/` 与撤销历史（功能未实现）。
- 抽象工厂：`IUdsProtocolVariant` / `UdsProtocolVariantFactory`（零调用方）。

### 9.2 约束

- 新增模式宣称前必须有接入调用链的代码，禁止“声明但未接入”。
- 接口变更同步 `Abstractions/`、调用方、测试替身与本文示例。
- 删除类型或目录时，同步删除本文相关描述。

---

## 十、变更与维护约定

- **功能变更**：SID、请求流程、ISO-TP 时序、会话/安全语义变化，必须同提交更新本文。
- **新增/维护**：新增 Handler、算法、配置提供者或呈现策略，同步更新本文“核心接口”“扩展点”和 [README](README.md)。
- **接口契约**：`IUdsProtocolStack`、`IUdsServiceHandler`、`ICanControllerAdapter` 的签名变化必须同步测试与文档。
- **命名与归位**：架构文档使用 `XXX_ARCHITECTURE.md`；新增文档归位以 [Directory-Structure.md](../Directory-Structure.md) 第四章为准。

---

## 十一、相关文档

- [CAN/UDS 文档索引](README.md)
- [CAN 驱动层架构设计](CAN_DRIVER_ARCHITECTURE.md)
- [UDS 规则](../agent/Uds-Rules.md)
- [目录结构规范](../Directory-Structure.md)
- [UdsToolView 页面规格](../views/UdsToolView-View.md)
