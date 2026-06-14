# CAN 通信架构设计方案分析与优化建议

## 一、架构总览

### 1.1 目录结构

```
Services/Can/
├── Abstractions/              ← 接口抽象层
│   ├── ICanService.cs         ← 硬件服务核心接口
│   ├── ICanServiceFactory.cs  ← 硬件工厂接口
│   ├── ICanMessageObserver.cs ← 观察者接口
│   └── ITransmissionStrategy.cs ← 发送策略接口 + TransmitResult
│
├── Common/                    ← 公共数据模型与枚举
│   ├── CanMessage.cs          ← 报文模型（不可变）
│   ├── CanChannelConfig.cs    ← 通道配置（原型模式）
│   ├── ChannelStatusInfo.cs   ← 通道状态信息
│   ├── CanServiceException.cs ← 自定义异常
│   ├── CanBaudrateInfo.cs     ← 波特率信息
│   ├── CanHardwareType.cs     ← 硬件类型枚举
│   ├── CanFrameType.cs        ← 帧类型枚举 (STD/FD)
│   ├── CanDirectionType.cs    ← 方向枚举 (Rx/Tx/Both)
│   └── TriggerMode.cs         ← 发送触发方式枚举
│
├── Strategy/                  ← 策略层（策略模式）
│   ├── NormalCanStrategy.cs   ← 标准 CAN 发送（≤8字节）
│   └── CanFdStrategy.cs       ← CAN FD 发送（≤64字节，BRS）
│
├── Hardware/                  ← 硬件适配层（模板方法模式）
│   ├── HardwareServiceBase.cs ← 抽象基类（公共流程）
│   ├── KvaserCanService.cs    ← Kvaser CANlib 实现
│   └── TosunCanService.cs     ← TOSUN TSMaster 实现
│
├── Observer/                  ← 观察者层（观察者模式）
│   ├── CanMessageSubject.cs   ← 消息主题（Subject）
│   └── ObserverExtensions.cs  ← 观察者工厂方法
│
├── Factory/                   ← 工厂层（工厂模式）
│   └── CanServiceFactory.cs   ← 硬件服务工厂 + 实例缓存
│
└── Manager/                   ← 管理协调层（门面模式）
    └── CanServiceManager.cs   ← 统一入口，硬件切换，事件转发
```

### 1.2 分层架构图

```
┌─────────────────────────────────────────────────────────┐
│                    Presentation Layer                    │
│  CanToolViewModel / LinToolViewModel                    │
└───────────────────────┬─────────────────────────────────┘
                        │ 依赖
┌───────────────────────▼─────────────────────────────────┐
│                  Manager Layer (门面)                     │
│  CanServiceManager                                      │
│  · 硬件切换 · 事件转发 · 生命周期管理                      │
└───────┬───────────────────────┬─────────────────────────┘
        │                       │
┌───────▼──────────┐   ┌───────▼──────────────────────────┐
│  Factory Layer   │   │  Observer Layer                   │
│ CanServiceFactory│   │ CanMessageSubject                 │
│ · 创建/缓存实例   │   │ · 消息/状态分发                     │
└───────┬──────────┘   └───────────────────────────────────┘
        │
┌───────▼──────────────────────────────────────────────────┐
│                   Strategy Layer                          │
│  ITransmissionStrategy                                    │
│  ├── NormalCanStrategy (CAN 2.0)                          │
│  └── CanFdStrategy     (CAN FD)                           │
└───────────────────┬──────────────────────────────────────┘
                    │
┌───────────────────▼──────────────────────────────────────┐
│                  Hardware Layer                            │
│  HardwareServiceBase (Template Method)                    │
│  ├── KvaserCanService  (Kvaser CANlib)                    │
│  └── TosunCanService   (TSMaster API)                     │
└──────────────────────────────────────────────────────────┘
```

### 1.3 设计模式应用

| 模式 | 应用类 | 说明 |
|------|--------|------|
| **策略模式** | `NormalCanStrategy` / `CanFdStrategy` | 不同帧类型的发送逻辑封装为独立策略，`HardwareServiceBase` 根据 `CanMessage.IsCanFd` 动态选择 |
| **模板方法模式** | `HardwareServiceBase` | 定义连接/断开/发送/接收的标准流程（`ConnectAsync` → `ConnectHardwareAsync`），子类实现硬件差异步骤 |
| **工厂模式** | `CanServiceFactory` | 根据 `CanHardwareType` 枚举创建对应 `ICanService` 实现，内置实例缓存（单例复用） |
| **观察者模式** | `CanMessageSubject` + `ICanMessageObserver` | 解耦报文接收源和消费方；`HardwareServiceBase` 发布消息，ViewModel 订阅更新 UI |
| **门面模式** | `CanServiceManager` | 对外提供统一 API，内部协调 Factory、Hardware、Observer 的协作 |
| **原型模式** | `CanChannelConfig` | 实现 `ICloneable` + `WithChannel()`/`WithBaudrate()` 不可变修改方法 |

---

## 二、类职责与继承关系

### 2.1 类继承关系图

```
                    IDisposable
                         │
        ┌────────────────┼──────────────────┐
        │                │                  │
  ICanService     ICanServiceFactory  ICanServiceManager
        │                │                  │
  HardwareServiceBase  CanServiceFactory  CanServiceManager
   (abstract)
        │
   ┌────┴────┐
   │         │
KvaserCan  TosunCan
Service    Service


ITransmissionStrategy
        │
   ┌────┴────┐
   │         │
NormalCan  CanFd
Strategy   Strategy


ICanMessageObserver
        │
ObserverExtensions.AnonymousObserver (internal)
```

### 2.2 各类职责详解

#### 接口层 (Abstractions/)

| 类/接口 | 职责 | 继承/实现 |
|---------|------|-----------|
| `ICanService` | **CAN 硬件核心接口**。定义连接/断开、收发报文、观察者注册、通道/波特率查询。所有异步方法都支持 `CancellationToken` | 继承 `IDisposable` |
| `ICanServiceFactory` | **硬件工厂接口**。定义 `GetOrCreate(CanHardwareType)` 创建/缓存实例，`Register<T>()` 注册自定义硬件 | 继承 `IDisposable` |
| `ICanMessageObserver` | **观察者接口**。`OnMessageReceived()` 接收报文回调，`OnChannelStatusChanged()` 通道状态变更回调 | 独立接口 |
| `ITransmissionStrategy` | **发送策略接口**。`TransmitAsync()` 执行发送，`ValidateConfig()` 校验配置合法性，`SupportsCanFd` 声明 FD 能力 | 独立接口 |
| `TransmitResult` | **发送结果值类型** (readonly struct)。封装 `Success` + `ErrorMessage`，提供 `Ok()`/`Fail()` 静态工厂 | 独立值类型 |
| `ICanServiceManager` | **管理器门面接口**。统一对外 API：`ConnectChannelAsync`/`SendAsync`/`SwitchHardwareAsync`，支持单元测试 Mock | 继承 `IDisposable` |

#### Common 层

| 类/枚举 | 职责 |
|---------|------|
| `CanMessage` | **报文数据模型**（不可变）。包含 TimestampUs、Channel、Id、Data、Direction、FrameType、IsCanFd、BitRateSwitch。构造函数做防御性拷贝（`data.Clone()`），提供 `GetDataCopy()` |
| `CanChannelConfig` | **通道配置**（不可变）。ChannelNumber、Baudrate、FdBaudrate、IsCanFdEnabled、EnableBitRateSwitch。实现 `ICloneable` 原型复制，提供 `WithChannel()`/`WithBaudrate()` 不可变链式修改 |
| `ChannelStatusInfo` | **通道状态信息**（不可变）。包含 ChannelNumber、State (枚举)、ErrorMessage、Timestamp |
| `CanServiceException` | **自定义异常**。封装 `ErrorCode` 驱动原始错误码、`HardwareType` 硬件标识 |
| `CanBaudrateInfo` | **波特率信息**。RealValue (实际值) + DisplayName (显示名) |
| `CanHardwareType` | **硬件类型枚举**：`KVASER`、`TOSUN` |
| `CanFrameType` | **帧类型枚举**：`STD` (标准CAN)、`FD` (CAN FD) |
| `CanDirectionType` | **方向枚举**：`Rx`、`Tx`、`Both` |
| `ChannelConnectionState` | **连接状态枚举**：`Disconnected`、`Connecting`、`Connected`、`Faulted` |
| `TriggerMode` | **触发模式枚举**：`Cycle` (周期)、`Manual` (手动) |

#### Strategy 层

| 类 | 职责 | 关联 |
|----|------|------|
| `NormalCanStrategy` | **标准 CAN 发送策略**。数据长度 ≤8 字节，波特率 ≤1Mbps。通过 `internal TransmitImpl` 委托注入硬件发送函数 | 实现 `ITransmissionStrategy`，被 `HardwareServiceBase` 持有 |
| `CanFdStrategy` | **CAN FD 发送策略**。数据长度 ≤64 字节，支持 BRS 比特率切换。需要 `IsCanFdEnabled=true` 且 `FdBaudrate>0` | 实现 `ITransmissionStrategy`，被 `TosunCanService` 持有 |

#### Hardware 层

| 类 | 职责 | 继承 |
|----|------|------|
| `HardwareServiceBase` | **硬件服务模板方法基类**。实现 `ICanService` 的全部公共流程（Connect、Disconnect、Transmit、Receive、Observer），留下 6 个 `abstract` 方法供子类实现硬件细节。构造函数默认注册 `NormalCanStrategy`，通过 `SelectStrategy()` 自动匹配策略。使用 `SemaphoreSlim` 防并发连接，`ConcurrentDictionary` 管理通道状态 | `abstract`，实现 `ICanService` |
| `KvaserCanService` | **Kvaser 硬件实现**。调用 Kvaser CANlib 原生 API（`canOpenChannel`、`canSetBusParams`、`canBusOn`、`canWrite`、`canReadWait`）。支持引用计数管理 CANlib 库加载/卸载。后台接收线程解析 CANlib 标志位并构造 `CanMessage` 发布 | 继承 `HardwareServiceBase` |
| `TosunCanService` | **TOSUN 硬件实现**。调用 TSMaster API。构造函数额外注册 `CanFdStrategy`。设备级别生命周期管理（`_deviceHandle`） | 继承 `HardwareServiceBase` |

#### Factory 层

| 类 | 职责 |
|----|------|
| `CanServiceFactory` | **硬件服务工厂**。`ConcurrentDictionary<CanHardwareType, ICanService>` 缓存已创建实例（按硬件类型单例）。`ConcurrentDictionary<CanHardwareType, Func<ICanService>>` 维护注册映射。构造函数内置注册 KVASER 和 TOSUN。提供 `CreateNew()` 绕过缓存创建独立实例（测试场景）。线程安全 |

#### Observer 层

| 类 | 职责 |
|----|------|
| `CanMessageSubject` | **观察者主题（Subject）**。`ConcurrentDictionary<string, ICanMessageObserver>` 管理注册。`NotifyMessageReceived()`/`NotifyChannelStatus()` 快照通知所有观察者，单个观察者异常不影响其他观察者 |
| `ObserverExtensions` | **观察者工厂扩展**。`CreateMessageObserver()` 快速创建匿名观察者，内部使用 `private sealed AnonymousObserver` 实现 |

#### Manager 层

| 类 | 职责 |
|----|------|
| `CanServiceManager` | **CAN 服务管理器（门面）**。实现 `ICanServiceManager`。持有 `CanServiceFactory` 和 `ICanService`（当前激活硬件）。提供硬件切换 `SwitchHardwareAsync()`（先清理旧 forwarder → 断开旧硬件 → 激活新硬件）。内置 `Channel<SendEntry>` 有界队列(1000) + `SemaphoreSlim` 并发流控(10) + 后台消费者循环 `RunSendLoopAsync()` 保证发送可靠性。观察者只注册到 Manager 层 `MessageSubject`，硬件层消息通过 `_internalForwarder` 单路转发。使用 `ReaderWriterLockSlim` 保护当前服务读写，`SemaphoreSlim` 保护切换操作。 |

---

## 三、依赖注入（DI）方案

### 3.1 Prism 容器注册

所有 CAN 组件通过 Prism Unity 容器注册，在 `App.xaml.cs` 中配置：

```csharp
// App.xaml.cs — RegisterTypes()
protected override void RegisterTypes(IContainerRegistry containerRegistry)
{
    // 基础服务
    containerRegistry.RegisterSingleton<ILogService, LogService>();

    // CAN 核心组件 — 依赖倒置，接口化注册
    containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
    {
        var factory = new CanServiceFactory();
        factory.RegisterDefaults();  // 组合根负责注册硬件映射
        return factory;
    });
    containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>();
}
```

### 3.2 依赖注入关系

```
┌─────────────────────────────────────────────────────────────┐
│ Prism Container (Unity)                                     │
│                                                              │
│  RegisterSingleton<CanServiceFactory>()                      │
│  RegisterSingleton<ICanServiceManager, CanServiceManager>()  │
│                                                              │
│  注入链:                                                      │
│  CanServiceManager (→ ICanServiceManager)                    │
│    └── 构造函数注入 CanServiceFactory                         │
│          └── RegisterDefaults() → KvaserCanService/TosunCan  │
│                                                              │
│  CanToolViewModel                                            │
│    ├── 构造函数注入 ICanServiceManager                        │
│    └── 构造函数注入 ILogService                               │
│                                                              │
│  LinToolViewModel                                            │
│    ├── 构造函数注入 ICanServiceManager                        │
│    ├── 构造函数注入 ILogService                               │
│    └── 构造函数注入 IUdsProtocolStack? (可选)                  │
└─────────────────────────────────────────────────────────────┘
```

### 3.3 Prism 导航与 ViewModel 自动绑定

```csharp
containerRegistry.RegisterForNavigation<CanToolView, CanToolViewModel>();
containerRegistry.RegisterForNavigation<LinToolView, LinToolViewModel>();
```

- Prism 导航到 `CanToolView` 时，自动通过容器解析 `CanToolViewModel`，构造函数注入自动生效
- `AutoWireViewModel="True"` 在 XAML 中配置，Prism 自动将 ViewModel 设为 View 的 `DataContext`

### 3.4 典型使用流程

```csharp
// CanToolViewModel 中使用示例：

// 1. 连接硬件
var config = new CanChannelConfig(channel: 0, baudrate: 500000);
await _canManager.ConnectChannelAsync(config);

// 2. 注册报文观察者（仅注册到 Manager 层，避免双重通知）
_observer = ObserverExtensions.CreateMessageObserver("UI",
    (_, msg) => _messageQueue.Enqueue(new CanMessageModel(msg)));
_canManager.AttachObserver(_observer);

// 3. 发送报文（自动入队，后台限流发送）
var msg = new CanMessage(0, 0, 0x400, new byte[] {0x11, 0x22}, 
    CanDirectionType.Tx);
await _canManager.SendAsync(msg);

// 4. 查看发送队列积压数量
int pending = ((CanServiceManager)_canManager).PendingSendCount;

// 5. 切换硬件类型（运行时，自动清理旧硬件观察者）
await _canManager.SwitchHardwareAsync(CanHardwareType.TOSUN);

// 6. 断开
await _canManager.DisconnectChannelAsync(0);
```

---

## 四、架构优势

### 4.1 设计合理之处

| 维度 | 说明 |
|------|------|
| **分层清晰** | Manager → Factory → Hardware → Strategy → Observer，每层职责单一，符合单一职责原则 |
| **扩展性强** | 新增硬件只需：新建 `XxxCanService : HardwareServiceBase`，在 `App.xaml.cs` 调用 `factory.Register<XxxCanService>(type)` 一行 |
| **线程安全** | 全链路使用 `SemaphoreSlim`、`ConcurrentDictionary`、`ReaderWriterLockSlim`、`CancellationToken` |
| **防御性编程** | `CanMessage` 构造函数 clone 数据、`ChannelStatusInfo` 不可变、`_disposed` 检查遍布公共方法 |
| **硬件解耦** | 上层（Manager/ViewModel）只依赖 `CanServiceManager`，不感知底层是 Kvaser 还是 TOSUN |
| **观察者容错** | `CanMessageSubject.NotifyXxx` 中单个观察者抛异常不影响其他观察者 |
| **运行时切换** | `SwitchHardwareAsync` 支持不重启应用切换硬件，先安全断开旧硬件再激活新硬件 |
| **数据不可变** | `CanMessage`、`CanChannelConfig`、`ChannelStatusInfo` 均为不可变模型，线程间安全传递 |

---

## 五、优化建议

### 5.1 高优先级 (High Priority) — 已全部修复 ✅

#### 5.1.1 CanServiceManager 消息重复问题 ✅ 已修复

**原问题**：`AttachObserver(observer)` 同时注册到硬件层和 Manager 层 MessageSubject，导致每帧触发 2 次回调。

**修复方案**：
- `AttachObserver` 只注册到 Manager 层 `MessageSubject`，不直接注册到硬件层
- 硬件层消息通过内部 `_internalForwarder` 观察者转发到 Manager 层统一主题
- `SwitchHardwareAsync` 切换前先清理旧服务的转发观察者（`DetachObserver(_internalForwarder)`），避免泄漏
- `RegisterForwarding()` 保存 `_internalForwarder` 引用供后续清理

#### 5.1.2 CanServiceFactory 硬依赖具体类 ✅ 已修复

**原问题**：`CanServiceFactory` 构造函数直接 `new KvaserCanService()` / `new TosunCanService()`，违背依赖倒置。

**修复方案**：
- `CanServiceFactory` 构造函数改为空参，不在内部硬编码硬件注册
- 提供 `RegisterDefaults()` 方法供外部主动调用
- 在 `App.xaml.cs` 组合根中配置注册：
  ```csharp
  containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
  {
      var factory = new CanServiceFactory();
      factory.RegisterDefaults();  // 组合根负责注册
      return factory;
  });
  ```

#### 5.1.3 CanServiceManager 缺少接口抽象 ✅ 已修复

**原问题**：ViewModel 直接依赖 `CanServiceManager` 具体类。

**修复方案**：
- 新建 `ICanServiceManager` 接口（包含全部公共 API）
- `CanServiceManager` 改为 `sealed class CanServiceManager : ICanServiceManager`
- `App.xaml.cs` 注册：`containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>()`
- `CanToolViewModel`、`LinToolViewModel`、`CanControllerAdapter` 统一改为依赖 `ICanServiceManager`

### 5.2 中优先级 (Medium Priority)

#### 5.2.1 策略模式中的委托注入方式

**现状**：`NormalCanStrategy` 和 `CanFdStrategy` 通过 `internal Func<...>? TransmitImpl { get; set; }` 注入发送实现，类型不安全，且是 setter 注入（可能遗漏）。

**建议**：改为构造函数注入或接口注入。

```csharp
public sealed class NormalCanStrategy : ITransmissionStrategy
{
    private readonly IHardwareTransmitter _transmitter;
    
    public NormalCanStrategy(IHardwareTransmitter transmitter)
    {
        _transmitter = transmitter ?? throw new ArgumentNullException(nameof(transmitter));
    }
    // ...
}
```

#### 5.2.2 缺少发送队列与流控 ✅ 已修复

**原问题**：`SendAsync` 直接将报文发送到硬件，高频调用可能导致缓冲区溢出。

**修复方案**：
- 引入 `Channel<SendEntry>` 有界通道（容量 1000，满时 `DropOldest` 丢弃最旧报文）
- 引入 `SemaphoreSlim(10, 10)` 并发流控（最多 10 个发送同时进行）
- 后台消费者循环 `RunSendLoopAsync()` 从 Channel 读取报文并限流发送
- `SendAsync` 返回 `Task<bool>`（通过 `TaskCompletionSource` 桥接），`PendingSendCount` 属性暴露队列积压数量
- 新增 `using System.Threading.Channels` 引用

#### 5.2.3 硬件切换时旧服务观察者泄漏 ✅ 已修复

**原问题**：`SwitchHardwareAsync` 切换后，`"ManagerForwarder"` 观察者残留在旧服务中。

**修复方案**：
- `RegisterForwarding()` 将 forwarder 保存到 `_internalForwarder` 字段
- `SwitchHardwareAsync` 切换前调用 `oldService.DetachObserver(_internalForwarder!)` 清理

```csharp
// 切换前清理旧服务的转发观察者，避免泄漏
try { oldService.DetachObserver(_internalForwarder!); } catch { }
```

#### 5.2.4 多通道管理能力不足

**现状**：`CanServiceManager` 只维护一个 `_currentService` 和一个 `GetConnectedChannel()`，无法同时管理多个硬件或多个通道。

**建议**：维护 `Dictionary<int, ICanService>` 通道到服务的映射，支持多通道并发。

### 5.3 低优先级 (Low Priority)

#### 5.3.1 CanMessageSubject 双重锁 ✅ 已修复

**现状**：~~`ConcurrentDictionary` 已经线程安全，外层又包裹 `lock (_lock)`。~~

**修复**：已移除 `_lock` 字段及所有 `lock` 语句，直接使用 `ConcurrentDictionary` 的索引器和 `TryRemove` 原子操作。`Clear()` 和 `Values.ToArray()` 在 snapshot 场景下无需外部锁。

#### 5.3.2 ChannelStatusInfo 缺少 Equals/GetHashCode ✅ 已修复

**现状**：~~作为通知消息，如果有去重场景需要比较，当前缺少相等性实现。~~

**修复**：已实现 `IEquatable<ChannelStatusInfo>`，重写 `Equals(object)`、`GetHashCode()`，添加 `==` / `!=` 运算符重载和 `ToString()` 方法。相等性比较基于 `ChannelNumber`、`State`、`ErrorMessage`（不含 `Timestamp`）。

#### 5.3.3 CanMessage DLC 属性与实际数据长度不一致 ✅ 已修复

**现状**：~~`CanMessage.Dlc` 返回 `Data.Length`，但 CAN 协议中 DLC 是 CAN FD 特有的编码值（对 12/16/20/24/32/48/64 字节有特定编码），不是简单的长度值。~~

**修复**：已将 `Dlc` 属性重命名为 `DataLength`，语义更准确。所有 6 处外部引用（`CanToolViewModel` ×2, `KvaserCanService` ×2, `NormalCanStrategy`, `CanFdStrategy`）已同步更新。

#### 5.3.4 缺少请求/命令抽象层

**现状**：发送报文直接传 `CanMessage` 原始数据，对上层调用者来说需要了解数据格式。

**建议**：参考 UDS 模块的命令模式，增加 `ICanCommand` 接口封装 CAN 请求（如 ReadECUInfo、FlashWrite 等高层语义）。

---

## 六、优化总结对照表

| 问题 | 优先级 | 影响 | 建议方案 |
|------|--------|------|----------|
| 观察者消息重复通知 | 高 | ~~每帧触发2次~~ | ✅ 已只注册到 Manager 层，并跟踪内部 forwarder |
| Factory 硬依赖具体类 | 高 | ~~违背依赖倒置~~ | ✅ 构造函数改空参，组合根调用 RegisterDefaults() |
| Manager 缺少接口 | 高 | ~~ViewModel 耦合具体类~~ | ✅ 已提取 ICanServiceManager 接口 |
| 策略委托注入方式 | 中 | setter 注入可能遗漏 | 改为构造函数接口注入 |
| 缺少发送队列/流控 | 中 | ~~高并发可能丢帧~~ | ✅ Channel<SendEntry> 队列 + SemaphoreSlim 流控 |
| 硬件切换观察者泄漏 | 中 | ~~内存泄漏风险~~ | ✅ 切换前清理旧 forwarder |
| 单通道管理 | 中 | 无法多通道并发 | Dictionary 通道映射 |
| 双重锁冗余 | 低 | ~~性能微损~~ | ✅ 已去掉外层 lock |
| DLC 语义歧义 | 低 | ~~协议兼容性~~ | ✅ 已重命名为 DataLength |
| ChannelStatusInfo 无相等性 | 低 | ~~集合操作受限~~ | ✅ 已实现 IEquatable |
| 缺少命令抽象 | 低 | 上层耦合报文细节 | 增加 ICanCommand |

---

## 七、总结

### 整体评价

当前 CAN 通信架构 **整体设计合理**，具有以下核心优势：

1. **分层架构清晰** — Manager / Factory / Hardware / Strategy / Observer 五层分工明确
2. **设计模式运用得当** — 策略、模板方法、工厂、观察者、门面、原型 6 种模式
3. **线程安全完备** — 全链路使用并发集合和锁机制
4. **可扩展性强** — 新增硬件仅需实现 `HardwareServiceBase` 的两个 `abstract` 方法
5. **运行时灵活性** — 支持不重启切换硬件类型

主要待改进方向：
- ~~**消息通知去重**~~ ✅ 已修复：Observer 只注册到 Manager 层，内部 forwarder 追踪管理
- ~~**依赖倒置强化**~~ ✅ 已修复：ICanServiceManager 接口化 + Factory 组合根注册
- ~~**发送可靠性提升**~~ ✅ 已修复：Channel 队列 + SemaphoreSlim 流控
- **策略委托改为接口注入**（中优先级）
- **多通道并发管理**（中优先级）

> **已修复 (v1.2)** — 高优先级全修复：
> - CanServiceManager.AttachObserver 消息通知去重
> - CanServiceManager 提取 ICanServiceManager 接口
> - CanServiceFactory 移出构造函数硬编码，组合根注册
> - CanServiceManager 发送队列 (Channel 1000) + 流控 (SemaphoreSlim 10)
> - SwitchHardwareAsync 内部观察者泄漏修复
>
> **已修复 (v1.1)** — 低优先级：
> - CanMessageSubject 双重锁 → 已移除外层 lock
> - ChannelStatusInfo 缺少 Equals → 已实现 IEquatable<T> + 运算符重载
> - CanMessage.Dlc 语义歧义 → 已重命名为 DataLength
