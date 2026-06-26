# CanToolView / LinToolView 视图与 ViewModel 分析报告

> 评审日期：2026-06-25
> 评审范围：`Views/CanToolView.xaml`、`Views/LinToolView.xaml`、`ViewModels/CanToolViewModel.cs`、`ViewModels/LinToolViewModel.cs`
> 技术架构：PRISM + MVVM + 依赖注入

---

## 一、CAN/UDS 驱动正确使用步骤

### 1.1 CAN 驱动使用步骤（CanToolViewModel 实践）

```text
1. 选择驱动类型  →  SelectedDriverType setter 自动触发 SwitchHardwareAsync
2. 选择通道 / 波特率（CAN + 可选 CANFD）
3. 点击 Bus On  →  ToggleBusAsync
     ├─ BuildChannelConfig 构建配置
     ├─ _canManager.SwitchHardwareAsync 切换硬件
     ├─ AttachMessageObserver 注册观察者（启动批量刷新 + 超时清理定时器）
     ├─ _canManager.ConnectChannelAsync 建立连接
     └─ StartRateCounter 启动报文速率统计
4. 发送报文  →  ToggleSendCommand（Cycle/Manual）
5. 应用筛选  →  ApplyFilterCommand（快照筛选条件到 _filteredXxx）
6. Bus Off  →  DisconnectBusAsync（DetachMessageObserver + StopRateCounter）
```

### 1.2 UDS 驱动使用步骤（LinToolViewModel 实践）

```text
1. CAN 连接由外部 CanToolView 完成，LinToolViewModel 通过 ICanMessageObserver 监听通道状态
2. 通道状态变化 → OnChannelStatusChanged → RefreshCanStatus → IsCanConnected setter
3. IsCanConnected=true → OnCanConnectionChangedAsync(true)
     └─ TryOpenUdsStackAsync：使用 UI 的 RequestCanId/ResponseCanId 调用 _udsStack.OpenAsync
4. 选择 UDS 服务（SID）→ 自动刷新子功能 / DID 预设 / 安全算法下拉
5. 点击"发送诊断" → SendUdsRequestAsync（防重入）→ SendUdsRequestCoreAsync → _udsStack.ExecuteAsync
6. 0x27 安全访问特殊路径：RequestSecurityAccessAsync 自动完成"请求种子→计算密钥→发送密钥"
7. 诊断在线：ToggleButton → CycleTesterPresentCommand → StartTesterPresentAsync/StopTesterPresentAsync
8. CAN 断开 → OnCanConnectionChangedAsync(false) → 自动 CloseAsync + StopTesterPresent
```

---

## 二、PRISM + MVVM 依赖注入正确性分析

### 2.1 已正确处理的依赖注入

| 项 | 状态 | 说明 |
|---|---|---|
| `ILogService` | ✅ 正确 | 单例注入，两个 ViewModel 均强制非空 |
| `ICanServiceManager` | ✅ 正确 | 单例注入，强制非空 |
| `IUdsProtocolStack` | ⚠️ 部分正确 | 已注册为 Singleton，但 LinToolViewModel 构造函数声明为可选参数 `IUdsProtocolStack? udsStack = null` |
| `IUdsConfigService` | ⚠️ 部分正确 | 已注册，但构造函数声明为可选参数并带 `?? new UdsConfigService(...)` 兜底 |

### 2.2 [中] LinToolViewModel 构造函数可选参数兜底冗余

**现象**（[LinToolViewModel.cs:36-41](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L36-L41)）：
```csharp
public LinToolViewModel(ILogService log, ICanServiceManager canManager,
    IUdsProtocolStack? udsStack = null, IUdsConfigService? configService = null)
{
    ...
    _configService = configService ?? new UdsConfigService(System.IO.Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "Configs", "UdsServiceConfig.json"));
}
```

**问题**：
- App.xaml.cs 已注册 `IUdsProtocolStack` 和 `IUdsConfigService`，DI 容器会自动注入，`?? new ...` 兜底分支永远不会执行
- 可选参数 + 兜底 new 掩盖了 DI 配置错误，如果将来忘记注册，运行时会静默使用默认实例而非报错
- 违反"显式依赖原则"

**建议**：
```csharp
public LinToolViewModel(ILogService log, ICanServiceManager canManager,
    IUdsProtocolStack udsStack, IUdsConfigService configService)
{
    _log = log ?? throw new ArgumentNullException(nameof(log));
    _canManager = canManager ?? throw new ArgumentNullException(nameof(canManager));
    _udsStack = udsStack ?? throw new ArgumentNullException(nameof(udsStack));
    _configService = configService ?? throw new ArgumentNullException(nameof(configService));
    ...
}
```

### 2.3 [中] IUdsProtocolStack 注册为 Singleton 但持有可变状态

**现象**：`IUdsProtocolStack` 在 App.xaml.cs 注册为 Singleton，但 `UdsProtocolStack` 内部持有 `_isOpen`、`_txId`、`_rxId`、`_channel`、TesterPresent 后台任务等可变状态。

**问题**：
- 当用户在 LinToolView 打开协议栈后切换到其他页面再返回，由于 `IsNavigationTarget` 返回 true，ViewModel 实例被复用，但协议栈状态保持
- 如果用户切换 CAN 通道，协议栈的 `_channel`/`_txId`/`_rxId` 不会自动同步
- 多 ViewModel 共享同一协议栈实例时存在状态串扰风险（当前架构下仅 LinToolViewModel 使用，但扩展性受限）

**建议**：将 `IUdsProtocolStack` 生命周期改为 Transient，或在 LinToolViewModel 的 `OnNavigatedFrom` 中显式 `CloseAsync`。

### 2.4 [低] CanToolViewModel 未注入 IUdsProtocolStack

**现象**：`CanToolViewModel` 仅注入 `ILogService` 和 `ICanServiceManager`，不依赖 UDS 协议栈。

**结论**：合理。CAN 工具页只负责原始 CAN 报文收发，不涉及 UDS 诊断。

---

## 三、视图与 ViewModel 逻辑问题

### 3.1 [高] LinToolViewModel 修改 CAN ID 后协议栈不会重新打开

**现象**（[LinToolViewModel.cs:521-532](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L521-L532)）：
```csharp
public string RequestCanId
{
    get => _requestCanId;
    set => SetProperty(ref _requestId, value);  // 仅更新字段，无联动
}
public string ResponseCanId
{
    get => _responseCanId;
    set => SetProperty(ref _responseCanId, value);  // 仅更新字段，无联动
}
```

**问题**：协议栈在 CAN 连接时已通过 `TryOpenUdsStackAsync` 使用当时的 `RequestCanId`/`ResponseCanId` 调用 `OpenAsync`。用户修改这两个 ID 后，协议栈仍使用旧 ID 收发，用户感知"修改未生效"。

**建议**：在 setter 中检测协议栈已打开时提示用户"需重新连接 CAN 才能生效"，或自动 CloseAsync → 重新 OpenAsync。

### 3.2 [中] SendUdsCommand 的 CanExecute 未校验 CAN 连接状态

**现象**（[LinToolViewModel.cs:78](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L78)）：
```csharp
SendUdsCommand = new DelegateCommand(async () => await SendUdsRequestAsync(), () => !IsSending);
```

**问题**：CanExecute 仅检查 `!IsSending`，未检查 `IsCanConnected` 和 `_udsStack.IsOpen`。用户在 CAN 未连接时点击按钮，会在 `SendUdsRequestCoreAsync` 内部才发现并返回错误日志。

**建议**：
```csharp
SendUdsCommand = new DelegateCommand(
    async () => await SendUdsRequestAsync(),
    () => !IsSending && IsCanConnected)
    .ObservesProperty(() => IsSending)
    .ObservesProperty(() => IsCanConnected);
```

### 3.3 [中] OnCanConnectionChangedAsync 采用 fire-and-forget

**现象**（[LinToolViewModel.cs:159](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L159)）：
```csharp
set
{
    if (SetProperty(ref _isCanConnected, value))
    {
        _ = OnCanConnectionChangedAsync(value);  // fire-and-forget
    }
}
```

**问题**：异常被吞掉（虽然方法内部有 try/catch，但仍是不佳实践），且无法保证执行顺序。

**建议**：使用 `SafeFireAndForget` 扩展方法或在属性 setter 中同步调度到后台线程并记录异常。

### 3.4 [低] OnNavigatedTo 每次导航都重新加载配置

**现象**（[LinToolViewModel.cs:1143-1147](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L1143-L1147)）：
```csharp
public void OnNavigatedTo(NavigationContext navigationContext)
{
    _log.Info($"[{nameof(LinToolViewModel)}] 页面激活");
    LoadConfiguration();  // 每次导航都加载
}
```

**问题**：用户在页面上修改 DID 预设但未保存时，切换页面再返回会从磁盘重新加载，可能覆盖内存中的修改（需确认 `UdsConfigService` 是否缓存）。

**建议**：仅在首次导航或显式点击"加载配置"时加载，或加脏标记保护。

### 3.5 [低] CanToolView.xaml 清空按钮缺失

**现象**：`CanToolViewModel.ClearMessagesCommand` 已定义（[CanToolViewModel.cs:109](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L109)），但 `CanToolView.xaml` 中只有注释"右侧：统计信息 + 清空按钮"，实际未放置清空按钮。

**建议**：补全清空按钮的 XAML 绑定，或删除未使用的 `ClearMessagesCommand`。

### 3.6 [低] CanToolView.xaml DataGrid 表头颜色已修复

**已修复**：本次评审重新应用了 `DataGrid.ColumnHeaderStyle` 局部覆盖，将表头背景色设为 `#263238`，覆盖全局 `MaterialDataGridColumnHeaderStyle` 的默认浅色背景。

---

## 四、死代码清单

### 4.1 LinToolViewModel 死代码

| 项 | 位置 | 说明 |
|---|---|---|
| `CommitCustomDidCommand` | [LinToolViewModel.cs:85, 614](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L85) | 命令定义并绑定 `CommitCustomDid()`，但 XAML 中无任何 `CommitCustomDidCommand` 绑定 |
| `CommitCustomDid()` 方法 | [LinToolViewModel.cs:426](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L426) | 仅被死命令调用 |
| `InitializeCollections()` | [LinToolViewModel.cs:88](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L88) | 空方法体 `private void InitializeCollections() { }` |
| `IsService22` 属性 | [LinToolViewModel.cs:283](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L283) | XAML 未绑定 |
| `IsService23` 属性 | [LinToolViewModel.cs:518](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L518) | XAML 未绑定 |
| `IsServiceNeedsDid` 属性 | [LinToolViewModel.cs:286](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L286) | XAML 未绑定 |
| `IsServiceNeedsDataPayload` 属性 | [LinToolViewModel.cs:295](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L295) | XAML 未绑定 |
| `using ToolKitHMI.Services.Can.Manager;` | [LinToolViewModel.cs:15](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/LinToolViewModel.cs#L15) | 未直接引用 `CanServiceManager` 具体类 |

### 4.2 CanToolViewModel 死代码

| 项 | 位置 | 说明 |
|---|---|---|
| `ClearMessagesCommand` | [CanToolViewModel.cs:109, 420](file:///d:/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L109) | XAML 中无 `ClearMessagesCommand` 绑定（清空按钮未放置） |

---

## 五、优化方向汇总

### 5.1 高优先级

1. **修复 CAN ID 修改未生效问题**：在 `RequestCanId`/`ResponseCanId` setter 中检测协议栈状态，提示或自动重新打开协议栈
2. **完善 SendUdsCommand.CanExecute**：加入 `IsCanConnected` 校验，避免用户在未连接时无效点击

### 5.2 中优先级

3. **修正 LinToolViewModel 构造函数签名**：移除可选参数和 `?? new` 兜底，改为强制依赖
4. **调整 IUdsProtocolStack 生命周期**：从 Singleton 改为 Transient，或在导航离开时显式关闭
5. **替换 fire-and-forget**：为 `OnCanConnectionChangedAsync` 和 `SwitchHardwareAsync` 提供 异常日志兜底

### 5.3 低优先级

6. **清理死代码**：删除 `CommitCustomDidCommand`、`InitializeCollections`、未绑定的 `IsService*` 属性、未使用的 using
7. **补全或移除 CanToolView 清空按钮**：补全 XAML 绑定或删除 `ClearMessagesCommand`
8. **优化 OnNavigatedTo 配置加载**：加脏标记保护，避免覆盖未保存的修改

---

## 六、总结

### 6.1 优点

- **观察者模式解耦**：`ICanMessageObserver` 实现 CAN 报文与通道状态的双通道通知，ViewModel 不直接持有底层驱动
- **批量刷新机制**：`ConcurrentQueue` + `DispatcherTimer` + `Interlocked` 实现高效无锁入队 + UI 批量更新，避免高频报文卡 UI
- **状态联动设计**：CAN 连接状态自动联动 UDS 协议栈打开/关闭，减少用户手动操作
- **防重入保护**：`IsSending` 状态位 + `DelegateCommand.CanExecute` 防止并发请求
- **资源清理完备**：`Destroy` 方法依次停止周期发送、关闭总线、注销观察者、清空报文

### 6.2 主要风险

- **DI 配置与生命周期**：Singleton 协议栈持有可变状态，扩展性受限
- **状态同步**：CAN ID 修改未联动协议栈，存在"修改未生效"的交互陷阱
- **fire-and-forget**：异步属性 setter 异常被吞，难以排查
- **死代码累积**：未绑定的命令和属性增加维护成本

建议按优先级依次修复，重点关注高优先级的交互缺陷和 DI 生命周期问题。
