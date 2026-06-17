using System.Windows;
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
using ToolKitHMI.ViewModels;
using ToolKitHMI.Views;

namespace ToolKitHMI
{
    public partial class App : PrismApplication
    {
        protected override Window CreateShell()
        {
            return Container.Resolve<MainWindow>();
        }

        protected override void ConfigureModuleCatalog(IModuleCatalog moduleCatalog)
        {
            moduleCatalog.AddModule<SidebarModule>();
        }

        protected override void RegisterTypes(IContainerRegistry containerRegistry)
        {
            // 通用服务
            containerRegistry.RegisterSingleton<ILogService, LogService>();

            // ── CAN 硬件服务：注册为 Singleton，构造时加载原生库（失败仅记日志不抛异常）───
            containerRegistry.RegisterSingleton<TosunCanService>();
            containerRegistry.RegisterSingleton<KvaserCanService>();

            // ── CAN 工厂：注入 IServiceProvider，工厂内部通过容器解析注册的服务 ──
            containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
            {
                var factory = new CanServiceFactory(sp);
                factory.Register<TosunCanService>(CanHardwareType.TOSUN);
                factory.Register<KvaserCanService>(CanHardwareType.KVASER);
                return factory;
            });
            containerRegistry.RegisterSingleton<ICanServiceFactory>(sp => sp.Resolve<CanServiceFactory>());

            // CAN 管理器：注入工厂
            containerRegistry.RegisterSingleton<ICanServiceManager, CanServiceManager>();

            // ViewModels
            containerRegistry.Register<SidebarViewModel>();
            containerRegistry.Register<MainWindowViewModel>();

            // Views for navigation (AutoWireViewModel will match ViewModels by convention)
            containerRegistry.RegisterForNavigation<RealTimeDataView, RealTimeDataViewModel>();
            containerRegistry.RegisterForNavigation<HistoryReplayView, HistoryReplayViewModel>();
            containerRegistry.RegisterForNavigation<CanToolView, CanToolViewModel>();
            containerRegistry.RegisterForNavigation<LinToolView, LinToolViewModel>();
            containerRegistry.RegisterForNavigation<SettingsView, SettingsViewModel>();
        }

        protected override void ConfigureRegionAdapterMappings(RegionAdapterMappings regionAdapterMappings)
        {
            base.ConfigureRegionAdapterMappings(regionAdapterMappings);
        }
    }
}
