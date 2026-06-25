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
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Adapter;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Factory;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Services.Uds.Security;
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

            // 注册 CAN 硬件驱动，直接注册为 Singleton，构造函数参数由 Prism 容器自动注入
            // 例如 TosunCanService(ILogService) / KvaserCanService(ILogService) 都能得到实例
            // 避免出现 _log == null 的问题
            containerRegistry.RegisterSingleton<TosunCanService>();
            containerRegistry.RegisterSingleton<KvaserCanService>();

            // 注册 CAN 服务工厂，注入 IServiceProvider，用于内部通过容器解析注入的服务
            containerRegistry.RegisterSingleton<CanServiceFactory>(sp =>
            {
                var factory = new CanServiceFactory(sp);
                factory.Register<TosunCanService>(CanHardwareType.TOSUN);
                factory.Register<KvaserCanService>(CanHardwareType.KVASER);
                return factory;
            });
            containerRegistry.RegisterSingleton<ICanServiceFactory>(sp => sp.Resolve<CanServiceFactory>());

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
            containerRegistry.RegisterSingleton<IUdsConfigService>(sp =>
            {
                var configPath = System.IO.Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "Configs", "UdsServiceConfig.json");
                return new UdsConfigService(configPath);
            });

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