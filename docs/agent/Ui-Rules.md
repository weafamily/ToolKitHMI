# WPF 页面规则

## 十三、XAML / View 层规范

### 13.1 数据绑定 🔴

- 绑定模式优先级：`OneTime`（源不变）> `OneWay`（只读展示）> `TwoWay`（仅用户可编辑控件）；模式由**可编辑语义**决定，性能仅作次要权衡（高频刷新场景避免 `TwoWay`，防止 setter 递归与校验抖动）
- **省略 `Mode` 时不存在全局默认值**——实际模式由目标依赖属性的元数据决定：
  - 默认 `TwoWay`：仅「用户可编辑值」类属性，如 `TextBox.Text`、`ToggleButton.IsChecked`、`Selector.SelectedItem`/`SelectedValue`、`Slider.Value`、`DatePicker.SelectedDate`
  - 默认 `OneWay`：其余绝大多数属性，如 `TextBlock.Text`、`ItemsSource`、`IsEnabled`、`Visibility`、`Content`、`DataTrigger.Binding`
  - 只读展示场景**必须显式写出** `Mode=OneWay`，避免读者误判实际模式
- 只绑定 ViewModel 公共属性；**禁止**绑定 code-behind 字段/方法
- `FallbackValue`/`TargetNullValue` 用于占位显示，避免 UI 出现空白/绑定错误输出

### 13.2 样式与资源 🟡

- 全局样式、主题资源统一放 `Styles/` 目录；页面级样式仅在确无复用价值时内联
- 颜色、尺寸、间距等魔法值必须提取为资源（`x:Key`），禁止在多处硬编码
- 资源字典按功能域拆分，`App.xaml` 合并入口保持精简

### 13.3 转换器 🟡

- 转换器集中在 `Converters/` 目录，实现必须无状态
- 同一转换逻辑在**第三处**复用时才抽 `IValueConverter`（Rule of Three）；1–2 处优先在 VM 暴露计算属性
- 转换器抛异常必须返回 `Binding.DoNothing` / `DependencyProperty.UnsetValue`，不得向上传播

### 13.4 code-behind 约束 🔴

- code-behind 只允许纯 UI 行为：焦点控制、动画、拖拽事件、视觉状态切换
- **禁止**在 code-behind 中编写业务逻辑、IO、硬件操作——一律归属 ViewModel
- 事件处理器保持最小化，转调 VM 命令；视图生命周期钩子（Loaded/Unloaded）只做 UI 资源操作

### 13.5 MVVM 纯绑定 + 零硬编码 🔴

> 核心原则：**View 是 VM 状态的纯投影**。View 层（XAML + code-behind）不得承载可被单元测试的逻辑，
> 不得嵌入任何"魔法"常量、字符串、业务分支判断；所有交互走 Command 绑定、所有状态走 Property 绑定、
> 所有列表走 ItemsSource 绑定、所有外观映射走 Style/DataTrigger/Converter。

#### 13.5.1 事件 → Command 绑定 🔴

- 🔴 **禁止 XAML 中使用 `Click=` / `SelectionChanged=` / `Checked=` / `TextChanged=` 等事件处理器
  直接挂接 code-behind 方法**；统一改用：
  - 按钮/菜单：`Command="{Binding XxxCommand}"`，如需参数加 `CommandParameter`
  - 选择/文本变更：`TwoWay` 绑定到 VM 属性，属性 setter 内触发逻辑（含 `OnNavigatedTo` 初值保护，避免递归/循环赋值）
  - 必须用事件触发的 UI 交互（如 Drop、KeyDown、右键菜单打开）：**仅允许
    `Microsoft.Xaml.Behaviors.Wpf` 的 `EventTrigger` + `InvokeCommandAction`**，
    在 XAML 内把事件路由到 VM 的 `ICommand`
- 🔴 **code-behind 仅保留 `InitializeComponent()`**（Window/UserControl），额外代码
  **仅限** AttachedProperty / Behavior 注册、`IDisposable.Dispose`、以及无任何业务分支的
  `Loaded` 一次性焦点设置；若出现 `if` / `switch` / 循环 / 字符串拼接 / 算法计算，
  一律视为业务逻辑，必须下沉到 ViewModel

#### 13.5.2 禁止 `x:Name` 充当状态/逻辑通道 🔴

> 判定原则：给控件起名（`x:Name`）本身不是问题，**用名字取到控件再读写它的状态**才是问题——
> 那等于在 View 内私自开一条绕过 VM 的隐式状态通道：不可单测，且绑定失效时无人察觉。

- 🔴 **禁止在 ViewModel/Service 中访问任何 `x:Name` 控件字段**（包括通过 FindName、
  名称强转、View 接口暴露控件）—— 破坏 MVVM 分层
- 🔴 code-behind 内部也**禁止用 `x:Name` 读写控件属性作为逻辑的输入或输出**（`TextBox.Text` /
  `TextBlock.Foreground` / `ItemsControl.ItemsSource` 等）；等价绑定写法：
  - 文本/数值：`{Binding XxxProperty, Mode=TwoWay}`
  - ItemsSource：`{Binding XxxCollection}`
  - 外观（颜色、可见性、样式切换）：`Style.Triggers` / `DataTrigger` / `IValueConverter`
- 🟡 允许的纯 UI 用途（不承载业务状态，仅作 WPF 基础设施的引用目标）：`Style`/`ControlTemplate`
  内的 `Setter TargetName`、`ElementName` 绑定、模板部件命名（如 `PART_ContentHost`）、
  `Loaded` 一次性焦点目标、以及 Behavior/AttachedProperty 内部对关联控件对象的访问——但
  **不得**把控件引用向上传递给 VM，也不得借此读写业务状态

#### 13.5.3 弹窗/对话框的打开与回调 🔴

- 🔴 **禁止 View 层（UserControl/Window）直接 `new DialogWindow()` + `ShowDialog()`**，
  也**禁止在 code-behind 中捕获 Dialog 结果并处理业务**
- 弹窗打开必须通过下列任一方式解耦（优先级从高到低）：
  1. **IDialogService 交互服务**：抽象 `IDialogService.ShowDialog<TViewModel>(params)`
     ，VM 构造注入该接口并在命令内调用，View 层通过 `ViewModelLocator` 按命名约定找到
     对应 Dialog Window 并显示
  2. **Interaction.TriggerAction + DialogHost**：在 XAML 内用
     `EventTrigger` → `ShowDialogAction`（或 MaterialDesign `DialogHost`）绑定，
     参数/结果均经过 VM 属性与 Command
  3. **IEventAggregator 弹窗事件**：VM 发布 `ShowXxxDialogEvent`，View 订阅后在
     code-behind 纯 UI 地 ShowDialog（**回调必须走 VM Command/CommandParameter**，
     code-behind 不处理结果）；订阅必须在 `OnNavigatedFrom`/`Destroy` 中退订
- 🟡 当前仓内尚未实现 `IDialogService`；新增弹窗时必须先落地该抽象或采用第 2/3 种方式，禁止在 View 层直接 `new DialogWindow()`。

#### 13.5.4 零硬编码（魔法值） 🔴

- 🔴 **禁止 XAML/C# 内散落"魔法字符串"与"魔法数值"**，所有常量必须走如下任一规范化路径：
  1. 颜色/尺寸/间距/字体 → `Styles/*.xaml` 资源（`SolidColorBrush x:Key="PrimaryBrush"`），
     引用用 `{StaticResource Xxx}`
  2. 枚举/选项集合 → 对应 `enum` 类型 + XAML `ObjectDataProvider` 绑定 / VM 暴露只读
     集合属性，**禁止 XAML 内硬编码 `ComboBoxItem Content="XXX"`**
  3. 消息文本/状态提示 → ViewModel 计算属性（可单测），或资源层 `Resx`（多语种时）
  4. CAN ID/超时时间/批大小等业务常量 → 对应 Service 层 `const int` / `readonly`
     字段 + XML 文档注释，或经 `IOptions<T>` / 配置文件注入；**禁止 `case 0x5FF:` /
     `if (timeout > 3000)` 直接出现**
  5. 十六进制图标 Unicode（如 `&#x2699;` 齿轮）→ 允许内嵌（=纯 UI 数据，非业务常量），
     但多处复用时必须抽 `Canvas/Geometry` 资源或 `IconPacks` 包
- 🔴 字符串拼接（如 `"帧 " + f + " = 0x" + id.ToString("X3")`）不得出现在 code-behind
  或 XAML Converter 以外的层——属于"可单测逻辑"，统一放在 VM 计算属性 / Model 的
  `ToString()` / 专用格式化方法

#### 13.5.5 违规判定 Checklist（Code Review 必查） 🔴

提交前逐项复核，任一命中即视为违规：
- [ ] `*.xaml.cs` 中出现 §13.5.1 许可范围（`InitializeComponent()` / `Dispose()` /
  AttachedProperty 与 Behavior 注册 / 无任何业务分支的 `Loaded` 一次性焦点设置）之外的非空方法
- [ ] `*.xaml` 中出现 `Click="` / `Checked="` / `TextChanged="` / `SelectionChanged="`
  等事件挂接
- [ ] `*.xaml.cs` 中用 `x:Name` 读写控件属性作为逻辑输入/输出（`.Text` / `.ItemsSource`
  / `.Foreground` / `.IsEnabled` 等；纯 UI 引用目标见 13.5.2 🟡 许可清单）
- [ ] 同一常量（色值、间距、帧计数、超时毫秒）在 2 处以上硬编码而未抽资源/常量
- [ ] `ComboBoxItem Content="中文选项"`、`<TextBlock Text="固定提示">` 等固定文本未经
  VM 属性或资源输出（纯 UI 装饰图标 / 静态 Label 可豁免，但业务含义文本必须绑定）

### 13.6 列表与虚拟化 🟢

- 大数据量列表使用 `VirtualizingWrapPanel`（已在依赖中），禁止关闭虚拟化（`VirtualizationMode="Standard"` 需说明理由）
- `ItemTemplate` 保持简单，复杂转换逻辑下沉 VM 或预计算模型
## 十四、Prism 使用细则

### 14.1 Region 导航 🔴

- 页面通过 `regionManager.RequestNavigate` 进入；VM 实现 `INavigationAware` 接收导航参数与感知离开
- 页面间传参经 `NavigationParameters`（键值对），**禁止** VM 之间直接持有引用
- `IsNavigationTarget` 返回 true 复用实例时，必须确保 `OnNavigatedTo` 能完整刷新状态

### 14.2 EventAggregator 🔴

- 跨 VM/模块的松耦合通信用 `IEventAggregator`；Pub/Sub 事件类按域归位——有对应域时进 `Models/{域}/`，无则平铺 `Models/`（`XxxEvent.cs`），**事件类达 3 个及以上**时才建 `Models/Events/`（受 `Directory-Structure.md` §5.3 单文件目录禁令约束）。禁止散放在 `ViewModels/`。本仓当前尚未接入事件类，首个事件类出现时按 `docs/Directory-Structure.md` §4 映射表归位
- 🔴 订阅与退订必须配对：`OnNavigatedFrom` / `Destroy` 中退订，防止内存泄漏
- 事件载体为不可变 record/class；订阅回调内异常自行捕获，不中断发布方

### 14.3 命令 🔴

- 命令属性只读，`DelegateCommand` / `DelegateCommand<T>` + `CanExecute` 控制可用性
- 🔴 异步命令体必须经 `AsyncCommandGuard.RunAsync`（`Globals/AsyncCommandGuard.cs`）包裹（等价的手写 try-catch 全覆盖亦可），**禁止**异常逃逸到 UI 线程。依据：Prism 9 的 `DelegateCommand` 仅有 `(Action)` / `(Action, Func<bool>)` 两个构造，**无 `Func<Task>` 重载**（Prism 8 的 `FromAsyncHandler` 已移除），故 `async () => await ...` 实为 async void，未捕获异常直接抛到 UI 同步上下文；守卫把该契约收敛为唯一入口，`OperationCanceledException` 与非取消异常分别落 `onCanceled` / `onFailure`
- `CanExecute` 依赖的状态变化后调用 `RaiseCanExecuteChanged`（或使用 `ObservesProperty`）
- 🔴 破坏性操作（`0x11`/`0x14`/`0x2E`/`0x28`/`0x31`/`0x85`）必须二次确认，默认焦点在“取消”，禁止回车直接执行；确认框展示影响与不可恢复性，不可恢复操作要求输入确认词或勾选“已知晓风险”（联动 Uds §8.11）。
## 十九、新增页面（View + ViewModel）固定流程

> 新增一个导航页面必须按本流程逐项完成。核心机制：Prism `ViewModelLocator` 按命名约定自动配对 View/VM，`RegisterForNavigation` 注册后 VM 由容器构造——**构造函数声明的 `ILogService`（Debug/诊断模式为 `LogService`，Release 默认为 `NullLogService`）等依赖即自动注入，VM 内禁止自建日志对象**。

### 19.1 文件与命名约定 🔴

- 文件成对创建：`Views/XxxView.xaml`（+.cs）与 `ViewModels/XxxViewModel.cs`，命名必须满足约定 `XxxView` ↔ `XxxViewModel`（`ViewModelLocator.AutoWireViewModel` 靠此约定配对）
- 每文件一个类型（1.3）；页面专属模型放 `Models/`，不放 VM 同文件

### 19.2 View（XAML）固定要点 🔴

```xml
<UserControl x:Class="Allinone.Views.XxxView"
             xmlns:prism="http://prismlibrary.com/"
             prism:ViewModelLocator.AutoWireViewModel="True">
    <!-- 绑定一律指向 VM 公共属性；code-behind 仅限纯 UI 行为（13.4） -->
</UserControl>
```

- `prism:ViewModelLocator.AutoWireViewModel="True"` 必须设置——DataContext 自动绑定为对应 VM
- View 构造函数只留 `InitializeComponent()`；**禁止**在 code-behind `new` ViewModel

### 19.3 ViewModel 标准骨架 🔴

```csharp
public class XxxViewModel : BindableBase, INavigationAware, IDestructible, IRegionMemberLifetime
{
    private readonly ILogService _log;

    // 日志包装方法（可选便利写法，非强制）：仅转发到 _log，也可直接调用 _log.Xxx(...)；
    // Debug/Release 输出差异由组合根注册的实现决定
    private void LogDebug(string message) => _log.Debug(message);
    private void LogInfo(string message) => _log.Info(message);
    private void LogWarn(string message) => _log.Warn(message);
    private void LogError(string message) => _log.Error(message);
    private void LogError(Exception ex, string message) => _log.Error(ex, message);

    public XxxViewModel(ILogService log)   // 依赖自动注入：Debug/诊断为 LogService，Release 默认为 NullLogService
    {
        ArgumentNullException.ThrowIfNull(log);
        _log = log;
        // 仅字段赋值/命令初始化/观察者注册（1.4）；禁止硬件操作与长耗时任务
    }

    public bool KeepAlive => false;        // 按 1.5 判定：工具页 false / 运行时页 true

    // INavigationAware：OnNavigatedTo 刷新状态；OnNavigatedFrom 取消订阅/停定时器
    // IDestructible：Destroy 兜底释放 CTS/Timer/Task（3.2 三重清理）
    // KeepAlive=false 的页面：跨越 await 的续体必须过 ActivationScope 代际校验（11.3）
}
```

- 🔴 `ILogService` 必经构造注入（10.5 依赖注入原则）；**禁止** `new LogService()`、`LogService.DefaultInstance`（仅限无 DI 通道的基础设施类）、`Debug/Trace/Console.WriteLine`（5.4）
- 🔴 KeepAlive=false 页面异步解析/生成传 `CancellationToken`，`OnNavigatedFrom`/`Destroy` 取消（11.3）

### 19.4 注册与接入（缺一页面无法到达）🔴

1. **DI/导航注册**：`App.xaml.cs.RegisterTypes` 中添加
   ```csharp
   containerRegistry.RegisterForNavigation<XxxView, XxxViewModel>();
   ```
   注册后 Prism 构造 VM 时自动注入 `ILogService` 等构造依赖
2. **侧边栏菜单**：`SidebarViewModel` 菜单集合添加 `MenuItemModel { TargetView = nameof(XxxView), ... }`——导航经 `_regionManager.RequestNavigate(RegionNames.ContentRegion, ...)` 到达
3. **页面文档**：创建 `docs/views/XxxView-View.md`（十六章）

### 19.5 完成自检 🔴

- [ ] View/VM 命名满足配对约定，`AutoWireViewModel` 已设置
- [ ] VM 构造注入 `ILogService` 且非空校验；日志一律经 `_log` 记录（`LogXxx` 包装方法为可选便利写法，非强制）
- [ ] `RegisterForNavigation` + 侧边栏菜单两处登记齐全
- [ ] KeepAlive 已按 2.5 判定；`KeepAlive=false` 页面有 11.3 代际守卫
- [ ] `docs/views/XxxView-View.md` 已创建
- [ ] 编译零警告，应用启动后页面可导航；Debug 构建下 `Logs/` 有该页日志输出，Release 默认无日志（启用 `--diagnostics` 时按 Engineering §5.2）
