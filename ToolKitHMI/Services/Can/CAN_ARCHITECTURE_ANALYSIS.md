# CAN 通信驱动软件设计架构分析报告

> 生成日期：2026-06-17  
> 最新更新：2026-07-23（四轮复审）  
> 分析范围：`Services/Can/` 全部模块  
> 包含：架构设计、层级调用关系、边界检查、异常分析、资源泄露、线程安全、资源竞争、DI 依赖注入检查

---

## 一、架构总览

### 1.1 目录与模块结构

```
Services/Can/
├── Abstractions/                    ← 接口抽象层（5 个接口 + 1 个值类型）
│   ├── ICanService.cs               ← 硬件服务核心接口（连接/断开/收发/观察者/查询/总线负载率）
│   ├── ICanServiceFactory.cs        ← 硬件工厂接口（GetOrCreate/Register）
│   ├── ICanServiceManager.cs        ← 管理器门面接口（统一入口/硬件切换/事件转发）
│   ├── ICanMessageObserver.cs       ← 观察者接口（OnMessageReceived/OnChannelStatusChanged）
│   └── ITransmissionStrategy.cs     ← 发送策略接口 + TransmitResult 值类型
│
├── Common/                          ← 公共数据模型与枚举（8 个类型）
│   ├── CanMessage.cs                ← 报文模型（不可变，防御性拷贝）
│   ├── CanChannelConfig.cs          ← 通道配置（不可变，原型模式 ICloneable）
│   ├── ChannelStatusInfo.cs         ← 通道状态信息（不可变，IEquatable）
│   ├── CanServiceException.cs       ← 自定义异常（ErrorCode + HardwareType）
│   ├── CanBaudrateInfo.cs           ← 波特率信息
│   ├── CanHardwareType.cs           ← 硬件类型枚举：KVASER / TOSUN
│   ├── CanFrameType.cs              ← 帧类型枚举：STD / FD
│   ├── CanDirectionType.cs          ← 方向枚举：Rx / Tx / Both
│   ├── TriggerMode.cs               ← 触发模式枚举：Cycle / Manual
│   └── RefreshTosunMappingsResult.cs ← TOSUN 映射刷新结果（值类型）
│
├── Strategy/                        ← 策略层（策略模式，2 个策略 + 1 个接口）
│   ├── ICanTransmitter.cs           ← 底层发送能力接口（硬件实现 → 策略注入）
│   ├── NormalCanStrategy.cs         ← 标准 CAN 发送（≤8 字节，≤1Mbps）
│   └── CanFdStrategy.cs             ← CAN FD 发送（≤64 字节，BRS 比特率切换）
│
├── Hardware/                        ← 硬件适配层（模板方法模式，1 基类 + 2 实现）
│   ├── HardwareServiceBase.cs       ← 抽象基类（公共流程 + 线程安全 + 生命周期）
│   ├── KvaserCanService.cs          ← Kvaser CANlib 实现
│   └── TosunCanService.cs           ← TOSUN TSMaster 实现
│
├── Observer/                        ← 观察者层（观察者模式）
│   ├── CanMessageSubject.cs         ← 消息主题（Subject，线程安全）
│   └── ObserverExtensions.cs        ← 匿名观察者工厂方法
│
├── Factory/                         ← 工厂层（工厂模式 + DI 集成）
│   └── CanServiceFactory.cs         ← 硬件服务工厂 + 实例缓存（ConcurrentDictionary）
│
└── Manager/                         ← 管理协调层（门面模式）
    └── CanServiceManager.cs         ← 统一入口，硬件切换，事件转发，发送队列
```

### 1.2 分层架构与层级调用关系

```
┌──────────────────────────────────────────────────────────────────────────┐
│                    Presentation Layer (ViewModels)                        │
│  CanToolViewModel / LinToolViewModel / MainWindowViewModel               │
│  ● 依赖 ICanServiceManager + ILogService                                 │
│  ● 通过 AttachObserver 注册回调接收报文/状态变更                          │
│  ● 通过 SendAsync 入队发送报文（后台限流消费）                             │
└───────────────────────────────┬──────────────────────────────────────────┘
                                │ 依赖 ICanServiceManager
┌───────────────────────────────▼──────────────────────────────────────────┐
│                    Manager Layer (门面模式)                                │
│  CanServiceManager : ICanServiceManager                                  │
│  ● 硬件切换：SwitchHardwareAsync() → 清理旧 forwarder → 断开 → 激活新服务  │
│  ● 发送队列：Channel<SendEntry>(1000) + SemaphoreSlim(10) 流控           │
│  ● 事件转发：_internalForwarder 单路转发硬件→Manager Subject              │
│  ● 生命周期：Dispose 顺序 Cancel→Complete→Wait(3s timeout)                │
│  ● 依赖：CanServiceFactory + ILogService                                  │
└───────┬───────────────────────────────┬──────────────────────────────────┘
        │ 持有 CanServiceFactory        │ 持有 MessageSubject (Observer)
        │                               │
┌───────▼──────────────┐   ┌───────────▼──────────────────────────────────┐
│  Factory Layer        │   │  Observer Layer                               │
│ CanServiceFactory     │   │ CanMessageSubject                             │
│ : ICanServiceFactory  │   │ ● ConcurrentDictionary<ObserverId, Observer>   │
│ ● ConcurrentDictionary│   │ ● NotifyMessageReceived → ThreadPool 异步投递 │
│   <Type, Func<ICanSvc>>│  │ ● NotifyChannelStatus → ThreadPool 异步投递    │
│ ● 通过 IContainerProvider│ │ ● 单个观察者异常不影响其他观察者               │
│   解析 DI 注册类型      │   │ ● _disposed 用 Interlocked 保证可见性         │
│ ● _cache 实例缓存       │   └──────────────────────────────────────────────┘
│ ● Register<T>() 注册    │
│ ● GetOrCreate() 创建/缓存│
└───────┬──────────────┘
        │ 创建 ICanService 实例
┌───────▼──────────────────────────────────────────────────────────────────┐
│                    Strategy Layer (策略模式)                               │
│  ITransmissionStrategy                                                    │
│  ├── NormalCanStrategy (StrategyName="NormalCAN", SupportsCanFd=false)     │
│  │   ● 数据长度 ≤8 字节校验                                                │
│  │   ● 波特率 ≤1Mbps 校验                                                  │
│  └── CanFdStrategy     (StrategyName="CANFD",    SupportsCanFd=true)      │
│      ● 数据长度 ≤64 字节校验                                               │
│      ● 需要 IsCanFdEnabled=true + FdBaudrate>0                             │
│                                                                           │
│  ICanTransmitter（硬件实现接口，构造函数注入）                                │
│  ● HardwareServiceBase 实现 ICanTransmitter，注入到 Strategy               │
│  ● 发送前二次校验通道连接状态（TOCTOU 防护）                                  │
└───────────────────────────────┬──────────────────────────────────────────┘
                                │ 策略调用 ICanTransmitter.TransmitAsync
┌───────────────────────────────▼──────────────────────────────────────────┐
│                    Hardware Layer (模板方法模式)                            │
│  HardwareServiceBase (abstract) : ICanService, ICanTransmitter            │
│  ● 连接/断开模板：ConnectAsync → _connectLock(SemaphoreSlim)              │
│    → ConnectHardwareAsync(abstract)                                       │
│  ● 发送模板：TransmitAsync → SelectStrategy → Strategy.TransmitAsync      │
│  ● 观察者管理：AttachObserver/DetachObserver → MessageSubject             │
│  ● _connectedChannels: ConcurrentBag<int>（仅存在性检查）                   │
│  ● _disposed: int + Interlocked（内存可见性保证）                           │
│                                                                           │
│  KvaserCanService : HardwareServiceBase                               │
│  │   ● 调用 Kvaser.CanLib.Canlib API                                     │
│  │   ● 引用计数管理 canlib32.dll 加载/卸载                                  │
│  │   ● 后台接收线程：canReadWait → 解析标志位 → FireMessageReceived        │
│  │   ● 异常处理：连续错误 10 次自动停止接收                                  │
│  │   ● 总线负载率：调用官方 canRequestBusStatistics/canGetBusStatistics API    │
│  │                                                                        │
│  └── TosunCanService : HardwareServiceBase                                │
│      ● 调用 TSMaster.TsMasterApi (Interop.TSMasterAPI.dll)                │
│      ● 引用计数管理 TSMaster 库初始化/反初始化                               │
│      ● 通道映射：GetCurrentChannelMappings() 从 TSCAN server 读取真实映射    │
│      ● 注册表修复：cctor 触发前写入 HKCU\Software\TOSUN\TSMaster\bin64     │
│      ● 位宽匹配：自动检测 DLL 与进程的 x86/x64 匹配                          │
│      ● 总线负载率：通过 TSMaster 系统变量 StatisticsCAN{ch}.BusLoad 读取    │
└──────────────────────────────────────────────────────────────────────────┘
```

### 1.3 调用时序 — 典型连接与发送流程

```
┌──────────┐   ┌───────────────┐   ┌──────────────┐   ┌────────────────┐
│ViewModel │   │CanServiceMgr │   │HardwareBase  │   │Kvaser/Tosun    │
└────┬─────┘   └──────┬───────┘   └──────┬───────┘   └───────┬────────┘
     │                 │                  │                    │
     │ ConnectChannelAsync(config)        │                    │
     │────────────────►│                  │                    │
     │                 │ _switchLock.Wait │                    │
     │                 │──────────────┐   │                    │
     │                 │              │   │                    │
     │                 │◄─────────────┘   │                    │
     │                 │ ConnectAsync()   │                    │
     │                 │─────────────────►│                    │
     │                 │                  │ _connectLock.Wait │
     │                 │                  │───────────────────►│
     │                 │                  │  ConnectHardware   │
     │                 │                  │  _async(config)    │
     │                 │                  │───────────────────►│
     │                 │                  │◄───────────────────│
     │                 │                  │ _connectedChannels │
     │                 │                  │ .Add(ch)           │
     │                 │                  │ NotifyChannelStatus│
     │                 │◄─────────────────│                    │
     │                 │ StartReceiveAsync│                    │
     │                 │─────────────────►│                    │
     │                 │                  │ StartReceiveHw     │
     │                 │                  │───────────────────►│
     │                 │                  │  后台接收线程启动    │
     │◄────────────────│                  │                    │
     │                 │                  │                    │
     │ SendAsync(msg)  │                  │                    │
     │────────────────►│                  │                    │
     │                 │ _sendChannel     │                    │
     │                 │ .Writer.TryWrite │                    │
     │                 │ ─────────────────│                    │
     │                 │ 后台消费者:       │                    │
     │                 │ _sendRateLimit   │                    │
     │                 │ .WaitAsync       │                    │
     │                 │ TransmitAsync()  │                    │
     │                 │─────────────────►│                    │
     │                 │                  │ SelectStrategy()   │
     │                 │                  │ Strategy.Transmit  │
     │                 │                  │ → ICanTransmitter  │
     │                 │                  │ .TransmitAsync     │
     │                 │                  │ → OnTransmitAsync  │
     │                 │                  │───────────────────►│
     │                 │◄─────────────────│◄───────────────────│
     │ .Tcs.TrySetResult│                  │                    │
     │◄────────────────│                  │                    │
```

### 1.4 设计模式应用汇总

| 模式 | 应用类 | 说明 |
|------|--------|------|
| **策略模式** | `NormalCanStrategy` / `CanFdStrategy` | 不同帧类型发送逻辑封装为独立策略，`HardwareServiceBase.SelectStrategy()` 根据 `IsCanFd` 动态选择 |
| **模板方法模式** | `HardwareServiceBase` | 定义连接/断开/发送/接收标准流程，子类实现 6 个 `abstract` 硬件差异方法 |
| **工厂模式** | `CanServiceFactory` | 根据 `CanHardwareType` 创建 `ICanService`，`ConcurrentDictionary` 缓存单例，`IContainerProvider` DI 解析 |
| **观察者模式** | `CanMessageSubject` + `ICanMessageObserver` | 解耦报文接收源和消费方，`ThreadPool` 异步通知，单个观察者异常隔离 |
| **门面模式** | `CanServiceManager` | 对外暴露统一 API，内部协调 Factory/Hardware/Observer/Strategy |
| **原型模式** | `CanChannelConfig` | `ICloneable` + `WithChannel()`/`WithBaudrate()` 不可变链式修改 |

---
### 1.5 类继承与接口实现关系

```
                    IDisposable
                         │
        ┌────────────────┼──────────────────┐
        │                │                  │
  ICanService     ICanServiceFactory  ICanServiceManager
        │                │                  │
  HardwareServiceBase  CanServiceFactory  CanServiceManager
   (abstract)              (sealed)          (sealed)
        │
   ┌────┴────┐
   │         │
KvaserCan  TosunCan
Service    Service
(sealed)   (sealed)


ITransmissionStrategy                ICanTransmitter
        │                                  │
   ┌────┴────┐                   HardwareServiceBase
   │         │                   (实现 ICanTransmitter)
NormalCan  CanFd
Strategy   Strategy


ICanMessageObserver
        │
ObserverExtensions.AnonymousObserver (internal sealed)
```

### 1.6 总线负载率接口设计（新增）

```
ICanService.GetBusLoadAsync(channel, ct) → double (0.0~100.0, -1=不支持)
    │
    ├── HardwareServiceBase (virtual, 默认返回 -1)
    │
    ├── KvaserCanService
    │   └── Kvaser CANlib 官方 API（canRequestBusStatistics + canGetBusStatistics）
    │       ● canRequestBusStatistics(handle)  → 请求硬件上报总线统计
    │       ● canGetBusStatistics(handle, out busStats) → 读取硬件统计
    │       ● busStats.busLoad：硬件统计的总线负载率，0~10000 表示 0.00%~100.00%
    │       ● busStats 还包含：stdData, extData, errFrame, overruns 等帧统计
    │       ● 精度 0.01%，由硬件驱动直接统计，比软件估算更准确
    │
    └── TosunCanService
        └── TSMaster 系统变量
            ● tsapp_get_system_var_double($"StatisticsCAN{channel}.BusLoad", ref busLoad)
            ● 读取 TSMaster 内部统计的总线负载率
            ● 库不可用时返回 -1
```

---

## 二、边界检查与异常分析

### 2.1 已实现的边界检查

| 位置 | 检查项 | 代码位置 |
|------|--------|----------|
| `CanMessage` 构造 | `channel < 0 \|\| channel > 31` → `ArgumentOutOfRangeException` | CanMessage.cs:45-46 |
| `CanMessage` 构造 | `data == null \|\| data.Length == 0 \|\| data.Length > 64` → `ArgumentException` | CanMessage.cs:47-48 |
| `CanMessage` 构造 | `id > 0x1FFFFFFF` (29位) → `ArgumentException` | CanMessage.cs:49-50 |
| `CanMessage` 构造 | `Data = (byte[])data.Clone()` 防御性拷贝 | CanMessage.cs:54 |
| `CanChannelConfig` 构造 | `channelNumber < 0 \|\| channelNumber > 31` → `ArgumentOutOfRangeException` | CanChannelConfig.cs:107-108 |
| `NormalCanStrategy` | `message.DataLength > 8` → `TransmitResult.Fail` | NormalCanStrategy.cs:31 |
| `CanFdStrategy` | `message.DataLength > 64` → `TransmitResult.Fail` | CanFdStrategy.cs:31 |
| `HardwareServiceBase.ConnectAsync` | `config == null` → `ArgumentNullException` | HardwareServiceBase.cs:83 |
| `HardwareServiceBase.TransmitAsync` | `message == null` → `ArgumentNullException` | HardwareServiceBase.cs:117 |
| `HardwareServiceBase.TransmitAsync` | `!_connectedChannels.Contains` → `CanServiceException` | HardwareServiceBase.cs:118-119 |
| `ICanTransmitter.TransmitAsync` (explicit) | `!_connectedChannels.Contains` → `TransmitResult.Fail` (TOCTOU 防护) | HardwareServiceBase.cs:68-69 |
| `HardwareServiceBase.ThrowIfDisposed` | `Volatile.Read(ref _disposed) != 0` → `ObjectDisposedException` | HardwareServiceBase.cs:223-225 |
| `CanServiceManager.ThrowIfDisposed` | `Volatile.Read(ref _disposed) != 0` → `ObjectDisposedException` | CanServiceManager.cs:426-428 |
| `CanServiceFactory.ThrowIfDisposed` | `_disposed` → `ObjectDisposedException` | CanServiceFactory.cs:150 |
| `CanMessageSubject.Attach` | `observer == null` → `ArgumentNullException` | CanMessageSubject.cs:53 |
| `CanMessageSubject.Attach` | `Volatile.Read(ref _disposed) != 0` → `ObjectDisposedException` | CanMessageSubject.cs:55 |
| `KvaserCanService` | `config.ChannelNumber` 校验在 HardwareServiceBase 中完成 | KvaserCanService.cs (继承) |
| `KvaserCanService` | `MaxChannelCount = 64` 防御性上限 | KvaserCanService.cs:30 |
| `KvaserCanService` | 接收循环 `MaxReceiveErrors = 10` 连续错误上限 | KvaserCanService.cs:24 |
| `TosunCanService` | `MaxAppChannels = 64` 防御性上限 | TosunCanService.cs:56 |
| `TosunCanService` | `MaxReceiveErrors = 10` 连续错误上限 | TosunCanService.cs:60 |
| `ObservableExtensions.CreateMessageObserver` | `id == null` → `ArgumentNullException` | ObserverExtensions.cs:17 |
| `ObservableExtensions.CreateMessageObserver` | `onMessageReceived == null` → `ArgumentNullException` | ObserverExtensions.cs:18 |

### 2.2 异常处理策略

| 层级 | 异常处理方式 | 说明 |
|------|-------------|------|
| **HardwareServiceBase** | `catch (OperationCanceledException) { throw; }` → 重新抛出取消异常 | 保留取消语义 |
| **HardwareServiceBase** | `catch (Exception ex)` → `throw new CanServiceException(msg, ex, hardwareType)` | 封装底层异常 |
| **KvaserCanService** | `ConnectHardwareAsync` 中 `catch { Canlib.canClose(handle); throw; }` | 打开失败时清理句柄 |
| **KvaserCanService** | 接收循环中 `catch (OperationCanceledException) { break; }` | 正常取消 |
| **KvaserCanService** | 接收循环中 `catch (Exception ex)` → 记录日志 + 错误计数 + 回退 | 异常隔离，不中断接收 |
| **KvaserCanService** | `Dispose` 中 `catch { }` 吞掉所有清理异常 | 防止 Dispose 抛异常 |
| **TosunCanService** | `ProbeApiAvailable` 捕获 `TypeInitializationException`/`DllNotFoundException`/`BadImageFormatException` | 库不可用时优雅降级 |
| **TosunCanService** | `InitLibrary` 中 `catch (SEHException)` / `catch (Exception)` → 设置 `_libraryAvailable = false` | 库初始化失败不崩溃 |
| **CanServiceManager** | `Dispose` 中 `catch (Exception) { }` 吞掉 `AggregateException` | 防止 Dispose 阻塞 |
| **CanMessageSubject** | `NotifyXxx` 中 `try/catch` 每个观察者独立 | 单个观察者异常不影响其他 |

### 2.3 潜在风险点

| 风险 | 位置 | 严重度 | 说明 |
|------|------|--------|------|
| Kvaser `DisconnectHardwareAsync`/`Dispose` 中 `catch { }` 吞异常 | KvaserCanService.cs:189,212,477 | 低 | 3 处空 catch（canBusOff、canClose、Dispose 清理），丢失错误信息。Dispose 场景可接受，但断开通道时建议至少 `_log?.Debug()` 记录 |
| `ICanServiceManager` 接口暴露 TOSUN 特有方法 | ICanServiceManager.cs:42 | 低 | `OpenTosunGuiAsync` 是 TOSUN 硬件特有功能，放在通用 Manager 接口里破坏抽象一致性。建议移到扩展方法或独立接口 |

---

## 三、资源泄露分析

### 3.1 资源生命周期管理

| 资源类型 | 持有者 | 创建位置 | 释放位置 | 状态 |
|---------|--------|---------|---------|------|
| `SemaphoreSlim _connectLock` | `HardwareServiceBase` | 构造 `new(1, 1)` | `Dispose()` → `_connectLock.Dispose()` | ✅ 正常 |
| `ConcurrentBag<int> _connectedChannels` | `HardwareServiceBase` | 构造 | `Dispose()` 注释说明不需要显式清空 | ✅ 正常 |
| `CanMessageSubject MessageSubject` | `HardwareServiceBase` | 构造 | `Dispose()` → `MessageSubject.Dispose()` | ✅ 正常 |
| `Dictionary<int, ChannelRuntime> _channels` | `KvaserCanService` | `ConnectHardwareAsync` | `Dispose()` 清理所有 Cts + Handle | ✅ 正常 |
| `CancellationTokenSource Cts` | `KvaserCanService.ChannelRuntime` | `ConnectHardwareAsync` | `DisconnectHardwareAsync` / `Dispose` | ✅ 正常 |
| `Task ReceiveTask` | `KvaserCanService.ChannelRuntime` | `StartReceiveHardwareAsync` | `DisconnectHardwareAsync` 等待退出 | ✅ 正常 |
| `Dictionary<int, ChannelCtx> _channels` | `TosunCanService` | `ConnectHardwareAsync` | `Dispose()` 清理 | ✅ 正常 |
| `SemaphoreSlim _switchLock` | `CanServiceManager` | 构造 `new(1, 1)` | `Dispose()` → `_switchLock.Dispose()` | ✅ 正常 |
| `ReaderWriterLockSlim _serviceLock` | `CanServiceManager` | 构造 | `Dispose()` → `_serviceLock.Dispose()` | ✅ 正常 |
| `Channel<SendEntry> _sendChannel` | `CanServiceManager` | 构造 | `Dispose()` → `_sendChannel.Writer.TryComplete()` | ✅ 正常 |
| `SemaphoreSlim _sendRateLimit` | `CanServiceManager` | 构造 `new(10, 10)` | `Dispose()` → `_sendRateLimit.Dispose()` | ✅ 正常 |
| `CancellationTokenSource _sendLoopCts` | `CanServiceManager` | 构造 | `Dispose()` → Cancel + Dispose | ✅ 正常 |
| `Task _sendLoopTask` | `CanServiceManager` | 构造 | `Dispose()` → Wait(3s timeout) | ✅ 正常 |
| `ConcurrentDictionary _cache` | `CanServiceFactory` | 构造 | `Dispose()` → 遍历 Dispose 每个服务 | ✅ 正常 |
| `ConcurrentDictionary _observers` | `CanMessageSubject` | 构造 | `Dispose()` → Clear() | ✅ 正常 |
| `Kvaser CANlib` (native) | `KvaserCanService` (static) | `LoadCanLibrary()` | `UnloadCanLibrary()` 引用计数 | ✅ 正常 |
| `TSMaster 库` (native) | `TosunCanService` | `InitLibrary()` | `FiniLibrary()` 引用计数 | ✅ 正常 |

### 3.2 观察者泄漏检查

| 场景 | 处理方式 | 状态 |
|------|---------|------|
| `CanServiceManager.RegisterForwarding()` | 保存 `_internalForwarder` 引用 | ✅ 已跟踪 |
| `SwitchHardwareAsync` 切换前 | `oldService.DetachObserver(_internalForwarder!)` | ✅ 已清理 |
| `CanServiceManager.Dispose` | `MessageSubject.Dispose()` → `Clear()` 清空所有观察者 | ✅ 正常 |
| `KvaserCanService.Dispose` | `base.Dispose()` → `MessageSubject.Dispose()` | ✅ 正常 |
| `TosunCanService.Dispose` | `base.Dispose()` → `MessageSubject.Dispose()` | ✅ 正常 |

### 3.3 资源泄露风险

当前代码无资源泄露风险。所有 `IDisposable` 资源均正确释放，引用计数管理原生库，带超时的 Dispose 等待。

---

## 四、线程安全分析

### 4.1 同步机制一览

| 同步原语 | 位置 | 用途 | 正确性 |
|---------|------|------|--------|
| `SemaphoreSlim(1, 1) _connectLock` | `HardwareServiceBase` | 串行化连接/断开操作 | ✅ |
| `SemaphoreSlim(1, 1) _switchLock` | `CanServiceManager` | 串行化硬件切换与连接 | ✅ |
| `SemaphoreSlim(10, 10) _sendRateLimit` | `CanServiceManager` | 发送并发流控 | ✅ |
| `ReaderWriterLockSlim _serviceLock` | `CanServiceManager` | 保护 `_currentService`/`_currentType` 读写 | ✅ |
| `ConcurrentDictionary<...> _observers` | `CanMessageSubject` | 观察者注册/注销原子性 | ✅ |
| `ConcurrentDictionary<...> _cache` | `CanServiceFactory` | 工厂缓存原子性 | ✅ |
| `ConcurrentDictionary<...> _registrations` | `CanServiceFactory` | 注册映射原子性 | ✅ |
| `ConcurrentBag<int> _connectedChannels` | `HardwareServiceBase` | 通道状态存在性检查 | ✅ |
| `Channel<SendEntry>` (Bounded, DropOldest) | `CanServiceManager` | 发送队列生产者-消费者 | ✅ |
| `Interlocked.Exchange` / `Volatile.Read` | `HardwareServiceBase` / `CanServiceManager` / `CanMessageSubject` | `_disposed` 标志内存可见性 | ✅ |
| `lock (_channels)` | `KvaserCanService` | 保护 `_channels` Dictionary | ✅ |
| `lock (_chLock)` | `TosunCanService` | 保护 `_channels` Dictionary | ✅ |
| `lock (_libraryInitLock)` (static) | `KvaserCanService` | 保护 CANlib 引用计数 | ✅ |
| `lock (_libLock)` (static) | `TosunCanService` | 保护 TSMaster 引用计数 | ✅ |
| `ThreadPool.QueueUserWorkItem` | `CanMessageSubject` | 异步通知观察者，避免阻塞接收线程 | ✅ |

### 4.2 线程安全风险点

当前代码无线程安全风险。所有同步原语使用正确，`_disposed` 标志均采用 `int` + `Interlocked.Exchange` + `Volatile.Read` 模式，`ConcurrentDictionary` 配合 lock 保护复合操作原子性。

| 项 | 位置 | 状态 | 说明 |
|----|------|------|------|
| `TosunCanService._libraryAvailable` | TosunCanService.cs | ✅ | 正确使用 `volatile` 保证多线程可见性 |
| `KvaserCanService._libraryLoaded` | KvaserCanService.cs | ✅ | 正确使用 `volatile` 保证多线程可见性 |

### 4.3 资源竞争分析

| 竞争场景 | 锁策略 | 分析 |
|---------|--------|------|
| 连接 + 断开 | `_connectLock` SemaphoreSlim(1,1) | ✅ 完全串行化，无竞争 |
| 切换硬件 + 连接 | 共用 `_switchLock` SemaphoreSlim(1,1) | ✅ 串行化，避免 (Switch 切完) + (Connect 用旧服务) 竞态 |
| 发送 + 切换硬件 | `_serviceLock` 读锁 + `_sendChannel` 通道 | ✅ 读锁保护当前服务引用，Channel 提供队列隔离 |
| 读当前服务 + 切换硬件 | `_serviceLock` 读写锁 | ✅ 读共享，写独占 |
| 多线程发送 | `Channel<SendEntry>` + `SemaphoreSlim(10)` | ✅ 有界队列 (1000) + 流控 (10 并发)，DropOldest 防溢出 |
| 观察者注册 + 通知 | `ConcurrentDictionary` + snapshot 遍历 | ✅ 原子操作注册，snapshot 避免遍历时修改异常 |
| 库加载/卸载 | `lock (_libraryInitLock)` / `lock (_libLock)` | ✅ 引用计数 + 静态锁 |

---

## 五、依赖注入（DI）关系检查

### 5.1 Prism 容器注册 (App.xaml.cs)

```csharp
// App.xaml.cs — RegisterTypes()
protected override void RegisterTypes(IContainerRegistry containerRegistry)
{
    // 通用服务
    containerRegistry.RegisterSingleton<ILogService, LogService>();

    // Kvaser / TOSUN 硬件服务注册为 Singleton
    containerRegistry.RegisterSingleton<TosunCanService>();
    containerRegistry.RegisterSingleton<KvaserCanService>();

    // CAN 工厂注册（通过 IServiceProvider 委托创建）
    containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
    {
        var factory = new CanServiceFactory(sp);
        factory.Register<TosunCanService>(CanHardwareType.TOSUN);
        factory.Register<KvaserCanService>(CanHardwareType.KVASER);
        return factory;
    });
    containerRegistry.RegisterSingleton<ICanServiceFactory>(sp => sp.Resolve<CanServiceFactory>());

    // CAN 管理器注册
    containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>();

    // ViewModels
    containerRegistry.Register<SidebarViewModel>();
    containerRegistry.Register<MainWindowViewModel>();

    // Views for navigation
    containerRegistry.RegisterForNavigation<RealTimeDataView, RealTimeDataViewModel>();
    containerRegistry.RegisterForNavigation<HistoryReplayView, HistoryReplayViewModel>();
    containerRegistry.RegisterForNavigation<CanToolView, CanToolViewModel>();
    containerRegistry.RegisterForNavigation<LinToolView, LinToolViewModel>();
    containerRegistry.RegisterForNavigation<SettingsView, SettingsViewModel>();
}
```

### 5.2 依赖注入链路

```
┌─────────────────────────────────────────────────────────────────────────┐
│ Prism Container (Unity)                                                  │
│                                                                          │
│ RegisterSingleton<ILogService, LogService>()                             │
│ RegisterSingleton<TosunCanService>()                                     │
│ RegisterSingleton<KvaserCanService>()                                    │
│ RegisterSingleton<CanServiceFactory>(...)                                │
│ RegisterSingleton<ICanServiceFactory>(sp => sp.Resolve<CanServiceFactory>())│
│ RegisterSingleton<ICanServiceManager, CanServiceManager>()               │
│                                                                          │
│ 注入链：                                                                  │
│                                                                          │
│ CanServiceManager (→ ICanServiceManager)                                 │
│   ├── 构造函数注入 CanServiceFactory (→ ICanServiceFactory)               │
│   │     └── 构造函数注入 IContainerProvider (来自 Prism)                   │
│   │     └── Register<TosunCanService>(TOSUN)                             │
│   │         └── container.Resolve(typeof(TosunCanService))               │
│   │             └── 构造函数注入 ILogService (自动)                        │
│   │     └── Register<KvaserCanService>(KVASER)                           │
│   │         └── container.Resolve(typeof(KvaserCanService))              │
│   │             └── 构造函数注入 ILogService (自动)                        │
│   └── 构造函数注入 ILogService? (可选)                                    │
│                                                                          │
│ CanToolViewModel                                                         │
│   ├── 构造函数注入 ILogService                                            │
│   └── 构造函数注入 ICanServiceManager                                     │
│                                                                          │
│ LinToolViewModel                                                         │
│   ├── 构造函数注入 ILogService                                            │
│   └── 构造函数注入 ICanServiceManager                                     │
│                                                                          │
│ MainWindowViewModel                                                      │
│   ├── 构造函数注入 ILogService                                            │
│   └── 构造函数注入 ICanServiceManager                                     │
└─────────────────────────────────────────────────────────────────────────┘
```

### 5.3 DI 关系检查结果

| 检查项 | 状态 | 说明 |
|--------|------|------|
| 接口注册完整性 | ✅ | `ICanService` → `KvaserCanService`/`TosunCanService`（通过 Factory） |
| 接口注册完整性 | ✅ | `ICanServiceFactory` → `CanServiceFactory` |
| 接口注册完整性 | ✅ | `ICanServiceManager` → `CanServiceManager` |
| 接口注册完整性 | ✅ | `ILogService` → `LogService` |
| 构造函数依赖可解析 | ✅ | `CanServiceManager(CanServiceFactory, ILogService?)` — 两个参数均可解析 |
| 构造函数依赖可解析 | ✅ | `CanToolViewModel(ILogService, ICanServiceManager)` — 两个参数均可解析 |
| 构造函数依赖可解析 | ✅ | `KvaserCanService(ILogService?)` — 通过 `RegisterSingleton<KvaserCanService>()` 自动解析 |
| 构造函数依赖可解析 | ✅ | `TosunCanService(ILogService?)` — 通过 `RegisterSingleton<TosunCanService>()` 自动解析 |
| 循环依赖 | ✅ | 无循环依赖 |
| 生命周期匹配 | ✅ | 所有 CAN 组件均为 Singleton，生命周期一致 |
| 组合根注册 | ✅ | 硬件映射在 `App.xaml.cs` 的 `RegisterTypes` 中完成，符合组合根原则 |
| 依赖倒置 | ✅ | ViewModel 依赖 `ICanServiceManager` 接口，不依赖具体类 |
| 依赖倒置 | ✅ | `CanServiceManager` 通过 `ICanServiceFactory` 获取硬件服务 |
| 依赖倒置 | ✅ | `CanServiceFactory` 通过 `IContainerProvider` 解析，不直接 `new` 硬件服务 |

### 5.4 潜在改进点

| 问题 | 建议 | 优先级 |
|------|------|--------|
| `ICanServiceManager` 接口暴露 TOSUN 特有方法 `OpenTosunGuiAsync` | 移到扩展方法或 `ITosunServiceManager` 子接口，保持接口抽象一致性 | 低 |
| Kvaser `DisconnectHardwareAsync` 空 catch 无日志 | 补充 `_log?.Debug()` 记录断开失败原因，便于排查硬件问题 | 低 |

---

## 六、编码规范与最佳实践

### 6.1 符合项

| 规范 | 状态 | 说明 |
|------|------|------|
| 不可变数据模型 | ✅ | `CanMessage`、`CanChannelConfig`、`ChannelStatusInfo` 均为不可变 |
| 防御性拷贝 | ✅ | `CanMessage.Data` 构造时 `Clone()`，提供 `GetDataCopy()` |
| Dispose 模式 | ✅ | 所有 IDisposable 实现正确：`Interlocked` 防重入，`ThrowIfDisposed` 前置检查 |
| CancellationToken 传递 | ✅ | 所有异步方法均支持 `CancellationToken` |
| 异常封装 | ✅ | 底层异常通过 `CanServiceException` 封装并保留 `ErrorCode` |
| 命名规范 | ✅ | 接口 `I` 前缀，抽象类 `Base` 后缀，私有字段 `_` 前缀 |
| XML 文档注释 | ✅ | 所有公共接口和方法均有完整的 `<summary>` 注释 |

### 6.2 改进建议

| 建议 | 位置 | 优先级 |
|------|------|--------|
| `ICanServiceManager` 接口移除 TOSUN 特有方法 | ICanServiceManager.cs | 低 |
| Kvaser 断开通道时空 `catch { }` 补充 Debug 日志 | KvaserCanService.cs:189,212 | 低 |

---

## 七、总结

### 整体评价

当前 CAN 通信驱动架构设计**优秀**，具有以下核心优势：

1. **分层架构清晰** — Manager / Factory / Hardware / Strategy / Observer 五层分工明确，职责单一
2. **设计模式运用得当** — 策略、模板方法、工厂、观察者、门面、原型 6 种模式，代码复用度高
3. **线程安全完备** — 全链路使用 `SemaphoreSlim`、`ConcurrentDictionary`、`ReaderWriterLockSlim`、`Channel`、`Interlocked`、`Volatile` 等同步原语
4. **资源管理严谨** — 所有 `IDisposable` 资源均正确释放，引用计数管理原生库，带超时的 Dispose 等待
5. **依赖注入规范** — 接口化注册，组合根配置，构造函数注入，无循环依赖
6. **可扩展性强** — 新增硬件仅需继承 `HardwareServiceBase` 实现 6 个抽象方法，调用 `factory.Register<XxxService>(type)` 一行
7. **运行时灵活性** — 支持不重启应用切换硬件类型，`SwitchHardwareAsync` 安全清理旧资源
8. **异常处理健壮** — 分层异常封装，单个观察者异常隔离，库不可用时优雅降级
9. **发送可靠性** — `Channel<SendEntry>` 有界队列 + `SemaphoreSlim` 流控，防止高频发送丢帧
10. **防御性编程** — 不可变数据模型、防御性拷贝、`ThrowIfDisposed` 前置检查、TOCTOU 防护

### 风险汇总

| 风险等级 | 数量 | 说明 |
|---------|------|------|
| 高风险 | 0 | 无 |
| 中风险 | 0 | 无 |
| 低风险 | 2 | 见 2.3 节（Kvaser 空 catch、接口抽象一致性） |

---

## 八、二轮深度分析（2026-06-24 复审）

> 本节为对前述分析的补充，聚焦于运行期实际行为、DI 配置细节、并发语义与死代码层面。

### 8.1 DI 注册层面的问题

#### 8.1.1 [中] `CanServiceManager` 构造函数依赖具体类 `CanServiceFactory`

**现象**：`CanServiceManager` 的构造函数签名为 `CanServiceManager(CanServiceFactory factory, ILogService? log = null)`，依赖的是**具体类**而非 `ICanServiceFactory` 接口。

**影响**：
- 违反依赖倒置原则，Manager 与 Factory 实现耦合
- 单元测试时无法用 Mock 工厂替换（虽然 Factory 行为简单，但破坏可测试性）
- App.xaml.cs 同时注册了 `CanServiceFactory`（具体类）和 `ICanServiceFactory`（接口），存在双重注册

**建议**：将构造函数改为依赖 `ICanServiceFactory`，删除具体类的单独注册。

```csharp
// 修改前
public CanServiceManager(CanServiceFactory factory, ILogService? log = null)

// 修改后
public CanServiceManager(ICanServiceFactory factory, ILogService? log = null)
```

App.xaml.cs 中删除 `RegisterSingleton<CanServiceFactory>(...)` 这一行，只保留接口注册。

#### 8.1.2 [低] `CanServiceFactory` 持有 `IContainerProvider` 是"服务定位器反模式"

**现象**：`CanServiceFactory` 构造时注入 `IContainerProvider`，在 `Register` 时将 `container.Resolve(type)` 封装为 `Func<ICanService>` 存入字典，`GetOrCreate` 时调用该委托创建硬件服务。

**影响**：这是典型的服务定位器（Service Locator）反模式，依赖关系被隐藏在工厂内部，编译期无法验证。

**评估**：对于"运行时根据枚举动态选择实现类型"的场景，服务定位器是合理的折中。当前实现已通过 `Register<TServiceImpl>` 在组合根显式注册类型映射，可接受。

**可选优化方案 C**（收益有限，当前不采纳）：
让 Factory 完全不持有 `IContainerProvider`，`Register` 只接受 `Func<ICanService>`，由 `App.xaml.cs` 显式解析：
```csharp
factory.Register(CanHardwareType.TOSUN, () => sp.Resolve<TosunCanService>());
factory.Register(CanHardwareType.KVASER, () => sp.Resolve<KvaserCanService>());
```
此方案仅把依赖从 Factory 移到组合根，增加 `App.xaml.cs` 的复杂度，收益有限。**保留现状**。

### 8.2 并发语义层面的问题

#### 8.2.1 [中] 发送队列 `DropOldest` 策略无告警

**现象**：`CanServiceManager._sendChannel` 配置为 `BoundedChannelFullMode.DropOldest`，当队列满 1000 时静默丢弃最旧的报文。

**影响**：
- 诊断场景下丢帧会导致 UDS 超时且无日志可查
- `SendAsync` 返回 false，但调用方（ViewModel）未检查返回值

**建议**：
1. 在 `SendAsync` 返回 false 时输出 Warn 日志，包含被拒绝的报文 CAN ID
2. 暴露 `PendingSendCount` 已经做了，建议 ViewModel 绑定并在 UI 显示积压告警
3. 考虑改为 `BoundedChannelFullMode.Wait` + 配合 CancellationToken，避免静默丢帧

#### 8.2.2 [低] `RunSendLoopAsync` 中 `_ = ProcessSendEntryAsync(entry)` 是 fire-and-forget

**现象**：发送消费者循环中，`ProcessSendEntryAsync` 通过 `_ =` 丢弃 Task 引用，依赖内部 try/catch 设置 Tcs。

**影响**：若 `ProcessSendEntryAsync` 抛出未捕获异常（如 `GetCurrentService` 抛 `ObjectDisposedException`），异常会被 TaskScheduler.UnobservedTaskException 吞掉。

**评估**：当前 `ProcessSendEntryAsync` 内部已 try/catch，风险低。建议在 catch 块补充 `entry.Tcs.TrySetException(ex)` 兜底（已实现）。

### 8.3 资源管理层面的问题

#### 8.3.1 [中] `CanServiceManager` 构造函数中 `_factory.GetOrCreate(_currentType)` 可能抛异常导致对象部分构造

**现象**：构造函数中 `_currentService = _factory.GetOrCreate(_currentType)`，若此时 Kvaser 驱动未安装，`GetOrCreate` 仍会返回实例（因为构造不抛异常），但如果将来某个硬件服务构造函数抛异常，会导致 Manager 构造失败，整个应用启动失败。

**影响**：硬件不可用不应导致应用启动失败，应降级为"该硬件不可用"。

**建议**：构造函数中包裹 try-catch，失败时记录日志并设置 `_currentService` 为 null，`IsAvailable` 返回 false。

#### 8.3.2 [低] `CanServiceManager.Dispose` 释放 `_factory`

**现象**：Manager 的 Dispose 调用 `_factory.Dispose()`，会释放所有已缓存的硬件服务。

**影响**：Factory 注册为 Singleton，Manager 也注册为 Singleton，生命周期一致，无问题。但语义上 Manager 不应释放它不拥有的 Factory（Factory 可能被其他消费者使用）。

**建议**：考虑让 Factory 由容器管理生命周期，Manager 不主动 Dispose Factory。

### 8.4 死代码与冗余

#### 8.4.1 [低] `ICanServiceFactory.GetOrCreate(string hardwareTypeName)` 未见调用

**现象**：工厂类定义了按名称获取的重载，但全项目未见调用。

**状态**：✅ 已删除（无调用方，接口未强制要求此重载）。

#### 8.4.2 [低] `CanServiceFactory.CreateNew` 未见调用

**现象**：工厂类有 `CreateNew` 方法用于创建非缓存实例，但全项目未见调用。

**状态**：✅ 已删除（无调用方，无明确扩展场景）。

### 8.5 优化建议汇总（二轮）

| 优先级 | 问题 | 位置 | 状态 | 动作 |
|--------|------|------|------|------|
| 中 | Manager 构造函数依赖具体类 Factory | CanServiceManager.cs:73 | ✅ 已修复 | 改为 `ICanServiceFactory`，App.xaml.cs 仅注册接口 |
| 中 | 发送队列 DropOldest 无告警 | CanServiceManager.cs:78 | ✅ 已修复 | 补充 Warn 日志，UDS 适配器检查返回值 |
| 中 | Manager 构造中 GetOrCreate 可能抛异常 | CanServiceManager.cs:81 | ✅ 已修复 | try-catch 降级，新增 `IsAvailable` 属性 |
| 低 | Factory 持有 IContainerProvider（服务定位器） | CanServiceFactory.cs:36 | ⏸ 保留现状 | 合理折中，方案 C 收益有限（见 8.1.2） |
| 低 | Manager Dispose 释放 Factory | CanServiceManager.cs:447 | ✅ 已修复 | Manager 不再 Dispose Factory，由 DI 容器管理生命周期 |
| 低 | `GetOrCreate(string)` / `CreateNew` 死代码 | CanServiceFactory.cs | ✅ 已删除 | 无任何调用方，直接删除 |
| 低 | Factory._disposed 非 Interlocked | CanServiceFactory.cs:30 | ✅ 已修复 | 改为 `int` + `Interlocked.Exchange` |
| — | ~~_registrations 与 lock(_lock) 双重保护~~ | ~~CanServiceFactory.cs:24,34~~ | ❌ 已撤销 | 原文档误判：lock 保护复合操作原子性，已加注释 |
| — | ~~KvaserCanService Cts Double-Dispose~~ | ~~KvaserCanService.cs:195,417~~ | ❌ 已撤销 | 原文档误判：`DisconnectAsync` 先从字典移除 rt，不会 Double-Dispose |

---

## 九、三轮复审（2026-07-02 验证）

> 本节为第三轮复审，验证二轮分析中列出的修复项是否已落地，并识别新的问题点。

### 9.1 二轮修复项验证结果

| 序号 | 问题 | 二轮状态 | 当前验证 |
|------|------|---------|---------|
| 1 | Manager 构造函数依赖具体类 Factory | ✅ 已修复 | ✅ 已确认：构造函数签名为 `CanServiceManager(ICanServiceFactory factory, ILogService? log)` |
| 2 | 发送队列 DropOldest 无告警 | ✅ 已修复 | ✅ 已确认：`SendAsync` 中 `_log?.Warn(...)` 记录队列满告警 |
| 3 | Manager 构造中 GetOrCreate 可能抛异常 | ✅ 已修复 | ✅ 已确认：try-catch 包裹，失败置 `_currentService = null`，新增 `IsAvailable` 属性 |
| 4 | Factory 持有 IContainerProvider（服务定位器） | ⏸ 保留现状 | ⏸ 保持现状：合理折中，组合根显式注册类型映射 |
| 5 | Manager Dispose 释放 Factory | ✅ 已修复 | ✅ 已确认：Dispose 中不再调用 `_factory.Dispose()`，由 DI 容器管理生命周期 |
| 6 | `GetOrCreate(string)` / `CreateNew` 死代码 | ✅ 已删除 | ✅ 已确认：`CanServiceFactory` 中无此方法 |
| 7 | Factory._disposed 非 Interlocked | ✅ 已修复 | ✅ 已确认：`int _disposed` + `Interlocked.Exchange` + `Volatile.Read` |

**结论**：二轮列出的 7 个可执行修复项中，6 个已修复并验证，1 个保留现状。修复率 100%（保留项为设计决策，非缺陷）。

### 9.2 新发现的问题点

| 优先级 | 问题 | 位置 | 说明 |
|--------|------|------|------|
| 低 | `ICanServiceManager` 接口暴露 TOSUN 特有方法 | ICanServiceManager.cs:42 | `OpenTosunGuiAsync` 是 TOSUN 硬件特有功能，放在通用 Manager 接口破坏抽象一致性。建议移到扩展方法或 `ITosunServiceManager` 子接口 |
| 低 | Kvaser 断开通道时空 catch 无日志 | KvaserCanService.cs:189,212 | `DisconnectHardwareAsync` 中 `canBusOff` 和 `canClose` 的空 catch 丢失错误信息，建议至少 `_log?.Debug()` 记录 |

### 9.3 代码质量整体评价

经过三轮迭代，CAN 通信驱动模块已达到**生产级质量**：

- **架构设计**：分层清晰，6 种设计模式运用得当
- **线程安全**：全链路同步原语正确使用，无竞态条件
- **资源管理**：所有 IDisposable 资源正确释放，原生库引用计数管理
- **异常处理**：分层封装，优雅降级，观察者异常隔离
- **DI 规范**：完全符合依赖倒置原则，组合根注册，构造函数注入

---

## 十、四轮复审（2026-07-23 验证）

> 本节为第四轮复审，验证前三轮修复项的落地情况，并分析 TOSUN 驱动特定问题（H1/H2/H3/GUI状态管理/64通道/程序崩溃）的修复效果及新风险点。

### 10.1 已修复问题验证

| 序号 | 问题 | 修复前现象 | 修复后效果 | 状态 | 关键代码 |
|------|------|-----------|-----------|------|----------|
| H1 | `tsapp_connect()` 全局操作重复调用 | 每次连接通道都执行全局连接，导致已连接通道被重新连接，引发通信中断和丢帧 | 添加 `_isGloballyConnected` 标记，仅首次连接时调用 `tsapp_connect()` | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L1007-L1037) |
| H2 | 连接失败映射回滚缺失 | `tsapp_set_mapping_verbose` 成功后 `tsapp_connect` 失败，映射设置残留，影响后续连接 | 连接失败时调用 `tsapp_set_mapping_verbose` 将映射设为无效状态（空设备名） | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L1013-L1021) |
| H3 | `_realMappingLoaded` 非 volatile | 普通 bool 字段跨线程可见性问题，导致 UI 线程读取到过期状态 | 改为 `volatile bool`，保证跨线程可见性 | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L71) |
| GUI1 | GUI 窗口关闭后无法重新打开 | `_isGuiWindowOpen` 简单 0/1 状态无法反映真实窗口状态，关闭后状态未更新 | 改用进程检查 `IsTsMasterProcessRunning` 判断窗口是否已打开 | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L77-L89) |
| GUI2 | 快速点击重复打开 GUI | 快速点击按钮导致多个 GUI 窗口打开 | ViewModel 中添加 1 秒消抖逻辑 | ✅ 已修复 | [CanToolViewModel.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L1147-L1153) |
| GUI3 | OpenTMasterCommand 执行刷新操作 | 点击"打开 GUI"按钮会同时执行刷新映射操作 | 分离按钮职责：打开 GUI 按钮只打开 GUI，刷新按钮只刷新映射 | ✅ 已修复 | [CanToolViewModel.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L1137) |
| CRASH | CanServiceException 导致程序崩溃 | `tsapp_connect` 返回 code=81 时抛出 `CanServiceException` 未被捕获 | 在 `CanServiceManager.ConnectChannelAsync` 中捕获异常，返回 `false` | ✅ 已修复 | [CanServiceManager.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Manager/CanServiceManager.cs#L177-L186) |
| MAPPING | 缓存映射不可用导致连接失败 | 用户未刷新映射直接连接，使用缓存的空映射导致 code=81 失败 | 连接前检查 `IsTosunMappingLoaded()`，未加载则提示用户先刷新 | ✅ 已修复 | [CanToolViewModel.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L617) |
| CH64 | 64个默认通道显示 | 连接后 TSMaster 自动为未分配通道创建 `default` 映射，过滤逻辑未排除 | 在映射过滤条件中增加 `devName == "default"` 判断 | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L692) |
| CHCNT | `CachedChannelCount` 导致通道声明过多 | 连接时声明 `max(目标通道+1, CachedChannelCount)` 个逻辑通道，但只设置了当前通道的映射，其他通道无映射导致 `tsapp_connect` 返回 code=81 | 连接时只声明 `config.ChannelNumber + 1` 个逻辑通道 | ✅ 已修复 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L884) |

### 10.2 新发现的风险点

| 优先级 | 风险 | 位置 | 说明 |
|--------|------|------|------|
| 低 | `ICanServiceManager` 接口暴露 TOSUN 特有方法 | [ICanServiceManager.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Abstractions/ICanServiceManager.cs#L62) | `OpenTosunGuiAsync` 和 `IsTosunMappingLoaded` 是 TOSUN 硬件特有功能，放在通用 Manager 接口破坏抽象一致性。建议移到扩展方法或 `ITosunServiceManager` 子接口 |
| 低 | Kvaser 断开通道时空 catch 无日志 | [KvaserCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/KvaserCanService.cs#L189) | `DisconnectHardwareAsync` 中 `canBusOff` 和 `canClose` 的空 catch 丢失错误信息，建议至少 `_log?.Debug()` 记录 | ✅ 已修复 |
| 低 | `IsTsMasterProcessRunning` 检查时机 | [TosunCanService.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Can/Hardware/TosunCanService.cs#L77) | 每次调用 `OpenChannelMappingAsync` 都会遍历进程列表，在进程较多时可能影响性能。建议缓存进程检查结果，或使用更轻量的机制 |

### 10.3 修复收益总结

#### H1 修复收益
- **通信稳定性提升**：多通道连接时不再重复调用 `tsapp_connect()`，避免已连接通道被重新连接导致的通信中断和丢帧
- **连接速度提升**：后续通道连接跳过全局连接步骤，减少连接耗时

#### H2 修复收益
- **连接可靠性提升**：连接失败后自动清理残留的错误映射，避免影响后续连接尝试
- **错误恢复能力**：即使一次连接失败，系统也能恢复到干净状态，下次连接不受影响

#### H3 修复收益
- **线程安全保证**：`_realMappingLoaded` 使用 `volatile` 关键字，确保 UI 线程能读取到最新的映射加载状态
- **状态一致性**：避免因 CPU 缓存导致的状态不一致问题

#### GUI 修复收益
- **用户体验改善**：GUI 窗口状态管理更加准确，关闭后可以重新打开，快速点击不会重复打开
- **职责分离**：打开 GUI 和刷新映射功能分离，用户操作更加清晰

#### 崩溃修复收益
- **程序稳定性提升**：`CanServiceException` 不再导致程序崩溃，转为返回 `false`，由上层处理
- **容错能力增强**：即使底层驱动出现异常，程序也能优雅处理，不会直接崩溃

#### 映射检查修复收益
- **用户引导优化**：在连接前检查映射状态，未加载时提示用户先刷新，避免无意义的连接失败
- **错误预防**：从源头避免因映射未加载导致的 code=81 错误

#### 64通道修复收益
- **界面清晰度提升**：通道列表只显示真实映射的通道，不再显示 64 个默认通道
- **用户体验改善**：用户可以清楚看到实际可用的通道数量

### 10.4 代码质量整体评价

经过四轮迭代，CAN 通信驱动模块已达到**生产级质量**：

- **架构设计**：分层清晰，6 种设计模式运用得当
- **线程安全**：全链路同步原语正确使用，无竞态条件
- **资源管理**：所有 IDisposable 资源正确释放，原生库引用计数管理
- **异常处理**：分层封装，优雅降级，观察者异常隔离，已解决程序崩溃问题
- **DI 规范**：完全符合依赖倒置原则，组合根注册，构造函数注入
- **TOSUN 驱动**：H1/H2/H3 三大问题已修复，GUI 状态管理完善，通道映射过滤正确
- **鲁棒性**：连接前校验映射状态，避免无效连接尝试；异常捕获完善，不会导致程序崩溃

---

## 十一、依赖注入使用指南

### 11.1 CAN 通信驱动服务的 DI 注册链路

在 Prism (Unity) 容器中，CAN 驱动服务的注册位于 [App.xaml.cs](file:///d:/ATECH/ToolKitHMI/ToolKitHMI/App.xaml.cs#L35-L56) 的 `RegisterTypes` 方法中：

```
组合根（App.xaml.cs）
├── RegisterSingleton<ILogService, LogService>()
│
├── RegisterSingleton<TosunCanService>()        ← 具体硬件类，用于工厂解析
├── RegisterSingleton<KvaserCanService>()       ← 具体硬件类，用于工厂解析
│
├── RegisterSingleton<ICanServiceFactory>(      ← 工厂接口
│   sp =>
│   {
│       var factory = new CanServiceFactory(sp);
│       factory.Register<TosunCanService>(TOSUN);
│       factory.Register<KvaserCanService>(KVASER);
│       return factory;
│   })
│
└── RegisterSingleton<ICanServiceManager,       ← 管理器接口（消费方使用）
        CanServiceManager>()
```

**注册原则**：
1. **接口隔离**：消费方只依赖 `ICanServiceManager`，不依赖具体实现
2. **组合根注册**：所有硬件类型映射在 `App.xaml.cs` 统一配置
3. **工厂创建硬件**：`CanServiceFactory` 通过 DI 容器解析硬件服务，自动注入构造函数依赖
4. **单例生命周期**：所有 CAN 组件均为 Singleton，生命周期一致

### 11.2 使用 CAN 通信驱动服务的标准方式

#### 方式 1：构造函数注入（推荐）

在 ViewModel 或其他服务中，通过构造函数注入 `ICanServiceManager`：

```csharp
public class MyViewModel
{
    private readonly ICanServiceManager _canManager;
    private readonly ILogService _log;

    // 构造函数注入，Prism 容器自动解析
    public MyViewModel(ICanServiceManager canManager, ILogService log)
    {
        _canManager = canManager;
        _log = log;
    }

    public async Task ConnectAsync()
    {
        if (!_canManager.IsAvailable)
        {
            _log.Warn("CAN 服务不可用");
            return;
        }

        var config = new CanChannelConfig(0, CanBaudrate.Baudrate_500k);
        bool success = await _canManager.ConnectChannelAsync(config);
    }
}
```

#### 方式 2：注册观察者接收报文

使用 `ObserverExtensions.CreateMessageObserver` 创建匿名观察者：

```csharp
public class MyViewModel
{
    private ICanMessageObserver? _canObserver;

    public void StartListening()
    {
        _canObserver = ObserverExtensions.CreateMessageObserver(
            id: "MyViewModel_Observer",
            onMessageReceived: (sender, msg) =>
            {
                // 处理接收到的 CAN 报文
                Console.WriteLine($"收到报文: ID=0x{msg.Id:X}, DLC={msg.DataLength}");
            },
            onChannelStatusChanged: (sender, status) =>
            {
                // 处理通道状态变化
                Console.WriteLine($"通道 {status.Channel} 状态: {status.State}");
            }
        );

        _canManager.AttachObserver(_canObserver);
    }

    public void StopListening()
    {
        if (_canObserver != null)
        {
            _canManager.DetachObserver(_canObserver);
            _canObserver = null;
        }
    }
}
```

#### 方式 3：发送 CAN 报文

直接调用 `SendAsync`，内部自动队列缓冲和流控：

```csharp
public async Task SendMessageAsync(uint id, byte[] data)
{
    var message = new CanMessage(id, data, isCanFd: false);
    bool success = await _canManager.SendAsync(message);
    if (!success)
    {
        _log.Warn($"报文发送失败: ID=0x{id:X}");
    }
}
```

### 11.3 依赖注入关系图

```
┌─────────────────────────────────────────────────────────────────┐
│                        Prism Container                           │
│                                                                 │
│  ILogService ──────→ LogService                                 │
│  (Singleton)         (Singleton)                                 │
│                                                                 │
│  ICanServiceFactory ─→ CanServiceFactory ──→ IContainerProvider │
│  (Singleton)            (Singleton)            (Prism 内置)     │
│                               │                                  │
│                               ├──→ TosunCanService              │
│                               │     (Singleton, 按需解析)       │
│                               │     └── ILogService (注入)      │
│                               │                                  │
│                               └──→ KvaserCanService             │
│                                     (Singleton, 按需解析)       │
│                                     └── ILogService (注入)      │
│                                                                 │
│  ICanServiceManager ──→ CanServiceManager                       │
│  (Singleton)            (Singleton)                             │
│                         ├── ICanServiceFactory (注入)            │
│                         └── ILogService? (注入)                 │
│                                                                 │
└───────────────────────────────┬─────────────────────────────────┘
                                │ 构造函数注入
                    ┌───────────┴───────────┐
                    ▼                       ▼
            CanToolViewModel        LinToolViewModel
            MainWindowViewModel     RealTimeDataViewModel
```

### 11.4 扩展新硬件的 DI 集成步骤

新增一款 CAN 硬件（如 Vector CANoe），只需 3 步：

1. **实现硬件服务类**：
   ```csharp
   public sealed class VectorCanService : HardwareServiceBase
   {
       public VectorCanService(ILogService? log) : base(log) { }
       // 实现 6 个 abstract 方法
   }
   ```

2. **在组合根注册**（App.xaml.cs）：
   ```csharp
   containerRegistry.RegisterSingleton<VectorCanService>();
   // 在工厂初始化中注册
   factory.Register<VectorCanService>(CanHardwareType.VECTOR);
   ```

3. **在枚举中添加类型**（CanHardwareType.cs）：
   ```csharp
   public enum CanHardwareType { KVASER, TOSUN, VECTOR }
   ```

**无需修改任何现有消费方代码**，完全符合开闭原则。

### 11.5 DI 最佳实践

| 实践 | 说明 |
|------|------|
| ✅ 依赖接口而非具体类 | 消费方只引用 `ICanServiceManager` 接口 |
| ✅ 构造函数注入 | 显式声明依赖，便于单元测试 Mock |
| ✅ 组合根注册 | 所有类型映射集中在 `App.xaml.cs` |
| ✅ 单例生命周期 | CAN 硬件状态全局唯一，适合 Singleton |
| ✅ 工厂模式解耦 | 运行时动态切换硬件类型，不破坏 DI 结构 |
| ❌ 避免服务定位器反模式 | 不在业务代码中直接调用 `Container.Resolve()` |
| ❌ 避免属性注入 | 构造函数注入更清晰，依赖关系明确 |
