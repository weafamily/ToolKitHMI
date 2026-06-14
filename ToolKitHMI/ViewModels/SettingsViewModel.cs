using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 参数设置页面 ViewModel
    /// 非持久化页面：切换视图时销毁，下次进入重新加载配置。
    /// </summary>
    public class SettingsViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;

        public SettingsViewModel(ILogService log)
        {
            _log = log;
            _log.Debug($"[{nameof(SettingsViewModel)}] 构造函数");
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(SettingsViewModel)}] OnNavigatedTo — 页面激活");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext)
        {
            return true;
        }

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(SettingsViewModel)}] OnNavigatedFrom — 页面失活");
        }

        public void Destroy()
        {
            _log.Warn($"[{nameof(SettingsViewModel)}] Destroy — ViewModel 被销毁（非持久化页面）");
        }
    }
}