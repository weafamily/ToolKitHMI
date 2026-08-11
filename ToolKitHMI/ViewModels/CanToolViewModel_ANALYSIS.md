# CanToolViewModel 功能分析报告

> 生成日期：2026-08-11  
> 分析对象：`ToolKitHMI/ViewModels/CanToolViewModel.cs`  
> 配套视图：`ToolKitHMI/Views/CanToolView.xaml`  
> 依赖服务：`ICanServiceManager`、`ILogService`

---

## 一、功能总览

`CanToolViewModel` 是 CAN 工具页面的 ViewModel，依托 CAN 通信驱动服务（`ICanServiceManager`），实现了一个完整的 CAN 报文监控与发送工具。

### 1.1 核心功能模块

| 模块 | 功能 | 关键属性/命令 |
|------|------|-------------|
| **硬件管理** | 驱动类型切换、通道选择、波特率配置 | `DriverTypes`、`CanChannels`、`CanBaudrates`、`SwitchHardwareAsync` |
| **总线控制** | 总线开启/关闭、连接状态管理 | `ToggleBusCommand`、`IsBusOn`、`IsConnecting` |
| **报文接收** | 实时监听、合并去重、批量刷新、速率统计 | `Messages`、`MessageRate`、`FilterCount`、`AttachMessageObserver` |
| **报文发送** | 单次发送、周期发送、CAN FD 支持 | `ToggleSendCommand`、`SendId`、`SendData`、`SendPeriod`、`IsPeriodicRunning` |
| **报文筛选** | ID 范围筛选、通道筛选、方向筛选 | `ApplyFilterCommand`、`FilterIdStart`、`FilterIdEnd`、`FilterChannel`、`FilterDirection` |
| **TOSUN 专属** | 打开 TSMaster GUI、刷新通道映射 | `OpenTMasterCommand`、`RefreshTosunMappingsCommand`、`IsTosunSelected` |

### 1.2 依赖注入关系

```
CanToolViewModel
├── ILogService              ← 日志服务
└── ICanServiceManager       ← CAN 服务管理器（门面）
    ├── 硬件切换（Kvaser / TOSUN）
    ├── 通道连接/断开
    ├── 报文发送（队列+流控）
    └── 观察者模式（报文接收/状态变更）
```

---

## 二、全链路依赖关系（View → ViewModel → Service）

```
CanToolView.xaml
│
├── 【XAML 命名空间引用】
│   ├── prism:ViewModelLocator.AutoWireViewModel="True"          → CanToolViewModel.cs
│   ├── xmlns:b="http://schemas.microsoft.com/xaml/behaviors"    → Microsoft.Xaml.Behaviors
│   ├── xmlns:behaviors="clr-namespace:ToolKitHMI.Behaviors"     → HexByteInputBehavior.cs
│   └── xmlns:converters="clr-namespace:ToolKitHMI.Converters"   → 3 个转换器
│
├── 【App.xaml 全局资源（MergedDictionaries）】
│   ├── Styles/DataGridStyles.xaml    → MaterialDataGridStyle / Row / Cell / ColumnHeader
│   └── Styles/ComboBoxStyles.xaml    → MaterialComboBoxStyle
│
├── 【App.xaml 全局资源（直接定义）】
│   └── IconFont (Segoe MDL2 Assets)  → TOSUN 刷新按钮图标 &#xE72C;
│
├── 【本地样式（UserControl.Resources，14 个）】
│   ├── ToolbarLabelStyle             → 工具栏标签文本
│   ├── ToolbarToggleButtonStyle      → CAN FD / BRS 开关
│   ├── ToolbarActionButtonStyle      → 主操作按钮（蓝）
│   ├── ToolbarIconButtonStyle        → 图标按钮（描边蓝）
│   ├── ToolbarButtonGroupLeftStyle   → TSMaster GUI 按钮（BasedOn ToolbarActionButtonStyle）
│   ├── ToolbarButtonGroupRightStyle  → TSMaster 刷新按钮（BasedOn ToolbarIconButtonStyle）
│   ├── PanelHeaderStyle              → 右侧面板折叠头部
│   ├── PanelTextBoxStyle             → 面板输入框
│   ├── PanelComboBoxStyle            → 面板下拉框
│   ├── PanelSmallButtonStyle         → +/- 微调按钮
│   ├── PanelButtonBaseStyle          → 面板按钮基类
│   ├── PanelPrimaryButtonStyle       → 主按钮（绿，#00A86B）
│   ├── PanelSecondaryButtonStyle     → 次要按钮（浅绿描边）
│   └── CanBusButtonStyle             → Bus 开关按钮
│
├── 【转换器（x:Static 单例引用）】
│   ├── BoolToVisibilityConverter.Instance       → 面板显隐、TSMaster 按钮组显隐
│   ├── BoolToBusForegroundConverter.Instance     → Bus On=红(#F11336) / Off=绿(#1CAF50)
│   └── BoolToBusTextConverter.Instance           → Bus On="Bus Off" / Off="Bus On"
│
├── 【行为（Behavior）】
│   └── HexByteInputBehavior (MaxBytes=64)       → 发送面板 Data 输入框
│
├── 【ViewModel 绑定属性（Prism AutoWireViewModel）】
│   ├── DriverTypes / SelectedDriverType          → 驱动类型 ComboBox (MaterialComboBoxStyle)
│   ├── CanChannels / SelectedCanChannel          → 通道 ComboBox
│   ├── CanBaudrates / SelectedCanBaudrate        → 波特率 ComboBox
│   ├── CanfdBaudrates / SelectedCanfdBaudrate    → FD 波特率 ComboBox
│   ├── CanfdSupported / BrsEnabled               → ToggleButton 双向绑定
│   ├── IsTosunSelected                           → TSMaster 按钮组 Visibility
│   ├── ToggleBusCommand                          → Bus 开关按钮 Command
│   ├── CanBusRunStopIcon (play.png/pause.png)    → Bus 按钮内嵌 Image.Source
│   ├── IsBusOn                                    → Bus 按钮文字颜色/内容转换器
│   ├── Messages (BatchObservableCollection)       → DataGrid ItemsSource
│   ├── FilterCount / MessageRate                 → 统计信息栏 TextBlock
│   ├── IsSendPanelExpanded / IsFilterPanelExpanded → 面板 Visibility + 箭头指示
│   ├── ToggleSendPanelCommand / ToggleFilterPanelCommand → 面板 Header 点击
│   ├── 发送参数 (SendId/Dlc/Channel/Period/TriggerMode/FrameType/Data) → 发送面板控件
│   ├── 筛选参数 (FilterIdStart/End/Channel/Direction) → 筛选面板控件
│   ├── ToggleSendCommand                          → 统一发送按钮（动态文字）
│   ├── OpenTMasterCommand / RefreshTosunMappingsCommand → TSMaster 按钮组
│   └── ApplyFilterCommand                         → 条件筛选按钮
│
└── 【Assets 资源文件】
    ├── Assets/play.png     → Bus Off 图标
    └── Assets/pause.png    → Bus On 图标
```

---

## 三、工作流详解

### 3.1 页面初始化流程

```
用户导航到 CanToolView
    │
    ▼
Prism ViewModelLocator.AutoWireViewModel
    │
    ▼
CanToolViewModel 构造函数
    ├── 初始化所有命令（DelegateCommand）
    ├── 初始化 ObservableCollection（DriverTypes、Messages...）
    ├── 初始化 DataGrid 筛选视图（CollectionView）
    └── 等待用户操作（未连接状态）
```

**关键点**：构造函数不主动连接硬件，仅初始化 UI 状态和命令。首次进入页面时总线处于关闭状态。

### 3.2 硬件切换流程

```
用户选择驱动类型（KVASER / TOSUN）
    │
    ▼
SelectedDriverType 属性变更
    │
    ├── 解析硬件类型枚举
    ├── 调用 SafeSwitchHardwareAsync(hardwareType)
    │   ├── 取消上一次未完成的切换（竞态保护）
    │   ├── SwitchHardwareAsync
    │   │   ├── 若总线已开启 → 先断开
    │   │   ├── _canManager.SwitchHardwareAsync() 切换底层服务
    │   │   ├── 刷新通道列表（GetAvailableChannels）
    │   │   ├── 刷新波特率列表（GetBaudrates）
    │   │   └── 自动选中默认波特率（500K / 2M）
    │   └── 异常被记录到日志，不影响 UI
    │
    ├── 通知命令状态更新（RaiseCanExecuteChanged）
    └── 通知 IsTosunSelected 变更（控制 TSMaster 按钮可见性）
```

**设计亮点**：使用 `_switchHardwareCts` 实现快速切换时的竞态保护，取消上一次未完成的操作。

### 3.3 总线开启流程

```
用户点击 BUS 按钮
    │
    ▼
ToggleBusAsync()
    │
    ├── 参数校验（驱动类型、通道、波特率是否已选）
    │
    ├── 切换硬件（确保底层服务是当前选中类型）
    │
    ├── 注册报文观察者（AttachMessageObserver）
    │   ├── 创建 _observer（匿名观察者）
    │   ├── 注册到 _canManager
    │   ├── 启动批量刷新定时器（50ms）
    │   └── 启动超时清除定时器（每10秒扫描，移除1分钟未更新报文）
    │
    ├── 连接通道（ConnectChannelAsync）
    │   └── 失败 → 注销观察者 + 日志报错
    │
    ├── 启动速率计数器（StartRateCounter）
    │   └── 每2秒计算一次报文速率（msg/s）
    │
    └── 设置 IsBusOn = true
        ├── 切换 play.png → pause.png
        ├── 停止周期发送（如果正在运行）
        └── 更新发送按钮可用状态
```

### 3.4 报文接收与显示流程

```
硬件接收线程（ThreadPool）
    │
    ▼
OnMessageReceived(sender, message)
    │
    ├── try/catch 隔离（单条消息失败不中断观察者链）
    │
    ├── 筛选检查（PassFilter）
    │   └── 不符合 → 直接丢弃，不进入队列
    │
    ├── 映射为 CanMessageModel
    │   ├── 时间戳格式化
    │   ├── 数据十六进制格式化
    │   ├── 帧类型判断（STD/EXT/FD）
    │   └── 生成 MergeKey（通道+ID+方向）
    │
    ├── 入队 _messageQueue（ConcurrentQueue）
    │   └── 软上限检查：超过 MaxQueueSize(10000) 时丢弃最旧消息
    │
    └── Interlocked.Increment 总报文计数
         │
         ▼
DispatcherTimer（50ms 批量刷新）
    │
    ▼
FlushMessages()
    │
    ├── 快速出队所有待处理消息
    │
    ├── Task.Run 后台线程合并去重
    │   ├── lock (_mergeLock)
    │   ├── _mergeDict.TryGetValue → 存在则更新计数/数据/时间戳
    │   └── 不存在 → 加入 toAdd 列表 + 写入字典
    │
    └── Dispatcher.Invoke UI 线程
        ├── Messages.AddRange(toAdd) 批量添加（仅1次 Reset 通知）
        ├── 维护上限（MaxMessages=10000，超出用 RemoveRangeBatch 移除最早）
        └── 更新 FilterCount
```

**设计亮点**：
- **生产者-消费者分离**：接收线程只入队，不阻塞
- **批量刷新**：50ms 间隔批量处理，减少 UI 线程压力
- **合并去重**：相同 CAN ID 的报文只保留最新一条 + 计数，避免列表膨胀
- **队列软上限**：防止高负载时内存溢出
- **虚拟化**：DataGrid 启用行/列虚拟化 + 回收模式

### 3.5 报文发送流程

#### 单次发送模式

```
用户点击"单次发送"
    │
    ▼
SendMessageAsync()
    │
    ├── 总线状态检查（未开启则警告）
    │
    ├── 参数解析
    │   ├── ParseHexId(SendId) → uint
    │   ├── ParseHexData(SendData) → byte[]
    │   ├── DLC 归一化（不足补0，超出截断）
    │   └── 帧类型判断（STD/FD）
    │
    ├── FD 校验（未开启 FD 则阻止发送 FD 帧）
    │
    ├── 构建 CanMessage
    │
    ├── _canManager.SendAsync(message) → 入队发送
    │
    ├── 成功 → 将 TX 报文也加入显示队列
    │
    └── 失败 → 日志警告
```

#### 周期发送模式

```
用户点击"开始周期"
    │
    ▼
StartPeriodicAsync()
    │
    ├── 周期校验（<10ms 则重置为 100ms）
    │
    ├── 创建 PeriodicTimer（.NET 6+）
    │   └── 串行化重入：上一 tick 未完成则不触发下一 tick
    │
    ├── RunPeriodicAsync(ct) 后台循环
    │   └── while (WaitForNextTickAsync(ct))
    │       └── await SendMessageAsync()
    │           └── 单次失败 → Warn 日志，不终止循环
    │
    └── 通知 IsPeriodicRunning 变更
```

**设计亮点**：使用 `PeriodicTimer` 替代 `System.Threading.Timer`，避免回调重入导致硬件缓冲区溢出。

### 3.6 报文筛选流程

```
用户设置筛选条件 → 点击"应用筛选"
    │
    ▼
ApplyFilter()
    │
    ├── 解析筛选参数（ID范围、通道、方向）
    │
    ├── 判断是否为默认值（全通道、全ID、双向）
    │   │
    │   ├── 是默认值 → 清除筛选
    │   │   ├── _messageView.Filter = null
    │   │   ├── _filteredChannel = -1
    │   │   └── FilterCount = Messages.Count
    │   │
    │   └── 非默认值 → 应用筛选
    │       ├── 快照筛选条件到 _filteredXXX 字段
    │       ├── 设置 _messageView.Filter = PassFilterModel
    │       ├── 刷新视图
    │       └── 计算 FilterCount
    │
    └── 记录筛选日志
```

**关键点**：筛选使用"快照"模式，点击"应用筛选"时才生效，避免输入过程中实时筛选导致卡顿。

### 3.7 页面销毁流程

```
用户导航离开 / ViewModel 销毁
    │
    ▼
Destroy()
    │
    ├── 取消并释放硬件切换 CTS
    │
    ├── 停止周期发送（StopPeriodic）
    │
    ├── 断开总线（fire-and-forget 异步，避免 UI 死锁）
    │   └── 本地状态同步清理（不等待硬件断开完成）
    │
    ├── 注销观察者（DetachMessageObserver）
    │   ├── 停止批量刷新定时器
    │   ├── 停止超时清除定时器
    │   ├── _canManager.DetachObserver
    │   └── 释放 _receiveCts
    │
    ├── 停止速率统计（StopRateCounter）
    │
    └── 清空报文列表（ClearItemsBatch）
```

**设计亮点**：使用 `Task.Run` + fire-and-forget 模式断开总线，避免 UI 线程死锁。

---

## 四、XAML 视图结构分析

### 4.1 整体布局

```
UserControl (Background=#F5F7FA)
└── Grid (3 行)
    ├── Row 0: 顶部工具栏 (Auto Height)
    │   └── Border (圆角卡片) 内含 Grid (14 列)
    │       ├── DriverType ComboBox (MaterialComboBoxStyle)
    │       ├── TSMaster 按钮组 (ToggleButtonGroupLeft + Right)
    │       ├── Channel ComboBox
    │       ├── Baudrate ComboBox
    │       ├── FD Baudrate ComboBox
    │       ├── Spacer
    │       ├── Canfd ToggleButton (ToolbarToggleButtonStyle)
    │       └── BRS ToggleButton (ToolbarToggleButtonStyle)
    │
    ├── Row 1: 统计信息 + Bus 开关 (Auto Height)
    │   └── Border (圆角卡片) 内含 Grid (3 列)
    │       ├── Bus On/Off 按钮 (CanBusButtonStyle)
    │       ├── Spacer
    │       └── 统计信息 Grid (筛选数 + 速率)
    │
    └── Row 2: 主内容区 (*)
        └── Grid (2 列)
            ├── 左侧: DataGrid (虚拟化报文列表, 9 列)
            └── 右侧: 面板区 (280px 固定宽度)
                └── ScrollViewer
                    ├── 报文发送面板 (可折叠)
                    │   ├── Header (PanelHeaderStyle) + 箭头
                    │   └── 内容区
                    │       ├── ID / DLC 行
                    │       ├── Channel(±) / FrameType 行
                    │       ├── Period(±) / TriggerMode 行
                    │       ├── Data 输入 (HexByteInputBehavior)
                    │       └── 统一发送按钮 (动态文字)
                    │
                    └── 报文筛选面板 (可折叠)
                        ├── Header (PanelHeaderStyle) + 箭头
                        └── 内容区
                            ├── Start ID ~ End ID
                            ├── Channel(±) / Direction
                            └── 条件筛选按钮
```

### 4.2 DataGrid 列定义与 CanMessageModel 映射

| 列头 | 宽度 | 绑定属性 | 列类型 | CanMessageModel 属性 |
|------|------|----------|--------|---------------------|
| 时间戳 | 130 | `Timestamp` | DataGridTextColumn | `string Timestamp` |
| 计数 | 80 | `Count` | DataGridTextColumn | `uint Count` |
| 标识符 | 80 | `Identifier` | DataGridTextColumn | `string Identifier` |
| 通道 | 50 | `Channel` | DataGridTextColumn | `int Channel` |
| 方向 | 50 | `Direction` | DataGridTextColumn | `CanDirectionType Direction` |
| 帧类型 | 70 | `FrameTypeDisplay` | DataGridTextColumn | `string FrameTypeDisplay` |
| DLC | 50 | `Length` | DataGridTextColumn | `int Length` |
| BRS | 50 | `BrsDisplay` | DataGridTextColumn | `string BrsDisplay` |
| 原始数据 | `*` | `RawData` | DataGridTemplateColumn | `string RawData` (Consolas, Warp) |

**说明**：`RawData` 列使用 `DataGridTemplateColumn`（而非 TextColumn），以支持 Consolas 等宽字体 + 自动换行。

### 4.3 虚拟化配置

```xml
EnableRowVirtualization="True"
EnableColumnVirtualization="True"
VirtualizingPanel.IsVirtualizing="True"
VirtualizingPanel.VirtualizationMode="Recycling"
VirtualizingPanel.IsVirtualizingWhenGrouping="True"
```

五重虚拟化保障，确保万级报文列表流畅渲染。外部 DataGrid 外观由 [DataGridStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/DataGridStyles.xaml) 中的 `MaterialDataGridStyle` 统一控制。

---

## 五、样式分析

### 5.1 本地样式（14 个，定义于 CanToolView.xaml UserControl.Resources）

| 样式名称 | TargetType | 用途 | BasedOn | 评估 |
|----------|------------|------|---------|------|
| `ToolbarLabelStyle` | TextBlock | 工具栏标签 | - | ✅ 简洁 |
| `ToolbarToggleButtonStyle` | ToggleButton | CAN FD/BRS 开关 | - | ✅ 现代滑块，Track+Thumb 动画 |
| `ToolbarActionButtonStyle` | Button | 主操作按钮 | - | ✅ 蓝(#0078D4)实色 + Hover/Pressed/Disabled 三级 |
| `ToolbarIconButtonStyle` | Button | 图标按钮 | - | ✅ 蓝描边 + Hover/Pressed/Disabled 三级 |
| `ToolbarButtonGroupLeftStyle` | Button | TSMaster 按钮左 | ToolbarActionButtonStyle | ✅ Material 填充，左侧圆角 5px |
| `ToolbarButtonGroupRightStyle` | Button | TSMaster 按钮右 | ToolbarIconButtonStyle | ✅ Material 填充+分隔线，右侧圆角 5px |
| `PanelHeaderStyle` | Border | 面板折叠头部 | - | ✅ 统一背景 #EBEDF3 |
| `PanelTextBoxStyle` | TextBox | 面板输入框 | - | ✅ 底部线条风格，Hover/Focus 蓝 |
| `PanelComboBoxStyle` | ComboBox | 面板下拉框 | - | ✅ 底部线条+TogggleButton+Popup+ItemContainer |
| `PanelSmallButtonStyle` | Button | +/- 微调按钮 | - | ✅ 三态反馈 |
| `PanelButtonBaseStyle` | Button | 面板按钮基类 | - | ✅ 统一模板，透明度反馈 |
| `PanelPrimaryButtonStyle` | Button | 主按钮（绿） | PanelButtonBaseStyle | ✅ 绿(#00A86B) |
| `PanelSecondaryButtonStyle` | Button | 次要按钮 | PanelButtonBaseStyle | ✅ 浅绿描边(#B8E6D5) |
| `CanBusButtonStyle` | Button | Bus 开关 | - | ✅ AccentLine 底部反馈 |

### 5.2 外部样式依赖

| 样式 Key | 来源文件 | 用途 | 加载方式 |
|----------|----------|------|----------|
| `MaterialComboBoxStyle` | [Styles/ComboBoxStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/ComboBoxStyles.xaml#L43) | 工具栏 4 个下拉框 | App.xaml MergedDictionaries |
| `MaterialDataGridStyle` | [Styles/DataGridStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/DataGridStyles.xaml#L172) | 报文 DataGrid 主样式 | App.xaml MergedDictionaries |
| `MaterialDataGridRowStyle` | [Styles/DataGridStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/DataGridStyles.xaml#L53) | DataGrid 行样式 | App.xaml MergedDictionaries |
| `MaterialDataGridCellStyle` | [Styles/DataGridStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/DataGridStyles.xaml#L83) | DataGrid 单元格样式 | App.xaml MergedDictionaries |
| `MaterialDataGridColumnHeaderStyle` | [Styles/DataGridStyles.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Styles/DataGridStyles.xaml#L122) | DataGrid 列头样式 | App.xaml MergedDictionaries |
| `IconFont` | [App.xaml](file:///d:/OHB/ToolKitHMI/ToolKitHMI/App.xaml#L17) | Segoe MDL2 Assets 图标字体 | App.xaml 直接定义 |

**MaterialComboBoxStyle 关键参数**：高度 32px，圆角顶部边框，底部 2px 强调线（默认 #BDBDBD，焦点 #1976D2），填充色 #F5F5F5。

**MaterialDataGrid 系列**：列头底色 `#47B0F0` 白字，行悬停 `#F5F5F5`，选中左侧 3px 蓝色竖条，单元格 Padding `12,4`。

### 5.3 样式冗余分析

**[低] ToolbarButtonGroupLeftStyle / ToolbarButtonGroupRightStyle 重复模板**

两个样式虽然基于不同的基础样式，但 ControlTemplate 结构高度相似：
- 都包含 `BtnBorder` + `AccentLine` + `ContentPresenter`
- 都有相同的 IsMouseOver/IsPressed/IsEnabled 触发器

**优化建议**：提取公共模板到独立 Style，通过圆角属性差异化左右按钮。

**[低] PanelComboBoxStyle 与 MaterialComboBoxStyle 并存**

View 内部定义了一个 `PanelComboBoxStyle`（底部线条风格），而工具栏使用外部的 `MaterialComboBoxStyle`（填充式）。两者视觉风格不同，但功能重叠。

**说明**：这是有意为之——发送/筛选面板内部使用底部线条风格，工具栏使用填充式风格，视觉上有场景区分。

---

## 六、转换器分析

### 6.1 BoolToVisibilityConverter

- **文件**：[Converters/BoolToVisibilityConverter.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Converters/BoolToVisibilityConverter.cs)
- **逻辑**：`true → Visible`，`false → Collapsed`
- **单例**：`BoolToVisibilityConverter.Instance`
- **使用位置**：
  - TSMaster 按钮组显隐（`IsTosunSelected`）
  - 发送面板内容显隐（`IsSendPanelExpanded`）
  - 筛选面板内容显隐（`IsFilterPanelExpanded`）

### 6.2 BoolToBusForegroundConverter

- **文件**：[Converters/BoolToBusForegroundConverter.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Converters/BoolToBusForegroundConverter.cs)
- **逻辑**：`true(Bus On) → Red(#F11336)`，`false → Green(#1CAF50)`
- **单例**：`BoolToBusForegroundConverter.Instance`
- **使用位置**：Bus 按钮文字 `Foreground`

### 6.3 BoolToBusTextConverter

- **文件**：[Converters/BoolToBusTextConverter.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Converters/BoolToBusTextConverter.cs)
- **逻辑**：`true → "Bus Off"`，`false → "Bus On"`（语义反转：IsBusOn=true 时显示"Bus Off"表示点击将关闭）
- **单例**：`BoolToBusTextConverter.Instance`
- **使用位置**：Bus 按钮文字 `Text`

---

## 七、行为（Behavior）分析

### 7.1 HexByteInputBehavior

- **文件**：[Behaviors/HexByteInputBehavior.cs](file:///d:/OHB/ToolKitHMI/ToolKitHMI/Behaviors/HexByteInputBehavior.cs)
- **类型**：`Behavior<TextBox>`
- **功能**：
  1. 禁用 IME（`InputMethod.SetIsInputMethodEnabled`），防止中文/日文输入
  2. 输入过滤：仅允许 `0-9`、`A-F`、`a-f`、空格、换行
  3. 自动格式化：每两个 hex 字符自动加空格分隔
  4. Ctrl+V 自定义粘贴：仅保留 hex 字符并格式化
  5. 字节数上限：`MaxBytes` 属性，本文配置为 64
- **使用位置**：发送面板 Data 输入框（支持多行）

---

## 八、交互行为分析

### 8.1 面板折叠/展开

发送面板和筛选面板通过 `ToggleSendPanelCommand` / `ToggleFilterPanelCommand` 控制展开状态：
- Header Border 绑定 `MouseLeftButtonDown` 事件（通过 `Interaction.Triggers`）
- 箭头 TextBlock 通过 DataTrigger 切换 `▶` / `▼`
- 内容区 Border 通过 `BoolToVisibilityConverter` 控制显隐

### 8.2 统一发送按钮动态文字

通过 `MultiDataTrigger` 根据 `SendTriggerMode` + `IsPeriodicRunning` 的组合决定显示文字：

| SendTriggerMode | IsPeriodicRunning | 按钮文字 | 样式 |
|-----------------|-------------------|----------|------|
| Manual | - | "单次发送" | PanelPrimaryButtonStyle |
| Cycle | False | "开始周期" | PanelPrimaryButtonStyle |
| Cycle | True | "停止周期" | PanelSecondaryButtonStyle |

### 8.3 加减按钮（Channel / Period / FilterChannel）

- Channel ±1 步进（0~15）
- Period ±50 步进（50~1000）
- FilterChannel ±1 步进（0~15）

### 8.4 TSMaster 按钮组消抖

`OpenTMasterCommand` 内置 1 秒消抖（`_lastOpenGuiClickMs`），防止快速双击导致重复打开 TSMaster GUI。

---

## 九、属性绑定完整性

**所有绑定均在 ViewModel 中完整实现**：

| 绑定属性 | ViewModel 属性/命令 | 状态 |
|----------|---------------------|------|
| `DriverTypes` | `DriverTypes` | ✅ |
| `SelectedDriverType` | `SelectedDriverType` | ✅ |
| `CanChannels` | `CanChannels` | ✅ |
| `SelectedCanChannel` | `SelectedCanChannel` | ✅ |
| `CanBaudrates` | `CanBaudrates` | ✅ |
| `SelectedCanBaudrate` | `SelectedCanBaudrate` | ✅ |
| `CanfdBaudrates` | `CanfdBaudrates` | ✅ |
| `SelectedCanfdBaudrate` | `SelectedCanfdBaudrate` | ✅ |
| `CanfdSupported` | `CanfdSupported` | ✅ |
| `BrsEnabled` | `BrsEnabled` | ✅ |
| `IsTosunSelected` | `IsTosunSelected` | ✅ |
| `ToggleBusCommand` | `ToggleBusCommand` | ✅ |
| `OpenTMasterCommand` | `OpenTMasterCommand` | ✅ |
| `RefreshTosunMappingsCommand` | `RefreshTosunMappingsCommand` | ✅ |
| `CanBusRunStopIcon` | `CanBusRunStopIcon` | ✅ |
| `IsBusOn` | `IsBusOn` | ✅ |
| `Messages` | `Messages` | ✅ |
| `FilterCount` | `FilterCount` | ✅ |
| `MessageRate` | `MessageRate` | ✅ |
| `IsSendPanelExpanded` | `IsSendPanelExpanded` | ✅ |
| `IsFilterPanelExpanded` | `IsFilterPanelExpanded` | ✅ |
| `ToggleSendPanelCommand` | `ToggleSendPanelCommand` | ✅ |
| `ToggleFilterPanelCommand` | `ToggleFilterPanelCommand` | ✅ |
| `SendId` | `SendId` | ✅ |
| `SendDlc` | `SendDlc` | ✅ |
| `SendChannel` | `SendChannel` | ✅ |
| `SendPeriod` | `SendPeriod` | ✅ |
| `SendTriggerMode` | `SendTriggerMode` | ✅ |
| `SendFrameType` | `SendFrameType` | ✅ |
| `SendData` | `SendData` | ✅ |
| `TriggerModes` | `TriggerModes` | ✅ |
| `FrameTypes` | `FrameTypes` | ✅ |
| `DlcOptions` | `DlcOptions` | ✅ |
| `IncreaseChannelCommand` | `IncreaseChannelCommand` | ✅ |
| `DecreaseChannelCommand` | `DecreaseChannelCommand` | ✅ |
| `IncreasePeriodCommand` | `IncreasePeriodCommand` | ✅ |
| `DecreasePeriodCommand` | `DecreasePeriodCommand` | ✅ |
| `ToggleSendCommand` | `ToggleSendCommand` | ✅ |
| `IsPeriodicRunning` | `IsPeriodicRunning` | ✅ |
| `FilterIdStart` | `FilterIdStart` | ✅ |
| `FilterIdEnd` | `FilterIdEnd` | ✅ |
| `FilterChannel` | `FilterChannel` | ✅ |
| `FilterDirection` | `FilterDirection` | ✅ |
| `DirectionOptions` | `DirectionOptions` | ✅ |
| `IncreaseFilterChannelCommand` | `IncreaseFilterChannelCommand` | ✅ |
| `DecreaseFilterChannelCommand` | `DecreaseFilterChannelCommand` | ✅ |
| `ApplyFilterCommand` | `ApplyFilterCommand` | ✅ |

**结论**：XAML 中的所有属性绑定和命令绑定在 ViewModel 中均有完整实现，无缺失。

---

## 十、功能缺陷分析

### 10.1 [中] MergeKey 使用字符串拼接，GC 压力较大

**位置**：[CanToolViewModel.cs:791](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L791)

```csharp
model.MergeKey = $"{message.Channel}|{message.Id:X3}|{(int)message.Direction}";
```

**问题**：每条报文都生成一个字符串作为字典键，高频场景下（如 1000 msg/s）会产生大量临时字符串，增加 GC 压力。

**修复建议**：使用值类型 `(int channel, uint id, CanDirectionType dir)` 作为键，或自定义 `struct` 实现 `IEquatable`。

### 10.2 [低] CleanupStaleMessages 两次遍历 Messages 集合

**位置**：[CanToolViewModel.cs:1404-1421](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L1404-L1421)

```csharp
var staleMessages = Messages.Where(m => m.LastUpdated < threshold).ToList();  // 第一次遍历
// ...
for (int i = Messages.Count - 1; i >= 0; i--)  // 第二次遍历
{
    if (Messages[i].LastUpdated < threshold)
        Messages.RemoveAt(i);
}
```

**问题**：先 `Where().ToList()` 收集超时报文，再倒序遍历移除，对同一集合遍历了两次。

**修复建议**：直接倒序遍历一次，边判断边移除边清理字典。

### 10.3 [低] 筛选逻辑重复（PassFilter / PassFilterModel）

**位置**：[CanToolViewModel.cs:965-975](file:///d:/OHB/ToolKitHMI/ToolKitHMI/ViewModels/CanToolViewModel.cs#L965-L975)

两个方法逻辑几乎相同，但参数类型不同：
- `PassFilter(CanMessage)` — 接收时过滤
- `PassFilterModel(CanMessageModel)` — CollectionView 过滤

**修复建议**：提取公共过滤方法：

```csharp
private bool PassFilterCore(int channel, uint id, CanDirectionType direction)
{
    if (_filteredChannel >= 0 && _filteredChannel != channel) return false;
    if (id < _filteredIdStart || id > _filteredIdEnd) return false;
    if (_filteredDirection == CanDirectionType.Rx && direction != CanDirectionType.Rx) return false;
    if (_filteredDirection == CanDirectionType.Tx && direction != CanDirectionType.Tx) return false;
    return true;
}
```

### 10.4 [低] ToolbarButtonGroupLeft/RightStyle 重复模板

见 §5.3 冗余分析。

---

## 十一、边界处理与异常分析

### 11.1 边界处理完整性

| 边界场景 | 处理方式 | 状态 |
|----------|----------|------|
| **队列溢出** | MaxQueueSize=10000，丢弃最旧消息 | ✅ |
| **报文数量上限** | MaxMessages=10000，超出 RemoveRangeBatch | ✅ |
| **周期发送下限** | <10ms 自动重置为 100ms | ✅ |
| **DLC 归一化** | 不足补0x00，超出截断 | ✅ |
| **CAN FD DLC 编码** | DlcToByteLength 映射 9-15 → 12-64 字节 | ✅ |
| **FD 帧发送校验** | 未开启 FD 时阻止发送 FD 帧 | ✅ |
| **快速硬件切换** | CTS 取消上一次未完成操作 | ✅ |
| **发送数据为空** | 日志警告，跳过发送 | ✅ |
| **Hex 输入非 hex 字符** | HexByteInputBehavior 拦截 | ✅ |
| **Hex 输入超长** | MaxBytes=64 限制 | ✅ |
| **TSMaster 按钮连击** | 1 秒消抖 | ✅ |

### 11.2 异常处理完整性

| 场景 | 处理方式 | 状态 |
|------|----------|------|
| **OnMessageReceived** | try/catch 隔离，记录日志，不中断观察者链 | ✅ |
| **总线连接失败** | catch CanServiceException，记录错误码 | ✅ |
| **总线断开异常** | catch 记录警告，finally 确保清理 | ✅ |
| **周期发送单次失败** | catch 记录警告，继续循环 | ✅ |
| **硬件切换失败** | catch 记录日志，不影响 UI | ✅ |
| **Destroy 异常** | try/catch 包裹整个流程 | ✅ |

### 11.3 资源释放完整性

| 资源类型 | 释放位置 | 状态 |
|----------|----------|------|
| **硬件切换 CTS** | Destroy() | ✅ |
| **周期发送 Timer** | StopPeriodic() | ✅ |
| **周期发送 CTS** | StopPeriodic() | ✅ |
| **报文观察者** | DetachMessageObserver() | ✅ |
| **批量刷新定时器** | DetachMessageObserver() | ✅ |
| **超时清除定时器** | DetachMessageObserver() | ✅ |
| **接收 CTS** | DetachMessageObserver() | ✅ |
| **速率统计 Timer** | StopRateCounter() | ✅ |
| **报文列表** | Destroy() → ClearItemsBatch() | ✅ |

---

## 十二、优化方向

### 12.1 [中] 报文模型优化：使用值类型键减少 GC

**现状**：`MergeKey` 是字符串，每条新报文都分配一个字符串对象。

**优化方案**：

```csharp
private readonly struct MessageKey : IEquatable<MessageKey>
{
    public int Channel { get; }
    public uint Id { get; }
    public CanDirectionType Direction { get; }
    
    public bool Equals(MessageKey other) => 
        Channel == other.Channel && Id == other.Id && Direction == other.Direction;
    
    public override int GetHashCode() => 
        HashCode.Combine(Channel, Id, Direction);
}

private readonly ConcurrentDictionary<MessageKey, CanMessageModel> _mergeDict = new();
```

**收益**：高频场景下减少 GC 压力，提升性能。

### 12.2 [低] 引入 Rx (Reactive Extensions) 简化事件流

**现状**：报文接收使用 `ConcurrentQueue` + `DispatcherTimer` + `Task.Run` 的组合，逻辑分散在多个方法中。

**优化方案**：使用 `IObservable<CanMessage>` + `System.Reactive` 操作符：

```csharp
_messageSubscription = _canManager.Messages
    .Where(msg => PassFilter(msg))
    .Buffer(TimeSpan.FromMilliseconds(50))
    .ObserveOn(DispatcherScheduler.Current)
    .Subscribe(batch => FlushBatch(batch));
```

**收益**：声明式代码，更易读易维护；内置背压、节流、窗口等操作符；减少手动队列和定时器管理。

### 12.3 [低] 筛选逻辑统一

**现状**：`PassFilter` 和 `PassFilterModel` 逻辑重复。

**优化方案**：提取公共核心方法（见 10.3）。

### 12.4 [低] 可观测性增强

**现状**：只暴露了 `MessageRate` 和 `FilterCount`。

**优化建议**：新增以下指标：
- `TotalMessageCount` — 总接收报文数
- `DroppedMessageCount` — 队列满丢弃数
- `BusLoad` — 总线负载率

---

## 十三、代码质量评价

### 13.1 优点

| 维度 | 评价 | 说明 |
|------|------|------|
| **架构分层** | ✅ 优秀 | ViewModel 只依赖 `ICanServiceManager` 接口，完全解耦硬件实现 |
| **线程安全** | ✅ 优秀 | 使用 `ConcurrentQueue`、`Interlocked`、`lock` 正确处理并发 |
| **性能优化** | ✅ 优秀 | 批量刷新、合并去重、虚拟化、限流机制都考虑到了 |
| **异常处理** | ✅ 良好 | 主要流程有 try/catch，边缘场景也有覆盖 |
| **资源管理** | ✅ 优秀 | Destroy 中正确释放所有资源，无明显泄漏 |
| **可维护性** | ✅ 良好 | 方法职责单一，命名清晰，注释充分 |
| **视图绑定** | ✅ 完整 | XAML 中所有绑定在 ViewModel 中均有实现 |
| **样式体系** | ✅ 完善 | 14 个本地样式 + 外部 Material 样式，交互状态完整 |

### 13.2 技术栈亮点

1. **PeriodicTimer** — 替代传统 Timer，避免回调重入
2. **ConcurrentQueue + DispatcherTimer** — 经典生产者-消费者批量刷新模式
3. **合并去重字典** — 相同 ID 报文只保留最新，减少 UI 压力
4. **CollectionView 筛选快照** — 避免输入过程中实时筛选卡顿
5. **竞态保护（CTS）** — 快速切换硬件时取消上一次操作
6. **fire-and-forget 销毁** — 避免 UI 线程死锁
7. **BatchObservableCollection** — 批量添加/移除仅触发 1 次 Reset 通知，支持嵌套批量操作
8. **HexByteInputBehavior** — 专用 hex 输入行为，禁用 IME + 自动格式化 + 自定义粘贴
9. **Prism 导航生命周期** — `INavigationAware` + `IDestructible` + `IRegionMemberLifetime` 完整支持

---

## 十四、修正策略优先级

| 优先级 | 问题 | 修复工作量 | 预期收益 |
|--------|------|-----------|---------|
| 🟡 中 | MergeKey 字符串 GC 压力 | 中 | 极端场景性能 |
| 🟢 低 | CleanupStaleMessages 两次遍历 | 小 | 微优化 |
| 🟢 低 | 筛选逻辑重复 | 小 | 代码可维护性 |
| 🟢 低 | ToolbarButtonGroupLeft/RightStyle 重复模板 | 小 | 代码可维护性 |
