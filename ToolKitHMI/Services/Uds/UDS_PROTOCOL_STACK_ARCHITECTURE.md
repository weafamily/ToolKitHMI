# UDS 协议栈架构设计文档

## 一、设计概述

本 UDS 协议栈基于 **12 种 GoF 设计模式** 构建，遵循 ISO 14229-1 / ISO 15765-2 标准，目标是实现高度可扩展、可测试、可维护的诊断通信框架。

### 核心技术栈

- **语言框架**: C# / .NET 6+ / WPF (.NET Framework 4.8 兼容)
- **DI 容器**: Prism (UnityContainer)
- **通信协议**: UDS on CAN (ISO 14229-1 / ISO 15765-2)
- **设计模式**: 策略 | 工厂 | 抽象工厂 | 命令 | 责任链 | 观察者 | 状态 | 建造者 | 适配器 | 模板方法 | 装饰器

### 架构设计评价

**总体评价：架构设计合理，分层清晰，设计模式运用得当。** 核心组件职责明确，耦合度低，扩展性好。

> **风险修复状态 (2026-06-18)**：所有高/中/低优先级风险项已全部修复。详见第十章。

---

## 二、目录结构

```
Services/Uds/
├── UDS_PROTOCOL_STACK_ARCHITECTURE.md    ← 本文件
├── UdsEnums.cs                           ← UDS 枚举定义（会话/安全/NRC/SID/OEM）
├── UdsResponse.cs                        ← NRC 错误码描述工具类
├── UdsConstants.cs                       ← ISO-TP 时序参数常量
├── UdsServiceDescriptor.cs               ← 诊断服务 UI 绑定模型
├── UdsConfigModels.cs                    ← JSON 配置模型定义
├── UdsConfigService.cs                   ← 配置服务（Repository 模式）
├── IUdsConfigService.cs                  ← 配置服务接口
│
├── Interfaces/                           ← 接口层（所有抽象定义）
│   ├── IUdsProtocolStack.cs              ← 协议栈顶层接口 + UdsServiceResult
│   ├── IUdsServiceHandler.cs             ← 策略接口 + UdsServiceContext
│   ├── IUdsServiceFactory.cs             ← 工厂接口
│   ├── ICanControllerAdapter.cs          ← 适配器接口
│   ├── IUdsCommand.cs                    ← 命令接口 + 命令历史接口
│   └── IUdsProtocolVariant.cs            ← 抽象工厂接口（协议变体族）
│
├── Core/                                 ← 核心层（协议栈主控 + 传输 + 状态机）
│   ├── UdsProtocolStack.cs               ← 协议栈主类（门面模式）
│   ├── UdsTransportLayer.cs              ← 传输层（ISO 15765-2）
│   └── UdsSessionStateMachine.cs          ← 会话状态机（状态模式）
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
│   ├── UdsServiceFactory.cs             ← 服务工厂（工厂模式）
│   └── UdsProtocolVariantFactory.cs     ← 抽象工厂（协议变体管理）
│
├── Command/                             ← 命令层
│   ├── UdsRequestCommand.cs             ← 命令封装（命令模式）
│   └── UdsCommandHistory.cs             ← 撤销/重做管理
│
├── Pipeline/                            ← 责任链层
│   └── UdsRequestPipeline.cs            ← 请求预处理验证链
│
├── Events/                              ← 事件层
│   └── UdsEvents.cs                     ← 观察者模式事件定义
│
├── Builder/                             ← 建造者层
│   └── IsoTpFrameBuilder.cs             ← ISO-TP 帧构造器
│
├── Adapter/                             ← 适配器层
│   └── CanControllerAdapter.cs          ← CAN 控制器适配器
│
└── Decorator/                           ← 装饰器层
    └── UdsDecorators.cs                 ← 日志/性能监控/DTC 快照装饰器
```

---

## 三、各类职责与调用关系

### 3.1 核心类职责总览

| 类名 | 文件路径 | 职责 | 实现的设计模式 |
|------|----------|------|---------------|
| `UdsProtocolStack` | `Core/UdsProtocolStack.cs` | 协议栈总调度，整合所有组件，提供统一 API | 门面(Facade) |
| `UdsTransportLayer` | `Core/UdsTransportLayer.cs` | ISO 15765-2 传输层，处理单帧/多帧发送接收 | — |
| `UdsSessionStateMachine` | `Core/UdsSessionStateMachine.cs` | 管理诊断会话状态和安全访问状态 | 状态(State) |
| `UdsServiceHandlerBase` | `Services/UdsServiceHandlerBase.cs` | 服务处理器基类，定义构建/解析骨架 | 模板方法(Template) |
| `UdsServiceFactory` | `Factory/UdsServiceFactory.cs` | 根据 SID 动态创建服务处理器实例 | 工厂(Factory) |
| `UdsProtocolVariantFactory` | `Factory/UdsProtocolVariantFactory.cs` | 管理协议变体族，切换整套服务实现 | 抽象工厂(Abstract) |
| `UdsRequestPipeline` | `Pipeline/UdsRequestPipeline.cs` | 编排 4 个校验处理器，统一请求预处理 | 责任链(Chain) |
| `UdsRequestCommand` | `Command/UdsRequestCommand.cs` | 封装 UDS 请求为可撤销命令对象 | 命令(Command) |
| `UdsCommandHistory` | `Command/UdsCommandHistory.cs` | 维护双栈撤销/重做历史 | 命令(Command) |
| `CanControllerAdapter` | `Adapter/CanControllerAdapter.cs` | 将 CAN 驱动适配为统一接口 | 适配器(Adapter) |
| `IsoTpFrameBuilder` | `Builder/IsoTpFrameBuilder.cs` | 构造 ISO-TP 单帧/多帧/流控帧 | 建造者(Builder) |
| `UdsEvents` | `Events/UdsEvents.cs` | 定义 UDS 诊断事件类型 | 观察者(Observer) |
| `UdsDecorators` | `Decorator/UdsDecorators.cs` | 日志/性能/DTC 快照装饰器 | 装饰器(Decorator) |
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
│                        LinToolViewModel                              │
│  ┌──────────────┐  ┌────────────────┐  ┌──────────────────────────┐ │
│  │IUdsProtocol  │  │ICanService     │  │IUdsConfigService         │ │
│  │Stack         │  │Manager         │  │(new UdsConfigService)    │ │
│  └──────┬───────┘  └────────────────┘  └──────────────────────────┘ │
└─────────┼───────────────────────────────────────────────────────────┘
          │
          ▼
┌─────────────────────────────────────────────────────────────────────┐
│                     UdsProtocolStack (门面)                          │
│                                                                     │
│  ┌──────────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │UdsRequestPipeline│  │UdsSessionState   │  │IUdsServiceFactory│  │
│  │(责任链)          │  │Machine (状态)    │  │(工厂)            │  │
│  │                  │  │                  │  │                  │  │
│  │ParameterValid    │  │CurrentSession    │  │Create(sid)       │  │
│  │  → TimingCheck   │  │IsAuthenticated   │  │IsSupported(sid)  │  │
│  │  → SessionCheck  │  │TransitionTo()    │  │RegisterHandler() │  │
│  │  → SecurityCheck │  │SetAuthenticated()│  └────────┬─────────┘  │
│  └──────────────────┘  └──────────────────┘           │            │
│                                                       ▼            │
│  ┌──────────────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │UdsTransportLayer │  │IsoTpFrameBuilder │  │13个ServiceHandler│  │
│  │(传输层)          │  │(建造者)          │  │(策略+模板方法)   │  │
│  │                  │  │                  │  │                  │  │
│  │SendAndWaitAsync()│  │SetData()         │  │BuildRequest()    │  │
│  │SendFramesAsync() │  │BuildSingleFrame()│  │ParseResponse()   │  │
│  │WaitForResponse() │  │BuildMultiFrames()│  │ParsePositiveRes()│  │
│  └────────┬─────────┘  └──────────────────┘  └──────────────────┘  │
│           │                                                        │
│  ┌────────┴─────────┐  ┌──────────────────┐  ┌──────────────────┐  │
│  │ICanController    │  │IUdsCommandHistory│  │Events (观察者)   │  │
│  │Adapter (适配器)  │  │(命令历史)        │  │                  │  │
│  │                  │  │                  │  │DiagnosticEvent   │  │
│  │SendAsync()       │  │Push()/Undo()     │  │SessionChanged    │  │
│  │ReceiveAsync()    │  │Redo()/Clear()    │  │StackError        │  │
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

### 4.3 抽象工厂 (Abstract Factory) — `Factory/UdsProtocolVariantFactory.cs`

管理三个预定义协议变体：`ISO14229-Base`(5个SID)、`ISO14229-Enhanced`(10个SID)、`ISO14229-Full`(13个SID)。

### 4.4 命令模式 (Command) — `Command/` 目录

- **UdsRequestCommand**: 封装 UDS 请求为命令对象，支持回滚上下文
- **UdsCommandHistory**: 双栈结构（UndoStack + RedoStack），最大 50 条历史

### 4.5 责任链模式 (Chain of Responsibility) — `Pipeline/UdsRequestPipeline.cs`

4 个处理器按序组装：参数校验 → 定时检查 → 会话校验 → 安全验证。任一环节失败立即短路返回。

### 4.6 状态模式 (State) — `Core/UdsSessionStateMachine.cs`

管理三种会话状态（Default/Programming/Extended），线程安全的状态管理，支持 S3 超时回退。

### 4.7 观察者模式 (Observer) — `Events/UdsEvents.cs` + `UdsProtocolStack`

定义三种事件类型，协议栈通过 `EventHandler<>` 委托发布，`LinToolViewModel` 在构造时订阅：

- **`DiagnosticEvent`** (`EventHandler<UdsLogEntry>`): 每次诊断请求完成时触发，覆盖正响应、负响应（NRC）、传输错误、0x78 等待响应
- **`SessionChanged`** (`EventHandler<UdsSessionInfo>`): 会话状态机变更时触发
- **`StackError`** (`EventHandler<UdsStackError>`): 协议栈错误时触发（超时、CAN 通信错误）

ViewModel 通过 `Dispatcher.Invoke` 在 UI 线程更新 `DiagnosticLog` 和 `SessionInfo`。

### 4.8 建造者模式 (Builder) — `Builder/IsoTpFrameBuilder.cs`

流式 API 构建 ISO-TP 帧，支持单帧(SF)、首帧(FF)、连续帧(CF)、流控帧(FC)四种帧类型。

### 4.9 适配器模式 (Adapter) — `Adapter/CanControllerAdapter.cs`

将 `ICanServiceManager` 适配为 `ICanControllerAdapter` 标准接口，隔离底层 CAN 驱动变化。

**已修复**：实现 `ICanMessageObserver` 接口，通过观察者模式接收 CAN 报文。使用 `ConcurrentDictionary<uint, PendingReceiver>` 按 CAN ID 管理待接收任务，通过 `TaskCompletionSource<byte[]>` 将异步回调转换为 `async/await` 模型。实现 `IDisposable` 接口正确释放资源。

### 4.10 模板方法模式 (Template Method) — `Services/UdsServiceHandlerBase.cs`

```
ParseResponse(byte[] response, UdsServiceContext context)
  ├── 1. 空响应检查 → 返回 ValidationError
  ├── 2. 负响应判断 (0x7F) → 解析 NRC → 返回 NrcError
  ├── 3. 正响应 SID 匹配检查
  └── 4. 调用 ParsePositiveResponse() (子类实现)
```

### 4.11 装饰器模式 (Decorator) — `Decorator/UdsDecorators.cs`

三个装饰器实现：
- **LoggingHandlerDecorator**: 请求/响应日志记录
- **PerformanceMonitorDecorator**: 构建/解析耗时监控（可配置告警阈值）
- **DtcSnapshotDecorator**: DTC 相关 NRC 时自动捕获快照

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
| `IsoTpFrameBuilder.BuildSingleFrame()` | 数据≤7字节 | 显式抛出 `InvalidOperationException` |
| `IsoTpFrameBuilder.BuildMultiFrames()` | 无最大 PDU 检查 | **缺失**: 未检查超过 4095 字节 |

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
| `IsoTpFrameBuilder.BuildMultiFrames()` 未检查 PDU 上限 | 中 | **已修复**：显式检查 4095 字节上限，超限抛出 `InvalidOperationException` |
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
| `UdsCommandHistory._historyStack` | `_historyStack`、`_redoStack` | **已修复**：`lock(_lock)` 保护所有操作 | **安全** |
| `UdsServiceFactory.HandlerRegistry` | `static Dictionary` | 无同步保护，但一般只在初始化时写入 | **低风险** |

### 6.2 具体问题

**问题 1: `UdsCommandHistory` 线程不安全** [文件: `Command/UdsCommandHistory.cs`]
> **已修复**：添加 `lock(_lock)` 保护所有双栈操作（`Push`/`Undo`/`Redo`/`Clear`），`CanUndo`/`CanRedo`/`Count` 属性均在锁内访问。

**问题 2: `UdsProtocolStack` TesterPresent 状态竞争** [文件: `Core/UdsProtocolStack.cs`]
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

**问题 2: `LinToolViewModel` 直接创建 `UdsConfigService` 未释放** [文件: `ViewModels/LinToolViewModel.cs`]
> **已修复**：构造函数添加 `IUdsConfigService? configService` 参数，优先通过 DI 注入，回退到直接创建。`UdsConfigService` 当前无需要释放的资源，生命周期由 DI 容器管理。

**问题 3: `UdsProtocolStack` 构造函数中直接 new 组件** [文件: `Core/UdsProtocolStack.cs`]
> **已修复**：`_serviceFactory` 和 `_commandHistory` 现通过 DI 注入，生命周期由容器管理。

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

**问题 3: `LinToolViewModel` 直接创建 `UdsConfigService`**
> **已修复**：`LinToolViewModel` 构造函数添加 `IUdsConfigService? configService` 参数，DI 注入优先，回退到直接创建。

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
| 4 | `UdsCommandHistory` 线程不安全 | `Command/UdsCommandHistory.cs` | **已修复**：添加 `lock` 保护 |
| 5 | `UdsProtocolStack` TesterPresent 状态管理无同步 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `_testerPresentLock` |
| 6 | `_canAdapter` 未在 `Dispose` 中释放 | `Core/UdsProtocolStack.cs` | **已修复**：`(_canAdapter as IDisposable)?.Dispose()` |
| 7 | `IsoTpFrameBuilder.BuildMultiFrames()` 未检查 PDU 上限 | `Builder/IsoTpFrameBuilder.cs` | **已修复**：检查 4095 字节上限 |

### 低优先级（改善建议）

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 8 | `UdsServiceFactory` 使用 `Activator.CreateInstance` | `Factory/UdsServiceFactory.cs` | **已修复**：优先通过 DI 容器解析 |
| 9 | `LinToolViewModel` 直接 new `UdsConfigService` | `ViewModels/LinToolViewModel.cs` | **已修复**：改为 DI 注入 |
| 10 | `TesterPresentLoopAsync` 异常完全静默 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `Debug.WriteLine` 日志 |
| 11 | `IsOpen` 等属性无同步保护 | `Core/UdsProtocolStack.cs` | **已修复**：添加 `volatile` 修饰 |
| 12 | `UdsProtocolStack.OpenAsync()` 未验证 CAN ID 范围 | `Core/UdsProtocolStack.cs` | **已修复**：添加 29 位 ID 范围校验 |

### 新增修复：LinToolViewModel 功能完整性

| # | 问题 | 文件 | 修复状态 |
|---|------|------|----------|
| 13 | 未订阅协议栈事件（`DiagnosticEvent`/`SessionChanged`/`StackError`） | `ViewModels/LinToolViewModel.cs` | **已修复**：`SubscribeToEvents()` 订阅三类事件 |
| 14 | `SendUdsRequestAsync` 不传 DID/数据负载 | `ViewModels/LinToolViewModel.cs` | **已修复**：解析 `CustomDid`/`SelectedDidPreset`/`DataPayload` |
| 15 | `ToggleTesterPresent` 不调用协议栈 | `ViewModels/LinToolViewModel.cs` | **已修复**：实际调用 `StartTesterPresentAsync`/`StopTesterPresentAsync` |
| 16 | 无 CAN 通道管理（连接/断开） | `ViewModels/LinToolViewModel.cs` | **已修复**：新增 `ConnectCanBusAsync`/`DisconnectCanBusAsync` |
| 17 | 不检查 CAN 连接状态就发送请求 | `ViewModels/LinToolViewModel.cs` | **已修复**：发送前检查 `IsOpen` 和 `IsCanConnected` |

---

## 十一、设计优势总结

| 维度 | 评价 |
|------|------|
| **扩展性** | 新增 SID 只需实现 Handler + 注册到 Factory，符合开闭原则 |
| **可测试性** | 接口隔离完善，每个组件可独立 Mock 测试 |
| **维护性** | 责任链各步骤独立，策略按 SID 分离，修改互不影响 |
| **可观测性** | 装饰器 + 观察者模式统一事件流，`DiagnosticEvent`/`SessionChanged`/`StackError` 三类事件覆盖全部响应场景 |
| **协议变体** | 抽象工厂支持一键切换整套服务实现 |
| **用户交互** | 命令模式支持撤销/重做，历史栈管理 |
| **会话安全** | 状态模式集中管理，行为随状态变化 |
| **耦合度** | 适配器模式隔离 CAN 驱动，传输层与协议层解耦 |
| **UI 完整性** | `LinToolViewModel` 完整支持 CAN 通道管理、事件订阅、DID/数据负载传递、TesterPresent 控制 |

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

#### 12.1.2 [高] 装饰器模式 `LoggingHandlerDecorator` 未接入工厂

**现象**：`UdsServiceFactory.Create(sid)` 直接返回原始 Handler，未用 `LoggingHandlerDecorator` 包装。`UdsProtocolStack` 也未在调用 `factory.Create` 后包装装饰器。

**影响**：日志装饰器代码完整但永不执行，属于死代码。

**建议**：
- 方案 A：在 `UdsServiceFactory.Create` 中默认包装 `LoggingHandlerDecorator`
- 方案 B：删除 `UdsDecorators.cs` 整个文件

推荐方案 A，装饰器对调试有价值，且当前 `Debug.WriteLine` 应替换为 `ILogService`。

#### 12.1.3 [中] 命令模式 `IUdsCommand` / `UdsCommandHistory` 未在 ViewModel 使用

**现象**：`UdsProtocolStack` 持有 `_commandHistory`，但 `ExecuteAsync` 未将请求入栈；`LinToolViewModel` 也未调用撤销 API。

**影响**：命令模式与历史栈形同虚设，撤销/重做功能不可用。

**建议**：若短期不实现撤销功能，应删除 `Command/` 目录避免误导；若要实现，需在 `ExecuteAsync` 成功后 `_commandHistory.Push(command)`，并在 ViewModel 暴露 `UndoCommand`。

### 12.2 DI 配置层面的问题

#### 12.2.1 [中] `IUdsProtocolStack` 注册为 Singleton 但持有 CAN 通道状态

**现象**：`UdsProtocolStack` 注册为 Singleton，内部 `_transport` 持有 `_channel`、`_txId`、`_rxId` 等通道状态。`OpenAsync` 修改这些状态，`CloseAsync` 重置。

**影响**：
- 单例协议栈无法同时诊断多个 ECU（不同 CAN ID 对）
- 若两个 ViewModel 同时调用 `OpenAsync` 配置不同通道，后调用者覆盖前者状态

**评估**：当前项目只有 `LinToolViewModel` 使用 UDS，暂无冲突。但架构上 Singleton + 可变通道状态是隐患。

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
_frameBuilder = new IsoTpFrameBuilder();
_commandHistory = commandHistory ?? new UdsCommandHistory();
_securityManager = securityManager ?? new SecurityAlgorithmManager(new SecurityAlgorithmFactory());
```

**影响**：`UdsTransportLayer`、`UdsSessionStateMachine`、`UdsRequestPipeline`、`IsoTpFrameBuilder` 无法被 Mock，单元测试只能通过 `ICanControllerAdapter` 间接控制传输层行为。

**评估**：这些组件行为稳定，不注入可接受。但 `_frameBuilder` 根本未使用（见 12.1.1），应删除。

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
| `Builder/IsoTpFrameBuilder.cs` | 未被使用 | 删除或接入 TransportLayer |
| `Decorator/UdsDecorators.cs` | 未被接入工厂 | 接入工厂或删除 |
| `Command/UdsRequestCommand.cs` + `UdsCommandHistory.cs` | 未被使用 | 实现撤销功能或删除 |
| `UdsProtocolStack._frameBuilder` 字段 | 未被使用 | 删除 |
| `UdsProtocolStack._commandHistory` 字段 | 未被使用 | 删除或实现撤销 |
| `IUdsProtocolVariant` / `UdsProtocolVariantFactory` | 未见调用 | 评估是否预留 |

### 12.5 优化建议汇总（二轮）

| 优先级 | 问题 | 位置 | 建议动作 |
|--------|------|------|---------|
| 高 | IsoTpFrameBuilder 死代码 | Builder/ | 删除整个目录 |
| 高 | Decorator 未接入 | Decorator/ + Factory | 接入工厂或删除 |
| 高 | TransportLayer.Open 不调用 Adapter.Open | Core/UdsTransportLayer.cs:38 | 统一入口 |
| 中 | 命令模式死代码 | Command/ | 实现撤销或删除 |
| 中 | ProtocolStack/Adapter 单例+可变状态 | App.xaml.cs + Core | 改 Transient 或加锁 |
| 中 | ExecuteAsync 隐含多往返无提示 | Core/UdsProtocolStack.cs | 补充 FramesSent 计数 |
| 中 | ReceiveAsync 严格按 CAN ID 匹配 | Adapter/CanControllerAdapter.cs | 文档明确功能寻址限制 |
| 低 | ProtocolStack 内部 new 组件绕过 DI | Core/UdsProtocolStack.cs | 评估是否注入 |
| 低 | IUdsProtocolVariant 预留接口 | Factory/ | 标注预留或删除 |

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
| 0x0A | `ParseDtcList(false)` | DTC 列表(无可用掩码) |
| 0x03 | `ParseSnapshotIdentification` | DTC 码 + 快照记录数 + 记录编号列表 |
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
