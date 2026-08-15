# UdsToolViewModel 全功能分析报告

> **更新日期**: 2026-08-14
> **分析对象**: [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs)（≈2200 行）
> **配套文件**: [UdsServiceDescriptor.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsServiceDescriptor.cs), [UdsConfigService.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs), [UdsToolView.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml), [UdsEnums.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsEnums.cs), [ProgressBarStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/ProgressBarStyles.xaml)
> **分析范围**: 代码质量、Combobox 联动逻辑、诊断配置加载策略、参数传递全链路分析、批量执行功能、异步化改造、进度条 UI 演进

> **版本历史**:
> - v1.0 (2026-07-05): 初始分析 — 29 个代码质量问题 + ComboBox 联动 + 配置加载策略
> - v1.1 (2026-08-12): 新增参数歧义全链路分析（15 项，已修复 10 项）+ 批量执行 DID 功能（已实现）
> - v1.2 (2026-08-13): 配置加载/保存异步化（LoadConfig/SaveConfig → Async）+ 批量执行统计逻辑修复 + 进度条 UI 演进（三色文字叠加进度条）
> - v1.3 (2026-08-13): 命令序列（cmd 命令执行）功能 + 状态机同步修复 + 批量执行数据预览同步修复
> - v1.4 (2026-08-13): 数据预览拆分为「固定前缀（只读）+ 净载荷 payload（可编辑）」两个独立控件
> - v1.5 (2026-08-14): 取消 Phase 2 自动会话切换（Extended 服务与 0x27 安全访问均改为手动切会话）+ 会话状态机死代码清理

---

## 目 录

- [一、问题清单总览](#一问题清单总览)
- [二、Combobox 联动逻辑详解](#二combobox-联动逻辑详解)
- [三、SID 联动验证代码（自测脚本）](#三sid-联动验证代码自测脚本)
- [四、诊断配置加载逻辑分析](#四诊断配置加载逻辑分析)
- [五、配置加载优化策略](#五配置加载优化策略)
- [六、问题修复优先级建议](#六问题修复优先级建议)
- [七、参数传递全链路分析（v1.1 新增）](#七参数传递全链路分析v11-新增)
- [八、批量执行 DID 功能（v1.1 新增）](#八批量执行-did-功能v11-新增)
- [九、配置加载/保存异步化改造（v1.2 新增）](#九配置加载保存异步化改造v12-新增)
- [十、批量执行统计修复与进度条 UI 演进（v1.2 新增）](#十批量执行统计修复与进度条-ui-演进v12-新增)
- [十一、命令序列（cmd 命令执行）功能与相关修复（v1.3 新增）](#十一命令序列cmd-命令执行功能与相关修复v13-新增)
- [十二、数据预览拆分：固定前缀 + 净载荷（v1.4 新增）](#十二数据预览拆分固定前缀--净载荷v14-新增)
- [十三、Phase 2 自动会话切换取消（v1.5 新增）](#十三phase-2-自动会话切换取消v15-新增)

---

## 一、问题清单总览

按严重程度分级：**P0（阻断功能）/ P1（影响正确性）/ P2（代码异味）/ P3（优化建议）**

### 1.1 Combobox 联动相关（重点）

| # | 等级 | 问题 | 位置 |
|---|------|------|------|
| C1 | **P0** | 子功能区显示控制缺失 — View 中 `SubFunction` ComboBox 没有 `Visibility` 绑定到 `IsServiceNeedsSubFunction`，0x14/0x22/0x2E/0x23 服务被选中时仍显示空 ComboBox | [UdsToolView.xaml#L485-491](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L485-491) |
| C2 | **P0** | DID 区显示控制缺失 — View 中 `DID 标识符` ComboBox 没有 `Visibility` 绑定，0x10/0x11/0x14/0x19/0x27/0x28/0x85 等不需要 DID 的服务仍显示 DID 输入框 | [UdsToolView.xaml#L493-501](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L493-501) |
| C3 | **P0** | ViewModel 未暴露 `IsServiceNeedsSubFunction` / `IsServiceNeedsDataIdentifier` 属性 — `UdsServiceDescriptor` 已定义 `NeedsSubFunction`/`NeedsDataIdentifier`，但 ViewModel 没有把它们暴露给 View 绑定 | [UdsToolViewModel.cs#L280-284](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L280-284) |
| C4 | **P1** | 0x27 安全访问子功能选项不完整且语义错误 — 只提供 `RequestSeedLevel1/3`，缺少 Level5；且 0x27 走 `RequestSecurityAccessAsync` 全流程，子功能选择实际无效 | [UdsToolViewModel.cs#L805-809](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L805-809) |
| C5 | **P1** | 0x14 清除诊断信息缺少 groupOfDTC 输入 — `UdsEnums.cs` 已定义 `DtcGroupClearType.AllDTCs=0xFFFFFF`，但 ViewModel 未提供选项；用户只能通过 `DataPayload` 手动输入 `FF FF FF` | [UdsToolViewModel.cs#L786-811](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L786-811) |
| C6 | **P1** | 0x22 与 0x2E/0x2F/0x31 的 DID 解析逻辑不一致 — 0x22 优先用 `CustomDid`，其他服务优先用 `SelectedDidPreset`；同一 DID 输入在不同 SID 下行为不同 | [UdsToolViewModel.cs#L1012-1047](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1012-1047) |
| C7 | **P1** | 0x23 内存地址 ALFI 计算无校验 — `AddressAndLengthFormatIdentifier` 在 `MemoryAddress`/`MemorySize` 为空时返回 0x00（非法 ISO-TP 格式），无任何告警 | [UdsToolViewModel.cs#L454-462](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L454-462) |
| C8 | **P1** | 0x31 的 DID 在 UI 上标为 "DID 标识符"，实际语义是 RoutineIdentifier — 引导用户误解 | [UdsToolView.xaml#L494](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L494) |
| C9 | **P2** | 0x23 在 `SendUdsRequestCoreAsync` 中 `didBytes = ParseHexToBytes(MemoryAddress)` — 与 0x23 实际不需要 `dataIdentifier` 参数矛盾，handler 内部用 `AddressAndLengthFormatIdentifier`，赋值的 `didBytes` 实际被忽略，代码可读性差 | [UdsToolViewModel.cs#L1068-1072](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1068-1072) |
| C10 | **P2** | CustomDid ↔ SelectedDidPreset 互斥逻辑依赖 `_isDidInternalUpdate` 标志位，路径复杂、脆弱 — 任一遗漏点就会死循环或联动失效 | [UdsToolViewModel.cs#L323-388](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L323-388) |
| C11 | **P2** | `UdsRequestPreview` 双向绑定解析 prefix 提取 DataPayload — 依赖 `BuildUdsRequestPrefix()` 当前状态，用户手动编辑时可能错误覆盖 DataPayload（✅ 已修复 v1.4） | [UdsToolViewModel.cs#L557-571](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L557-571) |
| C12 | **P2** | `CommitCustomDid` 仅补齐 3 位 → 4 位，未校验长度上限 — 用户输入 5+ 位 hex 不报错，DID 解析时被截断 | [UdsToolViewModel.cs#L890-908](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L890-908) |

### 1.2 代码质量与逻辑问题

| # | 等级 | 问题 | 位置 |
|---|------|------|------|
| G1 | **P0** | `LoadConfiguration()` 直接修改私有字段 `_requestCanId`/`_responseCanId`/`_functionCanId`，**绕过 setter** — 协议栈已打开时加载配置，CAN ID 不会热更新到协议栈（`UpdateStackAddressesIfOpen` 不被调用） | [UdsToolViewModel.cs#L1140-1145](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1140-1145) |
| G2 | **P1** | `_udsStack` 字段声明为 `IUdsProtocolStack?` 但构造函数已 `?? throw` — 类型不一致，所有 `_udsStack == null` 检查（line 92/168/946/981/998/1098）都是死代码 | [UdsToolViewModel.cs#L31, L92, L168](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L31) |
| G3 | **P1** | `SendUdsCommand` 的 CanExecute 不完整 — 只检查 `!IsSending && IsCanConnected`，未检查 `_selectedService != null` 和 `_udsStack.IsOpen`，用户可能点到可用按钮但实际发送失败 | [UdsToolViewModel.cs#L77-79](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L77-79) |
| G4 | **P1** | `OnCanConnectionChangedAsync` 是 fire-and-forget（`_ = ...`） — 异常被吞掉，无法捕获；async void 等价语义 | [UdsToolViewModel.cs#L156](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L156) |
| G5 | **P1** | `Destroy()` 中 `_ = _udsStack.StopTesterPresentAsync()` 也是 fire-and-forget，未等待，可能资源未释放 | [UdsToolViewModel.cs#L1224](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1224) |
| G6 | **P1** | `Destroy()` catch 块完全吞异常 — `try { _canManager.DetachObserver(this); } catch { /* 忽略 */ }`，无日志 | [UdsToolViewModel.cs#L1219-1220](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1219-1220) |
| G7 | **P1** | `SyncServiceToConfig` 只同步当前选中服务 — 用户切换服务前未 SaveConfig，之前服务配置丢失 | [UdsToolViewModel.cs#L1163-1186](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1163-1186) |
| G8 | **P2** | `OnStackError` 中 `error.Exception!` 用 null-forgiving — `UdsStackError.Exception` 可能为 null，应做检查 | [UdsToolViewModel.cs#L114](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L114) |
| G9 | **P2** | `UpdateStackAddressesIfOpen` 中 `_log?.Error($"...")` — `_log` 不可能为 null（构造已检查），且丢失异常堆栈（应用 `Error(ex, ...)` 重载） | [UdsToolViewModel.cs#L544](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L544) |
| G10 | **P2** | `ParseHexToBytes` 解析失败静默填 0 — 无日志，调试困难 | [UdsToolViewModel.cs#L488-490](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L488-490) |
| G11 | **P2** | `DiagnosticLog` 是 `ObservableCollection<UdsLogEntry>` — `OnDiagnosticEvent` 用 `Dispatcher.Invoke` 同步添加，高频事件会阻塞 UI；应使用 `BatchObservableCollection` 批量更新 | [UdsToolViewModel.cs#L101-103, L595](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L101-103) |
| G12 | **P2** | `IsNavigationTarget` 返回 `true` 但 UDS 在 SidebarViewModel 中标记为 `IsPersistent=false` — 行为不一致；`IsPersistent` 实际未在代码中生效（无 `IRegionMemberLifetime` 实现） | [UdsToolViewModel.cs#L1203](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1203) |
| G13 | **P2** | `OnNavigatedTo` 条件加载配置 — "协议栈开启时不加载"，但 `LoadConfigCommand` 又是用户手动触发应总是加载；逻辑分支不一致 | [UdsToolViewModel.cs#L1192-1201](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1192-1201) |
| G14 | **P2** | `SecurityAlgorithmOptions` 顺序 Avatr/Supplier/General，默认 General — UI 默认选中最后一项，体验不佳 | [UdsToolViewModel.cs#L579-584](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L579-584) |
| G15 | **P2** | `SelectedDidPreset` 设为 null 时不清空 CustomDid — 注释说"设为 null 时不清"，反直觉；用户从下拉选"无"应清空所有 DID | [UdsToolViewModel.cs#L331-343](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L331-343) |
| G16 | **P3** | `PopulateDidPresets` 中 `di.DataIdentifier.Replace("0x", "")` 未处理 `"0X"` 大写 — 与 `ParseHexToUInt` 不一致 | [UdsToolViewModel.cs#L918](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L918) |
| G17 | **P3** | `CanStatusDisplay` 用 `—` (em dash) 而非 `-` (hyphen) — 可能造成编码问题 | [UdsToolViewModel.cs#L243](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L243) |
| G18 | **P3** | `SendUdsRequestCoreAsync` 中 `if (svc !=null && svc.NeedsDataIdentifier)` — `svc` 已在前文 null 检查，此处的 null 检查冗余 | [UdsToolViewModel.cs#L1009](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1009) |
| G19 | **P3** | `SubscribeToEvents` 中 `if (_udsStack == null) return` — 死代码 | [UdsToolViewModel.cs#L92](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L92) |
| G20 | **P3** | `ServiceDescriptors` 在构造函数硬编码 12 个服务 — 与 `UdsConfigService.BuildTemplateConfig` 中的 13 个服务（含 0x3E）重复且不一致 | [UdsToolViewModel.cs#L50-64](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L50-64) |

---

## 二、Combobox 联动逻辑详解

### 2.1 当前联动设计

```
                    ┌─────────────────────────┐
                    │  ServiceDescriptors      │
                    │  (12 个 SID)             │
                    └──────────┬──────────────┘
                               │ SelectedService
                               ▼
                    ┌─────────────────────────┐
                    │  OnServiceChanged()     │
                    └──────────┬──────────────┘
                               │
        ┌──────────────────────┼──────────────────────┐
        ▼                      ▼                      ▼
┌───────────────┐    ┌─────────────────┐    ┌─────────────────┐
│ SubFunction   │    │ DidPreset       │    │ 清空 CustomDid  │
│ Options       │    │ Options         │    │ MemoryAddress   │
│ (按 SID 分支)  │    │ (仅 NeedsDID)   │    │ MemorySize      │
└───────────────┘    └─────────────────┘    └─────────────────┘
        │                      │
        ▼                      ▼
┌───────────────┐    ┌─────────────────┐
│ SelectedSub   │    │ SelectedDid     │
│ Function      │    │ Preset          │
└───────┬───────┘    └────────┬────────┘
        │                     │
        └──────────┬──────────┘
                   ▼
        ┌─────────────────────┐
        │ BuildUdsRequestPrefix│
        │ → UdsRequestPreview  │
        └─────────────────────┘
```

### 2.2 各 SID 的预期联动行为

| SID | 子功能选项 | DID 预设 | 安全算法 | 内存地址 | 预期 RequestFormatHint |
|-----|-----------|---------|---------|---------|----------------------|
| 0x10 | SessionType (3 项) | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `10 [SF]` |
| 0x11 | EcuResetType (3 项) | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `11 [SF]` |
| 0x14 | ❌ 隐藏（应提供 groupOfDTC） | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `14` |
| 0x19 | DtcReportType (6 项) | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `19 [SF]` |
| 0x22 | ❌ 隐藏 | ✅ 显示 (11 项预设) | ❌ 隐藏 | ❌ 隐藏 | `22 [DID]` |
| 0x23 | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | ✅ 显示 | `23 [ALFI] [Addr] [Size]` |
| 0x27 | ❌ 隐藏（自动流程） | ❌ 隐藏 | ✅ 显示 | ❌ 隐藏 | `27 [SF]` |
| 0x28 | CommunicationControlType (4 项) | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `28 [SF]` |
| 0x2E | ❌ 隐藏 | ✅ 显示 (2 项预设) | ❌ 隐藏 | ❌ 隐藏 | `2E [DID] [Data]` |
| 0x2F | InputOutputControlType (4 项) | ✅ 显示 (1 项预设) | ❌ 隐藏 | ❌ 隐藏 | `2F [DID] [SF] [ControlState]` |
| 0x31 | RoutineControlType (3 项) | ✅ 显示 (2 项预设) | ❌ 隐藏 | ❌ 隐藏 | `31 [SF] [DID] [RoutineControlOptionRecord]` |
| 0x85 | DtcControlType (2 项) | ❌ 隐藏 | ❌ 隐藏 | ❌ 隐藏 | `85 [SF]` |

### 2.3 联动逻辑缺陷详解

#### 缺陷 1：子功能 / DID 区无可见性控制（C1/C2/C3 — P0）

**问题**：当前 View 中所有 ComboBox（子功能、DID、安全算法、内存地址）的 `Visibility` 都没有绑定到对应 `IsServiceNeedsXxx` 属性。仅有"安全算法"和"内存地址"区做了 `Visibility` 绑定（line 505/513/525），**子功能和 DID 区始终可见**。

**根因**：
- ViewModel 暴露了 `IsServiceNeedsSecurityAccess` 和 `IsServiceNeedsMemoryAddress`（line 281/284），但**没有暴露** `IsServiceNeedsSubFunction` 和 `IsServiceNeedsDataIdentifier`。
- View 没有为子功能和 DID 区添加 `Visibility` 绑定。

**影响**：用户选择 0x10/0x11/0x14/0x19/0x27/0x28/0x85 等服务时，DID 输入框还显示着（虽然选项为空）；选择 0x22/0x2E/0x23 时，子功能 ComboBox 还显示着（虽然选项为空）。

#### 缺陷 2：0x27 安全访问子功能选项不合理（C4 — P1）

**问题**：
```csharp
0x27 => new[]
{
    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel1, Name = "安全访问等级1" },
    new EnumOption { Value = (byte)SecurityAccessLevelType.RequestSeedLevel3, Name = "安全访问等级3" },
},
```

- 只提供 Level1/3，缺少 Level5
- 0x27 在 `SendUdsRequestCoreAsync` 中走特殊分支 `RequestSecurityAccessAsync(level, oem)`，自动完成 Seed→Key 全流程，子功能选项实际只决定起始等级
- 用户无法选择 SendKey 子功能（虽然 SendKey 不应让用户选，但当前选项语义模糊）

#### 缺陷 3：0x22 与其他 DID 服务的 DID 解析不一致（C6 — P1）

**问题**：`SendUdsRequestCoreAsync` 中：

```csharp
if (svc.Sid == 0x22)
{
    // 0x22: 优先 CustomDid，再 SelectedDidPreset
    if (SelectedDidPreset != null) didValue = SelectedDidPreset.DataIdentifier;
    else if (!string.IsNullOrWhiteSpace(CustomDid)) { /* parse */ }
    else didValue = 0;
}
else if (!string.IsNullOrWhiteSpace(CustomDid))
{
    // 其他服务：优先 CustomDid，失败回退 SelectedDidPreset
    if (ushort.TryParse(...)) didValue = customDidVal;
    else didValue = SelectedDidPreset?.DataIdentifier ?? 0;
}
else
{
    didValue = SelectedDidPreset?.DataIdentifier ?? 0;
}
```

**问题点**：
- 0x22 当 `SelectedDidPreset != null` 时**完全忽略 CustomDid**，但 UI 上 `DidDisplayText` 可能显示自定义输入
- 其他服务当 CustomDid 解析失败时回退到 SelectedDidPreset，但此时 `SelectedDidPreset` 已被 setter 清空为 null
- 同一 DID 输入在不同 SID 下行为不同，违反一致性

#### 缺陷 4：0x23 ALFI 计算无校验（C7 — P1）

```csharp
public byte AddressAndLengthFormatIdentifier
{
    get
    {
        int addrLen = GetHexByteCount(MemoryAddress);  // 空字符串返回 0
        int sizeLen = GetHexByteCount(MemorySize);      // 空字符串返回 0
        return (byte)((sizeLen << 4) | addrLen);        // 空时返回 0x00（非法）
    }
}
```

ALFI = 0x00 表示地址和大小都占 0 字节，ISO-TP 不允许。应在 `MemoryAddress`/`MemorySize` 为空时禁用发送按钮或显示警告。

---

## 三、SID 联动验证代码（自测脚本）

以下代码可作为单元测试或调试用脚本，验证所有 12 个 SID 的 Combobox 联动行为是否符合预期。

```csharp
// 文件位置建议：ToolKitHMI.Tests/UdsToolViewModelLinkageTests.cs
// 或作为临时调试代码放在 Program.cs / App.xaml.cs 中调用

using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.ViewModels;

namespace ToolKitHMI.Tests
{
    [TestClass]
    public class UdsToolViewModelLinkageTests
    {
        private UdsToolViewModel _vm = null!;
        private Mock<ILogService> _logMock = null!;
        private Mock<ICanServiceManager> _canMock = null!;
        private Mock<IUdsProtocolStack> _stackMock = null!;
        private Mock<IUdsConfigService> _configMock = null!;

        [TestInitialize]
        public void Setup()
        {
            _logMock = new Mock<ILogService>();
            _canMock = new Mock<ICanServiceManager>();
            _stackMock = new Mock<IUdsProtocolStack>();
            _configMock = new Mock<IUdsConfigService>();

            // 默认配置返回空预设列表
            _configMock.Setup(c => c.GetPresetsForService(It.IsAny<byte>()))
                       .Returns(new System.Collections.Generic.List<UdsParameterPresetJson>());
            _configMock.SetupGet(c => c.CurrentConfig)
                       .Returns(new UdsServiceRootConfig());

            _vm = new UdsToolViewModel(
                _logMock.Object, _canMock.Object,
                _stackMock.Object, _configMock.Object);
        }

        // ============== 期望表（每个 SID 的预期联动状态）==============
        // 元组：(SID, 子功能数量, DID 预设数量, 是否需要安全算法, 是否需要内存地址, 期望 FormatHint)
        private static readonly (byte Sid, int SubFnCount, int DidCount,
                                  bool NeedSec, bool NeedMem, string Hint)[] _expectations = new[]
        {
            (0x10, 3, 0, false, false, " — 格式: 10 [SF]"),
            (0x11, 3, 0, false, false, " — 格式: 11 [SF]"),
            (0x14, 0, 0, false, false, " — 格式: 14"),
            (0x19, 6, 0, false, false, " — 格式: 19 [SF]"),
            (0x22, 0, 0, false, false, " — 格式: 22 [DID]"),   // DID 数量取决于配置
            (0x23, 0, 0, false, true,  " — 格式: 23 [AddressAndLengthFormatIdentifier] [Addr] [Size]"),
            (0x27, 2, 0, true,  false, " — 格式: 27 [SF]"),    // 当前实现 2 项（缺陷 C4）
            (0x28, 4, 0, false, false, " — 格式: 28 [SF]"),
            (0x2E, 0, 0, false, false, " — 格式: 2E [DID] [Data]"),
            (0x2F, 4, 0, false, false, " — 格式: 2F [DID] [SF] [ControlState]"),
            (0x31, 3, 0, false, false, " — 格式: 31 [SF] [DID] [RoutineControlOptionRecord]"),
            (0x85, 2, 0, false, false, " — 格式: 85 [SF]"),
        };

        [TestMethod]
        public void Verify_AllSid_Linkage_Behavior()
        {
            foreach (var exp in _expectations)
            {
                VerifySidLinkage(exp.Sid, exp.SubFnCount, exp.DidCount,
                                exp.NeedSec, exp.NeedMem, exp.Hint);
            }
        }

        private void VerifySidLinkage(byte sid, int expectedSubFnCount, int expectedDidCount,
                                       bool expectedNeedSec, bool expectedNeedMem, string expectedHint)
        {
            // === 安装 ===
            var svc = _vm.ServiceDescriptors.FirstOrDefault(s => s.Sid == sid);
            Assert.IsNotNull(svc, $"SID 0x{sid:X2} 未在 ServiceDescriptors 中找到");

            // 模拟配置返回预设（仅对需要 DID 的服务）
            if (svc.NeedsDataIdentifier && expectedDidCount > 0)
            {
                _configMock.Setup(c => c.GetPresetsForService(sid))
                           .Returns(Enumerable.Range(0, expectedDidCount)
                               .Select(i => new UdsParameterPresetJson
                               {
                                   DataIdentifier = new UdsDataIdentifierJson
                                   {
                                       DataIdentifier = $"0xF{i:X3}",
                                       DidDescription = $"DID_{i}"
                                   }
                               }).ToList());
            }

            // === 执行 ===
            _vm.SelectedService = svc;

            // === 断言 ===

            // 1. 子功能选项数量
            int actualSubFn = _vm.SubFunctionOptions.Count;
            Assert.AreEqual(expectedSubFnCount, actualSubFn,
                $"SID 0x{sid:X2}: 子功能数量期望 {expectedSubFnCount}, 实际 {actualSubFn}");

            // 2. DID 预设数量（仅 NeedsDataIdentifier 时校验）
            if (svc.NeedsDataIdentifier)
            {
                int actualDid = _vm.DidPresetOptions.Count;
                Assert.AreEqual(expectedDidCount, actualDid,
                    $"SID 0x{sid:X2}: DID 预设数量期望 {expectedDidCount}, 实际 {actualDid}");
            }

            // 3. IsServiceNeedsSecurityAccess
            Assert.AreEqual(expectedNeedSec, _vm.IsServiceNeedsSecurityAccess,
                $"SID 0x{sid:X2}: IsServiceNeedsSecurityAccess 应为 {expectedNeedSec}");

            // 4. IsServiceNeedsMemoryAddress
            Assert.AreEqual(expectedNeedMem, _vm.IsServiceNeedsMemoryAddress,
                $"SID 0x{sid:X2}: IsServiceNeedsMemoryAddress 应为 {expectedNeedMem}");

            // 5. RequestFormatHint
            Assert.AreEqual(expectedHint, _vm.RequestFormatHint,
                $"SID 0x{sid:X2}: RequestFormatHint 不匹配");

            // 6. 默认子功能选中校验
            if (expectedSubFnCount > 0)
            {
                Assert.IsNotNull(_vm.SelectedSubFunction,
                    $"SID 0x{sid:X2}: 应有默认选中的子功能");
            }

            // 7. 0x10 默认应选中 Extended (0x03)
            if (sid == 0x10)
            {
                Assert.AreEqual(0x03, _vm.SelectedSubFunction?.Value,
                    "0x10 默认子功能应为 Extended (0x03)");
            }

            // 8. 切换服务后 CustomDid / MemoryAddress 应被清空
            Assert.AreEqual(string.Empty, _vm.CustomDid,
                $"SID 0x{sid:X2}: 切换服务后 CustomDid 应被清空");
            Assert.AreEqual(string.Empty, _vm.MemoryAddress,
                $"SID 0x{sid:X2}: 切换服务后 MemoryAddress 应被清空");
        }

        [TestMethod]
        public void Verify_BuildUdsRequestPrefix_AllSid()
        {
            // 验证每个 SID 的请求前缀构建逻辑
            foreach (var exp in _expectations)
            {
                var svc = _vm.ServiceDescriptors.FirstOrDefault(s => s.Sid == exp.Sid);
                Assert.IsNotNull(svc);
                _vm.SelectedService = svc;

                // 通过反射调用私有 BuildUdsRequestPrefix 方法
                var method = typeof(UdsToolViewModel).GetMethod("BuildUdsRequestPrefix",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.IsNotNull(method);
                var prefix = (string)method.Invoke(_vm, null)!;

                // 验证前缀以 SID 开头
                Assert.IsTrue(prefix.StartsWith($"{exp.Sid:X2}"),
                    $"SID 0x{exp.Sid:X2}: 前缀应以 '{exp.Sid:X2}' 开头, 实际 '{prefix}'");

                // 验证非空（所有 SID 都应产生有效前缀）
                Assert.IsFalse(string.IsNullOrEmpty(prefix),
                    $"SID 0x{exp.Sid:X2}: 前缀不应为空");
            }
        }

        [TestMethod]
        public void Verify_DidComboBox_CustomAndPreset_MutualExclusion()
        {
            // 验证 CustomDid 与 SelectedDidPreset 的互斥逻辑
            var svc = _vm.ServiceDescriptors.First(s => s.Sid == 0x22);
            _vm.SelectedService = svc;

            // 配置一个预设
            _configMock.Setup(c => c.GetPresetsForService(0x22))
                       .Returns(new[] { new UdsParameterPresetJson
                       {
                           IsDefault = true,
                           DataIdentifier = new UdsDataIdentifierJson
                           {
                               DataIdentifier = "0xF190",
                               DidDescription = "VIN"
                           }
                       }}.ToList());
            // 重新填充
            _vm.SelectedService = svc;

            // 1. 默认应选中预设
            Assert.IsNotNull(_vm.SelectedDidPreset, "应默认选中预设");
            Assert.AreEqual("F190", _vm.SelectedDidPreset!.DidHex);

            // 2. 设置 CustomDid 应清空 SelectedDidPreset
            _vm.CustomDid = "0xF1A0";
            Assert.IsNull(_vm.SelectedDidPreset, "设置 CustomDid 后 SelectedDidPreset 应为 null");
            Assert.AreEqual("0xF1A0", _vm.CustomDid);

            // 3. 重新选预设应清空 CustomDid
            _vm.SelectedDidPreset = _vm.DidPresetOptions.First();
            Assert.AreEqual(string.Empty, _vm.CustomDid, "选预设后 CustomDid 应被清空");
        }

        [TestMethod]
        public void Verify_MemoryAddress_CalculatesAlfi()
        {
            // 验证 0x23 的 ALFI 计算
            var svc = _vm.ServiceDescriptors.First(s => s.Sid == 0x23);
            _vm.SelectedService = svc;

            // 4 字节地址 + 1 字节大小 → ALFI = 0x14
            _vm.MemoryAddress = "00 1F F1 90";
            _vm.MemorySize = "01";
            Assert.AreEqual(0x14, _vm.AddressAndLengthFormatIdentifier,
                "4 字节地址 + 1 字节大小 → ALFI 应为 0x14");

            // 2 字节地址 + 2 字节大小 → ALFI = 0x22
            _vm.MemoryAddress = "F1 90";
            _vm.MemorySize = "00 04";
            Assert.AreEqual(0x22, _vm.AddressAndLengthFormatIdentifier,
                "2 字节地址 + 2 字节大小 → ALFI 应为 0x22");

            // 空值 → ALFI = 0x00（缺陷 C7：应为非法）
            _vm.MemoryAddress = string.Empty;
            _vm.MemorySize = string.Empty;
            Assert.AreEqual(0x00, _vm.AddressAndLengthFormatIdentifier,
                "空值时 ALFI = 0x00（当前实现未校验，建议增加校验）");
        }

        [TestMethod]
        public void Verify_ServiceSwitch_ClearsState()
        {
            // 验证切换服务时所有相关状态被正确清空
            var svc1 = _vm.ServiceDescriptors.First(s => s.Sid == 0x22);
            _vm.SelectedService = svc1;
            _vm.CustomDid = "0xF190";
            _vm.DataPayload = "AA BB CC";

            var svc2 = _vm.ServiceDescriptors.First(s => s.Sid == 0x10);
            _vm.SelectedService = svc2;

            Assert.AreEqual(string.Empty, _vm.CustomDid, "切换服务后 CustomDid 应被清空");
            Assert.AreEqual(string.Empty, _vm.DataPayload, "切换服务后 DataPayload 应被清空");
            Assert.AreEqual(string.Empty, _vm.MemoryAddress, "切换服务后 MemoryAddress 应被清空");
            Assert.AreEqual(string.Empty, _vm.MemorySize, "切换服务后 MemorySize 应被清空");
        }
    }
}
```

### 3.1 验证结果（基于当前代码的预期）

执行上述测试，预期会暴露以下问题（与第一章节问题清单对应）：

| 测试用例 | 预期结果 | 实际结果（推断） |
|---------|---------|----------------|
| `Verify_AllSid_Linkage_Behavior` - 0x14 | SubFunction 数量 = 0 | ✅ 通过（当前返回 `Array.Empty<EnumOption>()`） |
| `Verify_AllSid_Linkage_Behavior` - 0x22 | SubFunction 数量 = 0 | ✅ 通过 |
| `Verify_AllSid_Linkage_Behavior` - 0x27 | SubFunction 数量 = 2 | ✅ 通过（但有缺陷 C4） |
| `Verify_BuildUdsRequestPrefix_AllSid` - 0x14 | 前缀 = `"14"` | ✅ 通过 |
| `Verify_MemoryAddress_CalculatesAlfi` - 空值 | ALFI = 0x00 | ✅ 通过（但暴露缺陷 C7：无校验） |
| `Verify_DidComboBox_CustomAndPreset_MutualExclusion` | 互斥正常 | ✅ 通过（但有 C10 的脆弱性） |
| **缺失测试**：子功能区可见性 | View 应隐藏 | ❌ **失败** — ViewModel 未暴露 `IsServiceNeedsSubFunction` |
| **缺失测试**：DID 区可见性 | View 应隐藏 | ❌ **失败** — ViewModel 未暴露 `IsServiceNeedsDataIdentifier` |

---

## 四、诊断配置加载逻辑分析

### 4.1 当前加载流程

```
┌──────────────────────────────────────────────────────────────┐
│ App 启动                                                       │
│                                                                │
│  App.xaml.cs RegisterTypes():                                  │
│  ┌─────────────────────────────────────────────────────────┐  │
│  │ containerRegistry.RegisterSingleton<IUdsConfigService>  │  │
│  │   (sp => new UdsConfigService(configPath))              │  │
│  │   // 此时仅传入路径，不加载文件                            │  │
│  └─────────────────────────────────────────────────────────┘  │
└──────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌──────────────────────────────────────────────────────────────┐
│ 用户导航到 UDS 页面 → UdsToolViewModel 构造                    │
│                                                                │
│  构造函数:                                                      │
│  1. 注入 IUdsConfigService (已实例化，但配置未加载)              │
│  2. 注册 CAN 观察者                                            │
│  3. RefreshCanStatus()                                        │
│  4. 硬编码 ServiceDescriptors (12 个 SID)                      │
│  5. InitializeCommands / SubscribeToEvents                    │
│  6. 默认选中 0x10 → 触发 OnServiceChanged → PopulateDidPresets │
│     (此时调用 _configService.GetPresetsForService(0x10)        │
│      但 _configService.CurrentConfig 还是空对象！)             │
└──────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌──────────────────────────────────────────────────────────────┐
│ OnNavigatedTo 触发                                              │
│                                                                │
│  if (_udsStack?.IsOpen != true)                                │
│  {                                                             │
│      LoadConfiguration();  // 此时才真正加载 JSON 文件           │
│  }                                                             │
└──────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌──────────────────────────────────────────────────────────────┐
│ LoadConfiguration()                                            │
│                                                                │
│  1. _configService.LoadConfig()  // 从 JSON 文件读取            │
│  2. _requestCanId = conn.RequestCanId     // ❌ 绕过 setter    │
│  3. _responseCanId = conn.ResponseCanId   // ❌ 绕过 setter    │
│  4. _functionCanId = conn.FunctionCanId   // ❌ 绕过 setter    │
│  5. RaisePropertyChanged(nameof(RequestCanId)) // 仅 UI 更新    │
│  6. if (selectedService.NeedsDataIdentifier)                   │
│         PopulateDidPresets(...)  // 重新填充 DID                │
└──────────────────────────────────────────────────────────────┘
```

### 4.2 当前加载逻辑的 8 个问题

| # | 问题 | 影响 |
|---|------|------|
| L1 | **加载时机分散** — 构造函数不加载，`OnNavigatedTo` 条件加载，`LoadConfigCommand` 又加载一次；逻辑分散在 3 处 | 配置加载流程不可预测，难以调试 |
| L2 | **绕过 setter 直接赋值私有字段** — `_requestCanId = conn.RequestCanId` 不触发 `UpdateStackAddressesIfOpen` | **协议栈已打开时加载配置，CAN ID 不会热更新到协议栈**（P0） |
| L3 | **未订阅 ConfigChanged 事件** — `IUdsConfigService.ConfigChanged` 定义了但 ViewModel 没订阅 | 外部修改配置不会通知 ViewModel |
| L4 | **重复加载** — `OnNavigatedTo` + `LoadConfigCommand` 都调用 `LoadConfiguration`，无去重 | 性能浪费，且第一次加载可能覆盖用户当次修改 |
| L5 | **错误处理弱** — `LoadConfig` 失败时只 Warn，不抛异常，ViewModel 不知道是否成功 | 用户看到"加载成功"但实际配置未生效 |
| L6 | **配置同步单向且只同步当前服务** — `SaveConfig` 时仅导出默认模板（`ApplyDefaultTemplate`），不保存当前 UI 修改 | 用户在 UI 上的修改不会持久化 |
| L7 | **DID 预设与 Services 配置割裂** — `UdsServiceConfig.Did` 字段与 `UdsParameterPresetConfig` 中 DID 列表不同步 | 持久化的"上次选中 DID"与预设列表可能不一致 |
| L8 | **默认配置硬编码且重复** — `BuildTemplateConfig` 中 13 个服务 DisplayName 与 ViewModel 中 `ServiceDescriptors` 12 个服务硬编码重复（少 0x3E） | 两处维护，易不一致 |

### 4.3 配置文件结构问题

```json
{
  "Connection": { "RequestCanId": "0x7E4", ... },      // ← 字符串，应用 uint
  "Services": [                                          // ← List 查找低效
    { "Sid": "0x10", "DisplayName": "...",               // ← Sid 是字符串，应用 byte
      "SubFunctionId": "0x03",                           // ← 字符串
      "Did": "0xF190",                                   // ← 字符串
      "DataPayload": "..." }
  ],
  "ParameterPreset": {                                   // ← 与 Services 割裂
    "0x22": [ { "IsDefault": true, "DataIdentifier": {...} } ],
    "0x2E": [...], "0x2F": [...], "0x31": [...]
  }
}
```

**问题：**
1. 所有数值字段用字符串存储（`"0x7E4"` 而非 `2012`），序列化/反序列化需额外解析
2. `Services` 是 List，按 SID 查找需 O(n) 遍历，应用 Dictionary
3. `ParameterPreset` 按 SID 平铺属性，扩展新 SID 需修改类定义
4. `Services[].Did` 与 `ParameterPreset[].DataIdentifier` 语义重叠，前者记录"上次选中"，后者是"可选列表"，但两者无关联约束

---

## 五、配置加载优化策略

### 5.1 策略 1：分离配置加载与 UI 状态（推荐）

**核心思想**：配置服务在 App 启动时立即加载，ViewModel 只读取已加载的配置。

```
┌─────────────────────────────────────────────────────┐
│ App 启动                                             │
│   └─ IUdsConfigService 构造时立即 LoadConfig()       │
│      └─ 失败则 ApplyDefaultTemplate + SaveConfig      │
└──────────────────────┬──────────────────────────────┘
                       │ ConfigChanged 事件
                       ▼
┌─────────────────────────────────────────────────────┐
│ UdsToolViewModel 构造                                │
│   └─ 订阅 _configService.ConfigChanged               │
│      └─ OnConfigChanged → 重新读取 CAN ID + DID 预设  │
└─────────────────────────────────────────────────────┘
```

**改动点：**
- [UdsConfigService 构造函数](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs#L31) 末尾调用 `LoadConfig()`
- ViewModel 构造函数订阅 `ConfigChanged`
- 移除 `OnNavigatedTo` 中的 `LoadConfiguration()` 调用

### 5.2 策略 2：统一 DID 解析工具

提取 `DidParser` 静态类，统一处理 `"0xF190"` ↔ `ushort` 转换：

```csharp
public static class DidParser
{
    public static ushort Parse(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return 0;
        var clean = hex.Replace("0x", "").Replace("0X", "").Trim();
        return ushort.TryParse(clean, NumberStyles.HexNumber, null, out var v) ? v : 0;
    }

    public static string Format(ushort did) => $"0x{did:X4}";

    public static bool TryParse(string? hex, out ushort did) { ... }
}
```

替换 ViewModel 中 6 处重复的 `Replace("0x", "")` + `TryParse` 模式。

### 5.3 策略 3：用值对象替代字符串

```csharp
// 配置模型改用强类型
public class UdsConnectionConfig
{
    public uint RequestCanId { get; set; } = 0x7E4;   // 而非 string
    public uint ResponseCanId { get; set; } = 0x7EC;
    public uint FunctionCanId { get; set; } = 0x7DF;
}

public class UdsServiceConfig
{
    public byte Sid { get; set; }                      // 而非 string "0x10"
    public string DisplayName { get; set; } = "";
    public byte? SubFunctionId { get; set; }
    public ushort? Did { get; set; }                   // 而非 string
    public byte[]? DataPayload { get; set; }
}
```

ViewModel 的 `RequestCanId` 等属性改为 `uint`，UI 层用 `IValueConverter` 做 string ↔ uint 转换。

### 5.4 策略 4：抽取 SID 元数据为静态字典

将散落在 `UdsServiceDescriptor.NeedsSubFunction`/`NeedsDataIdentifier` 等的 `switch` 抽取为静态字典：

```csharp
public static class UdsSidMetadata
{
    public record SidInfo(
        byte Sid, string DisplayName,
        bool NeedsSubFunction, bool NeedsDataIdentifier,
        bool NeedsMemoryAddress, bool NeedsSecurityAccess,
        bool NeedsDataPayload, string FormatHint);

    public static readonly Dictionary<byte, SidInfo> All = new()
    {
        [0x10] = new(0x10, "诊断会话控制", true, false, false, false, false, "10 [SF]"),
        [0x11] = new(0x11, "ECU 复位",     true, false, false, false, false, "11 [SF]"),
        [0x14] = new(0x14, "清除诊断信息", false, false, false, false, false, "14 [GroupOfDTC]"),
        // ... 其余 9 个 SID
    };
}
```

`UdsServiceDescriptor` 从字典查询属性，避免 12 处 `switch` 散落。

### 5.5 策略 5：配置校验

```csharp
public class UdsConfigValidator
{
    public List<string> Validate(UdsServiceRootConfig config)
    {
        var errors = new List<string>();
        if (config.Connection.RequestCanId > 0x1FFFFFFF)
            errors.Add("RequestCanId 超出 29 位 ID 范围");
        if (config.Services.GroupBy(s => s.Sid).Any(g => g.Count() > 1))
            errors.Add("存在重复的 SID");
        foreach (var svc in config.Services)
        {
            if (svc.Did is not null and > 0xFFFF)
                errors.Add($"SID {svc.Sid} 的 DID 超出 16 位范围");
        }
        return errors;
    }
}
```

### 5.6 策略 6：支持配置文件热重载

```csharp
public class UdsConfigService : IUdsConfigService, IDisposable
{
    private FileSystemWatcher? _watcher;

    public UdsConfigService(string path)
    {
        _configFilePath = path;
        LoadConfig();
        SetupFileWatcher(path);
    }

    private void SetupFileWatcher(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.LastWrite,
            EnableRaisingEvents = true
        };
        _watcher.Changed += (s, e) =>
        {
            // 防抖：文件可能被多次写入
            Task.Delay(200).ContinueWith(_ =>
            {
                LoadConfig();
            });
        };
    }
}
```

### 5.7 推荐的组合优化方案

按投入产出比排序，建议按以下顺序实施：

| 优先级 | 策略 | 改动量 | 收益 |
|--------|------|--------|------|
| **P0** | 修复 L2：`LoadConfiguration` 用 setter 赋值而非直接改字段 | 小（5 行） | 修复协议栈热更新失效 bug |
| **P0** | 修复 C1/C2/C3：暴露 `IsServiceNeedsSubFunction`/`IsServiceNeedsDataIdentifier` + View 加 Visibility 绑定 | 小（10 行） | 修复 ComboBox 显示混乱 |
| **P1** | 策略 1：App 启动时立即加载配置 + ViewModel 订阅 ConfigChanged | 中（30 行） | 配置加载时机统一 |
| **P1** | 策略 2：提取 `DidParser` 工具类 | 中（40 行） | 消除 6 处重复代码 |
| **P2** | 策略 4：抽取 SID 元数据字典 | 中（80 行） | 消除散落 switch，便于扩展 |
| **P2** | 策略 5：配置校验 | 中（50 行） | 提前发现配置错误 |
| **P3** | 策略 3：值对象替代字符串 | 大（200+ 行） | 类型安全，但改动面广 |
| **P3** | 策略 6：文件热重载 | 中（30 行） | 外部编辑配置自动生效 |

---

## 六、问题修复优先级建议

### 6.1 P0（必修，阻断功能）

1. **C1/C2/C3**：暴露 `IsServiceNeedsSubFunction`/`IsServiceNeedsDataIdentifier` 属性，View 中所有 ComboBox 区加 `Visibility` 绑定
2. **G1**：`LoadConfiguration` 改用属性 setter 赋值，确保协议栈热更新

### 6.2 P1（应修，影响正确性）

3. **C4**：0x27 子功能选项改为完整的 6 项（或仅保留 SeedLevel1/3/5 三项，并标注"自动完成 Seed→Key"）
4. **C5**：0x14 增加 groupOfDTC 选项（`AllDTCs=0xFFFFFF`）
5. **C6**：统一 0x22 与其他 DID 服务的 DID 解析逻辑（建议都走"CustomDid 优先，失败回退预设"）
6. **C7**：0x23 ALFI = 0 时禁用发送按钮或显示警告
7. **G3**：`SendUdsCommand` CanExecute 增加 `_selectedService != null && _udsStack.IsOpen` 检查
8. **G4/G5**：`OnCanConnectionChangedAsync` 和 `Destroy` 中避免 fire-and-forget，用 try/catch 包裹
9. **G6**：`Destroy` catch 块添加日志
10. **G7**：`SaveConfig` 时遍历所有服务同步（或改用属性变更即时同步）

### 6.3 P2（建议修，代码质量）

11. **G2**：`_udsStack` 字段去掉 `?` 修饰，移除所有死代码 null 检查
12. **G8**：`OnStackError` 中 `error.Exception` 做 null 检查
13. **G9**：`UpdateStackAddressesIfOpen` 用 `Error(ex, ...)` 重载保留堆栈
14. **G11**：`DiagnosticLog` 改用 `BatchObservableCollection` 批量更新
15. **G12/G13**：统一 `OnNavigatedTo` 与 `LoadConfigCommand` 的加载条件
16. **C10/C11**：简化 CustomDid ↔ SelectedDidPreset 互斥逻辑（用 `ActiveDidSource` 枚举状态机替代标志位）
17. **C12**：`CommitCustomDid` 校验 hex 长度 ≤ 4

### 6.4 P3（可选，优化）

18. **G14**：`SecurityAlgorithmOptions` 顺序调整为 General/Avatr/Supplier
19. **G15**：`SelectedDidPreset = null` 时清空 CustomDid
20. **G16/G17/G18/G19**：细节清理
21. **G20**：`ServiceDescriptors` 从 `UdsConfigService` 加载，消除硬编码重复

---

## 七、参数传递全链路分析（v1.1 新增）

> **分析日期**: 2026-08-12  
> **分析结论**: 15 处参数歧义中发现 10 处已修复，5 处低优先级待议

### 7.1 全链路概览

| 链路 | 路径 | 类型匹配 | 空值安全 | 边界校验 |
|------|------|:---:|:---:|:---:|
| SID/子功能 → `ExecuteAsync` | UI → ViewModel → ProtocolStack | OK | OK | OK |
| DID → `ExecuteAsync` | `ResolveDidValue()` → `ushort?` | OK | null-safe | **已修复** — 0x0000 拦截 |
| DataPayload → `ExecuteAsync` | HEX 字符串 → `byte[]` | OK | null-safe | **已修复** — 无效 token Warn |
| CAN ID → `OpenAsync` | `ParseHexToUInt` → `uint` | OK | **已修复** — `IsValidCanId` | **已修复** — 0 值拦截 |
| SecurityLevel → `RequestSecurityAccessAsync` | `EnumOption.Value: byte` → `SecurityAccessLevelType` | OK | OK | OK |
| OemType → `RequestSecurityAccessAsync` | `OemType` 枚举 | OK | OK | **已修复** — 默认值统一 |
| SessionTimeout → `SetS3Timeout` | `int` → `TimeSpan` | OK | OK | OK |

### 7.2 已修复问题清单（12 项）

| # | 等级 | 问题 | 修复位置 | 状态 |
|---|:---:|------|------|:--:|
| A1 | P0 | `ResolveDidValue()` 返回 0 作为"无 DID"兜底 → 发送无效 DID 0x0000 | [L1266-L1278](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1266) — 返回 `ushort?`, [L1558-L1571](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1558) — null/0 拦截 | ✅ |
| A2 | P0 | `TryOpenUdsStackAsync` 中 CAN ID 解析失败直接传入 0 | [L256-L261](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L256-L261) — `IsValidCanId` 前置拦截 | ✅ |
| A3 | P0 | `DataPayload` 无效 HEX token 静默替换 0x00 | [L1582-L1597](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1582-L1597) — 收集无效 token + Warn | ✅ |
| A4 | P0 | 0x14 默认填充 FFFFFF，`RequestFormatHint` 与 UI 不一致 | [L369](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L369) — `FormatHint` 补充说明，[L1199-L1218](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1199) — 注释修正 | ✅ |
| A5 | P0 | `CanIdSets` 超上限时 `SelectedCanIdSet=null`，UI 与内部状态不一致 | [L1882-L1889](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1882-L1889) — 不再设 null，仅 Warn | ✅ |
| A6 | P1 | 0x19 状态掩码默认 `00` 含义不明 | [L370](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L370) — `RequestFormatHint` 补充 | ✅ |
| A7 | P1 | 安全算法默认值 VM `B70KSVDC` vs `ApplyDefaultTemplate` `B70KSVIU` | [UdsConfigService.cs#L142](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs#L142) — 统一为 `B70KSVDC` | ✅ |
| A8 | P1 | `CustomDid` setter 单向清理 `DataPayload`，`_isServiceChanging` 时不一致 | [L474-L476](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L474-L476) — 注释说明有意设计 | ✅ |
| A9 | P1 | `UdsRequestPreview` setter 反向解析前缀可能截断 | [L674-L678](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L674-L678) — 前缀不匹配时 `LogDebug` | ✅ |
| A10 | P1 | `PopulateDidPresets` DID 字符串解析失败无反馈 | [L1468-L1471](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1468-L1471) — `LogWarn` | ✅ |
| A11 | P2 | `EnumOption.Value:byte` 承载多种枚举语义 | [L2020-L2022](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L2020-L2022) — 类注释 | ✅ |
| A12 | P2 | `_isBatchUpdatingCanIds` 标志双语义 | [L50-L52](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L50-L52) — 字段注释 | ✅ |

### 7.3 未修复问题（3 项低优先级，建议后续优化）

| # | 等级 | 问题 | 说明 |
|---|:---:|------|------|
| A13 | P3 | 0x31(SF→DID) 与 0x2F(DID→SF) 顺序相反，提示中未标明 | 两个服务格式提示已分别正确标注，但用户切换时需注意 |
| A14 | P3 | `Service` 格式化逻辑分布在 VM 和 ProtocolStack 两处 | `"0x{result.Sid:X2}"` 格式一致但代码重复 |
| A15 | P3 | 0x23 按地址读内存无默认前缀提示 | 完全依赖用户手动输入 AddressAndLengthFormatIdentifier |

---

## 八、批量执行 DID 功能（v1.1 新增）

> **实现日期**: 2026-08-12  
> **状态**: 已实现，编译通过
>
> ⚠️ 本章记录 v1.1 初始实现；进度统计逻辑与进度条 UI 已在 v1.2 重构，详见 [第十章](#十批量执行统计修复与进度条-ui-演进v12-新增)。

### 8.1 功能概述

为 0x22（读取）、0x2E（写入）、0x2F（I/O 控制）、0x31（例程控制）四个服务提供"一键遍历所有 DID 预设"的批量执行功能。

### 8.2 架构设计

```
┌──────────────────────────────────────────────────────┐
│ 用户点击"批量执行"                                      │
│   │                                                    │
│   ▼                                                    │
│ BatchSendDidsCommand.CanExecute                         │
│   → !IsSending && IsCanConnected && NeedsDID            │
│   │                                                    │
│   ▼                                                    │
│ BatchSendDidsAsync()                                    │
│   ├─ 获取 _sendLock（非阻塞，避免与手动发送竞争）         │
│   ├─ IsBatchSending = true（禁用手动发送按钮）           │
│   ├─ 快照 DidPresetOptions                              │
│   │                                                    │
│   ├─ for each DID:                                     │
│   │   ├─ 跳过 DataIdentifier==0 的无效预设              │
│   │   ├─ 构建 didBytes[2]（ushort → byte[2]）           │
│   │   ├─ 写入类服务使用 preset.DefaultValue 作为 payload │
│   │   ├─ ExecuteSingleUdsRequestAsync(sid, sf, did, pl) │
│   │   ├─ 异常隔离：单失败不中断流程                      │
│   │   ├─ 更新进度文本                                   │
│   │   └─ Delay 50ms 避免总线拥塞                        │
│   │                                                    │
│   └─ finally: 清理 _batchCts, 释放 _sendLock            │
│                                                         │
│ 点击"停止执行" → CancelBatchIfRunning()                  │
│   → _batchCts.Cancel() → OperationCanceledException     │
│   → finally 清理                                       │
└──────────────────────────────────────────────────────┘
```

### 8.3 核心变更摘要

#### ViewModel 层

| 新增成员 | 类型 | 位置 | 说明 |
|----------|------|------|------|
| `BatchSendDidsCommand` | `ICommand` | [L122](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L122) | 批量执行/停止按钮命令 |
| `IsBatchSending` | `bool` | [L1115](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1115) | 批量执行中标志 |
| `BatchProgressText` | `string` | [L1130](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1130) | 进度文本（如 "√12 ✗1 ⊘2 / 15"） |
| `BatchSendButtonText` | `string` | [L1138](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1138) | 按钮文字（"批量执行"/"停止执行"） |
| `_batchCts` | `CancellationTokenSource?` | [L1494](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1494) | 批量取消令牌 |

| 新增/重构方法 | 位置 | 说明 |
|---------------|------|------|
| `BatchSendDidsAsync()` | [L1751](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1751) | 批量执行主循环 |
| `CancelBatchIfRunning()` | [L1863](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1863) | 取消批量 + 服务切换/CAN 断开/销毁时调用 |
| `BuildBatchProgressText()` | [L1872](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1872) | 构建 "√N ✗M ⊘K / T" 格式进度文本 |
| `ExecuteSingleUdsRequestAsync()` | [L1636](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1636) | **重构**：从 `SendUdsRequestCoreAsync` 提取的参数化发送入口 |
| `ParseDataPayloadToBytes()` | [L1555](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1555) | **重构**：DataPayload 解析提取为独立方法 |

#### View 层

| 新增元素 | 位置 | 说明 |
|----------|------|------|
| `UdsBatchSendButtonStyle` | [L335](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L335) | 批量按钮样式（绿色系） |
| 批量按钮 + 进度文本 | [L690-L725](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L690-L725) | Button + Border StackPanel |
| DataTrigger（停止状态） | [L699-L704](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L699-L704) | `IsBatchSending=true` → 红色危险样式 |

### 8.4 按钮状态切换

| 状态 | 文字 | 背景 | 边框 | 行为 |
|------|------|------|------|------|
| 空闲 | `批量执行` | `#E8F5E9`（浅绿） | 透明 | 开始批量 |
| 执行中 | `停止执行` | `#FFEBEE`（浅红） | `#E57373`（红，1.5px） | 取消批量 |

### 8.5 进度文本格式

| 场景 | 示例 | 说明 |
|------|------|------|
| 全部成功 | `√15 / 15` | succeed=15, failed=0, skipped=0 |
| 部分失败 | `√14 ✗1 / 15` | 1 个请求抛了异常 |
| 部分跳过 | `√13 ⊘2 / 15` | 2 个预设 DataIdentifier==0 |
| 混合状态 | `√12 ✗1 ⊘2 / 15` | 12 成功 + 1 失败 + 2 跳过 |
| 手动停止 | `√7 / 15`（停止前已完成 7 个） | 按钮恢复"批量执行" |

### 8.6 取消机制

| 触发场景 | 方法 | 行为 |
|----------|------|------|
| 点击"停止执行"按钮 | `CancelBatchIfRunning()` | `_batchCts.Cancel()` → `OperationCanceledException` → finally 清理 |
| 切换诊断服务 | `OnServiceChanged()` → `CancelBatchIfRunning()` | 同上 |
| CAN 断开 | `OnCanConnectionChangedAsync(false)` → `CancelBatchIfRunning()` | 同上 |
| ViewModel 销毁 | `Destroy()` → `CancelBatchIfRunning()` | 同上 |

### 8.7 设计决策

| 决策 | 理由 |
|------|------|
| 持有 `_sendLock` 而非使用 `IsSending` | 保持锁语义语义清晰，避免与手动发送的状态耦合 |
| 快照 `DidPresetOptions` | 防止执行期间用户修改服务导致列表变更 |
| 跳过 `DataIdentifier==0` 的预设 | 避免发送无效 DID 0x0000（ISOSAEReserved） |
| 写入类服务使用 `DefaultValue` 作为 payload | 预设的默认值来自配置文件，用户无需手动输入 |
| 单个请求失败不中断批量 | 避免一个异常 DLL 导致剩余预设全部跳过 |
| 请求间 50ms 延迟 | 避免 CAN 总线拥塞，同时保证批量速度 |
| 进度显示为暂停图标 | 使用 `⏳` 而非静态文本传达"进行中"语义 |

---

## 九、配置加载/保存异步化改造（v1.2 新增）

> **改造日期**: 2026-08-13
> **动机**: 加载/保存配置为文件 IO（`File.ReadAllText` / `File.WriteAllText`），原先在 UI 线程同步执行，会阻塞界面。

### 9.1 改造范围

| 层 | 类型 | 改造内容 |
|----|------|----------|
| 接口 | [IUdsConfigService.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/IUdsConfigService.cs#L15-L16) | `bool LoadConfig(string)` → `Task<bool> LoadConfigAsync(string)`；`bool SaveConfig(string?)` → `Task<bool> SaveConfigAsync(string?)` |
| 服务实现 | [UdsConfigService.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs#L63-L106) | `File.ReadAllText` → `await File.ReadAllTextAsync(...)`；`File.WriteAllText` → `await File.WriteAllTextAsync(...)`（均显式 `Encoding.UTF8`） |
| ViewModel | [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L118-L119) | 命令改为 `async () => await LoadConfigurationAsync()/SaveConfigurationAsync()` |
| ViewModel | [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1977-L1994) | `LoadConfiguration` → `LoadConfigurationAsync`，内部 `await _configService.LoadConfigAsync(filePath)` |
| ViewModel | [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L2201-L2221) | `SaveConfiguration` → `SaveConfigurationAsync`，内部 `await _configService.SaveConfigAsync(filePath)` |
| 测试 | `UdsConfigServiceNullFieldTests.cs` | 4 个测试方法改 `async Task`，`await svc.LoadConfigAsync` |

### 9.2 关键设计决策

| 决策 | 理由 |
|------|------|
| 命令回调用 `async () => await ...` 而非 `async void` | `DelegateCommand` 的 `Action` 委托无法返回 `Task`，用 lambda 包裹 `async Task` 方法，异常仍能在方法内被 `try/catch` 捕获并记录日志，不向上抛 |
| 文件 IO 保留显式 `Encoding.UTF8` | 遵循 AGENTS.md §1.2，禁止依赖 `Encoding.Default`，避免中文 Windows 下 GBK 乱码 |
| `LoadConfigAsync`/`SaveConfigAsync` 返回 `Task<bool>` | 与原先 `bool` 语义一致，调用方据此判断成功/失败并 `LogWarn`，不改变既有错误处理契约 |

### 9.3 注意事项

- **异步化未改变业务语义**：加载/保存仍通过 `OpenFileDialog`/`SaveFileDialog` 弹窗，用户取消时直接 `return`。
- **配置加载后仍沿用 `_isBatchUpdatingCanIds` + `finally UpdateStackAddressesIfOpen()`** 的批量热更新策略，异步改造不影响该逻辑。
- 三个数据页 ViewModel（Analog/Input/Output）也已完成同款异步化改造（构造函数加载延迟到 `OnNavigatedTo`，`async void` 实现 `INavigationAware`），风格与 UDS 保持一致。

---

## 十、批量执行统计修复与进度条 UI 演进（v1.2 新增）

> **改造日期**: 2026-08-13
> **背景**: v1.1 的批量执行存在两个问题——① 进度仅用文本 `√N ✗M ⊘K / T`，视觉反馈弱；② 统计逻辑错误：2E 服务返回 NRC 否定响应时被误计为成功。

### 10.1 统计逻辑修复

**根因**：v1.1 的 `ExecuteSingleUdsRequestAsync` 返回 `void`，批量循环用「是否抛异常」区分成功/失败。但 `_udsStack.ExecuteAsync` 对 NRC 否定响应**不抛异常**，而是返回 `Success=false`，导致失败被漏计。

**修复**：`ExecuteSingleUdsRequestAsync` 改为返回 `Task<bool>`，返回 `execResult?.Success == true`；批量循环据此统计：

```csharp
// [UdsToolViewModel.cs#L1729-L1743]
private async Task<bool> ExecuteSingleUdsRequestAsync(byte sid, byte? subFunction, byte[]? didBytes, byte[]? payload)
{
    if (_udsStack == null) return false;
    var execResult = await _udsStack.ExecuteAsync(sid, subFunction, dataIdentifier: didBytes, dataPayload: payload);
    // ... 0x2E 自动回读 0x22 逻辑不变 ...
    return execResult?.Success == true;   // ← 以业务结果为准，而非是否抛异常
}
```

```csharp
// [UdsToolViewModel.cs#L1895-L1909]
if (ok) { succeeded++; }
else    { failed++; }  // 含 NRC 否定响应 / 校验失败 / 传输失败
BatchProgressValue = succeeded + failed + skipped;
BatchFailedCount = failed;
BatchSucceededCount = succeeded;
BatchTotalCount = total;
BatchProgressText = BuildBatchProgressText(total, succeeded, failed);
```

### 10.2 进度呈现从文本改为进度条 + 三色统计文字

| 维度 | v1.1（旧） | v1.2（新） |
|------|-----------|-----------|
| 载体 | 文本 `BatchProgressText` | `ProgressBar`（`MaterialProgressBarStyle`）+ 叠加文字 |
| 文字格式 | `√N ✗M ⊘K / T` | `失败 / 成功 / 总数`（三色区分） |
| 失败颜色 | 无 | `#FF5252`（红） |
| 成功颜色 | 无 | `#00E676`（绿） |
| 总数颜色 | 无 | `#FFFFFF`（白，带阴影） |
| 位置 | 左栏按钮区下方 | 左栏 UDS 诊断服务区域底部（`DockPanel.Dock="Bottom"`） |

### 10.3 ViewModel 进度属性拆分

| 属性 | 类型 | 说明 |
|------|------|------|
| `BatchProgressValue` | `int` | 进度条当前值（已处理 = 成功 + 失败 + 跳过） |
| `BatchProgressMaximum` | `int` | 进度条最大值（空闲时为 1，避免 indeterminate 动画） |
| `BatchFailedCount` | `int` | 失败次数（红色） |
| `BatchSucceededCount` | `int` | 成功次数（绿色） |
| `BatchTotalCount` | `int` | 总个数（白色） |
| `BatchProgressText` | `string` | 备用文本，格式 `{failed} / {succeeded} / {total}` |

`BuildBatchProgressText` 与 `ResetBatchProgressDisplay` 相应更新为 `0 / 0 / {total}` 初始/重置值。

### 10.4 按钮互斥

`SendUdsCommand`（发送诊断）的 `CanExecute` 增加 `!IsBatchSending` 条件，与 `BatchSendDidsCommand` 双向互斥：

```csharp
// [UdsToolViewModel.cs#L111-L117]
SendUdsCommand = new DelegateCommand(
    async () => await SendUdsRequestAsync(),
    () => !IsSending && !IsBatchSending && IsCanConnected && _selectedService != null && _udsStack != null && _udsStack.IsOpen)
    .ObservesProperty(() => IsSending)
    .ObservesProperty(() => IsBatchSending)
    ...
```

### 10.5 UI 布局与样式调整

| 变更 | 位置 |
|------|------|
| 删除底部状态栏 | [UdsToolView.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml) |
| 进度条移至左栏底部 | [UdsToolView.xaml#L622-L662](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L622-L662) |
| 三色统计文字叠加在进度条上 | 同上（`Grid` + `StackPanel HorizontalAlignment=Center`） |
| 新增 `MaterialProgressBarStyle`（高度 10px，轨道 `#BBDEFB`，指示器 `#1976D2`） | [ProgressBarStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/ProgressBarStyles.xaml) |
| 保存配置按钮改青色 Teal 系 `UdsSaveConfigButtonStyle`，与批量按钮区分 | [UdsToolView.xaml#L222](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml#L222) |
| 消除按钮视觉抖动：移除所有 `ScaleTransform`/`TranslateTransform`/`RenderTransform` | [UdsToolView.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml) |

### 10.6 进度条样式维护提示

后续如需调整进度条颜色或动画，应修改 [ProgressBarStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/ProgressBarStyles.xaml) 中的 `MaterialProgressBarStyle`，而非在 View 内联修改。

---

## 十一、命令序列（cmd 命令执行）功能与相关修复（v1.3 新增）

> **改造日期**: 2026-08-13
> **背景**: 用户需要新增一个「cmd 命令执行」ComboBox（复用与子功能相同的 `MaterialComboBoxStyle`），用于从配置文件加载并执行 UDS 诊断命令序列。

### 11.1 命令序列数据模型与解析

**配置格式**：`$Cmd:{cmd1},{cmd2},...,{name}`，最后一个字段为命令序列名称，其余为连续十六进制字节流。

```json
"CmdPresets": [
  "$Cmd:1003,31011234,3101FF00,3101FFFF,boot热身"
]
```

**改动**：

| 文件 | 改动 |
|------|------|
| [UdsConfigModels.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigModels.cs) | `UdsServiceRootConfig` 新增 `CmdPresets` 字段；新增 `UdsCmdPreset` 类与 `TryParse`（解析 `$Cmd:` 前缀、逗号分隔、奇数长度/非法 HEX 容错） |
| [Uds_Config_B70KS_VIU.json](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Files/Uds_Config_B70KS_VIU.json) / [Uds_Config_B70KS_VDC.json](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Files/Uds_Config_B70KS_VDC.json) | 添加 `CmdPresets` 示例 |
| [UdsConfigService.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConfigService.cs) | `BuildTemplateConfig` 默认模板含命令序列；`LoadConfigAsync` 补 `config.CmdPresets ??= new()` 防御初始化；新增 `GetCmdPresets()`（当前配置为空时回退默认模板，保证未加载配置前下拉也有选项） |
| [IUdsConfigService.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/IUdsConfigService.cs) | 新增 `GetCmdPresets()` 接口 |

### 11.2 UI 与执行逻辑

**ViewModel** [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs)：

- 新增 `CmdCommandOptions`、`SelectedCmdCommand`、`ExecuteCmdCommand`
- `PopulateCmdCommandOptions()` 在构造函数与 `LoadConfigurationAsync` 中调用
- `ExecuteCmdCommandAsync()` 逐条执行命令序列，并按服务类型走状态机同步路径（见 11.3）

**View** [UdsToolView.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml)：

- DID 下方新增「命令序列」ComboBox（复用 `MaterialComboBoxStyle`）
- 「命令执行」按钮移除 `IsEnabled="False"`，绑定 `ExecuteCmdCommand`

### 11.3 命令序列执行的状态机同步修复

**问题**：命令序列中 `1003`（切换扩展会话）原走 `ExecuteRawAsync`，只发原始帧、不更新会话状态机（仅 `Touch()`，不 `TransitionTo`），导致后续 `2701` 的 Phase 2 自动会话切换又发一次 `1003`（重复发送）；同时 `2701` 不会自动续发 `2702`（种子→密钥）。

**修复**：`ExecuteCmdCommandAsync` 对三类会改变协议栈状态的服务改走状态机同步路径：

| 命令 SID | 走哪个方法 | 效果 |
|----------|-----------|------|
| `0x10` | `ChangeSessionAsync` | 同步会话状态，避免重复 1003 |
| `0x11` | `ExecuteAsync(0x11, subFunction)` | 复位后回 Default + 未解锁 + 等待 P3 恢复 |
| `0x27` | `RequestSecurityAccessAsync` | 请求种子 → 提取种子 → 计算密钥 → 发送密钥全流程 |
| 其余 | `ExecuteRawAsync` | 原始字节流发送（跳过验证） |

**附带修复**：`ExecuteRawAsync` 原用固定 `ExtendedP2Ms`(5000ms) 盲等响应，导致「第一次延迟很久」；改走 `ExecuteAsync` 后按标准 `P2TimeoutMs` + NRC 0x78 循环时序等待，延迟明显改善。

### 11.4 批量执行数据预览同步修复

**问题**：批量执行时 DID 标识符 ComboBox 在自动切换，但数据预览没有随之变化。

**根因**：[BatchSendDidsAsync](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs#L1949-L2038) 更新当前 DID 时用字段直写 `_selectedDidPreset = preset;` + `RaisePropertyChanged`，绕过了 `SelectedDidPreset` setter（setter 内会更新 `DataPayload` 并调用 `UpdateRequestPreview()`）。

**修复**：将 DID 选中项更新移到数据负载计算之后，并同步 `DataPayload` 与 `UpdateRequestPreview()`：

```csharp
_isDidInternalUpdate = true;
_selectedDidPreset = preset;
RaisePropertyChanged(nameof(SelectedDidPreset));
_isDidInternalUpdate = false;

DataPayload = shouldApplyDefaultValue && !string.IsNullOrEmpty(preset.DefaultValue)
    ? preset.DefaultValue
    : string.Empty;
UpdateRequestPreview();
```

### 11.5 字段直写绕过 setter 全量排查

对 [UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs) 全部 46 个私有字段逐一排查，确认：

- 唯一「绕过 setter 且未同步副作用」的字段直写是 `_selectedDidPreset`（已修复，见 11.4）。
- `_isTesterPresentRunning`（`RollbackTesterPresentState`）是**有意绕过 setter**（避免触发递归/副作用），且已手动 `RaisePropertyChanged` 同步，无数据不同步风险。
- `_udsRequestPreview`（原 `UpdateRequestPreview`）在 v1.4 已由 `UdsRequestPrefix` 属性（带 private setter）取代，不再属于「有意绕过 setter」范畴。
- 其余带副作用的属性（`SelectedService`/`SelectedSubFunction`/`SelectedCanIdSet`/`CustomDid`/`IsSending`/`IsBatchSending`/`IsCanConnected` 等）均仅通过 setter 更新。

### 11.6 单元测试

新增 [UdsCmdPresetTests.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI.Tests/Services/UdsCmdPresetTests.cs) 共 7 个用例，覆盖：正常解析、前缀大小写、无前缀、空值、字段不足、非法 HEX、奇数长度字节。

## 十二、数据预览拆分：固定前缀 + 净载荷（v1.4 新增）

### 12.1 需求与背景

原「数据预览」为单个可编辑 `TextBox`，绑定 `UdsRequestPreview = BuildUdsRequestPrefix() + " " + DataPayload`。用户可编辑整段文本，`UdsRequestPreview` setter 反向剥离前缀回填 `DataPayload`。该设计存在两个问题：

1. 前缀（SID + 子功能 + DID）由 ComboBox 决定，本应固定不可编辑，却暴露给用户修改；
2. setter 需要「识别前缀 → 剥离 → 回填」的脆弱逻辑，前缀状态变化时可能错误覆盖 payload（见 C11）。

### 12.2 改动内容

#### ViewModel（[UdsToolViewModel.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/UdsToolViewModel.cs)）

| 变化点 | 说明 |
|--------|------|
| 移除 `_udsRequestPreview` / `UdsRequestPreview` | 删除 setter 前缀剥离逻辑 |
| 新增 `UdsRequestPrefix` 只读属性 | 缓存 `BuildUdsRequestPrefix()` 结果 |
| `DataPayload` setter 触发 `UpdateRequestPreview()` | 处理 0x14/0x19 服务 payload 为空时自动补默认字节的前缀逻辑 |
| `UpdateRequestPreview()` 简化 | 仅 `UdsRequestPrefix = BuildUdsRequestPrefix()` |
| `CaretBytePosition` 基准变更 | `_udsRequestPreview` → `_dataPayload` |

#### View（[UdsToolView.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Views/UdsToolView.xaml)）

- 数据预览 Grid 由 2 行拆为 3 行：标签 + 只读前缀框 + 可编辑 payload 框。
- 前缀框绑定 `UdsRequestPrefix`（`IsReadOnly=True`，灰字）。
- payload 框绑定 `DataPayload`（双向），迁移 `HexByteInputBehavior` + `TextBoxCaretBindingBehavior`。
- 字节计数 `Run` 由 `UdsRequestPreview` 改为 `DataPayload`，即仅显示 payload 字节数。

### 12.3 关键设计决策

- **字节计数语义**：`数据预览(N)` 的 `N` 由「整帧字节数」改为「仅 payload 字节数」（用户拍板）。
- **DataPayload setter 刷新前缀**：`BuildUdsRequestPrefix()` 对 0x14（GroupOfDTC 默认 FF FF FF）与 0x19（statusMask 默认 00）依赖 `DataPayload` 是否为空决定是否补默认字节；因此 payload 变化时必须同步刷新前缀。
- **发送链路无影响**：发送始终走 `ParseDataPayloadToBytes(DataPayload)`，与预览字符串无关。

---

## 十三、Phase 2 自动会话切换取消（v1.5 新增）

### 13.1 背景与目标

UDS 协议栈在 [UdsProtocolStack.ExecuteAsync](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsProtocolStack.cs) 中内置 Phase 2 自动会话切换：对需要 Extended 会话的服务（0x11/0x27/0x2E/0x2F/0x31/0x28/0x85/0x14/0x23）在执行前自动发送 `10 03`。该逻辑依赖本地会话镜像判断，存在镜像漂移（S3 超时、外部复位、其他诊断仪抢占）导致误过滤 `10 03`、进而触发 NRC 0x7F 的风险。

本次按「Tester 不做硬性前置门槛、完全依赖 ECU NRC 反馈」的整体方向，**完全取消 Phase 2 自动会话切换**，包括 0x27 安全访问在内；会话切换统一由用户通过命令序列（显式 `10 03`）或手动发送会话控制请求完成。

### 13.2 改动清单

#### 核心代码（[UdsProtocolStack.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsProtocolStack.cs)）

| 变化点 | 说明 |
|--------|------|
| 删除 Phase 2 代码块 | `ExecuteAsync` 中自动切会话整块移除，Phase 1 之后直接进入 Phase 3 |
| 删除 `GetRequiredSession` | 失去调用方后删除 |
| 删除 `IsSecurityAccessSendKey` | 失去调用方后删除 |
| 简化 `lockHeld` 逻辑 | `WaitAsync` 位于 try 之外，取消时不会进入 finally，改为 finally 直接 `Release()` |
| `RequestSecurityAccessAsync` 移除会话切换 | 0x27 不再自动切会话，Seed→Key 握手依赖调用方已处于 Extended 会话 |

#### 状态机（[UdsSessionStateMachine.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/Core/UdsSessionStateMachine.cs)）

| 变化点 | 说明 |
|--------|------|
| 删除 `NeedsSessionChange` | 本地镜像判断失去调用方后删除 |

#### 责任链（[UdsRequestPipeline.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/Pipeline/UdsRequestPipeline.cs)）

| 变化点 | 说明 |
|--------|------|
| `SessionCheckHandler` 注释与日志更新 | Extended 服务由「Phase 2 自动切换」改为「请先发送 10 03 切换会话」 |

#### 常量与测试

| 文件 | 说明 |
|--------|------|
| [UdsConstants.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI/Services/Uds/UdsConstants.cs) | `UdsSessionRequirements` 注释去除「Phase 2 自动会话切换」描述 |
| [UdsSessionRequirementsTests.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI.Tests/Services/UdsSessionRequirementsTests.cs) | 头注释同步更新 |
| [UdsSessionStateMachineTests.cs](file:///e:/OHB/ToolKitHMI/ToolKitHMI.Tests/Services/UdsSessionStateMachineTests.cs) | 删除 `NeedsSessionChange_ReturnsTrueForDifferentSession` 测试 |

### 13.3 行为变化对照

| 服务 | 取消前 | 取消后 |
|------|--------|--------|
| 0x27 安全访问 | Phase 2 自动切会话 | 需手动发 `10 03`，否则 NRC 0x7F |
| 0x2E/0x2F/0x31/0x28/0x85/0x14/0x23 | 自动切会话 | 需手动发 `10 03`，否则 NRC 0x7F |
| 0x11 ECU 复位 | 自动切会话 | 直接发送，不切会话 |
| 命令序列执行 | 本就不走 Phase 2 | 无变化 |

### 13.4 关键设计决策

- **0x27 也取消自动切会话**：安全访问的 Seed→Key 多步握手必须在同一会话内连续完成（若在 `27 01` 与 `27 02` 之间重新切会话会重置 ECU 安全状态），因此会话切换统一交给命令序列——在序列中先执行 `10 03`，再执行 `27 01` 触发完整安全访问流程。
- **所有 Extended 服务统一取消自动切会话**：完全依赖用户手动发 `10 03`（手动发送或命令序列中显式包含），与「取消 Programming 硬拦截」「取消 NRC 0x7F 自动恢复」的既有方向一致。
- **`ExecuteAsync` 锁简化**：删除 Phase 2 递归释放锁后，`lockHeld` 恒为 true，简化为 finally 直接 `Release()`。

---

> **附注**：本报告所述问题均基于静态代码分析得出。建议在修复前先运行第三章的验证代码确认问题，修复后再次运行验证代码确认修复效果。
