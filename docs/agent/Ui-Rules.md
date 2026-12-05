# WPF 页面规则

## 十三、XAML / View 层规范

### 13.1 数据绑定（P2）

- 绑定模式按语义选择：源不变用 `OneTime`，只读展示用 `OneWay`，仅用户可编辑控件用 `TwoWay`；只读展示场景显式写出 `Mode=OneWay`。
- 只绑定 ViewModel 公共属性，禁止绑定 code-behind 字段/方法。
- 用 `FallbackValue` / `TargetNullValue` 处理占位显示，避免绑定错误输出。

### 13.2 样式与资源（P3）

- 全局样式、颜色、尺寸、间距统一放 `Styles/` 并以资源键引用，避免多处硬编码。
- 页面级样式仅在无复用价值时内联。

### 13.3 转换器（P3）

- 转换器集中在 `Converters/`，实现必须无状态。
- 同一转换逻辑在第三处复用时才抽 `IValueConverter`；1–2 处优先在 VM 暴露计算属性。
- 转换器异常返回 `Binding.DoNothing` / `DependencyProperty.UnsetValue`，不得向上传播。

### 13.4 code-behind 约束（P1）

- code-behind 只允许纯 UI 行为：焦点控制、动画、视觉状态切换、AttachedProperty/Behavior 注册；拖拽等事件若承载业务动作，按 §13.5.1 路由到 VM 命令。
- 禁止在 code-behind 中编写业务逻辑、IO、硬件操作；事件处理器只转调 VM 命令。

### 13.5 MVVM 约束（P1）

#### 13.5.1 事件 → Command

- 禁止在 XAML 中直接挂接 `Click=` / `Checked=` / `TextChanged=` / `SelectionChanged=` 到 code-behind 方法。
- 按钮/菜单用 `Command` + `CommandParameter`；选择/文本变更用 `TwoWay` 绑定到 VM 属性。
- 承载业务动作的事件交互（Drop、KeyDown 等）用 `Microsoft.Xaml.Behaviors.Wpf` 的 `EventTrigger` + `InvokeCommandAction` 路由到 VM 命令；纯视觉反馈可在 code-behind 处理（§13.4）。

#### 13.5.2 禁止 `x:Name` 充当状态/逻辑通道

- 禁止 ViewModel/Service 通过 `FindName`、名称强转或 View 接口访问控件字段。
- code-behind 禁止用 `x:Name` 读写控件属性作为逻辑输入/输出；改用绑定、`Style.Triggers` / `DataTrigger` 或 `IValueConverter`。
- 纯 UI 引用（模板部件、`ElementName`、一次性焦点目标、Behavior 内部访问）允许，但不得把控件引用传给 VM。

#### 13.5.3 弹窗/对话框

- 禁止 View 层直接 `new DialogWindow()` + `ShowDialog()`，也禁止 code-behind 处理对话框业务结果。
- 弹窗通过 `IDialogService`、`Interaction.TriggerAction`/`DialogHost` 或 `IEventAggregator` 解耦；结果回调走 VM 命令。
- 若仓内尚无 `IDialogService`，新增弹窗必须先落地该抽象或采用事件/交互方式。

#### 13.5.4 零硬编码（P2）

- 颜色、尺寸、间距、字体走 `Styles/*.xaml` 资源；枚举/选项集合由 VM 暴露，禁止 XAML 硬编码 `ComboBoxItem`。
- 提示文本由 VM 计算属性或资源输出；CAN ID、超时、批大小等业务常量放在 Service 层常量或配置中。
- 字符串拼接等可单测逻辑放在 VM/Model，不放在 code-behind 或 XAML Converter 之外。

### 13.6 列表与虚拟化（P3）

- 大数据量列表使用 `VirtualizingWrapPanel`；`ItemTemplate` 保持简单，复杂逻辑下沉 VM。

## 十四、Prism 使用细则

### 14.1 Region 导航（P1）

- 页面通过 `regionManager.RequestNavigate` 进入；VM 实现 `INavigationAware` 接收参数并感知离开。
- 页面间传参经 `NavigationParameters`，禁止 VM 之间直接持有引用。
- `IsNavigationTarget` 返回 true 复用实例时，必须确保 `OnNavigatedTo` 能完整刷新状态。

### 14.2 EventAggregator（P2）

- 跨 VM/模块通信使用 `IEventAggregator`；事件类按域归位（`Models/{域}/` 或 `Models/`），禁止散放在 `ViewModels/`。
- 订阅与退订必须配对：在 `OnNavigatedFrom` / `Destroy` 中退订。
- 事件载体为不可变 record/class；订阅回调内异常自行捕获，不中断发布方。

### 14.3 命令（P1）

- 命令属性只读；用 `DelegateCommand` / `DelegateCommand<T>` + `CanExecute` 控制可用性，状态变化后调用 `RaiseCanExecuteChanged`。
- 异步命令体必须经 `AsyncCommandGuard.RunAsync` 包裹（或等价的完整 try-catch），禁止异常逃逸到 UI 线程。
- 破坏性操作（`0x11`/`0x14`/`0x2E`/`0x28`/`0x31`/`0x85`）必须二次确认，默认焦点在“取消”，禁止回车直接执行；确认框展示影响与不可恢复性（联动 Uds §8.11）。

## 十九、新增页面（View + ViewModel）固定流程

### 19.1 文件与命名约定（P1）

- 成对创建 `Views/XxxView.xaml(.cs)` 与 `ViewModels/XxxViewModel.cs`，命名满足 `XxxView` ↔ `XxxViewModel`（`ViewModelLocator.AutoWireViewModel` 依赖此约定）。
- 页面专属模型放 `Models/`，不放进 VM 同文件。

### 19.2 View 要点（P1）

- 根元素设置 `prism:ViewModelLocator.AutoWireViewModel="True"`。
- View 构造函数只留 `InitializeComponent()`；禁止在 code-behind `new` ViewModel。

### 19.3 ViewModel 要点（P1）

- 按 Engineering §1.4 实现 `BindableBase`、`INavigationAware`、`IDestructible`、`IRegionMemberLifetime`；`KeepAlive` 按 Engineering §1.5 判定。
- 需要日志的 VM 必须构造注入 `ILogService`；禁止 `new LogService()`、`Debug/Trace/Console.WriteLine`（Engineering §5.4）。
- `KeepAlive=false` 页面的异步续体必须做代际校验（Quality §11.3），并在 `OnNavigatedFrom`/`Destroy` 取消令牌。

### 19.4 注册与接入（P1）

1. `App.xaml.cs.RegisterTypes` 添加 `containerRegistry.RegisterForNavigation<XxxView, XxxViewModel>();`
2. `SidebarViewModel` 菜单集合添加 `MenuItemModel { TargetView = nameof(XxxView), ... }`。
3. 创建 `docs/views/XxxView-View.md`（Quality §16）。

### 19.5 完成自检（P1）

- [ ] View/VM 命名配对，`AutoWireViewModel` 已设置。
- [ ] 需要日志的 VM 已构造注入 `ILogService`；`RegisterForNavigation` 与侧边栏菜单两处登记齐全。
- [ ] KeepAlive 已判定；`KeepAlive=false` 页面有代际守卫。
- [ ] 页面文档已创建；编译零警告，页面可导航。
