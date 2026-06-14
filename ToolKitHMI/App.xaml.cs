using System.Windows;
using Prism.Ioc;
using Prism.Modularity;
using Prism.Navigation.Regions;
using ToolKitHMI.Modules;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Factory;
using ToolKitHMI.Services.Can.Manager;
using ToolKitHMI.Services;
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
            // Services
            containerRegistry.RegisterSingleton<ILogService, LogService>();

            // CAN 核心组件：工厂 → 管理器（依赖倒置，接口化注册）
            containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
            {
                var factory = new CanServiceFactory();
                // 注册内置硬件类型（通过组合+配置，而非在 Factory 构造函数中硬编码）
                factory.RegisterDefaults();
                return factory;
            });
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
