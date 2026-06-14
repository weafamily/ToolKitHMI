using Prism.Ioc;
using Prism.Modularity;
using Prism.Navigation.Regions;
using ToolKitHMI.Constants;
using ToolKitHMI.Views;

namespace ToolKitHMI.Modules
{
    /// <summary>侧边栏模块 — 将 SidebarView 注册到 SideBarRegion</summary>
    public class SidebarModule : IModule
    {
        private readonly IRegionManager _regionManager;

        public SidebarModule(IRegionManager regionManager)
        {
            _regionManager = regionManager;
        }

        public void OnInitialized(IContainerProvider containerProvider)
        {
            _regionManager.RegisterViewWithRegion(RegionNames.SideBarRegion, typeof(SidebarView));
        }

        public void RegisterTypes(IContainerRegistry containerRegistry)
        {
            // SidebarViewModel 已在 App.xaml.cs 中注册，此处无需额外注册
        }
    }
}