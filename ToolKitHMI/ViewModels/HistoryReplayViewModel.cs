using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 历史回放页面 ViewModel
    /// 持久化页面：切换视图时不销毁，保留已加载的历史数据缓存。
    /// </summary>
    public class HistoryReplayViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;

        public HistoryReplayViewModel(ILogService log)
        {
            _log = log;
            _log.Debug($"[{nameof(HistoryReplayViewModel)}] 构造函数");
        }

        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedTo — 页面激活");
        }

        public bool IsNavigationTarget(NavigationContext navigationContext)
        {
            return true;
        }

        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(HistoryReplayViewModel)}] OnNavigatedFrom — 页面失活（不销毁）");
        }

        public void Destroy()
        {
            _log.Warn($"[{nameof(HistoryReplayViewModel)}] Destroy — ViewModel 被销毁");
        }
    }
}