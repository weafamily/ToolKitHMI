# ISO 14229 UDS 请求指令合规测试设计

> 版本 1.0 · 2026-08-19 · 状态：待评审
> 目标：为 Allinone 的 UDS 请求指令（UdsToolView 手动/批量/命令序列入口 → UdsProtocolStack 六阶段管线 → ISO-TP 传输）设计满足 ISO 14229-1 规范的测试用例，并给出自动化落地与报告方案。
> 前置交付物：`docs/views/UdsToolView-View.md`（VM 层 AC-01~68 已全覆盖）。

---

## 1. 目的与范围

| 项 | 内容 |
|---|---|
| 目的 | 以 ISO 14229-1:2020 为基准，对 UDS 请求指令的**编码、负响应处理、时序、会话/安全、传输**五个维度建立可追溯、可自动化的用例集 |
| 范围 | 协议栈层（`Services/Uds/Core`、`Pipeline`、`Services/*Handler`、`Security`）+ ISO-TP 层（`IsoTpStateMachine`/`IsoTpFrame`）+ VM 指令入口（衔接既有 AC 框架） |
| 不包含 | 刷写服务实现（0x34/0x36/0x37/0x38 本项目未实现处理器）、ECU 侧行为仿真（HIL 阶段另议） |
| 交付 | 本设计文档 → 协议栈层合规测试代码 → 运行器扩展与 Excel 合规报告 |

## 2. 规范依据

| 条款 | 内容 | 对应被测代码 |
|---|---|---|
| ISO 14229-1:2020 Annex A 各服务表 | 每 SID 请求/响应/负响应格式、子功能与参数编码 | `Services/*Handler.BuildRequest/ParseResponse` |
| ISO 14229-1:2020 Table A.1 | NRC 编码（0x10~0x7F）与含义 | `UdsResponse`、`UdsNrcComplianceTests` |
| ISO 14229-1:2020 Table A.31（0x19） | readDTCInformation 子功能格式、DTCStatusAvailabilityMask 规则 | `ReadDtcInfoHandler` |
| ISO 14229-1:2020 Annex C（时序） | P2、P2*、S3Client/S3Server、NRC 0x78 处理 | `UdsTiming`、`ResponsePendingRetryPolicy`、`UdsProtocolStack` Phase 4 |
| ISO 14229-1:2020 §11（安全访问 0x27） | 种子等级仅奇数、请求种子→发送密钥序列、全零种子语义 | `SecurityAccessHandler`、`SecurityAlgorithmManager` |
| ISO 15765-2:2016 | SF/FF/CF/FC 帧格式、PCI、BS/STmin、N_As/N_Bs/N_Cr 时序 | `IsoTpStateMachine`、`IsoTpFrame`、`UdsTransportLayer` |
| ISO 14229-2:2020（会话层时序） | S3 与会话超时 | `UdsSessionStateMachine`、`UdsConstants` |

## 3. 被测对象与现状盘点

### 3.1 六阶段管线（`UdsProtocolStack.ExecuteAsync`，UdsProtocolStack.cs:388 起）

| 阶段 | 职责 | 合规测试锚点 |
|---|---|---|
| Phase 0 构建上下文 | 服务启用检查；`SuppressPositiveResponse` 规则（功能寻址 && sid≠0x3E && !(0x27 奇数子功能)，:459-461）；按 SID 选超时：0x11→P2*、0x3E→P2_TP、其余→P2（:462-467） | 编码层/时序层 |
| Phase 1 责任链 | 参数校验（SID 非空、子功能≤0xFE）、定时参数校验（TimeoutMs ∈ [10,60000]）、会话校验（仅日志提示不拦截，见 3.3） | 编码层/会话层 |
| Phase 3 工厂+策略 | `IsSupported`/`Create`/`BuildRequest`；构建异常→ValidationError | 编码层 |
| Phase 4 ISO-TP 传输 | SPR 分支无等待发送；否则 SendAndWait + NRC 0x78 循环（P2→P2*） | 时序层/传输层 |
| Phase 5 解析响应 | 正响应/NRC/超时解析；5.1 特殊 SID 状态同步（会话/安全） | NRC 层/会话层 |
| Phase 6 发布事件+日志 | `DiagnosticEvent` 两阶段发布：发送前 Pending 行（UI 时效性，非 ISO 要求）+ 最终结果同 `PendingId` 原行补全；最终结果语义不变（仅对最终响应呈现完整行） | 可观测性 |

### 3.2 服务处理器（15 个，`Services/Uds/Services/`）

| SID | Handler | 关键合规点 |
|---|---|---|
| 0x10 | SessionControl | 子功能 ∈ {01 Default, 02 Programming, 03 Extended, 04 SafetySystem} |
| 0x11 | EcuReset | 子功能 ∈ {01 Hard, 02 KeyOffOn, 03 Soft}；响应超时 P2*；复位后恢复延迟 2000/500ms |
| 0x14 | ClearDiagnosticInformation | 请求 = 14 + 3 字节 DTC 组（如 `14 FF FF FF`）；需 Extended 会话 |
| 0x19 | ReadDtcInfo | 子功能 01/02/04/06/0A/0B；0x0A 请求格式 `19 0A` 无掩码（ReadDtcInfoHandler.cs:32）；**0x02 与 0x0A 响应均含 availabilityMask、DTC 从 data[3] 起**（P2-10 修正，:51-54）；0x0B 无掩码 |
| 0x22 | ReadDataByIdentifier | `22 + 2字节DID`；DID 0x0000 保留→客户端校验无效；响应 `62 + DID + data` |
| 0x23 | ReadMemoryByAddress | addressAndLengthFormatIdentifier + 地址 + 长度；需 Extended |
| 0x27 | SecurityAccess | 请求种子等级仅奇数 1/3/5/7；全零种子=已解锁跳过；发送密钥用 level+1；失败后 LockSecurity |
| 0x28 | CommunicationControl | 子功能 + communicationType；SPR 时子功能 `\|0x80`（CommunicationControlHandler.cs:19-21）；commType 取 DataPayload[0]，缺省 0x01 |
| 0x2E | WriteDataByIdentifier | `2E + 2字节DID + data`；VM 支持自动回读（0x22 同 DID） |
| 0x2F | InputOutputControl | `2F + 2字节DID + controlOptionRecord`（DID 在子功能之前，VM 前缀 `2F FD A0 03`） |
| 0x31 | RoutineControl | 子功能 01/02/03 + 2 字节 routineIdentifier + 记录 |
| 0x3E | TesterPresent | `3E 80`（SPR）；间隔 3s；S3Client=4s < min(P2*, S3Server) |
| 0x85 | ControlDtcSetting | 子功能 01 On / 02 Off |

### 3.3 会话/安全规则（当前实现语义）

- `UdsSessionRequirements.ExtendedSessionServices` = {0x11, 0x27, 0x2E, 0x2F, 0x31, 0x28, 0x85, 0x14, 0x23}；`AllowedInDefault` = {0x10, 0x22, 0x19, 0x3E}；刷写 {0x34,0x36,0x37,0x38} 不拦截（依赖 ECU NRC）。
- **Phase 2 会话自动切换已取消**：Extended 会话依赖用户先手动 `10 03`；SessionCheckHandler 仅记日志不拦截（UdsRequestPipeline.cs:77-119）。
- 安全访问需 Extended 会话；`RequestSecurityAccessAsync` 自动完成 请求种子→计算密钥→发送密钥 序列。

### 3.4 时序常量（UdsConstants.cs，逐条有测试锚点）

| 参数 | 值 | ISO 依据 |
|---|---|---|
| P2（默认响应超时） | 50ms | ISO 14229-2（服务器 25~5000ms 区间内） |
| P2*（扩展） | 5000ms | Annex C，用于 0x11 复位等 |
| P2_TP（0x3E） | 常量 2000ms；**D1 已修复（2026-08-19）**：0x3E 分支改读 `UdsTiming.TesterPresentP2Ms`（UdsProtocolStack.cs:465），实际生效 2000ms | 项目工程选择 |
| 0x78 重试 | 每次收到 0x78（含 ECU 连发）重启 P2* 窗口继续等待（`ResponsePendingRetryPolicy.WindowTimeoutMs`），不重发请求；每次等待消费一次单请求预算（`ResponsePendingBudget`，由策略 `Begin()` 生成），次数（`UdsTiming.MaxPendingRetryCount`=100）或总时长（`UdsTiming.PendingTotalBudgetMs`=120000ms）越界 → 以明确原因的失败结果结束，不再等待；P2* 窗口内 ECU 无任何响应（含后续 0x78）→ 传输层窗口超时失败；窗口初值取配置 `P2StarTimeoutMs`（默认 5000ms），0x50 正响应广播的 P2*ServerMax 动态覆盖 | ISO 14229-2 标准语义（0x27/0x31/0x34/0x36 长处理 ECU 合法连发不被截断）+ 客户端自保护栏（防异常 ECU 无限占用执行门） |
| S3Client | 4000ms < min(P2*, S3Server) | ISO 14229-2 |
| TesterPresent 间隔 | 3000ms，功能寻址 0x7DF + SPR | §8.3 项目规则 |
| ISO-TP | N_As/N_Ar=25ms、N_Bs/N_Br/N_Cs/N_Cr=75ms、STmin=10ms、BS=0（不限） | ISO 15765-2 |
| 帧容量 | SF≤7/62B、FF≤6/62B（CAN FD 超 4095B 用 32 位转义首帧，净荷 58B）、CF≤7/63B、最大 PDU 经典 CAN 4095B / CAN FD 1MiB | ISO 15765-2:2016 |
| STmin 解码 | 0x00-0x7F=ms、0xF1-0xF9=100μs、0x80-0xEF/0xFA-0xFF 保留→回退配置默认（IsoTpStateMachine.cs:428-446） | ISO 15765-2 §9.2.3 |

### 3.5 既有测试资产（不重复造轮子）

| 文件 | 已覆盖 |
|---|---|
| `UdsNrcComplianceTests` | NRC 0x78 标记、合规/不合规 NRC 集合、服务专属文案、每 Handler `GetSupportedNrcs` 与 ISO 对照 |
| `UdsSessionRequirementsTests` | ExtendedSessionServices 精确集合 |
| `UdsRequestPipelineTests` | 空 SID/非法子功能/安全与编程会话前置 |
| `UdsSessionStateMachineTests` / `ResponsePendingRetryPolicyTests` / `ResponsePendingBudgetTests` | 会话状态机、0x78 窗口值与策略参数校验、单请求预算双护栏（次数/总时长越界、Begin 每请求独立） |
| `IsoTpStateMachineTests` / `IsoTpFrameParserTests` | SF/FF/CF/FC、FD escape 帧解析 |
| `ReadDtcInfoHandlerTests` | 0x19 各子功能响应解析（0x02/0x0A 掩码规则） |
| `SecurityAlgorithmTests` | 各 OEM 算法密钥计算 |
| VM 层 AC-01~68 | 指令入口/批量/序列/TP/配置（`UdsToolViewModelTests` + `UdsToolViewAcceptanceTests`） |

**缺口**（本设计补）：① 按 SID 的请求编码正向/负向向量；② NRC 0x10~0x7F 全表在协议栈层的端到端映射（现为 Handler 层文案级）；③ 时序参数边界与 0x78 状态机端到端；④ 会话/安全序列端到端（请求种子→密钥→锁定）；⑤ ISO-TP 帧层时序向量（STmin 编码/BS/FC 状态/超时）。

## 4. 覆盖维度与矩阵

编号规则：`ISO14229-<域>-<SID或参数>-<P正向|N负向><序号>`
域：`ENC`（编码）/ `NRC`（负响应）/ `TIM`（时序）/ `SES`（会话）/ `SEC`（安全）/ `TP`（传输）/ `VM`（指令入口，直接引用 AC 编号）

| 维度 | SID/参数 | 已覆盖 | 待补 | 优先级 |
|---|---|---|---|---|
| ENC | 0x10/0x11/0x14/0x19/0x22/0x23/0x27/0x28/0x2E/0x2F/0x31/0x3E/0x85 | VM 前缀层（0x14/0x19/0x2E/0x2F） | 各 SID BuildRequest 正/负向量 | P0 |
| NRC | 0x10~0x7F 全表 | Handler 文案 + 集合校验 | 协议栈端到端：mock 响应 `7F sid nrc` → Status/NrcCode 映射 | P0 |
| TIM | P2/P2*/P2_TP/0x78/S3/复位延迟 | 策略值对象单测 | 管线端到端（0x78 循环退出、预算耗尽→Timeout、SPR 不等待） | P0 |
| SES | 会话状态机 + Extended 依赖 | 状态机单测 | 端到端序列（10 03 → 0x2E 可执行；Default 下日志提示） | P1 |
| SEC | 0x27 序列 | 算法单测 | 端到端序列（种子→密钥→锁定；全零种子；奇数等级校验） | P1 |
| TP | SF/FF/CF/FC + 时序 | 帧解析单测 | 帧层时序向量（STmin 编码、BS 分块、WT/OVFLW、N_Bs 超时） | P1 |

## 5. 测试用例设计

### 5.1 请求编码向量（ENC，P0）

**方法**：每 SID 一张向量表——正向（合法参数 → 期望请求 PDU）+ 负向（非法参数 → 客户端校验错误，不产生发送）。期望 PDU 为**应用层字节（不含 ISO-TP PCI/填充）**，与 handler `BuildRequest` 输出对照。

| 编号 | 条款 | 前置 | 输入 | 期望 |
|---|---|---|---|---|
| ISO14229-ENC-0x10-P01 | Annex A 0x10 | 无 | subFunction=0x03 | 请求 `10 03`，Success |
| ISO14229-ENC-0x10-P02 | Annex A 0x10 | 无 | subFunction=0x04 | 请求 `10 04`（安全系统会话；SessionType 枚举补全后合法） |
| ISO14229-ENC-0x10-N01 | Annex A 0x10 | 无 | subFunction=0x05（非法） | 客户端校验失败（不发送） |
| ISO14229-ENC-0x11-P01 | Annex A 0x11 | 无 | subFunction=0x01 | 请求 `11 01`，且 Phase 0 选择 P2* 超时 |
| ISO14229-ENC-0x11-N01 | Annex A 0x11 | 无 | subFunction=0x04（非法） | 校验失败 |
| ISO14229-ENC-0x14-P01 | Annex A 0x14 | 无 | 无参数（组 FF FF FF） | 请求 `14 FF FF FF`（与 VM 前缀规则一致） |
| ISO14229-ENC-0x19-P01 | Table A.31 | 无 | subFunction=0x0A | 请求 `19 0A`（0x0A 无掩码，ReadDtcInfoHandler.cs:32） |
| ISO14229-ENC-0x19-P02 | Table A.31 | 无 | subFunction=0x02 + statusMask=0x08 | 请求 `19 02 08` |
| ISO14229-ENC-0x19-N01 | Table A.31 | 无 | subFunction=0x03（未定义） | 校验失败（**生产未实现，测试跳过**——0x03 实为合法子功能，见 §10 D4） |
| ISO14229-ENC-0x22-P01 | Table A.1 0x22 | 无 | DID=F190 | 请求 `22 F1 90`；响应 `62 F1 90 ...` 解析 Success |
| ISO14229-ENC-0x22-N01 | Table A.1 0x22 | 无 | DID=0x0000（保留） | 校验失败「DID=0x0000为保留值」（D3 已下沉到 Handler，2026-11-29） |
| ISO14229-ENC-0x22-N02 | Table A.1 0x22 | 无 | DID 缺省 | 校验失败「需要提供 DID」 |
| ISO14229-ENC-0x22-N03 | Table A.1 0x22 | 无 | DID 长度≠2（如 `F1`） | 校验失败「DID 必须为 2 字节」（D3 补全） |
| ISO14229-ENC-0x23-P01 | Annex A 0x23 | 无 | 合法地址长度组合 | 请求 = `23` + addrLenFmt + addr + size |
| ISO14229-ENC-0x27-P01 | §11 0x27 | 无 | level=0x01 | 请求 `27 01`（仅奇数等级允许） |
| ISO14229-ENC-0x27-N01 | §11 0x27 | 无 | level=0x02 且无密钥 | 校验失败「必须提供密钥数据」 |
| ISO14229-ENC-0x27-N02 | §11 0x27 | 无 | level=0x43（越界等级） | 校验失败「安全等级子功能 0x43 非法」（D8） |
| ISO14229-ENC-0x2E-P01 | Table A.1 0x2E | 无 | DID=F190 + payload `AA BB CC` | 请求 `2E F1 90 AA BB CC` |
| ISO14229-ENC-0x2E-N01 | Table A.1 0x2E | 无 | DID 缺省 | 校验失败 |
| ISO14229-ENC-0x2F-P01 | Table A.1 0x2F | 无 | DID=FDA0 + subFunction=0x03 | 请求 `2F FD A0 03`（DID 在子功能之前，与 VM AC-65 一致） |
| ISO14229-ENC-0x28-P01 | Annex A 0x28 | 无 | subFunction=0x01，无 payload | 请求 `28 01 01`（commType 缺省 0x01，CommunicationControlHandler.cs:23-25） |
| ISO14229-ENC-0x28-P02 | Annex A 0x28 | SPR=true | subFunction=0x01 | 子功能置位：`28 81 01`（:19-21） |
| ISO14229-ENC-0x31-P01 | Annex A 0x31 | 无 | subFunction=0x01 + routineId | 请求 `31 01` + 2 字节 routineId |
| ISO14229-ENC-0x3E-P01 | Table A.1 0x3E | 无 | SPR=true | 请求 `3E 80`；SPR 分支无等待发送（Phase 4） |
| ISO14229-ENC-0x85-P01 | Annex A 0x85 | 无 | subFunction=0x01 | 请求 `85 01` |

### 5.2 NRC 全表端到端（NRC，P0）

**方法**：mock 传输层回 `7F <sid> <nrc>`，断言 `UdsServiceResult`：`Success=false`、`NrcCode=<nrc>`、状态（Validation/Timeout/Exception）与文案。分组：

| 组 | NRC | 重点断言 |
|---|---|---|
| 通用 | 0x10/0x11/0x12/0x13/0x14 | 通用文案；0x11/0x12 与本项目 Handler 支持集交叉校验 |
| 条件 | 0x21/0x22/0x24/0x25/0x26 | conditionsNotCorrect 等在 Default 会话的可观测映射 |
| 参数 | 0x31 | requestOutOfRange → 文案含范围语义 |
| 安全 | 0x33/0x35/0x36/0x37 | 0x33 服务专属文案（已有）；0x37 后 `LockSecurity` 语义 |
| 会话 | 0x7E/0x7F | serviceNotSupportedInActiveSession |
| 挂起 | 0x78 | 见 5.3（端到端循环） |
| 刷写 | 0x70/0x71/0x72/0x73 | 文案级（处理器未实现刷写，仅映射校验） |

端到端编号行（栈级 mock `7F <sid> <nrc>`，0x22 通用 / 0x27 服务专属）：

| 编号 | 场景 | 期望 |
|---|---|---|
| ISO14229-NRC-0x10-01 | 0x22 回 `7F 22 10` | NrcCode=0x10，Success=false |
| ISO14229-NRC-0x11-01 | 0x22 回 `7F 22 11` | NrcCode=0x11 |
| ISO14229-NRC-0x12-01 | 0x22 回 `7F 22 12` | NrcCode=0x12 |
| ISO14229-NRC-0x13-01 | 0x22 回 `7F 22 13` | NrcCode=0x13 |
| ISO14229-NRC-0x14-01 | 0x22 回 `7F 22 14` | NrcCode=0x14 |
| ISO14229-NRC-0x21-01 | 0x22 回 `7F 22 21` | NrcCode=0x21 |
| ISO14229-NRC-0x22-01 | 0x22 回 `7F 22 22` | NrcCode=0x22 |
| ISO14229-NRC-0x24-01 | 0x22 回 `7F 22 24` | NrcCode=0x24 |
| ISO14229-NRC-0x31-01 | 0x22 回 `7F 22 31` | NrcCode=0x31 |
| ISO14229-NRC-0x7E-01 | 0x22 回 `7F 22 7E` | NrcCode=0x7E |
| ISO14229-NRC-0x7F-01 | 0x22 回 `7F 22 7F` | NrcCode=0x7F |
| ISO14229-NRC-0x33-01 | 0x27 回 `7F 27 33` | NrcCode=0x33（安全访问拒绝） |
| ISO14229-NRC-0x35-01 | 0x27 回 `7F 27 35` | NrcCode=0x35（密钥无效） |
| ISO14229-NRC-0x37-01 | 0x27 回 `7F 27 37` | NrcCode=0x37（延时未到） |

### 5.3 时序层（TIM，P0）

| 编号 | 场景 | 前置 | 期望 |
|---|---|---|---|
| ISO14229-TIM-P2-01 | 标准 P2 超时 | mock 在 P2 内不回 | Status=Timeout；Phase 0 已选 P2=50ms（断言上下文 TimeoutMs） |
| ISO14229-TIM-P2STAR-01 | 0x11 用 P2* | 发送 0x11 | 上下文 TimeoutMs=5000ms |
| ISO14229-TIM-P2TP-01 | 0x3E 用 P2_TP | 发送 0x3E | 上下文 TimeoutMs=2000ms（D1 已修复，测试断言 2000） |
| ISO14229-TIM-078-01 | 0x78 单次挂起 | mock 先回 `7F xx 78`，再回正响应 | 最终 Success；等待切换 P2*；**不重发请求**（发送次数=1） |
| ISO14229-TIM-078-02 | 窗口超时 | mock 连发 0x78 若干次后沉默 | 每次连发均重启 P2* 窗口继续等待（不重发、不截断）；窗口内 ECU 沉默 → Status=Timeout（不悬挂），断言等待超时序列逐次为 P2* |
| ISO14229-TIM-078-03 | 0x78 期间取消 | 第 2 次挂起时 Cancel | 抛/转 OCE 语义统一（P2-18），不产生 Error 事件 |
| ISO14229-TIM-078-04 | 预算护栏越界 | mock 持续回 `7F xx 78`（小 P2* 窗口 / 单窗口大于总预算两种配置） | 次数或总时长护栏越界 → Success=false、TransportError 含护栏原因、恰好消费完额度后停止接收（不重发、不悬挂）；单窗口大于总预算时首个窗口仍放行（不得 0 等待失败） |
| ISO14229-TIM-SPR-01 | SPR 不等待 | 功能寻址 + 非 0x3E | `SendFramesWithoutWaitAsync` 被调，无超时等待，Success「已发送（抑制正响应）」 |
| ISO14229-TIM-0x27-01 | 0x27 奇数等级 SPR 例外 | 功能寻址 + 0x27 奇数子功能 | 不抑制（Phase 0 例外规则），走正常等待路径（ReceiveAsync 被调） |
| ISO14229-TIM-S3-01 | S3 客户端策略 | 参数校验 | S3Client(4000ms) < min(P2*=5000, S3Server)；TP 间隔 3000ms |

> 实现技巧：时序测试全部**注入小值窗口**（如 P2StarTimeoutMs=100）或直接单测 `ResponsePendingRetryPolicy` 窗口值，禁止真实 sleep 断言；端到端 0x78 循环用 TaskCompletionSource / 队列 mock 控制 ECU 连发-沉默时序。

### 5.4 会话与安全序列（SES/SEC，P1）

| 编号 | 场景 | 期望 |
|---|---|---|
| ISO14229-SES-01 | Default 会话发 0x2E | 不拦截（仅 Debug 日志提示），请求照发（SessionCheckHandler 语义） |
| ISO14229-SES-02 | `10 03` 成功后发 0x2E | 会话状态同步为 Extended；0x2E 正常执行 |
| ISO14229-SES-03 | `10 01` 回 Default | 状态机回 Default；Phase 5.1 同步 |
| ISO14229-SES-04 | 会话切换请求响应 SID 不符 | Validation 错误 |
| ISO14229-SEC-01 | 0x27 level=1 全序列 | 请求 `27 01` → mock 回 `67 01 <seed>` → 自动算密钥发 `27 02 <key>` → 回 `67 02` → Success |
| ISO14229-SEC-02 | 全零种子 | 视为已解锁，跳过密钥计算与发送 |
| ISO14229-SEC-03 | 密钥被拒（0x35） | 失败后 `LockSecurity`；**客户端无安全拦截**（责任链仅 参数→定时→会话 三关，UdsRequestPipeline.cs:144-159），受保护服务的拒绝依赖 ECU NRC |
| ISO14229-SEC-04 | 偶数等级直接请求 | 客户端校验失败 |

### 5.5 ISO-TP 帧层（TP，P1）

| 编号 | 场景 | 期望 |
|---|---|---|
| ISO14229-TP-SF-01/02 | 经典 CAN 7B / CAN FD 62B 边界 | 恰好单帧（SF）编码，无多帧 |
| ISO14229-TP-FF-01 | 8B 数据 | FF(2B PCI) + 1 CF + FC 流控 |
| ISO14229-TP-STMIN-01 | FC 携带 STmin 0x00/0x14/0xF5 | 解析为 0/20ms/1ms（100μs 档 0xF1-0xF9 向上取整为 1ms，IsoTpStateMachine.cs:442-443） |
| ISO14229-TP-STMIN-02 | STmin 保留值 0x80 | 回退配置默认 10ms（IsoTpStateMachine.cs:445-446） |
| ISO14229-TP-BS-01 | FC BS=2 + 5 CF | 每 2 帧等待一次 FC（实现确实按 BS 分块，IsoTpStateMachine.cs:247-272） |
| ISO14229-TP-FC-01/02 | FC=WT / OVFLW | 两者均抛 UdsTransportException（WT：「ECU 请求等待 (FC.WAIT)」IsoTpStateMachine.cs:205；OVFLW：:206——与设计"WT 等待后继续"不同，已按实际断言） |
| ISO14229-TP-NBS-01 | FC 超时（N_Bs=75ms） | 传输失败，释放资源 |
| ISO14229-TP-CF-01 | CF 序号回绕（0xF→0x0） | 正确重组 |
| ISO14229-TP-LEN-01 | 经典 CAN PDU > 4095B | 客户端拒绝（MaxPduSize）；CAN FD 走 32 位转义首帧，上限 MaxCanFdPduSize=1MiB |

### 5.6 VM 指令入口（衔接，不重复）

VM 层 AC-01~68（已实现）覆盖指令入口行为；本设计仅新增交叉向量：协议栈层与 VM 层对同一规则的断言一致性（如 DID 0x0000：VM AC-23 与 ENC-0x22-N01 同规则；0x2F 前缀顺序：VM AC-65 与 ENC-0x2F-P01 同规则）。用例间以注释互引，防止两处规则漂移。

## 6. 数据驱动向量表格式

一份 JSON 向量表同时供协议栈单测与（未来）HIL 回放，单一事实来源。文件：`Allinone.Tests/TestData/iso14229-vectors.json`。

```json
{
  "version": 1,
  "standard": "ISO 14229-1:2020",
  "vectors": [
    {
      "id": "ISO14229-ENC-0x22-P01",
      "clause": "Table A.1 (0x22) + Annex A",
      "layer": "application",
      "sid": "0x22",
      "subFunction": null,
      "dataIdentifier": "F190",
      "dataPayload": "",
      "expectedRequest": "22 F1 90",
      "expectedOutcome": "Success",
      "mockResponse": "62 F1 90 01 02 03",
      "note": "应用层 PDU，不含 ISO-TP PCI 与填充"
    },
    {
      "id": "ISO14229-ENC-0x22-N01",
      "clause": "Table A.1 (0x22)",
      "layer": "application",
      "sid": "0x22",
      "dataIdentifier": "0000",
      "expectedOutcome": "Validation",
      "expectedNrc": null,
      "expectedErrorContains": "DID=0x0000为保留值",
      "note": "客户端侧校验，不产生发送（mockResponse 为空即断言零发送）"
    },
    {
      "id": "ISO14229-TP-STMIN-01",
      "clause": "ISO 15765-2:2016 §9.2.3",
      "layer": "transport",
      "fcStmin": "0x14",
      "expectedStMinMs": 20
    }
  ]
}
```

字段约定：`expectedRequest`/`mockResponse` 为 hex 字符串（空格分隔）；`expectedOutcome` ∈ {Success, Validation, Negative, Timeout, Exception}；`expectedNrc` 十六进制；`layer` ∈ {application, transport}；协议栈用例通过 xUnit `[Theory] + MemberData` 加载该 JSON 执行，HIL 阶段复用同一文件。

## 7. 自动化落地与报告

### 7.1 分层与 mock 点

| 层 | 测试类（新建） | Mock 点 | 执行成本 |
|---|---|---|---|
| 协议栈 | `UdsIso14229ComplianceTests`（ENC/NRC/TIM，数据驱动） | `ICanControllerAdapter` 喂响应序列；`IConnectionConfig` 注入时序参数；`UdsServiceFactory` 真实现 | 毫秒级、无硬件 |
| 会话/安全 | `UdsIso14229SessionSecurityTests` | 同上 + `SecurityAlgorithmManager` | 毫秒级 |
| 传输 | `UdsIso14229TransportTests` | `IsoTpStateMachine` 直测 + 帧流注入 | 毫秒级 |
| VM | 既有 AC 框架（不改） | 既有 | 已有 |
| HIL（可选，阶段 4） | 向量表重放 + 真实/虚拟通道 | TSMaster 虚拟通道或真实 ECU | 分钟级 |

### 7.2 命名与追溯

- 方法名：`ISO14229_<域>_<编号>_<简述>`，`[Fact(DisplayName = "...")]` + `[Trait("IsoClause", "Table A.1 0x22")]`；
- 报告映射 `docs/uds/iso14229-clause-map.json`：条款数组，每条含 `id`、`layer`、`requirement`、`tests`（对 TRX `testName` 的包含匹配片段）；未匹配到用例的条款报告为 `NOT RUN`。

### 7.4 验收标准（每阶段）

| 阶段 | 验收标准 |
|---|---|
| 1 协议栈合规 | ENC/NRC/TIM 全部用例绿；全量回归（752+）无破坏；零真实 sleep 断言 |
| 2 传输层 | TP 用例绿；STmin/BS/FC 状态覆盖表 100% |
| 3 合规报告 | `run-uds-compliance.ps1` 一键执行；68 条款全部出现在 Excel；PASS/FAIL/NOT RUN 与 TRX 一致；Summary/Clauses/Test Results 三表可打开 |
| 4 HIL（可选） | 向量表在虚拟通道回放通过；报告含真实硬件列 |

## 8. 实施步骤（每步评审后进入下一步）

1. **本设计文档评审**（当前）→ 确认覆盖矩阵、用例清单、向量表格式；
2. 阶段 1：`UdsIso14229ComplianceTests.cs`（5.1/5.2/5.3 全部向量）+ `iso14229-vectors.json`；
3. 阶段 2：`UdsIso14229TransportTests.cs` + 会话/安全序列（5.4/5.5）；
4. 阶段 3：运行器扩展 + `iso14229-clause-map.json` → 生成合规 Excel 报告（已完成，见 §11）；
5. 阶段 4（可选）：HIL 向量回放。

## 9. 术语

| 缩写 | 全称 |
|---|---|
| SID/SubFunction | Service Identifier / 子功能码 |
| NRC | Negative Response Code（负响应码） |
| P2/P2*/S3 | 服务响应超时 / 扩展超时 / 会话保持超时 |
| SPR | Suppress Positive Response |
| PCI | Protocol Control Information（ISO-TP 帧类型字节） |
| SF/FF/CF/FC | 单帧/首帧/连续帧/流控帧 |
| BS/STmin | Block Size / 连续帧最小间隔 |
| HIL | Hardware In the Loop |

## 10. 阶段 1 实施记录与差异清单（2026-08-19）

**已实施**（46 用例全绿，全量回归 798/798）：
- `Allinone.Tests\TestData\iso14229-vectors.json`（21 条 ENC 向量）
- `Allinone.Tests\Services\UdsIso14229ComplianceTests.cs`（ENC 21 + NRC 14 + TIM 6 + Phase 0/1 集成 5）
- 未重复既有覆盖：0x78 预算耗尽/取消、Dispose/序列化、TesterPresent、管线空 SID/非法子功能（XML 注释互引）。

**D1/D2 修复记录（2026-08-19，已回归验证）**：

| 编号 | 修复前 | 修复 | 验证 |
|---|---|---|---|
| D1 | 0x3E 超时读 P2StarTimeoutMs（5000），`?? TesterPresentP2Ms` 死代码 | `UdsProtocolStack.cs:465` 改为 `0x3E => UdsTiming.TesterPresentP2Ms`（用户选定最小改动方案） | `ISO14229_TIM_P2TP_01` 断言 2000 |
| D2 | 0x10/0x11 子功能仅校验 HasValue，非法值会编码进请求 | ① `SessionType` 补全 `SafetySystem = 0x04` 成员（UdsEnums.cs）；② `SessionControlHandler` 改 `Enum.IsDefined(typeof(SessionType), …)`；③ `EcuResetHandler` 改 `Enum.IsDefined(typeof(EcuResetType), …)`；④ VM 会话名 switch 补「安全系统会话」；非法抛 InvalidOperationException → Phase 3 捕获为 ValidationError | ENC-0x10-P01/P02/N01、ENC-0x11-P01/N01 + `ISO14229_Phase3_InvalidSubFunction_ReturnsValidationError`（零发送断言） |

**仍跳过的负向向量**（生产代码无对应校验，未写假测试）：

| 向量 | 原因 | 依据 |
|---|---|---|
| ENC-0x19-N01（子功能 0x03） | 0x03 实为 reportDTCSnapshotIdentification（合法），且 BuildRequest 不校验子功能 | ReadDtcInfoHandler.cs:13,23-38 |

> ENC-0x22-N01/N03（D3）与 ENC-0x27-N02（D8）已于 2026-11-29 修复生产校验后启用，见 §11 修复记录。

**剩余差异清单**：

| 编号 | 差异 | 依据 | 结论 |
|---|---|---|---|
| D3 | Handler 层不校验 DID 长度与 0x0000 保留值（仅 VM 层校验，AC-23） | ReadDataByIdentifierHandler.cs | ✅ 已修复（2026-11-29）：Handler 校验 2 字节 + 非 0x0000 |
| D4 | 0x19 子功能缺省 0x02（设计未标注）；0x19-N01 原设计「0x03 未定义」不成立（0x03 合法） | ReadDtcInfoHandler.cs:25 | 设计已按此修正 |

### 阶段 2 实施记录（2026-08-19）

**已实施**（21 用例全绿，全量回归 819/819）：
- `Allinone.Tests\Services\UdsIso14229TransportTests.cs`（13 用例）：TP-SF/FF 边界、STmin 解码（含 100μs 档取整 1ms）、BS 分块、FC=WT/OVFLW 抛异常、N_Bs 超时、CF 序号回绕、PDU>4095 拒绝
- `Allinone.Tests\Services\UdsIso14229SessionSecurityTests.cs`（8 用例）：SES-01~04 栈级会话序列、SEC-01 种子→密钥全序列、SEC-02 全零种子跳过、SEC-03 密钥被拒 LockSecurity、SEC-04 偶数子功能零发送
- 未重复：帧级编码/解析（IsoTpFrameParserTests 42 例）、状态机基础语义（UdsSessionStateMachineTests）、RequestSecurityAccess 失败路径（UdsProtocolStackTests:271-314）

**阶段 2 差异记录（按实际行为断言）**：

| 编号 | 差异 | 依据 | 结论 |
|---|---|---|---|
| D5 | FC=WT 抛 UdsTransportException（设计预想"等待后继续"） | IsoTpStateMachine.cs:205 | 设计已修正；如产品需要 WT 等待语义另议 |
| D6 | ParseStMin 100μs 档（0xF1-0xF9）向上取整为 1ms（0xF5→1 而非 0.5） | IsoTpStateMachine.cs:442-443 | 设计已修正；可接受（int 毫秒精度） |
| D7 | 客户端无安全拦截：密钥被拒后仅 LockSecurity，受保护服务依赖 ECU NRC 拒绝 | UdsRequestPipeline.cs:144-159 | 设计已修正；是否增加客户端拦截属独立决策 |
| D8 | 0x27 子功能不校验安全等级范围（越界等级如 0x43/0x7F 也照发）；原设计"偶数等级禁止"不成立（`27 02+key` 为合法 SendKey） | SecurityAccessHandler.cs | ✅ 已修复（2026-11-29）：仅允许 0x01-0x41/0x61-0x7E 奇数（请求种子）与对应偶数（发送密钥），见 ENC-0x27-N02 |

## 11. 阶段 3 实施记录（2026-11-29）

**交付物**

| 文件 | 职责 |
|---|---|
| `docs/uds/iso14229-clause-map.json` | 68 个条款（ENC 24、NRC 14、TIM 10、SES 5、SEC 4、TP 11）+ 条款描述 + 测试名匹配片段 |
| `tools/UdsComplianceReport/` | 独立控制台工具：TRX 解析 → 条款归并 → Excel（Summary / Clauses / Test Results） |
| `run-uds-compliance.ps1` | 一键运行合规相关测试（默认过滤：`UdsIso14229*` + 条款映射引用的 `UdsProtocolStackTests`/`ResponsePendingBudgetTests`）、输出 TRX、生成 `artifacts/uds-compliance/UDS-Compliance-Report.xlsx` |

**归并规则**

- 对每条条款，用 `tests` 片段对 TRX `testName` 做不区分大小写包含匹配；
- 任一批配用例失败 → `FAIL`；至少一条通过且无失败 → `PASS`；无匹配或仅有 `NotExecuted/Inconclusive` → `NOT RUN`；
- 报告保留匹配用例数、通过/失败/未执行数、耗时、首个失败信息与匹配片段，便于追溯。

**实测**

- 合规相关用例 124 条（`UdsIso14229*` 73：Compliance 51 + SessionSecurity 9 + Transport 13；`UdsProtocolStackTests` 38；`ResponsePendingBudgetTests` 13）；报告 68 条款 `PASS 68 / FAIL 0 / NOT RUN 0`；
- 4 条曾为 NOT RUN 的条款已按「映射到既有用例」收口，不重复造测试：
  - `TIM-078-02` → `ExecuteAsync_Nrc78_EcuPendsRepeatedly_ThenSilent_TimesOut_WithoutHang`（连发 0x78 后沉默 → P2* 窗口超时、不重发）
  - `TIM-078-03` → `ExecuteAsync_Nrc78_Cancellation_ReturnsPromptly`（0x78 等待期间取消快速返回）
  - `TIM-078-04` → `ResponsePendingBudgetTests` 的 `TryConsume_ExceedsCountLimit_ReturnsFalseWithReason` / `TryConsume_ExceedsTotalBudget_UsesActualElapsedTime` / `TryConsume_AfterExhausted_KeepsRejecting`
  - `TIM-S3-01` → 新增 `ISO14229_TIM_S3_01_S3ClientPolicy_BelowP2Star_AndTesterPresentInterval`（锁定 S3Client=4000ms、TP 间隔 3000ms 及其与 P2* 的大小关系，此前无任何用例断言）
- 未映射用例 52 条（`UdsProtocolStackTests` 的 Dispose/事件锁序等与 ISO 条款无关的行为用例，及 Phase 0/1/3 校验），保留在 `Test Results` 表，不影响条款结论。

**D3/D8 生产校验修复（2026-11-29，用户确认后实施）**

| 编号 | 修复 | 新增测试 |
|---|---|---|
| D3 | `ReadDataByIdentifierHandler.BuildRequest`：DID 必须 2 字节且不得为 0x0000，与 VM AC-23 规则一致 | `ENC-0x22-N01`（0x0000）、`ENC-0x22-N03`（长度≠2） |
| D8 | `SecurityAccessHandler.BuildRequest`：仅接受 0x01-0x41/0x61-0x7E 奇数（请求种子）与 0x02-0x42/0x62-0x7E 偶数（发送密钥），越界等级不发送 | `ENC-0x27-N02`（level=0x43） |

> D7（客户端安全拦截）经确认**不改**：需先有"服务→安全等级"配置表，客户端猜测会误拦合法请求，仍由 ECU NRC 兜底。

**使用**

```powershell
.\run-uds-compliance.ps1
# 指定输出/自定义构建目录：
.\run-uds-compliance.ps1 -ResultsDirectory artifacts\uds -BuildOutputPath artifacts\uds\bin
```
