# UDS 协议栈架构设计文档

## 一、设计概述

本 UDS 协议栈基于 **12 种 GoF 设计模式** 重新构建，遵循 ISO 14229 系列标准，目标是实现高度可扩展、可测试、可维护的诊断通信框架。

### 核心技术栈

- **语言框架**: C# / .NET 6+ / WPF (.NET Framework 4.8 兼容)
- **DI 容器**: Prism (UnityContainer)
- **通信协议**: UDS on CAN (ISO 14229-1 / ISO 15765-2)
- **设计模式**: 策略 | 工厂 | 抽象工厂 | 命令 | 责任链 | 观察者 | 状态 | 建造者 | 适配器 | 模板方法 | 单例 | 装饰器

---

## 二、目录结构

```
Services/Uds/
├── UDS_PROTOCOL_STACK_ARCHITECTURE.md    ← 本文件
├── UdsEnums.cs                           ← UDS 枚举定义（会话/安全/NRC/SID）
├── UdsResponse.cs                        ← NRC 错误码描述工具类
│
├── Interfaces/                           ← 接口层（所有抽象定义）
│   ├── IUdsProtocolStack.cs              ← 协议栈顶层接口 + UdsServiceResult
│   ├── IUdsServiceHandler.cs             ← 策略接口（每个SID一个实现）
│   ├── IUdsServiceFactory.cs             ← 工厂接口 + 抽象工厂接口
│   ├── ICanControllerAdapter.cs          ← 适配器接口
│   ├── IUdsCommand.cs                    ← 命令接口
│   ├── IUdsCommandHistory.cs             ← 命令历史接口
│   ├── IUdsPipelineStep.cs               ← 责任链步骤接口
│   └── IUdsSessionStateMachine.cs         ← 状态机接口
│
├── Core/                                 ← 核心层（协议栈主控 + 传输 + 状态机）
│   ├── UdsProtocolStack.cs               ← 协议栈主类（单例）
│   ├── UdsTransportLayer.cs              ← 传输层（ISO 15765-2）
│   └── UdsSessionStateMachine.cs          ← 会话状态机（状态模式）
│
├── Services/                             ← 策略层（13 个 UDS 服务处理器）
│   ├── UdsServiceHandlerBase.cs          ← 模板方法基类
│   ├── DiagnosticSessionControlHandler   ← SID 0x10
│   ├── EcuResetHandler                   ← SID 0x11
│   ├── ClearDiagnosticInfoHandler        ← SID 0x14
│   ├── ReadDtcInfoHandler               ← SID 0x19
│   ├── ReadDataByIdentifierHandler       ← SID 0x22
│   ├── SecurityAccessHandler            ← SID 0x27
│   ├── CommunicationControlHandler       ← SID 0x28
│   ├── WriteDataByIdentifierHandler      ← SID 0x2E
│   ├── InputOutputControlHandler         ← SID 0x2F
│   ├── RoutineControlHandler             ← SID 0x31
│   ├── TesterPresentHandler              ← SID 0x3E
│   ├── RequestDownloadHandler            ← SID 0x34
│   └── TransferDataHandler               ← SID 0x36
│
├── Factory/                             ← 工厂层
│   ├── UdsServiceFactory.cs             ← 服务工厂（工厂模式）
│   └── UdsAbstractFactory.cs            ← 抽象工厂（协议变体管理）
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
│   └── UdsFrameBuilder.cs              ← CAN + ISO-TP 帧构造器
│
├── Adapter/                             ← 适配器层
│   └── CanControllerAdapter.cs          ← CAN 控制器适配器
│
└── Decorator/                           ← 装饰器层
    ├── LoggingUdsHandlerDecorator.cs    ← 日志装饰器
    └── PerformanceMonitorDecorator.cs   ← 性能监控装饰器
```

---

## 三、设计模式详解及文件说明

### 3.1 策略模式 (Strategy) — `Services/` 目录

> 每个 UDS 服务封装为独立策略，通过上下文动态切换。

| 文件 | 说明 |
|------|------|
| `Interfaces/IUdsServiceHandler.cs` | **策略接口**。定义 `SID`、`BuildRequest()`、`ParseResponse()` 三个核心契约。每个 UDS 服务（0x10/0x22/0x2E...）必须实现此接口。还包含 `UdsServiceContext` 上下文对象。 |
| `Services/UdsServiceHandlerBase.cs` | **模板方法抽象基类**。实现通用算法骨架：`BuildRequest()` 构建 + `ParseResponse()` 解析（负响应 NRC 自动识别）。子类只需重写 `BuildSpecificRequest()` 和 `ParsePositiveResponse()`。 |
| `Services/DiagnosticSessionControlHandler.cs` | **SID 0x10 — 诊断会话控制**。构造 0x10 + SubFunction 请求帧，解析 0x50 正响应。 |
| `Services/EcuResetHandler.cs` | **SID 0x11 — ECU 复位**。构造 0x11 + ResetType 请求，解析 0x51 正响应。 |
| `Services/ClearDiagnosticInfoHandler.cs` | **SID 0x14 — 清除诊断信息**。构造 0x14 + DTC Group 请求，解析 0x54 正响应。 |
| `Services/ReadDtcInfoHandler.cs` | **SID 0x19 — 读取 DTC 信息**。构造 0x19 + SubFunction + DTC Status Mask 请求，解析 0x59 正响应。 |
| `Services/ReadDataByIdentifierHandler.cs` | **SID 0x22 — 按标识符读取数据 (DID)**。构造 0x22 + DID (2字节) 请求，解析 0x62 正响应。 |
| `Services/SecurityAccessHandler.cs` | **SID 0x27 — 安全访问 (Seed/Key)**。构造 0x27 + Level 请求，解析 0x67 正响应中的 Seed 或 Key 确认。 |
| `Services/CommunicationControlHandler.cs` | **SID 0x28 — 通信控制**。构造 0x28 + ControlType + ComType 请求，解析 0x68 正响应。 |
| `Services/WriteDataByIdentifierHandler.cs` | **SID 0x2E — 按标识符写入数据 (DID)**。构造 0x2E + DID + Data 请求，解析 0x6E 正响应。 |
| `Services/InputOutputControlHandler.cs` | **SID 0x2F — 输入输出控制**。构造 0x2F + DID + ControlOption 请求，解析 0x6F 正响应。 |
| `Services/RoutineControlHandler.cs` | **SID 0x31 — 例程控制**。构造 0x31 + SubFunction + RoutineID 请求，解析 0x71 正响应。 |
| `Services/TesterPresentHandler.cs` | **SID 0x3E — 诊断设备在线**。构造 0x3E + SubFunction (0x00/0x80) 请求，解析 0x7E 正响应。 |
| `Services/RequestDownloadHandler.cs` | **SID 0x34 — 请求下载**。构造 0x34 + Format + Address+Size 请求，解析 0x74 正响应。 |
| `Services/TransferDataHandler.cs` | **SID 0x36 — 数据传输**。构造 0x36 + BlockCounter + Data 请求，解析 0x76 正响应。 |

---

### 3.2 工厂模式 (Factory) — `Factory/` 目录

> 根据 SID 创建对应的服务处理器实例。

| 文件 | 说明 |
|------|------|
| `Interfaces/IUdsServiceFactory.cs` | **工厂接口**。定义 `Create(SID)` → `IUdsServiceHandler` 方法，以及 `IEnumerable<byte> SupportedServices` 列出所有支持的 SID。还包含 `IUdsAbstractFactory` 抽象工厂接口。 |
| `Factory/UdsServiceFactory.cs` | **具体工厂实现**。内部维护 `Dictionary<byte, Type>` 映射表（SID → Handler类型），通过 Prism 容器 `Resolve(Type)` 动态创建实例。支持运行时注册新 SID 处理器。 |

---

### 3.3 抽象工厂 (Abstract Factory) — `Factory/UdsAbstractFactory.cs`

> 管理不同协议变体的完整服务族。

| 文件 | 说明 |
|------|------|
| `Factory/UdsAbstractFactory.cs` | 实现 `IUdsAbstractFactory` 接口，管理多个 `IUdsServiceFactory` 实例（如 ISO 14229-1 标准版 / OEM 定制版）。通过 `SelectFactory(protocolVariant)` 切换协议版本，整套服务实现可替换。 |

---

### 3.4 命令模式 (Command) — `Command/` 目录

> 将 UDS 请求封装为命令对象，支持撤销/重做、请求队列管理。

| 文件 | 说明 |
|------|------|
| `Interfaces/IUdsCommand.cs` | **命令接口**。定义 `ExecuteAsync()` 和 `UndoAsync()` 方法，支持可选回滚。保留请求/响应的二进制快照用于撤销重建。 |
| `Interfaces/IUdsCommandHistory.cs` | **命令历史接口**。定义 `CanUndo`/`CanRedo` 状态及对应操作。 |
| `Command/UdsRequestCommand.cs` | **具体命令**。封装 UDS 请求描述（SID + SubFunction + DID + Payload），执行时委托给 `IUdsProtocolStack.ExecuteAsync()`。撤销机制基于回滚上下文 `RollbackContext`。 |
| `Command/UdsCommandHistory.cs` | **命令历史管理器**。维护双栈结构（UndoStack + RedoStack），支持撤销/重做操作。配合 Prism 的 `DelegateCommand` 绑定 UI 按钮。 |

---

### 3.5 责任链模式 (Chain of Responsibility) — `Pipeline/` 目录

> 处理 UDS 请求的预处理验证流程。

| 文件 | 说明 |
|------|------|
| `Interfaces/IUdsPipelineStep.cs` | **责任链步骤接口**。定义 `HandleAsync(UdsServiceContext, next, ct)` 方法，每个步骤决定处理或转发给 `next()`。 |
| `Pipeline/UdsRequestPipeline.cs` | **验证链实现**。按序组装：<br>① `TimingParameterValidationStep` — 定时参数检查 (P2/P2* Server/Client)<br>② `SessionModeValidationStep` — 会话模式校验（当前会话是否允许该 SID）<br>③ `SecurityAccessValidationStep` — 安全权限验证（服务是否需要解锁）<br>④ `SuppressPositiveResponseStep` — 抑制正响应标志处理<br>任一环节失败立即短路返回，不触发实际 CAN 发送。 |

---

### 3.6 观察者模式 (Observer) — `Events/` 目录

> 利用 Prism EventAggregator 实现模块间解耦通信。

| 文件 | 说明 |
|------|------|
| `Events/UdsEvents.cs` | 定义 5 种事件类型：<br>① `UdsRxEvent` — 收到 CAN 帧<br>② `UdsTxEvent` — 发送 CAN 帧<br>③ `UdsDiagnosticEvent` — 诊断事件（响应结果、NRC 错误）<br>④ `UdsSessionChangedEvent` — 会话切换<br>⑤ `UdsSecurityChangedEvent` — 安全等级变化<br>ViewModel 通过 `IEventAggregator.GetEvent<T>().Subscribe()` 订阅更新 UI。 |

---

### 3.7 状态模式 (State) — `Core/UdsSessionStateMachine.cs`

> 管理 UDS 定义的会话状态。

| 文件 | 说明 |
|------|------|
| `Interfaces/IUdsSessionStateMachine.cs` | **状态机接口**。定义 `CurrentSession`、`SecurityLevel`、`Transition(SessionType)`、`IsServiceAllowed(SID)`、`Touch()` 等方法。 |
| `Core/UdsSessionStateMachine.cs` | **状态机实现**。管理四种会话状态：Default (0x01)、Programming (0x02)、Extended (0x03)、Safety (0x04)。不同状态下 `IsServiceAllowed()` 返回不同结果（如 0x2E 写数据只允许在扩展/编程模式）。P2 timings 随会话切换自动调整。 |

---

### 3.8 建造者模式 (Builder) — `Builder/` 目录

> 构造复杂的 UDS 报文（单帧 / 首帧 / 连续帧 / 流控帧）。

| 文件 | 说明 |
|------|------|
| `Builder/UdsFrameBuilder.cs` | **ISO 15765-2 传输协议帧构造器**。支持四种帧类型：<br>① `BuildSingleFrame(SID, Data)` — 单帧（≤ 7 字节）<br>② `BuildFirstFrame(DataLength, Data)` — 首帧（6字节头部，前12字节数据）<br>③ `BuildConsecutiveFrame(Index, Data)` — 连续帧（1字节 SN + 7字节数据）<br>④ `BuildFlowControlFrame(Status, BlockSize, STmin)` — 流控帧<br>自动处理 CAN ID 扩展位和 DLC 填充。 |

---

### 3.9 适配器模式 (Adapter) — `Adapter/` 目录

> 适配不同 CAN 抽象接口。

| 文件 | 说明 |
|------|------|
| `Interfaces/ICanControllerAdapter.cs` | **适配器接口**。定义硬件无关的 CAN 操作：`Open()`/`Close()`/`SendAsync()`/`ReceiveAsync()`。隔离底层 CAN 驱动变化对协议栈的影响，支持虚拟驱动和硬件驱动的透明替换。 |
| `Adapter/CanControllerAdapter.cs` | **CAN 适配器实现**。将项目现有 `CanServiceManager` 适配为 `ICanControllerAdapter` 标准接口。TX 使用 `CanServiceManager.SendAsync(CanMessage)`，RX 预留 Observer 订阅接口。 |

---

### 3.10 模板方法模式 (Template Method) — `Services/UdsServiceHandlerBase.cs`

> 定义 UDS 服务处理的通用算法骨架。

UdsServiceHandlerBase 的模板方法骨架：

```
ParseResponse(byte[] response, UdsServiceContext context)
  ├── 1. 空响应检查 → 返回 ValidationError
  ├── 2. 负响应判断 (SID | 0x40) → 解析 NRC → 返回 NrcError
  ├── 3. 正响应 SID 匹配检查
  └── 4. 调用 ParsePositiveResponse() (子类实现)
```

每个具体的 SID Handler 只需实现 `BuildSpecificRequest()` 和 `ParsePositiveResponse()` 两个差异化步骤。

---

### 3.11 单例模式 (Singleton) — `Core/` 目录

> 全局唯一组件，通过 Prism 容器注册为单例生命周期。

| 文件 | 说明 |
|------|------|
| `Core/UdsProtocolStack.cs` | **协议栈主控类**。聚合所有组件：Adapter、Transport、SessionState、Factory、Pipeline、Events、History。通过 Prism `ContainerControlledLifetimeManager` 注册为单例。是外部访问 UDS 功能的唯一入口。 |
| `Core/UdsTransportLayer.cs` | **传输层**。实现 ISO 15765-2 多帧传输协议（发送端分段 / 接收端重组）。管理流控参数 (BlockSize / STmin)。 |
| `Core/UdsSessionStateMachine.cs` | 单例会话状态管理器（见 3.7）。 |

---

### 3.12 装饰器模式 (Decorator) — `Decorator/` 目录

> 动态增强功能，为原始服务处理器透明扩展。

| 文件 | 说明 |
|------|------|
| `Decorator/LoggingUdsHandlerDecorator.cs` | **日志装饰器**。包装任意 `IUdsServiceHandler`，在 `BuildRequest()` 和 `ParseResponse()` 前后自动记录 `Debug.WriteLine` 日志（SID、请求数据、响应数据、耗时）。对原始处理器透明，符合开闭原则。 |
| `Decorator/PerformanceMonitorDecorator.cs` | **性能监控装饰器**。包装任意 `IUdsServiceHandler`，使用 `Stopwatch` 测量每次调用的执行时间，通过 `IEventAggregator` 发布 `PerformanceMetricEvent`，用于诊断性能问题。 |

---

### 3.13 核心文件补充说明

| 文件 | 说明 |
|------|------|
| `UdsEnums.cs` | 所有 UDS 枚举定义：`SessionType`(会话)、`SecurityAccessLevelType`(安全等级)、`DiagnosticSessionSubFunction`(0x10 子功能)、`ResetType`(0x11 复位类型)、`CommunicationControlType`(0x28 控制类型)、`DtcSubFunction`(0x19 子功能)、`NrcCode`(否定响应码)、`OemType`(安全算法族) |
| `UdsResponse.cs` | `GetNrcDescriptionStatic(NrcCode)` 方法，将所有 NRC 码 (0x11~0x7F) 映射为中文描述字符串。 |
| `Interfaces/IUdsProtocolStack.cs` | 定义 `IUdsProtocolStack` 核心接口（`ExecuteAsync`、所有 UDS 服务方法）+ `UdsServiceResult` 结果类（含静态工厂方法 `SuccessResult`/`NrcError`/`CreateValidationError`）。 |

---

## 四、请求处理流程

```
用户调用 protocolStack.ExecuteAsync(sid, subFunc, did, data)
    │
    ▼
┌──────────────────────────────────────────────────────────────┐
│ Phase 1: 责任链模式 — 预验证                                  │
│   UdsRequestPipeline.HandleAsync(context)                     │
│   ├── TimingCheck → SessionCheck → SecurityCheck → SRD Check  │
│   └── 任一失败 → 返回 NrcError (提前短路)                     │
├──────────────────────────────────────────────────────────────┤
│ Phase 2: 工厂模式 — 创建 Handler                              │
│   IUdsServiceHandler handler = _serviceFactory.Create(sid)   │
│   └── 根据 SID 从容器解析对应策略实例                          │
├──────────────────────────────────────────────────────────────┤
│ Phase 3: 策略模式 — 构建请求                                  │
│   byte[] request = handler.BuildRequest(context)              │
│   └── 各 Handler 的 BuildSpecificRequest() 构造请求帧          │
├──────────────────────────────────────────────────────────────┤
│ Phase 4: 传输层 — 发送 + 接收                                 │
│   UdsTransportLayer.SendReceive(request, timeout)             │
│   ├── UdsFrameBuilder 构造 CAN/ISO-TP 帧                      │
│   ├── CanControllerAdapter.SendAsync() 发送                   │
│   ├── CanControllerAdapter.ReceiveAsync() 等待接收            │
│   └── UdsFrameBuilder 重组多帧                                │
├──────────────────────────────────────────────────────────────┤
│ Phase 5: 策略模式 — 解析响应                                  │
│   result = handler.ParseResponse(responseData, context)       │
│   ├── 正响应 → ParsePositiveResponse() → SuccessResult        │
│   └── 负响应 → 解析 NRC → NrcError                           │
├──────────────────────────────────────────────────────────────┤
│ Phase 6: 观察者模式 — 发布事件                                │
│   _eventAggregator.GetEvent<UdsDiagnosticEvent>().Publish()   │
│   └── ViewModels 订阅更新 UI 日志                              │
└──────────────────────────────────────────────────────────────┘
```

---

## 五、设计优势总结

| 维度 | 旧架构（面向过程） | 新架构（设计模式驱动） |
|------|-------------------|----------------------|
| **扩展性** | 新增SID需修改多处if/else | 新增一个Handler类 + 注册到Factory即可 |
| **可测试性** | 紧耦合，难以Mock | 接口隔离，每个组件可独立单元测试 |
| **维护性** | 修改验证逻辑需改核心代码 | 责任链各步骤独立，互不影响 |
| **可观测性** | 日志散落各处 | 装饰器 + 观察者模式统一事件流 |
| **协议变体** | 无法切换 | 抽象工厂一键切换整套实现 |
| **用户交互** | 无撤销重做 | 命令模式记录历史栈 |
| **会话安全** | 状态散落各处 | 状态模式集中管理，行为随状态变化 |
