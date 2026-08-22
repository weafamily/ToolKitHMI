using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Prism.Ioc;
using Prism.Modularity;
using Prism.Navigation.Regions;
using ToolKitHMI.Modules;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Can.Factory;
using ToolKitHMI.Services.Can.Hardware;
using ToolKitHMI.Services.Can.Manager;
using ToolKitHMI.Services.HwaIoGen;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Factory;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Presentation;
using ToolKitHMI.Services.Uds.Security;
using ToolKitHMI.Services.Excel;
using ToolKitHMI.ViewModels;
using ToolKitHMI.Views;

namespace ToolKitHMI
{
    public partial class App : PrismApplication
    {
        /// <summary>
        /// 全局异常三件套注册标志（0=未注册, 1=已注册）。
        /// 用 Interlocked 保证幂等：App 构造函数与 CreateShell 都可能触发注册。
        /// </summary>
        private int _globalHandlersRegistered;

        /// <summary>
        /// 静态构造函数：在任何类型引用之前注册 AssemblyResolve，
        /// 从嵌入式资源加载 3 个硬件驱动 DLL（TOSUN/Kvaser），实现独立 EXE 发布。
        /// </summary>
        static App()
        {
            AppDomain.CurrentDomain.AssemblyResolve += LoadEmbeddedAssembly;
        }

        /// <summary>
        /// P0-14 修复：实例构造函数中立即注册全局异常三件套。
        /// 注册时机早于 App.xaml 资源解析（Main 中 InitializeComponent）与 Prism 容器初始化，
        /// 确保启动早期异常（资源解析 / DI 注册 / 模块目录配置阶段）也被记录，
        /// 避免"启动崩溃无日志、以默认 .NET 对话框结束"的问题。
        /// </summary>
        public App()
        {
            RegisterGlobalExceptionHandlers();
        }

        /// <summary>
        /// 从嵌入式资源加载程序集（Interop.TSMasterAPI / Kvaser.CanLib / Kvaser.KvrLib）。
        /// 完整包裹 try-catch，确保任何异常都返回 null，不会导致进程崩溃。
        /// </summary>
        private static Assembly? LoadEmbeddedAssembly(object? sender, ResolveEventArgs args)
        {
            try
            {
                var asmName = new AssemblyName(args.Name).Name + ".dll";
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(asmName);
                if (stream == null) return null;

                long len = stream.Length;
                if (len <= 0 || len > int.MaxValue) return null;

                using var ms = new MemoryStream((int)len);
                stream.CopyTo(ms);
                return Assembly.Load(ms.ToArray());
            }
            catch
            {
                return null;
            }
        }

        protected override Window CreateShell()
        {
            // P0-14：注册已提前到 App 构造函数，此处保留幂等兜底（Interlocked 保证只注册一次）
            RegisterGlobalExceptionHandlers();
            return Container.Resolve<MainWindow>();
        }

        /// <summary>
        /// 应用退出时清理所有 Region 中持久化 ViewModel 的资源。
        /// F-4 修复：Prism 的 IDestructible.Destroy 仅在 Region 移除视图时自动调用，
        /// 但应用退出时视图仍保留在 Region 中，不会触发 Destroy → CAN/UDS/Output 等
        /// 持久化页面的硬件资源、事件订阅、观察者注册无法释放。
        /// 此处在 OnExit 主动遍历所有 Region 的所有 View，调用其 ViewModel 的 Destroy。
        /// </summary>
        protected override void OnExit(ExitEventArgs e)
        {
            // 规则 6.4：退出阶段日志经容器解析 ILogService（此时容器仍可用；解析失败仅静默）
            var log = ResolveLog();
            try
            {
                var regionManager = TryResolveRegionManager();
                if (regionManager != null)
                {
                    var destroyed = new HashSet<object>(ReferenceEqualityComparer.Instance);
                    foreach (var region in regionManager.Regions.ToList())
                    {
                        foreach (var view in region.Views.ToList())
                        {
                            var vm = (view as FrameworkElement)?.DataContext;
                            if (vm is IDestructible destructible && destroyed.Add(vm))
                            {

                                try { destructible.Destroy(); }
                                catch (Exception ex)
                                {
                                    try { log?.Error(ex, $"[OnExit] Destroy 失败 ({vm.GetType().Name})"); }
                                    catch { }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                try { log?.Error(ex, "[OnExit] 清理 ViewModel 异常"); }
                catch { }
            }

            base.OnExit(e);
        }

        /// <summary>
        /// 安全获取 IRegionManager，容器未注册时返回 null。
        /// Prism 9.0 的 IContainerProvider 无 TryResolve，用 IsRegistered + Resolve 组合。
        /// </summary>
        private IRegionManager? TryResolveRegionManager()
        {
            try
            {
                return Container.IsRegistered<IRegionManager>()
                    ? Container.Resolve<IRegionManager>()
                    : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// 注册全局异常处理三件套，确保未捕获异常不会导致进程静默崩溃且无日志。
        /// F-5 修复：分级异常处理策略 —— 致命异常不吞并允许崩溃；普通异常吞掉但通知用户。
        /// P0-14 修复：注册与容器解耦（日志惰性解析），可在 App 构造函数阶段安全调用；
        /// Interlocked 幂等，重复调用只注册一次。
        /// </summary>
        private void RegisterGlobalExceptionHandlers()
        {
            if (Interlocked.Exchange(ref _globalHandlersRegistered, 1) != 0)
                return;

            // 1) UI 线程未处理异常
            DispatcherUnhandledException += (s, e) =>
            {
                // P2-3：日志分级——致命 → Fatal（程序无法继续）；普通 → Error（可恢复）
                if (IsFatalException(e.Exception))
                {
                    try
                    {
                        ResolveLog()?.Fatal(e.Exception, "[全局异常] UI 线程 DispatcherUnhandledException（致命）");
                    }
                    catch { }

                    // F-5 修复：致命异常不吞并，让进程崩溃（避免应用进入不一致状态继续运行）
                    e.Handled = false;
                    return;
                }

                try
                {
                    ResolveLog()?.Error(e.Exception, "[全局异常] UI 线程 DispatcherUnhandledException");
                }
                catch { }

                // 普通异常：吞掉但弹窗通知用户（避免静默失败导致用户无感知）
                e.Handled = true;
                ShowUnexpectedError(e.Exception);
            };

            // 2) Task 未观察异常（fire-and-forget async 中的异常）
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                // P2-3：致命 → Fatal + FailFast（与 UI 路径"致命崩溃"策略统一——
                // 原实现 SetObserved 不崩溃，同一致命异常两种结局；F-5 原则：
                // 致命异常不允许应用进入不一致状态继续运行）
                if (IsFatalException(e.Exception))
                {
                    try
                    {
                        ResolveLog()?.Fatal(e.Exception, "[全局异常] TaskScheduler UnobservedTaskException（致命，进程终止）");
                    }
                    catch { }

                    e.SetObserved();  // 先标记已观察，防止 FailFast 前二次触发
                    Environment.FailFast("[全局异常] 检测到未观察的致命异常", e.Exception);
                    return;
                }

                // P2-3：普通 → Error（不再一律 Fatal——Fatal 仅限程序无法继续）
                try
                {
                    ResolveLog()?.Error(e.Exception, "[全局异常] TaskScheduler UnobservedTaskException");
                }
                catch { }

                e.SetObserved();
            };

            // 3) 非托管/后台线程未处理异常（最后防线）
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    if (e.ExceptionObject is Exception ex)
                        ResolveLog()?.Fatal(ex, "[全局异常] AppDomain UnhandledException");
                    else
                        ResolveLog()?.Fatal($"[全局异常] AppDomain UnhandledException: {e.ExceptionObject}");
                }
                catch { }
                // 此事件无法阻止进程终止，仅记录日志
            };
        }

        /// <summary>
        /// 惰性解析日志服务。
        /// 全局异常处理器可能在容器初始化之前触发（启动早期），此时容器不可用，
        /// 返回 null 仅表示"日志不可用"，不影响异常处理链本身。
        /// </summary>
        private ILogService? ResolveLog()
        {
            try
            {
                if (Container == null || !Container.IsRegistered<ILogService>())
                    return null;
                return Container.Resolve<ILogService>();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 判断是否为致命异常 —— 这类异常不应被吞掉，应让进程崩溃
        /// 避免应用进入不一致状态继续运行，造成数据损坏。
        /// P0-6 修复：递归展开 AggregateException / TypeInitializationException / TargetInvocationException
        /// 至最内层真实异常后再判断，避免"包装内的致命异常被误判为非致命"导致反复弹窗死循环。
        /// </summary>
        private static bool IsFatalException(Exception ex)
        {
            ex = UnwrapToInnerMost(ex);

            // 展开后仍为 TypeInitializationException（无内部异常可展的纯包装）→ 判为致命：
            // 类型初始化失败意味着应用状态不可信，继续运行只会反复失败（弹窗死循环）
            if (ex is TypeInitializationException)
                return true;

            return ex is StackOverflowException          // 栈溢出，状态不可恢复
                || ex is OutOfMemoryException             // 内存耗尽，无法继续
                || ex is System.Runtime.InteropServices.SEHException  // 本机代码严重错误
                || ex is ThreadAbortException            // 线程被强制终止
                || ex is AccessViolationException;       // 内存访问违规
        }

        /// <summary>
        /// 递归展开包装型异常（AggregateException / TypeInitializationException / TargetInvocationException）
        /// 至最内层真实异常。P0-6 修复。
        /// 设计要点：
        /// 1. 用 while 迭代而非递归——解包逻辑自身不能冒栈溢出风险；
        /// 2. 终止条件：无内部异常可展（返回 null）或引用相同（ReferenceEquals 防异常图成环死循环）；
        /// 3. 空 AggregateException（InnerExceptions 为空）原样返回，由调用方按非致命处理。
        /// </summary>
        private static Exception UnwrapToInnerMost(Exception ex)
        {
            while (true)
            {
                Exception? inner = ex switch
                {
                    AggregateException ae when ae.InnerExceptions.Count > 0 => ae.InnerExceptions[0],
                    TypeInitializationException tie when tie.InnerException != null => tie.InnerException,
                    TargetInvocationException tie when tie.InnerException != null => tie.InnerException,
                    _ => null
                };

                if (inner == null || ReferenceEquals(inner, ex))
                    return ex;
                ex = inner;
            }
        }

        // P2-4：错误弹窗互斥标志——0=无弹窗, 1=正在显示（防堆叠：
        // 多个异常连续触发时只展示一个，其余仅记录日志）
        private static int _errorDialogShowing;

        /// <summary>
        /// 向用户显示非致命异常的友好提示（非阻塞，异步弹出避免卡死 UI 线程）。
        /// 语义：普通异常被吞掉继续运行——弹窗告知用户异常发生（防静默失败）
        /// 并建议保存数据后重启（异常后状态可能部分不一致）。
        /// P2-4：调度到 UI 线程 + 绑定 MainWindow owner（后台线程无 owner 弹窗可能被遮挡）；
        /// Interlocked 防堆叠。
        /// </summary>
        private static void ShowUnexpectedError(Exception ex)
        {
            // P2-4：防堆叠——已有错误弹窗在显示时，新异常仅记录日志不重复弹窗
            if (Interlocked.Exchange(ref _errorDialogShowing, 1) != 0)
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                // 无 UI 上下文（应用关闭中）：复位标志并放弃弹窗
                Interlocked.Exchange(ref _errorDialogShowing, 0);
                return;
            }

            // P2-4：调度到 UI 线程弹窗（BeginInvoke 不阻塞 Dispatcher 队列），带 owner
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var owner = Application.Current?.MainWindow;
                    string message =
                        $"发生未预期错误：\n\n{ex.Message}\n\n详细信息已记录到日志。程序将继续运行，但建议保存数据后重启。";

                    if (owner != null)
                    {
                        MessageBox.Show(owner, message, "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    else
                    {
                        MessageBox.Show(message, "错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch { /* 弹窗本身失败时静默忽略 */ }
                finally
                {
                    // 弹窗关闭后复位互斥标志，允许后续异常再次提示
                    Interlocked.Exchange(ref _errorDialogShowing, 0);
                }
            }), System.Windows.Threading.DispatcherPriority.Normal);
        }

        protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        {
            moduleCatalog.AddModule<SidebarModule>();
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            // 通用服务
            containerRegistry.RegisterSingleton<ILogService, LogService>();

            // Excel 读写服务（基于 ClosedXML 封装，对上层屏蔽底层类型）
            containerRegistry.RegisterSingleton<IExcelService, ClosedXmlExcelService>();
            // Excel 解析服务（解析 EPRM 类别信号）
            containerRegistry.RegisterSingleton<IEPRMSignalParserService, EPRMSignalParserService>();
            // Rte_Type.h 头文件解析服务（解析结构体定义，用于 EPRM 导出列填充）
            containerRegistry.RegisterSingleton<IRteTypeParserService, RteTypeParserService>();
            // CDD_E2_Cfg.c 源码生成服务（从 EPRM Excel 生成 C 代码，占位行用 // 屏蔽）
            containerRegistry.RegisterSingleton<ICddE2CodeGeneratorService, CddE2CodeGeneratorService>();
            // E2 信号处理管道子服务
            containerRegistry.RegisterSingleton<IE2PreviousExportReader, E2PreviousExportReader>();
            containerRegistry.RegisterSingleton<IE2SignalSorter, E2SignalSorter>();
            containerRegistry.RegisterSingleton<IE2PortRowBuilder, E2PortRowBuilder>();
            // E2 信号处理管道（解析→富化→排序→合并 全流程编排）
            containerRegistry.RegisterSingleton<IE2SignalPipelineService, E2SignalPipelineService>();

            // HwaCodeGeneration 解析器（Parser 层）
            containerRegistry.RegisterSingleton<IHeaderParser, HeaderParser>();
            containerRegistry.RegisterSingleton<IDoutConfigParser, DoutConfigParser>();
            // HWA IO 代码生成 CAN ID 配置供应器（外部JSON→内嵌→硬编码兜底 三优先级）
            containerRegistry.RegisterSingleton<IHwaCanIdConfigProvider, HwaCanIdConfigProvider>();
            // HWA IO 代码生成服务（编排 Parser + Generator，业务逻辑门面）
            containerRegistry.RegisterSingleton<IHwaCodeGenService, HwaCodeGenService>();
            // IO 源文件解析器（SettingsView：hwa_Io_test.c → input/output/analog.json）
            containerRegistry.RegisterSingleton<IIoSourceParser, IoSourceParser>();

            // 注册 CAN 硬件驱动，直接注册为 Singleton，构造函数参数由 Prism 容器自动注入
            // 例如 TosunCanService(ILogService) / KvaserCanService(ILogService) 都能得到实例
            // 避免出现 _log == null 的问题
            containerRegistry.RegisterSingleton<TosunCanService>();
            containerRegistry.RegisterSingleton<KvaserCanService>();

            // 注册 CAN 服务工厂（通过接口注册，避免依赖具体类）
            containerRegistry.RegisterSingleton<ICanServiceFactory>(sp =>
            {
                var factory = new CanServiceFactory(sp);
                factory.Register<TosunCanService>(CanHardwareType.TOSUN);
                factory.Register<KvaserCanService>(CanHardwareType.KVASER);
                return factory;
            });

            // CAN 服务管理器，注入工厂
            containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>();

            // UDS 协议栈相关服务 (修复 DI 缺失)
            containerRegistry.RegisterSingleton<UdsServiceFactory>();
            containerRegistry.RegisterSingleton<IUdsServiceFactory>(sp => sp.Resolve<UdsServiceFactory>());
            containerRegistry.RegisterSingleton<ICanControllerAdapter, CanControllerAdapter>();
            // 安全算法: Factory & Manager (策略模式 + 工厂模式 + 管理器模式)
            containerRegistry.RegisterSingleton<ISecurityAlgorithmFactory, SecurityAlgorithmFactory>();
            containerRegistry.RegisterSingleton<SecurityAlgorithmManager>();
            containerRegistry.RegisterSingleton<IUdsProtocolStack, UdsProtocolStack>();

            // UDS 日志状态错误信息呈现注册表（状态列收敛为二态，错误详情下沉详情面板）
            // 内置策略在 UdsErrorPresenterRegistry 无参构造中注册，避免 Unity 集合注入失效
            containerRegistry.RegisterSingleton<UdsErrorPresenterRegistry>();

            // 日志详情条目组合器（OOP 策略链，2026-08-20 重构）：
            // 显式注册到容器，避免 UdsToolViewModel 可选构造参数依赖 Unity 的默认值解析行为
            containerRegistry.RegisterSingleton<UdsLogDetailComposer>(sp =>
                UdsLogDetailComposer.CreateDefault(sp.Resolve<UdsErrorPresenterRegistry>()));

            containerRegistry.RegisterSingleton<IUdsConfigService>(sp =>
            {
                var log = sp.Resolve<ILogService>();
                var configPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "Configs", "UdsServiceConfig.json");
                return new UdsConfigService(configPath, log);
            });

            // ViewModels
            containerRegistry.Register<SidebarViewModel>();
            containerRegistry.Register<MainWindowViewModel>();

            // Views for navigation (AutoWireViewModel will match ViewModels by convention)
            containerRegistry.RegisterForNavigation<InputDataView, InputDataViewModel>();
            containerRegistry.RegisterForNavigation<OutputDataView, OutputDataViewModel>();
            containerRegistry.RegisterForNavigation<AnalogDataView, AnalogDataViewModel>();
            containerRegistry.RegisterForNavigation<HwaCodeGenerationView, HwaCodeGenerationViewModel>();
            containerRegistry.RegisterForNavigation<CanToolView, CanToolViewModel>();
            containerRegistry.RegisterForNavigation<UdsToolView, UdsToolViewModel>();
            containerRegistry.RegisterForNavigation<HwaJsonGenerationView, HwaJsonGenerationViewModel>();
            containerRegistry.RegisterForNavigation<Excel2NvmSignalView, Excel2NvmSignalViewModel>();
        }

        protected override void ConfigureRegionAdapterMappings(RegionAdapterMappings regionAdapterMappings)
        {
            base.ConfigureRegionAdapterMappings(regionAdapterMappings);
        }
    }
}