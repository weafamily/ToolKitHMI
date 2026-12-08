using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Prism.Ioc;
using Prism.Modularity;
using Prism.Navigation.Regions;
using Allinone.Modules;
using Allinone.Globals;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Factory;
using Allinone.Services.Can.J1939;
using Allinone.Services.Can.Trace;
using Allinone.Services.Can.Hardware;
using Allinone.Services.Can.Manager;
using Allinone.Services.HwaIoGen;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Adapter;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Factory;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Confirmation;
using Allinone.Services.Uds.Presentation;
using Allinone.Services.Uds.Security;
using Allinone.Services.Excel;
using Allinone.ViewModels;
using Allinone.Views;
using Allinone.Services.Logging;
using Allinone.Services.Logging.Abstractions;

namespace Allinone
{
    public partial class App : PrismApplication
    {
        /// <summary>
        /// 全局异常三件套注册标志（0=未注册, 1=已注册）。
        /// 用 Interlocked 保证幂等：App 构造函数与 CreateShell 都可能触发注册。
        /// </summary>
        private int _globalHandlersRegistered;

        /// <summary>
        /// Release 诊断日志开关：--diagnostics 或 ALLINONE_LOG=1/true/yes/on。
        /// Debug 构建始终启用 NLog，不依赖该开关。
        /// </summary>
        private static readonly bool s_diagnosticsEnabled =
            DiagnosticsMode.IsEnabled(Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable("ALLINONE_LOG"));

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

        protected override Window CreateShell()
        {
            // 诊断模式下尽早初始化日志（构造 LogService、加载 NLog.config、设置 DefaultInstance），
            // 使启动阶段的异常尽量可落盘；Release 默认解析 NullLogService，无副作用。
            _ = Container.Resolve<ILogService>();

            // P0-14：注册已提前到 App 构造函数，此处保留幂等兜底（Interlocked 保证只注册一次）
            RegisterGlobalExceptionHandlers();
            var shell = Container.Resolve<MainWindow>();
            shell.Closing += OnShellClosing;
            return shell;
        }

        private bool _closingShell;
        private bool _canShutdownComplete;
        private bool _viewsDestroyed;
        private Task? _canShutdown;

        // 在 Dispatcher 仍能泵送消息时排空；不要在 OnExit 阻塞需要 UI 续体的操作。
        private async void OnShellClosing(object? sender, CancelEventArgs e)
        {
            if (_canShutdownComplete || sender is not Window shell || e.Cancel) return;
            e.Cancel = true;
            if (_closingShell) return;
            _closingShell = true;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (!_viewsDestroyed)
                {
                    // 静默执行不可逆清理：禁用页面并销毁视图，不再弹出退出确认。
                    if (shell.Content is UIElement content) content.IsEnabled = false;
                    DestroyViewsOnce();
                }
                var shutdown = GetShutdownTask();
                try
                {
                    await shutdown.WaitAsync(TimeSpan.FromSeconds(3));
                }
                catch (TimeoutException) when (!shutdown.IsCompleted)
                {
                    ResolveLog()?.Warn("[退出] 等待 CAN 关闭超过 3 秒；强制退出，未释放资源由进程结束回收");
                }
                _canShutdownComplete = true;
                shell.Close();
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                ResolveLog()?.Error(ex, "[退出] CAN 关闭未确认；强制退出");
                if (!_canShutdownComplete)
                {
                    _canShutdownComplete = true;
                    shell.Close();
                }
            }
            finally { _closingShell = false; }
        }

        // 仅由 Dispatcher 线程调用。超时后沿用同一个任务，包括最后的工厂释放。
        private Task GetShutdownTask()
        {
            if (_canShutdown == null || _canShutdown.IsFaulted || _canShutdown.IsCanceled)
            {
                _canShutdown = AsyncShutdownCan();
                _ = _canShutdown.ContinueWith(t => ResolveLog()?.Error(t.Exception!, "[退出] 后台关闭失败"),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
            return _canShutdown;
        }

        private async Task AsyncShutdownCan()
        {
            // 修复 P1：UDS 协议栈是单例且实现 IDisposable，退出时必须显式释放
            // （内含 S3 定时器、传输层、执行锁与共享 CAN 适配器）。
            // 放到线程池执行，避免 Dispose 内部的有界等待阻塞 UI 线程。
            if (Container.IsRegistered<IUdsProtocolStack>())
            {
                await Task.Run(() =>
                {
                    try { Container.Resolve<IUdsProtocolStack>().Dispose(); }
                    catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
                    {
                        ResolveLog()?.Error(ex, "[退出] UDS 协议栈释放失败");
                    }
                }, CancellationToken.None).ConfigureAwait(false);
            }

            if (Container.IsRegistered<ICanServiceManager>())
                await Container.Resolve<ICanServiceManager>().DisposeAsync().ConfigureAwait(false);
            if (Container.IsRegistered<ICanServiceFactory>())
                await Task.Run(Container.Resolve<ICanServiceFactory>().Dispose, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// 应用退出时清理所有 Region 中持久化 ViewModel 的资源。
        /// F-4 修复：Prism 的 IDestructible.Destroy 仅在 Region 移除视图时自动调用，
        /// 但应用退出时视图仍保留在 Region 中，不会触发 Destroy → CAN/UDS/Output 等
        /// 持久化页面的硬件资源、事件订阅、观察者注册无法释放。
        /// 正常关窗先解绑页面；绕过 Closing 的退出路径由 OnExit 兜底。
        /// </summary>
        private void DestroyViewsOnce()
        {
            if (_viewsDestroyed) return;
            _viewsDestroyed = true;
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
                                    // 兜底清理循环：非致命异常记录后继续其它页面；致命异常不吞（AGENTS §5.2）重新抛出
                                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                                    try { log?.Error(ex, $"[OnExit] Destroy 失败 ({vm.GetType().Name})"); }
                                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // 清理异常不得中断退出流程；致命异常不吞（AGENTS §5.2）重新抛出
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                try { log?.Error(ex, "[OnExit] 清理 ViewModel 异常"); }
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
            }

        }

        protected override void OnExit(ExitEventArgs e)
        {
            DestroyViewsOnce();
            var log = ResolveLog();
            // 强制 Shutdown/系统退出可能绕过可取消的 Closing；此时只作有界兜底。
            try
            {
                if (!_canShutdownComplete)
                {
                    var disposeTask = GetShutdownTask();

                    if (!disposeTask.Wait(TimeSpan.FromSeconds(2)))
                    {
                        try { log?.Warn("[OnExit] 后台资源释放超时（2s），继续退出"); }
                        catch (Exception) { }
                    }
                }
            }
            catch (AggregateException ex) when (ex.InnerException is { } inner
                && FatalExceptionClassifier.IsFatal(inner))
            {
                throw; // 致命异常不吞（AGENTS §5.2）
            }
            catch (Exception ex)
            {
                try { log?.Warn($"[OnExit] 等待后台释放失败: {ex.Message}"); }
                catch (Exception) { }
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
            catch (Exception ex)
            {
                // 非容忍语境（AGENTS §5.2）：容器未注册/已处置导致解析失败，降级返回 null；
                // 致命异常重新抛出，其余记日志（日志调用自身容忍失败，§5.4）
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                try { ResolveLog()?.Error(ex, "[OnExit] 解析 IRegionManager 失败"); }
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
                return null;
            }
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
                // P0 修复：分级逻辑提取至 FatalExceptionClassifier（与 ViewModel/Service 层共用同一标准）
                if (FatalExceptionClassifier.IsFatal(e.Exception))
                {
                    try
                    {
                        ResolveLog()?.Fatal(e.Exception, "[全局异常] UI 线程 DispatcherUnhandledException（致命）");
                    }
                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）

                    // F-5 修复：致命异常不吞并，让进程崩溃（避免应用进入不一致状态继续运行）
                    e.Handled = false;
                    return;
                }

                try
                {
                    ResolveLog()?.Error(e.Exception, "[全局异常] UI 线程 DispatcherUnhandledException");
                }
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）

                // 普通异常：已记录日志，吞掉继续运行（不再弹窗打扰用户）
                e.Handled = true;
            };

            // 2) Task 未观察异常（fire-and-forget async 中的异常）
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                // P2-3：致命 → Fatal + FailFast（与 UI 路径"致命崩溃"策略统一——
                // 原实现 SetObserved 不崩溃，同一致命异常两种结局；F-5 原则：
                // 致命异常不允许应用进入不一致状态继续运行）
                if (FatalExceptionClassifier.IsFatal(e.Exception))
                {
                    try
                    {
                        ResolveLog()?.Fatal(e.Exception, "[全局异常] TaskScheduler UnobservedTaskException（致命，进程终止）");
                    }
                    catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）

                    e.SetObserved();  // 先标记已观察，防止 FailFast 前二次触发
                    Environment.FailFast("[全局异常] 检测到未观察的致命异常", e.Exception);
                    return;
                }

                // P2-3：普通 → Error（不再一律 Fatal——Fatal 仅限程序无法继续）
                try
                {
                    ResolveLog()?.Error(e.Exception, "[全局异常] TaskScheduler UnobservedTaskException");
                }
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）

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
                catch (Exception) { } // 日志兜底（AGENTS §5.2.1-4）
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
            catch (Exception)
            {
                // 日志兜底（AGENTS §5.2.1-4）：日志基础设施自身不可用时无日志可写，降级返回 null
                return null;
            }
        }

        protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        {
            moduleCatalog.AddModule<SidebarModule>();
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            // 通用服务：日志实现按构建配置在组合根一次性选择（单一决策点，AGENTS §6.2）
            // Debug：NLog 文件日志；Release：默认 NullLogService，--diagnostics/ALLINONE_LOG=1 时启用 NLog。
#if DEBUG
            containerRegistry.RegisterSingleton<ILogService, LogService>();
#else
            if (s_diagnosticsEnabled)
                containerRegistry.RegisterSingleton<ILogService, LogService>();
            else
                containerRegistry.RegisterSingleton<ILogService, NullLogService>();
#endif
            // CAN 驱动层统一时钟源（接收/发送/Trace 共用同一时间基准，单测可替换为假时钟）
            containerRegistry.RegisterInstance<ICanTimeSource>(SystemCanTimeSource.Instance);
            // JSON 配置加载器（外部 Files\{name}.json 优先 → 内嵌资源兜底，供三个数据页统一复用）
            containerRegistry.RegisterSingleton<IJsonConfigLoader, JsonConfigLoader>();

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
            // SignalList 按 CDD 模块拆分服务（从 Remark 的 #CDD_XXX# 提取模块，用于按模块建 Sheet）
            containerRegistry.RegisterSingleton<ICddSignalSplitterService, CddSignalSplitterService>();
            // 源文件（.c/.h）信号映射服务（展开文件夹，按标识符匹配信号是否被引用）
            containerRegistry.RegisterSingleton<ISourceSignalMappingService, SourceSignalMappingService>();

            // HwaCodeGeneration 解析器（Parser 层）
            containerRegistry.RegisterSingleton<IHeaderParser, HeaderParser>();
            containerRegistry.RegisterSingleton<IDoutConfigParser, DoutConfigParser>();
            // HWA IO 代码生成 CAN ID 配置供应器（外部JSON→内嵌→硬编码兜底 三优先级）
            containerRegistry.RegisterSingleton<IHwaCanIdConfigProvider>(sp => new HwaCanIdConfigProvider(sp.Resolve<ILogService>()));
            // HWA IO 代码生成服务（编排 Parser + Generator，业务逻辑门面）
            containerRegistry.RegisterSingleton<IHwaCodeGenService, HwaCodeGenService>();
            // IO 源文件解析器（SettingsView：hwa_Io_test.c → input/output/analog.json）
            containerRegistry.RegisterSingleton<IIoSourceParser, IoSourceParser>();

            // 注册 CAN 硬件驱动，直接注册为 Singleton，构造函数参数由 Prism 容器自动注入
            // 例如 TosunCanService(ILogService) / KvaserCanService(ILogService) 都能得到实例
            // 避免出现 _log == null 的问题
            containerRegistry.RegisterSingleton<TosunCanService>();
            containerRegistry.RegisterSingleton<KvaserCanService>();

            // 开发入口：虚拟 CAN 驱动（dev-options.json 或环境变量 ALLINONE_ENABLE_VIRTUAL_CAN 开启）。
            // 未开启时不注册、驱动下拉框也不显示，运行时行为与引入前完全一致。
            if (DevFeatureFlags.VirtualCanEnabled)
            {
                containerRegistry.RegisterSingleton<VirtualCanService>(sp =>
                    new VirtualCanService(
                        "virtual-default",
                        VirtualCanService.DefaultChannelCount,
                        sp.Resolve<ILogService>(),
                        enableDemoTraffic: DevFeatureFlags.VirtualCanDemoTraffic));
            }

            // 注册 CAN 服务工厂（通过接口注册，避免依赖具体类）
            containerRegistry.RegisterSingleton<ICanServiceFactory>(sp =>
            {
                var factory = new CanServiceFactory(sp);
                factory.Register<TosunCanService>(CanHardwareType.TOSUN);
                factory.Register<KvaserCanService>(CanHardwareType.KVASER);
                if (DevFeatureFlags.VirtualCanEnabled)
                    factory.Register<VirtualCanService>(CanHardwareType.VIRTUAL);
                return factory;
            });

            // CAN 服务管理器，注入工厂
            containerRegistry.RegisterSingleton<ICanServiceManager>(sp => new CanServiceManager(sp.Resolve<ICanServiceFactory>(), sp.Resolve<ILogService>()));

            // 硬件热插拔监视器（WM_DEVICECHANGE）：MainWindow 挂接窗口句柄，CanToolViewModel 订阅重扫描
            containerRegistry.RegisterSingleton<IHardwareDeviceMonitor, WpfDeviceChangeMonitor>();

            // 系统电源监视器（待机/恢复）：CanToolViewModel 在待机前主动断开，恢复后要求手动重连
            // 使用 PowerRegisterSuspendResumeNotification，覆盖 Modern Standby（连接待机）场景
            containerRegistry.RegisterSingleton<ISystemPowerMonitor, SuspendResumePowerMonitor>();

            // P0：Trace 录制与 J1939 重组（页面级瞬时实例：录制器随页面生命周期）
            containerRegistry.Register<ICanTraceRecorder, CanTraceRecorder>();
            containerRegistry.Register<IJ1939TransportReassembler, J1939TransportReassembler>();

            // UDS 协议栈相关服务 (修复 DI 缺失)
            containerRegistry.RegisterSingleton<UdsServiceFactory>(sp => new UdsServiceFactory(sp));
            containerRegistry.RegisterSingleton<IUdsServiceFactory>(sp => sp.Resolve<UdsServiceFactory>());
            containerRegistry.RegisterSingleton<ICanControllerAdapter, CanControllerAdapter>();
            // 安全算法: Factory & Manager (策略模式 + 工厂模式 + 管理器模式)
            containerRegistry.RegisterSingleton<ISecurityAlgorithmFactory, SecurityAlgorithmFactory>();
            containerRegistry.RegisterSingleton<SecurityAlgorithmManager>();
            containerRegistry.RegisterSingleton<IUdsProtocolStack, UdsProtocolStack>();
            // 破坏性 UDS 服务二次确认网关（0x11/0x14/0x28/0x2E/0x31/0x85）
            containerRegistry.RegisterSingleton<IUdsDestructiveActionConfirmation, WpfUdsDestructiveActionConfirmation>();

            // UDS 日志状态错误信息呈现注册表（状态列收敛为二态，错误文案写入 StatusDetail）
            // 内置策略在 UdsErrorPresenterRegistry 无参构造中注册，避免 Unity 集合注入失效
            containerRegistry.RegisterSingleton<UdsErrorPresenterRegistry>();

            // 内置诊断 CanId 预设提供者（内嵌资源 Files.Uds_BuiltinCanIdPresets.json）：
            // ① 寻址配置 ComboBox 初始数据源；② 外部 JSON 配置加载门禁的匹配基准
            // （资源缺失/全部非法时返回空集合，真实加载无硬编码兜底）
            containerRegistry.RegisterSingleton<IUdsCanIdConfigProvider>(sp =>
                new AppConfigUdsCanIdConfigProvider(sp.Resolve<ILogService>()));

            // UDS 标准诊断服务目录提供者（内嵌资源 Files.Uds_BuiltinStandardServices.json）：
            // 诊断服务 ComboBox 的唯一数据源；JSON 配置不承载服务目录与状态
            // （资源缺失/全部非法时返回空集合，真实加载无硬编码兜底）
            containerRegistry.RegisterSingleton<IUdsStandardServiceConfigProvider>(sp =>
                new AppConfigUdsStandardServiceConfigProvider(sp.Resolve<ILogService>()));

            // UDS 配置服务（Repository）：JSON 文件/嵌入式资源加载 + 导出配置（预设出厂配置/标准模板）。
            // 不持有工作路径状态——文件路径由 VM 在每次加载/导出时显式传入
            //（对话框起始目录为 VM 层 UI 状态 _lastConfigDirectory）
            containerRegistry.RegisterSingleton<IUdsConfigService>(sp =>
                new UdsConfigService(sp.Resolve<ILogService>(), sp.Resolve<IUdsCanIdConfigProvider>()));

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
            containerRegistry.RegisterForNavigation<EprmSignalMappingView, EprmSignalMappingViewModel>();
            containerRegistry.RegisterForNavigation<CddSignalMappingView, CddSignalMappingViewModel>();
        }

        protected override void ConfigureRegionAdapterMappings(RegionAdapterMappings regionAdapterMappings)
        {
            base.ConfigureRegionAdapterMappings(regionAdapterMappings);
        }
    }
}