# UDS 协议栈架构设计文档

## 一、设计概述

本 UDS 协议栈基于 **8 种设计模式** 构建（其中会话安全由枚举驱动的会话状态机集中管理，非 GoF State——见 §4.4），遵循 ISO 14229-1 / ISO 15765-2 标准，目标是实现高度可扩展、可测试、可维护的诊断通信框架。

### 核心技术栈

- **语言框架**: C# / .NET 6+ / WPF (.NET Framework 4.8 兼容)
- **DI 容器**: Prism (UnityContainer)
- **通信协议**: UDS on CAN (ISO 14229-1 / ISO 15765-2)
- **设计模式**: 门面 | 策略 | 工厂 | 责任链 | 观察者 | 状态机(枚举驱动) | 适配器 | 模板方法

### 架构设计评价

**总体评价：架构设计合理，分层清晰，设计模式运用得当。** 核心组件职责明确，耦合度低，扩展性好。

> **风险修复状态 (2026-06-18)**：所有高/中/低优先级风险项已全部修复。详见第十章。

---

## 二、目录结构

```
Services/Uds/
├── UdsConfigService.cs                   ← 配置服务实现（Repository 模式）
├── AppConfigUdsCanIdConfigProvider.cs    ← 内嵌资源 CanId 预设提供者实现
├── AppConfigUdsStandardServiceConfigProvider.cs ← 内嵌资源标准服务目录实现
├── UdsCmdPreset.cs                       ← 请求预设 UI 模型
├── UdsServiceDescriptor.cs               ← 诊断服务 UI 绑定模型
│
├── Abstractions/                         ← 接口层（抽象定义 + 配套值对象）
│   ├── IUdsProtocolStack.cs              ← 协议栈顶层接口
│   ├── IUdsServiceHandler.cs             ← 策略接口
│   ├── IUdsServiceFactory.cs             ← 工厂接口
│   ├── ICanControllerAdapter.cs          ← 适配器接口
│   ├── ICanReceiveHandle.cs              ← 接收等待句柄（注册与超时计时解耦）
│   ├── IUdsConfigService.cs              ← 配置服务接口
│   ├── IUdsCanIdConfigProvider.cs        ← 内置寻址预设提供者接口
│   ├── IUdsStandardServiceConfigProvider.cs ← 标准服务目录接口
│   ├── UdsServiceResult.cs / UdsStackError.cs / UdsErrorKind.cs ← 结果与错误值对象
│   └── UdsServiceContext.cs              ← 服务执行上下文
│
├── Common/                               ← 公共层（协议枚举 + 配置模型 + 工具）
│   ├── （16 个协议枚举）SessionType / EcuResetType / SecurityAccessLevelType /
│   │   TesterPresentType / DtcControlType / DtcReportType / DtcGroupClearType /
│   │   CommunicationControlType / CommunicationType / RoutineControlType /
│   │   InputOutputControlType / UdsParameterType / FlowStatus / IsoTpPciType /
│   │   MemoryAddressLengthAlignType / MemorySizeLengthAlignType
│   ├── （8 个配置/JSON 模型）UdsConnectionConfig / UdsServiceRootConfig /
│   │   UdsSessionRequirements / UdsTiming / UdsDataIdentifierJson /
│   │   UdsParameterPresetConfig / UdsParameterPresetJson / UdsWriteParameterPresetJson
│   ├── UdsResponse.cs                    ← NRC 错误码描述工具类
│   ├── DtcDescriptionCatalog.cs          ← DTC 描述查表器（配置 DtcDescriptions 节，随 ECU 预设切换）
│   └── UdsMessageFormatter.cs           ← UDS/ISO-TP 报文文本格式化
│
├── Core/                                 ← 核心层（协议栈主控 + ISO-TP 传输）
│   ├── UdsProtocolStack.cs               ← 协议栈主类（门面模式）
│   ├── UdsTransportLayer.cs              ← 传输层（ISO 15765-2）
│   ├── UdsSessionStateMachine.cs         ← 会话状态机（枚举驱动）
│   ├── ResponsePendingRetryPolicy.cs     ← NRC 0x78 P2* 等待窗口策略（不可变配置）
│   ├── ResponsePendingBudget.cs          ← NRC 0x78 单请求等待预算（可选护栏，默认 0 = 不限制）
│   ├── SessionChangeCollector.cs         ← 会话变更"门内记录、放门后发布"请求作用域收集器
│   ├── IsoTpFrame.cs                     ← ISO-TP 帧模型
│   ├── IsoTpFrameEncoder.cs / IsoTpFrameParser.cs ← 帧编码器 / 帧解析器
│   ├── IsoTpStateMachine.cs              ← ISO-TP 多帧接收状态机
│   ├── IsoTpState.cs / IsoTpFrameKind.cs / IsoTpFrameDirection.cs ← 状态与帧类型枚举
│   ├── IsoTpFrameLog.cs / IsoTpTransactionResult.cs ← 帧日志 / 事务结果模型
│   └── UdsTransportException.cs / UdsTransportTimeoutException.cs ← 传输异常
│
├── Services/                             ← 策略层（13 个 UDS 服务处理器）
│   ├── UdsServiceHandlerBase.cs          ← 模板方法基类
│   ├── SessionControlHandler.cs          ← SID 0x10 诊断会话控制
│   ├── EcuResetHandler.cs                ← SID 0x11 ECU 复位
│   ├── ClearDiagnosticInfoHandler.cs     ← SID 0x14 清除诊断信息
│   ├── ReadDtcInfoHandler.cs             ← SID 0x19 读取 DTC 信息
│   ├── ReadDataByIdentifierHandler.cs    ← SID 0x22 按标识符读取
│   ├── SecurityAccessHandler.cs          ← SID 0x27 安全访问
│   ├── CommunicationControlHandler.cs    ← SID 0x28 通信控制
│   ├── WriteDataByIdentifierHandler.cs   ← SID 0x2E 按标识符写入
│   ├── InputOutputControlHandler.cs      ← SID 0x2F 输入输出控制
│   ├── RoutineControlHandler.cs          ← SID 0x31 例程控制
│   ├── TesterPresentHandler.cs           ← SID 0x3E 诊断设备在线
│   ├── ControlDtcSettingHandler.cs       ← SID 0x85 DTC 设置控制
│   └── ReadMemoryAddressHandler.cs       ← SID 0x23 按地址读内存
│
├── Factory/                             ← 工厂层
│   └── UdsServiceFactory.cs             ← 服务工厂（工厂模式）
│
├── Pipeline/                             ← 责任链层（请求预处理验证链）
│   ├── UdsRequestPipeline.cs            ← 管道编排
│   ├── UdsRequestHandler.cs             ← 链节点基类
│   ├── ParameterValidationHandler.cs    ← 参数校验
│   ├── TimingCheckHandler.cs            ← 时序校验
│   └── SessionCheckHandler.cs           ← 会话校验
│
├── Adapter/                             ← 适配器层
│   └── CanControllerAdapter.cs          ← CAN 控制器适配器
│
├── Security/                            ← 安全算法层（Seed/Key）
│   ├── ISecurityAlgorithm.cs / ISecurityAlgorithmFactory.cs ← 算法接口
│   ├── SecurityAlgorithmManager.cs      ← 算法管理器（注册与密钥计算调度）
│   ├── SecurityAlgorithmFactory.cs      ← 算法工厂
│   ├── SecurityKeyResult.cs             ← 密钥计算结果模型
│   ├── B70KSVDCSecurityAlgorithm.cs     ← B70 KSV DC 算法
│   ├── B70KSVIUSecurityAlgorithm.cs     ← B70 KSV IU 算法
│   ├── AVATRSecurityAlgorithm.cs        ← AVATR 算法
│   └── SupplierSecurityAlgorithm.cs     ← 供应商算法
│
└── Presentation/                        ← 日志呈现层（状态呈现器）
    ├── IUdsErrorPresenter.cs            ← 状态呈现器接口
    ├── UdsErrorPresenterRegistry.cs     ← 状态呈现器注册表
    └── （8 个状态呈现器）Positive / Negative / Error / Fail / Timeout /
        Validation / Exception / CanNotConnected
```

---

## 三、各类职责与调用关系

### 3.1 核心类职责总览

| 类名 | 文件路径 | 职责 | 实现的设计模式 |
|------|----------|------|---------------|
| `UdsProtocolStack` | `Core/UdsProtocolStack.cs` | 协议栈总调度，整合所有组件，提供统一 API | 门面(Facade) |
| `UdsTransportLayer` | `Core/UdsTransportLayer.cs` | ISO 15765-2 传输层，处理单帧/多帧发送接收 | — |
| `UdsSessionStateMachine` | `Core/UdsSessionStateMachine.cs` | 管理诊断会话状态和安全访问状态 | 状态机(枚举驱动) |
| `UdsServiceHandlerBase` | `Services/UdsServiceHandlerBase.cs` | 服务处理器基类，定义构建/解析骨架 | 模板方法(Template) |
| `UdsServiceFactory` | `Factory/UdsServiceFactory.cs` | 根据 SID 动态创建服务处理器实例 | 工厂(Factory) |
| `UdsRequestPipeline` | `Pipeline/UdsRequestPipeline.cs` | 编排 3 个校验处理器（参数→时序→会话），统一请求预处理 | 责任链(Chain) |
| `CanControllerAdapter` | `Adapter/CanControllerAdapter.cs` | 将 CAN 驱动适配为统一接口 | 适配器(Adapter) |
| `SecurityAlgorithmManager` | `Security/SecurityAlgorithmManager.cs` | 管理 Seed/Key 安全算法注册与密钥计算 | 工厂(Factory) |
| `UdsConfigService` | `UdsConfigService.cs` | 加载/保存 JSON 诊断配置 | 仓储(Repository) |
| `UdsServiceDescriptor` | `UdsServiceDescriptor.cs` | UI 绑定模型，描述诊断服务属性 | — |

### 3.2 13 个服务处理器职责

| 处理器 | SID | 职责 |
|--------|-----|------|
| `SessionControlHandler` | 0x10 | 切换诊断会话（默认/编程/扩展） |
| `EcuResetHandler` | 0x11 | 执行 ECU 复位（硬复位/软复位/KeyOffOn） |
| `ClearDiagnosticInfoHandler` | 0x14 | 清除 DTC 诊断信息 |
| `ReadDtcInfoHandler` | 0x19 | 读取 DTC 信息（按状态掩码/快照/扩展数据） |
| `ReadDataByIdentifierHandler` | 0x22 | 通过 DID 读取 ECU 数据 |
| `SecurityAccessHandler` | 0x27 | 安全访问 Seed/Key 握手 |
| `CommunicationControlHandler` | 0x28 | 控制通信模式（收发使能/禁用） |
| `WriteDataByIdentifierHandler` | 0x2E | 通过 DID 写入数据 |
| `InputOutputControlHandler` | 0x2F | 输入输出控制 |
| `RoutineControlHandler` | 0x31 | 例程控制（启动/停止/结果） |
| `TesterPresentHandler` | 0x3E | 诊断设备在线保活 |
| `ControlDtcSettingHandler` | 0x85 | DTC 设置控制（启用/禁用） |
| `ReadMemoryAddressHandler` | 0x23 | 按地址读取内存 |

### 3.3 调用关系图

```
┌──────────────────────────────────────────────────────────────────────┐
│                        UdsToolViewModel                              │
│  ┌──────────────┐  ┌────────────────┐  ┌──────────────────────────┐ │
│  │IUdsProtocol  │  │ICanService     │  │IUdsConfigService         │ │
│  │Stack         │  │Manager         │  │(DI 注入)                 │ │
│  └──────┬───────┘  └────────────────┘  └──────────────────────────┘ │
└─────────┼───────────────────────────────────────────────────────────┘
          │
          ▼
┌─────────────────────────────────────────────────────────────────────┐
│                     UdsProtocolStack (门面)                          │
│                                                                     │
│  ┌──────────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │UdsRequestPipeline│  │UdsSessionState   │  │IUdsServiceFactory│  │
│  │(责任链)          │  │Machine (状态机)  │  │(工厂)            │  │
│  │                  │  │                  │  │                  │  │
│  │ParameterValid    │  │CurrentSession    │  │Create(sid)       │  │
│  │  → TimingCheck   │  │IsAuthenticated   │  │IsSupported(sid)  │  │
│  │  → SessionCheck  │  │TransitionTo()    │  │RegisterHandler() │  │
│  └──────────────────┘  │SetAuthenticated()│  └────────┬─────────┘  │
│                       └──────────────────┘           │            │
│                                                       ▼            │
│  ┌──────────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │UdsTransportLayer │  │SecurityAlgorithm │  │13个ServiceHandler│  │
│  │(传输层)          │  │Manager(安全算法) │  │(策略+模板方法)   │  │
│  │                  │  │                  │  │                  │  │
│  │SendAndWaitAsync()│  │Register()        │  │BuildRequest()    │  │
│  │SendFramesAsync() │  │Create(oem)       │  │ParseResponse()   │  │
│  │WaitForResponse() │  │CalculateKey()    │  │ParsePositiveRes()│  │
│  └────────┬─────────┘  └──────────────────┘  └──────────────────┘  │
│           │                                                        │
│  ┌────────┴─────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │ICanController    │  │ResponsePending   │  │协议栈事件(观察者)│  │
│  │Adapter (适配器)  │  │RetryPolicy       │  │                  │  │
│  │                  │  │(NRC 0x78 等待)   │  │DiagnosticEvent   │  │
│  │SendAsync()       │  │WindowTimeoutMs   │  │SessionChanged    │  │
│  │BeginReceive()    │  │                  │  │StackError        │  │
│  │ReceiveAsync()    │  │                  │  │                  │  │
│  └────────┬─────────┘  └──────────────────┘  └──────────────────┘  │
│           │                                                        │
└───────────┼────────────────────────────────────────────────────────┘
            │
            ▼
┌───────────────────────┐
│  CanControllerAdapter │
│  ┌─────────────────┐  │
│  │ICanServiceManager│  │
│  │(CAN 硬件驱动)    │  │
│  └─────────────────┘  │
└───────────────────────┘
```

### 3.4 请求执行完整流程

```
用户调用: ExecuteAsync(sid, subFunc, did, data)
    │
    ▼
Phase 0: 构建 UdsServiceContext 上下文
    │
    ▼
Phase 1: 责任链预处理
    Pipeline.Execute(context, sessionState)
    ├── ParameterValidationHandler  → 参数合法性（SID非空、子功能范围）
    ├── TimingCheckHandler          → 超时参数检查（10ms ~ 60s）
    ├── SessionCheckHandler         → 会话模式校验（SID是否允许当前会话）
    └── SecurityCheckHandler        → 安全权限验证（0x2E/0x2F/0x31需解锁）
    任一失败 → 返回 ValidationError
    │
    ▼
Phase 2: 自动会话切换
    GetRequiredSession(sid) → 需要扩展会话的SID自动切换到Extended
    │
    ▼
Phase 3: 工厂创建 Handler + 策略构建请求
    _serviceFactory.Create(sid)  → 根据SID从字典查找Type
    handler.BuildRequest(context) → 子类构建请求字节数组
    │
    ▼
Phase 4: 传输层发送
    _transport.SendAndWaitAsync(requestData, timeoutMs, ct)
    ├── SendFramesAsync() → 单帧/多帧发送
    │   ├── SendSingleFrameAsync() → 数据≤7字节直接发送
    │   └── SendMultiFrameAsync()  → FF+CF序列（流控硬编码为CTS）
    └── WaitForResponseAsync() → 等待ECU响应
    │
    ▼
Phase 5: 策略解析响应
    handler.ParseResponse(responseData, context)
    ├── 空响应检查 → ValidationError
    ├── 负响应 (0x7F) → 解析NRC → NrcError
    ├── SID不匹配 → ValidationError
    └── 正响应 (SID|0x40) → ParsePositiveResponse() → SuccessResult
    │
    ▼
Phase 6: 发布事件
    OnDiagnosticEvent(result, handler.ServiceName) → DiagnosticEvent
    SessionChanged → 状态变更通知
```

---

## 四、设计模式详解

### 4.1 策略模式 (Strategy) — `Services/` 目录

每个 UDS SID 对应一个独立的 `IUdsServiceHandler` 实现，通过 `UdsServiceFactory` 动态切换。

| 文件 | 关键点 |
|------|--------|
| `IUdsServiceHandler.cs` | 策略接口：`SupportedSid`、`ServiceName`、`BuildRequest()`、`ParseResponse()` |
| `UdsServiceHandlerBase.cs` | 模板方法骨架：`ParseResponse()` 自动判断正/负响应，子类实现 `BuildRequest()` + `ParsePositiveResponse()` |
| 13 个 Handler | 每个实现 `BuildRequest()` 构造请求帧，`ParsePositiveResponse()` 解析正响应数据 |

### 4.2 工厂模式 (Factory) — `Factory/UdsServiceFactory.cs`

通过 `Dictionary<byte, Type>` 映射表管理 SID → Handler 的注册关系。**已修复**：优先通过 DI 容器（`IServiceProvider`）解析服务处理器实例，回退到 `Activator.CreateInstance` 动态创建。

```csharp
// 核心映射表
HandlerRegistry = {
    [0x10] = typeof(SessionControlHandler),
    [0x11] = typeof(EcuResetHandler),
    [0x22] = typeof(ReadDataByIdentifierHandler),
    [0x27] = typeof(SecurityAccessHandler),
    // ... 共13个
}

// 修复后：优先通过 DI 容器解析
public IUdsServiceHandler Create(byte sid)
{
    var handlerType = HandlerRegistry[sid];
    if (_serviceProvider != null)
    {
        var handler = _serviceProvider.GetService(handlerType);
        if (handler is IUdsServiceHandler h) return h;
    }
    return (IUdsServiceHandler)Activator.CreateInstance(handlerType)!;
}
```

### 4.3 责任链模式 (Chain of Responsibility) — `Pipeline/UdsRequestPipeline.cs`

3 个处理器按序组装：参数校验 → 定时检查 → 会话校验。任一环节失败立即短路返回。

### 4.4 会话状态机 (State Machine，枚举驱动) — `Core/UdsSessionStateMachine.cs`

管理三种会话状态（Default/Programming/Extended），线程安全的状态管理，支持 S3 超时回退。实现为 `SessionType` 枚举 + `lock` 集中驱动，**非 GoF State**（无状态对象多态，不存在独立的状态类层级）。

### 4.5 观察者模式 (Observer) — `UdsProtocolStack`

定义三种事件类型，协议栈通过 `EventHandler<>` 委托发布（`UdsStackError` 定义于 `Abstractions/IUdsProtocolStack.cs`，`UdsLogEntry`/`UdsSessionInfo` 定义于 `Models/Uds/`），`UdsToolViewModel` 在构造时订阅：

- **`DiagnosticEvent`** (`EventHandler<UdsLogEntry>`): 每次诊断请求完成时触发，覆盖正响应、负响应（NRC）、传输错误、0x78 等待响应；另在收到 NRC 0x78 中间响应时按同一 `PendingId` **增量发布**进度行（阶段 1.5），使中间帧即时上屏，最终结果仍由同一 `PendingId` 补全
- **`SessionChanged`** (`EventHandler<UdsSessionInfo>`): 会话状态机变更时触发。有请求在途（持执行门）时，变更记入该请求的 `SessionChangeCollector`，延迟到**执行权释放后**发布——保证订阅者绝不在持门期间被调用（防同步重入自死锁、异常污染请求结果、慢订阅者拉长持门）；无请求在途（S3 定时器回退、连接/断开）时立即发布
- **`StackError`** (`EventHandler<UdsStackError>`): 协议栈错误时触发（超时、CAN 通信错误）

ViewModel 通过 `Dispatcher.Invoke` 在 UI 线程更新 `DiagnosticLog` 和 `SessionInfo`。

### 4.6 适配器模式 (Adapter) — `Adapter/CanControllerAdapter.cs`

将 `ICanServiceManager` 适配为 `ICanControllerAdapter` 标准接口，隔离底层 CAN 驱动变化。

**已修复**：实现 `ICanMessageObserver` 接口，通过观察者模式接收 CAN 报文。使用 `ConcurrentDictionary<uint, PendingReceiver>` 按 CAN ID 管理待接收任务，通过 `TaskCompletionSource<byte[]>` 将异步回调转换为 `async/await` 模型。实现 `IDisposable` 接口正确释放资源。

### 4.7 模板方法模式 (Template Method) — `Services/UdsServiceHandlerBase.cs`

```
ParseResponse(byte[] response, UdsServiceContext context)
  ├── 1. 空响应检查 → 返回 ValidationError
  ├── 2. 负响应判断 (0x7F) → 解析 NRC → 返回 NrcError
  ├── 3. 正响应 SID 匹配检查
  └── 4. 调用 ParsePositiveResponse() (子类实现)
```

---

## 五、边界处理分析

### 5.1 参数边界校验（责任链）

| 处理器 | 检查内容 | 边界值 | 状态 |
|--------|----------|--------|------|
| `ParameterValidationHandler` | SID 不能为 0 | `sid == 0` | OK |
| `ParameterValidationHandler` | 子功能 ≤ 0xFE | `subFunc > 0xFE` | OK |
| `TimingCheckHandler` | 超时范围 10ms ~ 60s | `timeout < 10` 或 `> 60000` | OK |
| `SessionCheckHandler` | 9 个 SID 需要扩展会话 | 当前会话与要求不匹配 | OK |
| `SecurityCheckHandler` | 0x2E/0x2F/0x31 需要安全解锁 | `IsAuthenticated == false` | OK |

### 5.2 请求构建边界校验

| 位置 | 检查内容 | 处理方式 |
|------|----------|----------|
| `SessionControlHandler.BuildRequest()` | SubFunctionId 必须提供 | 抛出 `InvalidOperationException` |
| `EcuResetHandler.BuildRequest()` | SubFunctionId 必须提供 | 抛出 `InvalidOperationException` |
| `ReadDataByIdentifierHandler.BuildRequest()` | DataIdentifier 必须提供 | 抛出 `InvalidOperationException` |
| `WriteDataByIdentifierHandler.BuildRequest()` | DataIdentifier + DataPayload 必须提供 | 抛出 `InvalidOperationException` |
| `RoutineControlHandler.BuildRequest()` | SubFunctionId + DataIdentifier 必须提供 | 抛出 `InvalidOperationException` |
| `SecurityAccessHandler.BuildRequest()` | SubFunctionId 必须提供 | 抛出 `InvalidOperationException` |

### 5.3 传输层边界校验

| 位置 | 检查内容 | 状态 |
|------|----------|------|
| `UdsTransportLayer.SendSingleFrameAsync()` | 数据≤7字节 | 隐式（调用方保证） |
| `UdsTransportLayer.SendMultiFrameAsync()` | 数据>7字节 | 自动分帧 |
| `CanControllerAdapter.SendAsync()` | 数据≤8字节 | 显式抛出 `ArgumentException` |

### 5.4 响应解析边界校验

| 位置 | 检查内容 | 状态 |
|------|----------|------|
| `UdsServiceHandlerBase.ParseResponse()` | 空响应检查 | OK |
| `UdsServiceHandlerBase.ParseResponse()` | 负响应 `0x7F` 判断 | OK |
| `UdsServiceHandlerBase.ParseResponse()` | 正响应 SID 匹配 | OK |
| `UdsProtocolStack.ExtractSeed()` | 响应数据长度 ≤ 2 | OK |

### 5.5 缺失的边界处理

> **全部已修复 (2026-06-18)**

| 问题 | 严重程度 | 修复状态 |
|------|----------|----------|
| `UdsTransportLayer.SendMultiFrameAsync()` 流控硬编码为 CTS | 高 | **已修复**：发送 FF 后等待 ECU 流控帧（FC），解析 BlockSize/STmin 实现块传输 |
| `CanControllerAdapter.ReceiveAsync()` 为占位实现 | 高 | **已修复**：实现 `ICanMessageObserver`，通过 `ConcurrentDictionary` + `TaskCompletionSource` 异步接收 |
| `UdsProtocolStack.OpenAsync()` 未验证 CAN ID 范围 | 低 | **已修复**：验证 29 位 CAN ID 范围（0 ~ 0x1FFFFFFF） |
| `UdsServiceHandlerBase.ParseResponse()` 负响应长度检查 | 低 | 当前 `response.Length >= 3` 已足够，无需修改 |

---

## 六、资源竞争与线程安全分析

### 6.1 线程安全

| 组件 | 共享资源 | 保护措施 | 状态 |
|------|----------|----------|------|
| `UdsSessionStateMachine` | `_currentSession`、`_isAuthenticated`、`_securityLevel` | `lock(_lock)` 保护所有读写 | **安全** |
| `UdsProtocolStack._testerPresentCts` | `_testerPresentCts`、`_linkedCts` | **已修复**：`lock(_testerPresentLock)` | **安全** |
| `UdsProtocolStack.IsOpen` | `IsOpen` 属性 | `volatile` 修饰 | **安全** |
| `UdsProtocolStack.IsTesterPresentRunning` | `_testerPresentCts` | **已修复**：`lock` 保护状态切换 | **安全** |
| `UdsTransportLayer._isOpen` | `_isOpen` 字段 | `volatile` 修饰，单使用者 | **低风险** |
| `UdsServiceFactory.HandlerRegistry` | `static Dictionary` | 无同步保护，但一般只在初始化时写入 | **低风险** |

### 6.2 具体问题

**问题 1: `UdsProtocolStack` TesterPresent 状态竞争** [文件: `Core/UdsProtocolStack.cs`]
> **已修复**：添加 `_testerPresentLock` 锁，`StartTesterPresentAsync`/`StopTesterPresentAsync` 中所有 `_testerPresentCts`/`_linkedCts` 的创建和销毁操作均在锁保护下执行。

---

## 七、资源泄露分析

### 7.1 IDisposable 实现检查

| 类 | 实现 IDisposable | Dispose 内容 | 状态 |
|----|-----------------|-------------|------|
| `UdsProtocolStack` | 是 | **已修复**：取消/释放 CTS、释放 Transport、退订事件、释放 Adapter | **正确** |
| `UdsTransportLayer` | 是 | 设置 `_disposed = true`、`_isOpen = false` | **正确** |
| `CanControllerAdapter` | 是 | **已修复**：取消所有待接收任务、注销观察者、调用 `Close()` | **正确** |

### 7.2 具体问题

> **全部已修复 (2026-06-18)**

**问题 1: `UdsProtocolStack.Dispose()` 未释放 `_canAdapter`** [文件: `Core/UdsProtocolStack.cs`]
> **已修复**：在 `Dispose` 中添加 `(_canAdapter as IDisposable)?.Dispose()` 调用。

**问题 2: `UdsToolViewModel` 直接创建 `UdsConfigService` 未释放** [文件: `ViewModels/UdsToolViewModel.cs`]
> **已修复**：构造函数添加 `IUdsConfigService? configService` 参数，优先通过 DI 注入，回退到直接创建。`UdsConfigService` 当前无需要释放的资源，生命周期由 DI 容器管理。

**问题 3: `UdsProtocolStack` 构造函数中直接 new 组件** [文件: `Core/UdsProtocolStack.cs`]
> **已修复**：`_serviceFactory` 现通过 DI 注入，生命周期由容器管理。

---

## 八、异常处理分析

### 8.1 异常处理策略

| 位置 | 异常类型 | 处理方式 | 评估 |
|------|----------|----------|------|
| `UdsProtocolStack.ExecuteAsync()` | 所有异常 | 捕获 → 返回 `UdsServiceResult`（含错误信息） | **良好** |
| `UdsProtocolStack.OpenAsync()` | 所有异常 | 捕获 → `OnStackError` + 返回 false | **良好** |
| `UdsProtocolStack.ExecuteRawAsync()` | 所有异常 | 捕获 → 返回 `UdsServiceResult` | **良好** |
| `UdsTransportLayer.SendAndWaitAsync()` | `TimeoutException`、`UdsTransportException` | 重试最多3次（含首次） | **良好** |
| `UdsTransportLayer.SendAndWaitAsync()` | `OperationCanceledException` | 直接抛出（不重试） | **正确** |
| `UdsProtocolStack.TesterPresentLoopAsync()` | 所有异常 | 静默捕获（保活不中断） | **可接受** |
| `UdsProtocolStack.OnDiagnosticEvent()` | 所有异常 | 静默捕获（事件不中断主流程） | **正确** |
| `UdsServiceHandlerBase.ParseResponse()` | N/A | 返回错误结果，不抛异常 | **良好** |
| Handler 的 `BuildRequest()` | 参数缺失 | 抛出 `InvalidOperationException` | **可接受** |

### 8.2 具体问题

> **全部已修复 (2026-06-18)**

**问题 1: `TesterPresentLoopAsync` 静默捕获所有异常** [文件: `Core/UdsProtocolStack.cs`]
> **已修复**：添加 `Debug.WriteLine` 日志记录异常信息，保活不中断但异常可追踪。

**问题 2: Handler `BuildRequest` 抛出异常** [文件: `Services/` 下各 Handler]
> 多个 Handler 在参数缺失时抛出 `InvalidOperationException`。这些异常在 `UdsProtocolStack.ExecuteAsync()` Phase 3 被捕获并转换为 `ValidationError`，行为已足够。当前设计合理，无需修改。

**问题 3: `CanControllerAdapter.ReceiveAsync` 为占位实现** [文件: `Adapter/CanControllerAdapter.cs`]
> **已修复**：实现 `ICanMessageObserver` 接口，通过 `CanServiceManager` 订阅 CAN 报文，使用 `ConcurrentDictionary` + `TaskCompletionSource` 实现异步接收，支持超时和取消。

---

## 九、依赖注入分析

### 9.1 当前 DI 注册状态 [文件: `App.xaml.cs`]

> **全部已修复 (2026-06-18)**

| 服务 | 接口 | 注册状态 | 生命周期 |
|------|------|----------|----------|
| `ICanServiceManager` | `CanServiceManager` | **已注册** | Singleton |
| `ICanServiceFactory` | `CanServiceFactory` | **已注册** | Singleton |
| `ILogService` | `LogService` | **已注册** | Singleton |
| `IUdsProtocolStack` | `UdsProtocolStack` | **已修复** | Singleton |
| `ICanControllerAdapter` | `CanControllerAdapter` | **已修复** | Singleton |
| `IUdsServiceFactory` | `UdsServiceFactory` | **已修复** | Singleton |
| `IUdsConfigService` | `UdsConfigService` | **已修复** | Singleton |

### 9.2 具体问题

> **全部已修复 (2026-06-18)**

**问题 1: `IUdsProtocolStack` 未在 Prism 容器中注册** [严重]
> **已修复**：在 `App.xaml.cs` 中添加 `containerRegistry.RegisterSingleton<IUdsProtocolStack, UdsProtocolStack>()`。

**问题 2: `ICanControllerAdapter` 未注册**
> **已修复**：在 `App.xaml.cs` 中添加 `containerRegistry.RegisterSingleton<ICanControllerAdapter, CanControllerAdapter>()`。

**问题 3: `UdsToolViewModel` 直接创建 `UdsConfigService`**
> **已修复**：`UdsToolViewModel` 构造函数添加 `IUdsConfigService? configService` 参数，DI 注入优先，回退到直接创建。

**问题 4: `UdsServiceFactory` 使用 `Activator.CreateInstance` 而非 DI 容器**
> **已修复**：`UdsServiceFactory` 添加 `IServiceProvider?` 构造函数参数，优先通过 DI 容器解析服务处理器实例，回退到 `Activator.CreateInstance`。

---

## 十、问题汇总与优先级

> **全部已修复 (2026-06-18)**。以下为修复前的问题清单及修复后状态。

### 高优先级（影响功能正确性）

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 1 | DI 未注册 `IUdsProtocolStack` / `ICanControllerAdapter` | `App.xaml.cs` | **已修复**：添加 4 项 UDS 服务注册 |
| 2 | `CanControllerAdapter.ReceiveAsync()` 为占位实现 | `Adapter/CanControllerAdapter.cs` | **已修复**：实现 `ICanMessageObserver` 观察者模式 |
| 3 | `UdsTransportLayer.SendMultiFrameAsync()` 流控硬编码 | `Core/UdsTransportLayer.cs` | **已修复**：等待 ECU 流控帧，解析 BlockSize/STmin |

### 中优先级（影响健壮性）

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 4 | `UdsCommandHistory` 线程不安全 | `Command/UdsCommandHistory.cs` | **已删除**：命令模式死代码治理中移除（2026-08） |
| 5 | `UdsProtocolStack` TesterPresent 状态管理无同步 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `_testerPresentLock` |
| 6 | `_canAdapter` 未在 `Dispose` 中释放 | `Core/UdsProtocolStack.cs` | **已修复**：`(_canAdapter as IDisposable)?.Dispose()` |
| 7 | `IsoTpFrameBuilder.BuildMultiFrames()` 未检查 PDU 上限 | `Builder/IsoTpFrameBuilder.cs` | **已删除**：建造者死代码治理中移除（2026-08） |

### 低优先级（改善建议）

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 8 | `UdsServiceFactory` 使用 `Activator.CreateInstance` | `Factory/UdsServiceFactory.cs` | **已修复**：优先通过 DI 容器解析 |
| 9 | `UdsToolViewModel` 直接 new `UdsConfigService` | `ViewModels/UdsToolViewModel.cs` | **已修复**：改为 DI 注入 |
| 10 | `TesterPresentLoopAsync` 异常完全静默 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `Debug.WriteLine` 日志 |
| 11 | `IsOpen` 等属性无同步保护 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `volatile` 修饰 |
| 12 | `UdsProtocolStack.OpenAsync()` 未验证 CAN ID 范围 | `Core/UdsProtocolStack.cs` | **已修复**：添加 29 位 ID 范围校验 |

### 新增修复：UdsToolViewModel 功能完整性

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 13 | 未订阅协议栈事件（`DiagnosticEvent`/`SessionChanged`/`StackError`） | `ViewModels/UdsToolViewModel.cs` | **已修复**：`SubscribeToEvents()` 订阅三类事件 |
| 14 | `SendUdsRequestAsync` 不传 DID/数据负载 | `ViewModels/UdsToolViewModel.cs` | **已修复**：解析 `CustomDid`/`SelectedDidPreset`/`DataPayload` |
| 15 | `ToggleTesterPresent` 不调用协议栈 | `ViewModels/UdsToolViewModel.cs` | **已修复**：实际调用 `StartTesterPresentAsync`/`StopTesterPresentAsync` |
| 16 | 无 CAN 通道管理（连接/断开） | `ViewModels/UdsToolViewModel.cs` | **已修复**：新增 `ConnectCanBusAsync`/`DisconnectCanBusAsync` |
| 17 | 不检查 CAN 连接状态就发送请求 | `ViewModels/UdsToolViewModel.cs` | **已修复**：发送前检查 `IsOpen` 和 `IsCanConnected` |

---

## 十一、设计优势总结

| 维度 | 评价 |
|------|------|
| **扩展性** | 新增 SID 只需实现 Handler + 注册到 Factory，符合开闭原则 |
| **可测试性** | 接口隔离完善，每个组件可独立 Mock 测试 |
| **维护性** | 责任链各步骤独立，策略按 SID 分离，修改互不影响 |
| **可观测性** | 观察者模式统一事件流，`DiagnosticEvent`/`SessionChanged`/`StackError` 三类事件覆盖全部响应场景 |
| **会话安全** | 会话状态机集中管理（`SessionType` 枚举 + `lock` 驱动），行为随状态变化 |
| **耦合度** | 适配器模式隔离 CAN 驱动，传输层与协议层解耦 |
| **UI 完整性** | `UdsToolViewModel` 完整支持 CAN 通道管理、事件订阅、DID/数据负载传递、TesterPresent 控制 |

---

## 十二、二轮深度分析（2026-06-24 复审）

> 本节聚焦于模式落地真实性、死代码、DI 配置与运行期语义。

### 12.1 设计模式"声明 vs 实际使用"差异

#### 12.1.1 [高] `IsoTpFrameBuilder`（建造者模式）实际未被协议栈使用

**现象**：`UdsProtocolStack` 构造时创建 `_frameBuilder = new IsoTpFrameBuilder()`，但 `UdsTransportLayer` 内部的 `SendSingleFrameAsync` / `SendMultiFrameAsync` **自行手工组帧**，未调用 Builder。

**影响**：
- 建造者模式形同虚设，存在两套组帧逻辑（Builder 一套、TransportLayer 一套）
- 维护时改 Builder 不会影响实际行为，反之亦然，易产生不一致
- 文档声称"集成 12 种设计模式"实际生效的少 1 种

**建议**：二选一：
- 方案 A：删除 `IsoTpFrameBuilder`（若 TransportLayer 手工组帧更直观）
- 方案 B：让 `UdsTransportLayer` 依赖 `IsoTpFrameBuilder`，统一组帧入口

推荐方案 A，因为 `UdsTransportLayer` 的组帧逻辑已与 ISO-TP 时序、CAN FD DLC 填充深度耦合，Builder 难以覆盖。

**处置（已执行）**：方案 A 已执行，`Builder/` 目录与 `IsoTpFrameBuilder` 已于 2026-08 死代码治理中删除。

#### 12.1.2 [高] 装饰器模式 `LoggingHandlerDecorator` 未接入工厂

**现象**：`UdsServiceFactory.Create(sid)` 直接返回原始 Handler，未用 `LoggingHandlerDecorator` 包装。`UdsProtocolStack` 也未在调用 `factory.Create` 后包装装饰器。

**影响**：日志装饰器代码完整但永不执行，属于死代码。

**建议**：
- 方案 A：在 `UdsServiceFactory.Create` 中默认包装 `LoggingHandlerDecorator`
- 方案 B：删除 `UdsDecorators.cs` 整个文件

推荐方案 A，装饰器对调试有价值，且当前 `Debug.WriteLine` 应替换为 `ILogService`。

**处置（已执行）**：采用方案 B，`Decorator/UdsDecorators.cs` 已于 2026-08 死代码治理中删除（三个装饰器均从未接入调用链；如未来重建应接入工厂并使用 `ILogService`）。

#### 12.1.3 [中] 命令模式 `IUdsCommand` / `UdsCommandHistory` 未在 ViewModel 使用

**现象**：`UdsProtocolStack` 持有 `_commandHistory`，但 `ExecuteAsync` 未将请求入栈；`UdsToolViewModel` 也未调用撤销 API。

**影响**：命令模式与历史栈形同虚设，撤销/重做功能不可用。

**建议**：若短期不实现撤销功能，应删除 `Command/` 目录避免误导；若要实现，需在 `ExecuteAsync` 成功后 `_commandHistory.Push(command)`，并在 ViewModel 暴露 `UndoCommand`。

**处置（已执行）**：已删除 `Command/` 目录（`UdsRequestCommand`/`UdsCommandHistory`）及 `Interfaces/IUdsCommand.cs`，撤销/重做功能实现前不再保留。

#### 12.1.4 [中] 抽象工厂 `IUdsProtocolVariant` / `UdsProtocolVariantFactory` 零调用方

**现象**：`IUdsProtocolVariant` / `IUdsProtocolVariantFactory`（`Abstractions/`）与 `UdsProtocolVariantFactory` / `UdsProtocolVariant`（`Factory/`）四个类型互为实现，但全仓无任何调用方——`UdsProtocolStack` 未持有、`App.xaml.cs` 未注册 DI、测试项目零引用。

**影响**：抽象工厂宣称（§一 模式清单、§3.1 表、§十一 优势表）与实际不符，属 AGENTS §11.2 禁止的"声明但未接入"。

**建议**：变体族若确有 OEM 扩展需求，应先在调用链接入（由协议栈持有工厂、变体决定 SID 支持集）后再宣称；否则删除。

**处置（已执行）**：采用删除——4 个类型与 §四 中"抽象工厂"小节及四处宣称已一并移除。变体能力如未来需要，应在 §4.2 工厂模式之上重建并接入调用链。

### 12.2 DI 配置层面的问题

#### 12.2.1 [中] `IUdsProtocolStack` 注册为 Singleton 但持有 CAN 通道状态

**现象**：`UdsProtocolStack` 注册为 Singleton，内部 `_transport` 持有 `_channel`、`_txId`、`_rxId` 等通道状态。`OpenAsync` 修改这些状态，`CloseAsync` 重置。

**影响**：
- 单例协议栈无法同时诊断多个 ECU（不同 CAN ID 对）
- 若两个 ViewModel 同时调用 `OpenAsync` 配置不同通道，后调用者覆盖前者状态

**评估**：当前项目只有 `UdsToolViewModel` 使用 UDS，暂无冲突。但架构上 Singleton + 可变通道状态是隐患。

**建议**：
- 短期：在 `OpenAsync` 开头检查 `IsOpen`，若已打开且参数不同则抛异常或返回 false
- 长期：改为 `Transient` 生命周期，每个 ViewModel 持有独立协议栈实例

#### 12.2.2 [中] `ICanControllerAdapter` 注册为 Singleton，但 `Open/Close` 修改状态

**现象**：同上，`CanControllerAdapter` 单例持有 `_channel`、`_txId`、`_isOpen` 等可变状态。

**影响**：与 12.2.1 相同，多消费者场景下状态互相覆盖。

**建议**：改为 `Transient`，由 `UdsProtocolStack`（也改 Transient）独占持有。

#### 12.2.3 [低] `UdsProtocolStack` 构造函数中 `new` 多个内部组件，绕过 DI

**现象**：
```csharp
_transport = new UdsTransportLayer(canAdapter, log);
_sessionState = new UdsSessionStateMachine();
_serviceFactory = serviceFactory ?? new UdsServiceFactory();
_pipeline = new UdsRequestPipeline();
_securityManager = securityManager ?? new SecurityAlgorithmManager(new SecurityAlgorithmFactory(_log));
```

**影响**：`UdsTransportLayer`、`UdsSessionStateMachine`、`UdsRequestPipeline` 无法被 Mock，单元测试只能通过 `ICanControllerAdapter` 间接控制传输层行为。

**评估**：这些组件行为稳定，不注入可接受。原 `_frameBuilder`/`_commandHistory` 字段未使用，已随死代码治理删除（见 12.1）。

### 12.3 运行期语义问题

#### 12.3.1 [高] `UdsTransportLayer.Open` 不调用 `_adapter.Open`

**现象**：`UdsTransportLayer.Open` 仅设置自身的 `_channel`、`_txId` 等字段，不调用 `ICanControllerAdapter.Open`。`UdsProtocolStack.OpenAsync` 中需要单独调用 `_canAdapter.Open`。

**影响**：
- 职责分裂，调用方必须记得先 `adapter.Open` 再 `transport.Open`
- 单元测试中若只调用 `transport.Open`，`SendAndWaitAsync` 会抛"适配器未打开"

**建议**：让 `UdsTransportLayer.Open` 内部调用 `_adapter.Open`，统一入口。或在 `UdsProtocolStack.OpenAsync` 中明确顺序并加注释（当前已注释，但 TransportLayer.Open 仍可被独立误用）。

#### 12.3.2 [中] `CanControllerAdapter.ReceiveAsync` 按 CAN ID 严格匹配

**现象**：`OnMessageReceived` 中 `if (!_pendingQueues.TryGetValue(canId, out var queue))` 严格按 CAN ID 匹配等待队列。

**影响**：
- 若 ECU 响应 CAN ID 与请求的 RxId 不一致（如功能寻址 7DF 请求，ECU 用 7E8 响应），会收不到响应
- 功能寻址模式下 `IsFunctionalAddressing=true` 发送 7DF，但接收仍按 `_rxId`（如 7E8）等待，需要 ECU 严格按规范响应

**评估**：ISO 14229 规定功能寻址请求的响应必须用物理寻址 ID，当前设计正确。但 `_rxId` 必须在 `OpenAsync` 时正确配置为物理寻址 ID，否则失败。建议在文档和 UI 上明确提示。

#### 12.3.3 [中] `UdsProtocolStack.ExecuteAsync` 的 Phase 0-3 自动会话切换隐含多次往返

**现象**：`ExecuteAsync` 内部按 SID 自动判断需要的会话，依次执行：
- Phase 0: 参数校验（pipeline）
- Phase 1: 安全访问检查
- Phase 2: 会话切换（若需要 Extended）
- Phase 3: 安全访问解锁（若需要）
- Phase 4: 实际请求

**影响**：
- 一次 `ExecuteAsync(0x2E)` 可能产生 4 次总线往返（10 03 → 27 01 → 27 02 → 2E ...）
- 每次往返都有超时等待，总耗时显著增加
- 调用方无法预知实际发送了多少帧

**建议**：
- 在 `UdsServiceResult` 中补充 `FramesSent` 计数和 `TotalElapsedMs`
- UI 层显示"自动会话切换"提示，避免用户以为卡死

### 12.4 死代码汇总

| 文件/成员 | 状态 | 建议 |
|-----------|------|------|
| `Builder/IsoTpFrameBuilder.cs` | **已删除**（2026-08 死代码治理） | — |
| `Decorator/UdsDecorators.cs` | **已删除**（2026-08 死代码治理） | — |
| `Command/UdsRequestCommand.cs` + `UdsCommandHistory.cs` | **已删除**（2026-08 死代码治理） | — |
| `UdsProtocolStack._frameBuilder` 字段 | **已删除**（2026-08 死代码治理） | — |
| `UdsProtocolStack._commandHistory` 字段 | **已删除**（2026-08 死代码治理） | — |
| `IUdsProtocolVariant` / `UdsProtocolVariantFactory` | **已删除**（零调用方，死代码治理） | — |

### 12.5 优化建议汇总（二轮）

| 优先级 | 问题 | 位置 | 建议动作 |
|--------|------|------|---------|
| 高 | IsoTpFrameBuilder 死代码 | Builder/ | **已完成**：目录已删除（2026-08） |
| 高 | Decorator 未接入 | Decorator/ + Factory | **已完成**：文件已删除（2026-08） |
| 高 | TransportLayer.Open 不调用 Adapter.Open | Core/UdsTransportLayer.cs:38 | 统一入口 |
| 中 | 命令模式死代码 | Command/ | **已完成**：目录已删除（2026-08） |
| 中 | ProtocolStack/Adapter 单例+可变状态 | App.xaml.cs + Core | 改 Transient 或加锁 |
| 中 | ExecuteAsync 隐含多往返无提示 | Core/UdsProtocolStack.cs | 补充 FramesSent 计数 |
| 中 | ReceiveAsync 严格按 CAN ID 匹配 | Adapter/CanControllerAdapter.cs | 文档明确功能寻址限制 |
| 低 | ProtocolStack 内部 new 组件绕过 DI | Core/UdsProtocolStack.cs | 评估是否注入 |
| 低 | IUdsProtocolVariant 预留接口 | Factory/ | **已完成**：接口与实现已删除（零调用方） |

---

## 十三、三轮深度修复（2026-07-05）

> 本节聚焦于 SuppressPositiveResponse 规范合规性、递归锁安全、DTC/IO 控制响应解析完整性、ISO-TP FC 帧重试机制。

### 13.1 P0 修复：SuppressPositiveResponse 发送逻辑矛盾

**文件**：`Core/UdsProtocolStack.cs`

**问题**：当 `SuppressPositiveResponse = true`（功能寻址广播时），`ExecuteAsync` Phase 4 仍调用 `SendAndWaitAsync` 等待响应。但 ECU 按 SPR 位不回复正响应，导致必然超时失败。

**修复**：在 Phase 4 增加 SPR 分支，当 SPR=true 时使用 `SendFramesWithoutWaitAsync` 发送后直接返回成功：

```csharp
if (context.SuppressPositiveResponse)
{
    await _transport.SendFramesWithoutWaitAsync(_functionalCanId, requestData, ct);
    result = UdsServiceResult.SuccessResult(sid, "已发送（抑制正响应）", ...);
    result.RequestData = requestData;
    result.ElapsedMs = sw.ElapsedMilliseconds;
    _sessionState.Touch();
    if (!suppressDiagnosticEvent) OnDiagnosticEvent(result, serviceName);
    return result;
}
```

### 13.2 P1 修复：SPR 条件精细化 — 排除 0x27 RequestSeed

**文件**：`Core/UdsProtocolStack.cs` Phase 0

**问题**：原条件 `IsFunctionalAddressing && sid != 0x3E` 会把 0x27 的 RequestSeed 也设为 SPR=1，但 RequestSeed 必须收到 ECU 的 Seed 响应。

**修复**：排除 0x27 奇数子功能（RequestSeed）：

```csharp
SuppressPositiveResponse = IsFunctionalAddressing
    && sid != 0x3E
    && !(sid == 0x27 && subFunction.HasValue && subFunction.Value % 2 == 1),
```

### 13.3 P1 修复：递归锁释放风险（Phase 2 自死锁防护）

**文件**：`Core/UdsProtocolStack.cs` Phase 2

**问题**：Phase 2 自动会话切换时释放 `_executionLock` → 递归调用 `ExecuteAsync(0x10)` → `finally` 中重新获取锁。存在 3 个风险：
1. `WaitAsync()` 不传 `ct`，ct 取消后无限阻塞
2. `WaitAsync` 失败后外层 `finally` 仍调 `Release()` → `SemaphoreFullException`
3. 原始异常被 `SemaphoreFullException` 覆盖

**修复**：引入 `lockHeld` 标志跟踪锁持有状态：

```csharp
await _executionLock.WaitAsync(ct);
bool lockHeld = true;

try {
    // Phase 2: 释放锁 → lockHeld = false → 递归调用 → 重新获取锁 → lockHeld = true
    _executionLock.Release();
    lockHeld = false;
    try { ... }
    finally {
        await _executionLock.WaitAsync(ct);  // ← 传 ct，避免无限阻塞
        lockHeld = true;
    }
    // Phase 3-6...
}
finally {
    if (lockHeld)  // ← 仅在持锁时释放
        _executionLock.Release();
}
```

### 13.4 P2 修复：0x19 ReadDtcInfoHandler 响应解析增强

**文件**：`Services/ReadDtcInfoHandler.cs`

**问题**：原代码仅解析 DTC 总数 `(data[1]<<8 | data[2])`，未解析具体 DTC 列表和状态位。

**修复**：按 ISO 14229-1 规范，根据子功能分别解析：

| 子功能 | 解析方法 | 解析内容 |
|--------|----------|----------|
| 0x01 | `ParseNumberOfDtc` | DTC 数量 + DTC 格式(ISO14229/ISO14230/J1939) + 可用掩码 |
| 0x02 | `ParseDtcList(true)` | DTC 列表(3B DTC码 + 1B 状态) + 可用掩码 |
| 0x0A | `ParseDtcList(true)` | DTC 列表(3B DTC码 + 1B 状态) + 可用掩码（P2-10 修正：与 0x02 同结构） |
| 0x03 | `ParseSnapshotIdentification` | DTC(3B) + 快照记录号(1B) × N；记录数 = (len-2)/4（无单独数量字节） |
| 0x04 | `ParseSnapshotRecord` | DTC 码 + 状态 + 快照数据长度 |
| 0x06 | `ParseExtendedDataRecord` | DTC 码 + 状态 + 扩展数据长度 |

DTC 状态位解码（`FormatDtcStatus`）：

```
Bit0: TestFailed             Bit4: NotCompletedSinceClear
Bit1: TestFailedThisCycle     Bit5: FailedSinceClear
Bit2: Pending                 Bit6: NotCompletedThisCycle
Bit3: Confirmed               Bit7: WarningRequested
```

同时修复 `BuildRequest`：0x0A (reportSupportedDTCs) 无需状态掩码，请求格式为 `19 0A`。

**DTC 描述库（2026-11 增补）**：解析结果不再统一显示「未定义的故障码」——`ReadDtcInfoHandler` 的 DTC 列表/快照/扩展数据行与 `UdsLogEntry` 的 0x19 逐条列表均经 `DtcDescriptionCatalog.Describe(code)` 查表，命中输出「中文名（故障属性）」，未命中回退「未定义的故障码」。数据源为 UDS 配置根的 `DtcDescriptions` 数组（`DtcDescriptionEntry`：`Code`/`Name`/`NameEn`/`Level`/`FaultType`/`Effect`/`Causes`/`Repair`/`Note`），`UdsConfigService` 在 CanId 门禁通过后调用 `Update` 整体替换只读快照，因此描述库随 ECU 预设（VIU/VDC）切换；未配置时为空库。快照/扩展数据仍只展示记录字节数，不按 DTC 列表计数。

### 13.5 P2 修复：0x2F InputOutputControlHandler 响应解析增强

**文件**：`Services/InputOutputControlHandler.cs`

**问题**：原代码只返回 `"输入输出控制执行成功"`，未解析控制参数和控制状态。

**修复**：按 ISO 14229-1 响应格式 `6F [DID] [controlParameter] [controlState...]` 解析：

| 控制参数 | 代码 | 说明 |
|----------|------|------|
| 0x00 | returnControlToECU | 归还控制权给 ECU |
| 0x01 | resetToDefault | 重置为默认值 |
| 0x02 | freezeCurrentState | 冻结当前状态 |
| 0x03 | shortTermAdjustment | 短期调整 |

解析结果示例：
```
DID: 0x0100 | 控制参数: 短期调整 (ShortTermAdjustment) | 控制状态: 0A 0B 0C
```

### 13.6 P2 修复：ISO-TP FC 帧超时重试机制

**文件**：`Core/UdsTransportLayer.cs` `SendMultiFrameAsync`

**问题**：多帧传输中 FC 等待超时后直接抛异常失败，无重试。

**修复原理**：

```
Tester                    ECU
  │                        │
  │── FF (首帧) ──────────→│  ← 第1次发送
  │   等待 N_Bs=75ms...   │  (FC 丢失/ECU 繁忙)
  │                        │
  │── FF (重发首帧) ──────→│  ← 第2次发送 (RetryDelayMs 后)
  │←── FC (流控帧) ────────│  ← ECU 响应
  │── CF CF CF ... ───────→│  ← 按 FC 参数发送连续帧
```

**为什么重发 FF 而非延长等待？**
1. ISO 15765-2 规定 ECU 收到新 FF 时应中止当前接收并重新开始，重发安全
2. 每次等待仍遵守 N_Bs 超时，不违反协议规范
3. 覆盖常见故障：CAN 总线瞬时干扰导致 FF 丢失、ECU 繁忙未及时响应

**两处重试点**：

| 位置 | 场景 | 策略 | 最大重试 |
|------|------|------|----------|
| 首次 FC 等待 | FF 发送后等 ECU 回 FC | **重发 FF** + 重新等待 | MaxRetries=2 |
| 后续 FC 等待 | 块间 CF 发送完毕等下一块 FC | 重新等待（不重发 CF） | MaxRetries=2 |

**重试参数**：

| 参数 | 值 | 说明 |
|------|----|----|
| `N_BsMs` | 75ms | 单次 FC 等待超时 |
| `MaxRetries` | 2 | 最大重试次数 |
| `RetryDelayMs` | 50ms | 重试间隔 |

总最大等待时间：`(2+1) × (75+50) = 375ms`（原代码仅 75ms 后即失败）

### 13.7 P2 修复：代码质量改进

**文件**：`Core/UdsProtocolStack.cs`

| # | 问题 | 修复 |
|---|------|------|
| G8 | `OnStackError` 用 `error.Exception!` 强制解引用 | 加 null 检查，分别走有异常/无异常的日志路径 |
| G9 | `UpdateStackAddressesIfOpen` catch 只用 `ex.Message` 丢堆栈 | 改为 `_log.Error(ex, "...")` 保留完整堆栈 |
| G19 | `SubscribeToEvents` 中 `if (_udsStack == null) return;` 死代码 | 移除（构造函数已保证非空） |

### 13.8 SuppressPositiveResponse 全链路合规性验证

#### Handler 层（全部正确）

| SID | 服务 | 有 SubFunction | SPR 处理 | 状态 |
|-----|------|----------------|----------|------|
| 0x10 | 诊断会话控制 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x11 | ECU 复位 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x14 | 清除诊断信息 | ✗ | 不应用 SPR | ✅ |
| 0x19 | 读取 DTC 信息 | ✓ | `subFn \|= 0x80` | ✅ |
| 0x22 | 按标识符读数据 | ✗ | 不应用 SPR | ✅ |
| 0x23 | 按地址读内存 | ✗ | 不应用 SPR | ✅ |
| 0x27 | 安全访问 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x28 | 通讯控制 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x2E | 按标识符写数据 | ✗ | 不应用 SPR | ✅ |
| 0x2F | IO 控制 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x31 | 路试控制 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x3E | 测试仪在线 | ✓ | `SubFunctionId \| 0x80` | ✅ |
| 0x85 | DTC 设置控制 | ✓ | `SubFunctionId \| 0x80` | ✅ |

#### 协议栈层（已修复）

| 问题 | 严重度 | 修复状态 |
|------|--------|----------|
| SPR=true 时仍调 SendAndWaitAsync | P0 | **已修复**：SPR 分支使用 SendFramesWithoutWaitAsync |
| 0x27 RequestSeed 可能被误设 SPR | P1 | **已修复**：排除奇数子功能 |
| 用户无法手动控制 SPR | P2 | 待实现：ViewModel 暴露 SPR 选项 |

---

## 十四、响应早到竞态修复（2026-09-21）

### 14.1 症状与实证

实机日志（TOSUN + CAN FD，P2=50ms）中每会话出现 **1 次**「首个请求被必然重发」：

```
[Adapter] TX CAN ID=0x725 …        ← 请求帧已上总线（ret=0）
… 期间夹 20+ 条背景 RX 回调日志 …   ← 窗口被拉长
[STM] Send 0x725
[Adapter] ◉ RX ID=0x7A5            ← ECU 响应（亚毫秒级）
[Adapter] ⚠ 收到目标 RxId=0x7A5 的帧，但没有等待中的请求！   ← 被丢弃
[ISO-TP] retry=0 响应超时 (50ms)
[ISO-TP] 响应超时后重试 retry=1/2，重新发送请求
[ISO-TP] 收到原始帧 … 06 50 03 …   ← 重发后才拿到响应
```

### 14.2 根因：先发射、后注册（arm-after-fire）

`UdsTransportLayer.SendAndWaitAsync` 原实现为「**先 `SendAsync`（帧上总线）→ 再 `ReceiveAsync`（等待者入队）**」。
`CanControllerAdapter.OnMessageReceived` 在 `_pendingQueues` 中查不到该 CAN ID 的条目时
**直接丢弃**该帧（且不进入 `_frameBuffer` 兜底缓存——缓存分支的前置条件正是「队列条目已存在」）。
因此响应落在「帧上总线 → 等待者入队」窗口内时确定丢失，必然耗尽 P2 超时并重发一次。

「每会话仅 1 次」的解释：`ClearPendingReceivers` 只清理队列内容、**保留 `_pendingQueues` 的字典条目**，
故同一会话后续轮次的等待者条目已存在，早到帧改走 `_frameBuffer` 缓存路径被随后 `ReceiveAsync` 取回（自愈）。

### 14.3 修复：注册与超时计时解耦

| 层 | 变更 |
|----|------|
| `ICanReceiveHandle`（新增抽象） | `WaitAsync(timeoutMs)`：响应超时**自本调用起算**；`IDisposable` 释放未消费的等待者 |
| `ICanControllerAdapter` | 新增 `BeginReceive(canId, ct)`：仅登记等待者（先查帧缓存、未命中则入队），**不起算计时**；`ReceiveAsync` 保留为 `BeginReceive + WaitAsync` 的等价封装 |
| `CanControllerAdapter` | 等待者登记/入队从 `ReceiveAsync` 抽到 `BeginReceive`；句柄内部类 `PendingReceiveHandle` 承担超时/取消联动与释放（`Interlocked` 幂等；未消费即释放时标记取消，避免残留吞帧） |
| `UdsTransportLayer.SendAndWaitAsync` | **单帧路径**改为 `BeginReceive → SendAsync → WaitAsync`（注册严格早于发送；超时仍自发送完成后起算，ECU 不被 N_AsMs 吃掉响应时间）；**多帧路径**保持原序 `SendAsync → ReceiveAsync`（见下） |

**多帧路径的结构性约束（不得预注册）**：多帧请求时 ECU 的流控帧（FC）与最终响应帧**共用 `_rxId`**。
`IsoTpStateMachine.SendMultiFrameAsync` 在发完 FF 后需以 `ReceiveAsync(_rxId, N_Bs)` 取回 FC 帧，
若传输层先注册了响应等待者，该等待者会占据队列首部**抢走 FC 帧**，导致 FC 等待超时、整条多帧请求失败。
故多帧路径不预注册响应等待者；此路径的响应早到由适配器帧缓存兜底——FC 等待已建立该 CAN ID 的队列条目，
早到帧会被写入 `_frameBuffer` 并由随后的 `ReceiveAsync` 取回。
回归守卫：`UdsTransportLayerTests.SendAndWaitAsync_MultiFrameRequest_DoesNotPreRegister_KeepsFcExchangeOrdering`。

不变项：`ReceiveNextResponseAsync`（NRC 0x78 续等）与 `IsoTpStateMachine` 内部的 FC/CF 接收仍走
`ReceiveAsync`（后者本就「先预注册 CF 接收器，再发送 FC」，且等待者条目已存在时可依赖帧缓存兜底）。

### 14.4 验证

- 构建：`dotnet build` 零错误零 CS 警告
- 测试：全量 **1304** 通过 / 0 失败（新增 `UdsTransportLayerTests` 四例 + `CanControllerAdapterTests.BeginReceive_*` 三例）
- 实机验证：需 ECU 高流量场景下观察 `⚠ 收到目标 RxId…但没有等待中的请求` 与 `retry=0 响应超时` 是否消失

---

## 十五、传输健壮性修复（2026-11）

### 15.1 接收注册竞态：`_rxSync` 临界区

**文件**：`Adapter/CanControllerAdapter.cs`

**问题**：`BeginReceive` 的「查帧缓存 → 入队等待者」与 `OnMessageReceived` 的「取等待者 → 写帧缓存」是两组独立原子操作。帧若落在两者之间到达（典型：FF 发出后 ECU 在同一毫秒回 FC），收帧路径判定"无人等待"而写入缓存，而等待者随后入队且不再回查缓存 → FC 无人唤醒 → N_Bs 超时 → 重发 FF；`Close`/`CleanupCancelledReceivers` 与入队路径并发访问同一 `ConcurrentQueue`/CTS，还会出现 `ObjectDisposedException`。

**修复**：
- 新增 `_rxSync` 锁对象，统一保护 `_pendingQueues` 的入队/出队/清理、`_frameBuffer` 的读写决策。
- `BeginReceive`：入队后**二次查缓存**，命中则撤销刚入队的等待者并直接返回缓存帧（`RemoveReceiver` 保持其余等待者顺序）。
- `OnMessageReceived`：投递/缓存决策整体在锁内完成；日志输出移到锁外，避免日志落盘阻塞接收回调线程。
- `Close`：锁内先 `TrySetException(OperationCanceledException)` 主动完成在途接收（等待者立即返回而非空等自身 P2/N_Bs 超时），再取消/释放 CTS；重复释放异常忽略。

### 15.2 ISO-TP 连续帧末帧长度裁剪

**文件**：`Core/IsoTpFrameEncoder.cs`

`EncodeConsecutiveFrame` 原实现对 CAN FD 一律按 64 字节整帧构造，末帧有效负载远小于 64 时仍填充整帧。部分 ECU 会因尾帧长度与声明不符丢弃请求。修复：FD 路径按 `UdsTiming.GetValidCanFdLength(len + 1)` 取最小合法 FD 长度（如 8 字节负载 → 12 字节帧），仅末帧按实际剩余数据裁剪；经典 CAN 路径保持原逻辑。

### 15.3 Kvaser 接收长度二次换算修正

**文件**：`Hardware/KvaserCanService.cs`

原代码对 FD 帧把 `dlc`（`canReadWait` 返回的**实际字节数**）再次按 DLC 编码映射（9~15 → 12/16/20/24/32/48/64），导致 12 字节帧被放大为 24 字节，把复用接收缓冲区中上一帧的残留数据当作帧内容（典型表现：末帧 CF 显示 `0x18` 并夹带上一帧字节）。修复：删除二次换算，仅对经典 CAN 做 `dlc > 8 → 8` 的越界裁剪。

### 15.4 周期帧发送超时不重试

**文件**：`Common/CanMessage.cs`、`Hardware/KvaserCanService.cs`、`ViewModels/CanToolViewModel.cs`

`CanMessage` 新增 `AllowTimeoutRetry`（默认 true）。Kvaser `canERR_TIMEOUT` 时，周期帧（`AllowTimeoutRetry=false`）直接返回失败而不重试——超时可能只是"帧已入硬件队列、等待确认超时"，重试会在同一周期发出两帧；下一拍自然重发。单帧/手动路径保持原重试一次语义。

### 15.5 NRC 0x78 中间响应即时上屏 + 响应列完整交换流

**文件**：`Core/UdsProtocolStack.cs`、`Common/UdsMessageFormatter.cs`、`Models/Uds/UdsLogEntry.cs`、`ViewModels/UdsToolViewModel.cs`、`Views/UdsToolView.xaml`

**问题**：阶段一 Pending 行在请求发出后上屏，但响应列要等最终结果才填充；ECU 长处理期间已回传的 `7F xx 78` 帧在 UI 上不可见，且响应列此前只保留“最终有效响应段”，中间帧被丢弃。

**方案**：
- `PublishPendingProgress`（阶段 1.5）：`ExecuteAsync` / `ExecuteRawAsync` 每次识别到 NRC 0x78 后，按同一 `PendingId` 发布 `Status=Pending` 进度行（`ResponseData` 取当前帧日志交换流，`ResponsePayload` 留空）；订阅者异常隔离，不影响协议栈主流程。
- `UdsMessageFormatter.SelectExchangeFrames`：由“最后一段 SF/FF 起的接收帧”改为**全部接收帧**（含 0x78 中间响应段）+ 发送方向流控帧，`BuildExchangeStreamHex` 与逐帧显示共用该口径。
- `UdsLogEntry.BuildFrameRows`：跟踪响应段的 0x78 状态（新 SF/FF 开启新段，`7F xx 78` 段及其 CF 标记 `IsResponsePending`）。日志着色采用三色系（文字统一加粗）：**棕色系 = 请求侧**（时间/服务名/请求帧/响应列中的 TX 流控帧）、**绿色系 = 响应侧**（RX 首帧/连续帧、请求列中的 RX 流控帧，不区分肯定/否定响应；第二列解析内容为肯定绿/否定红）、**橙色系 = 处理中**（`0x78` 中间响应段，`#E65100`）。
- `UdsToolViewModel`：`CompletePendingEntry` 泛化为 `MergePendingEntry`，阶段 1.5 与阶段二共用；阶段 1.5 命中既有 Pending 行时原位合并、不新增行。
- DLC 口径不变：`CalculateResponseDlc` 仍只计最终有效响应段的接收帧，0x78 中间帧不计入 DLC，但完整出现在响应列交换流中。

**测试**：`UdsProtocolStackTests.ExecuteAsync_Nrc78_PublishesProgressPerPendingWithSamePendingId`（两次 0x78 → 阶段一 + 2 条进度 + 阶段二，同 `PendingId`，响应列逐次累积）、`UdsLogEntryTests.ResponseFrameRows_ResponsePendingSegment_FlaggedAndKept`（0x78 段 `IsResponsePending=true`，最终段为 false）。

### 15.6 NRC 0x78 等待语义按 ISO 14229-2 修正（2026-11-23）

**文件**：`Common/UdsTiming.cs`、`Core/ResponsePendingBudget.cs`、`Core/ResponsePendingRetryPolicy.cs`、`Core/UdsProtocolStack.cs`、`Common/UdsConnectionConfig.cs`

**问题**：ECU 对 `31 01 80 73 00 00` 每 ≈2.01s 回一次 `7F 31 78`，参考流程共 47 次（≈90s）后给出最终 `7F 31 22`；Allinone 却在第 24 次（真实 ≈48.3s）报「等待总时长已达上限（120000ms）」并放弃，永远收不到 ECU 的真实否定响应。

**根因**：`ResponsePendingBudget.TryConsume` 按**名义窗口**累计预算（每次 0x78 固定 `+WindowTimeoutMs` = 5s），而 ECU 实际 2.01s 一次——记账速度是真实时间的 2.5 倍，24 次即耗尽 120s 名义预算；且 ISO 14229-2 对 0x78 次数/总时长**不设上限**，只要求客户端在每个 P2* 窗口内等待 ECU 响应。

**方案（ISO 语义）**：
- **唯一自动终止条件**：P2 / P2* 窗口内 ECU 未给出任何响应（含后续 0x78）→ 传输层超时；以及用户取消（批量再次点击、CAN 断开、`CancellationToken`）。
- `UdsTiming.MaxPendingRetryCount = 0`、`UdsTiming.PendingTotalBudgetMs = 0`（**0 = 不限制**）；护栏保留为可选机制，非 0 时次数按次累计、总时长按**实际经过时间**累计（`Environment.TickCount64` 单调时钟，可注入），首个窗口无条件放行（ECU 声明的 P2*ServerMax 可大于预算）。
- 护栏**不通过配置文件暴露**：`UdsConnectionConfig` 无相关字段，`UdsProtocolStack` 在 `OpenAsync` 与 ECU 广播时序重建处统一使用 `ResponsePendingRetryPolicy.Create(p2StarMs)`，环境间行为一致。

**行为变化**：修复前真实 ≈48s 自行失败；修复后跟随 ECU 直到最终响应（本例 `7F 31 22`），日志如实呈现 ECU 语义。ECU 停止回 0x78 仍按 P2* 窗口超时结束，不会悬挂。

**风险**：异常 ECU 无限回 0x78 时，该请求会长期占用串行执行门，后续请求排队；现有缓解为批量再次点击取消、CAN 断开自动取消，单条请求暂无独立「停止」入口；高频 0x78 会使帧日志增长（正常 2s 一次约 1800 行/小时，可忽略）。

**测试**：`ResponsePendingBudgetTests`（47 次/实际 94s 不截断、0 = 不限制、首窗口 > 总预算仍放行、按实际耗时越界、策略 `Begin()` 独立预算）、`ResponsePendingRetryPolicyTests`（负值校验、0 = 不限制）；全量 1529 通过。

**关联文档**：[docs/history/Uds-Nrc78-ISO-Wait-Fix.md](../history/Uds-Nrc78-ISO-Wait-Fix.md)

### 15.7 诊断日志第二列描述口径统一（2026-11-24）

**文件**：`Models/Uds/UdsLogEntry.cs`、`Services/Uds/Common/ParameterNameCatalog.cs`、`Services/Uds/Common/ParameterIdentifier.cs`

**背景**：日志卡片第一列为「时间 + 服务名段（`ServiceNameDisplay`）」，第二列展示子功能/标识符（`SubFunctionDisplay`），二者同源于 `ServiceDescription`（`BuildServiceDescription`，首次读取即冻结为快照）。第二列文案必须与左侧 Combobox 的 `DisplayWithDid` 完全一致。

**口径**：
- 0x27 安全访问：按子功能奇偶展示「请求种子 / 密钥验证」，并带实际子功能字节；
- **0x31 例程控制：仅展示例程标识符（RID），不再拼接「启动例程/停止例程/请求例程结果」等子功能提示语**，形如 `[ Routine Control ---> 0x0202 - 电池包自检 ]`；报文缺少 RID 时回退为子功能名；
- **0x14 清除诊断信息：展示 3 字节 groupOfDTC**，形如 `[ Clear Diagnostic Information ---> 0xFFFFFF - 清除全组DTC ]`，非 0xFFFFFF 时只显示 `0xNNNNNN`；报文缺少组标识时回退为仅服务名；**左侧 DTC 组下拉仅保留「所有DTC组」(0xFFFFFF)**，其余分组不再提供；
- 0x22/0x2E/0x2F：展示 DID（0x22 支持多 DID，0x2E/0x2F 仅首个），名称由注入的 `ParameterNameCatalog` 提供，未命中时只显示 `0xNNNN`；
- **0x11 ECU 复位：展示子功能名（硬复位/开关键复位/软复位）**，登记在 `UdsServiceRegistry`，左侧下拉框同样取自该表，保证两处文案一致；
- 名称格式统一由 `ParameterIdentifier.Format`（`0xNNNN - 名称`）产出，避免与 Combobox 漂移；描述在首次读取后冻结，运行中重载配置只影响后续日志行。
- **DTC 描述折叠为单行**：配置 `DtcDescriptions` 中 `Name/FaultType` 常见「英文\\n中文」写法，`DtcDescriptionCatalog.Describe` 统一把任意空白折叠为单个空格，保证每条 `$XXXXXX SS ### 描述 ###` 只占一行。
- **0x19 解析前缀统一为 `--->`**：**0x01/0x02/0x0A 首行统一输出状态掩码行**（请求掩码十六进制 + 可用掩码 8 位二进制同行，请求缺失显示 `N/A`）：`--->Status Mask: Request=0xFF | Availability=0b10101101`；0x01 追加 `--->DTC Format:ISO 14229 (UDS) (0x00)`（响应无 formatId 的 0x02/0x0A 不输出该行）；随后统一 `--->DTC Number:n`，0x02/0x0A 再逐条输出 `$XXXXXX SS ### 描述 ###`（`59 01 <mask> <formatId> <count 2B>` / `59 <子功能> <mask> <DTCAndStatusRecord 4B × N>`）。

**测试**：`UdsLogEntryTests.ServiceDescription_RoutineControl_*`（RID-only、预设名称、快照冻结、RequestData 变更重算、无 RID 回退）、`ServiceDescription_ClearDiagnosticInformation_*`（0xFFFFFF 全组、自定义组、缺组标识回退）、`ServiceDescription_ReadDtcInformation_*`（0x19 子功能文案与下拉同源）、`ResponseDetailLines_DtcDescriptionWithNewline_*`（描述含换行时折叠为单行）、`ResponseDetailLines_19_01_*`（请求/可用掩码同行、格式标识、缺请求时 N/A）；全量 1535 通过。
