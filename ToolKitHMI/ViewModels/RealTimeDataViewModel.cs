using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 实时数据页面 ViewModel
    /// 持久化页面：切换视图时不销毁，保持数据采集持续运行。
    /// </summary>
    public class RealTimeDataViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;

        public RealTimeDataViewModel(ILogService log)
        {
            _log = log;
            _log.Debug($"[{nameof(RealTimeDataViewModel)}] 构造函数");
        }

        /// <summary>
        /// 导航到此页面时调用。
        /// 可在此恢复 UI 状态、启动定时器或数据订阅。
        /// </summary>
        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(RealTimeDataViewModel)}] OnNavigatedTo — 页面激活");
        }

        /// <summary>
        /// 决定是否允许导航离开此页面。
        /// 返回 true 表示允许导航。
        /// </summary>
        public bool IsNavigationTarget(NavigationContext navigationContext)
        {
            // 始终允许导航到此页面
            return true;
        }

        /// <summary>
        /// 导航离开此页面时调用。
        /// 持久化页面在此方法中清理非关键资源，但保留 ViewModel 实例。
        /// </summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(RealTimeDataViewModel)}] OnNavigatedFrom — 页面失活（不销毁）");
        }

        /// <summary>
        /// ViewModel 被 Region 销毁时调用。
        /// 仅当 IsPersistent = false 的页面切换时才会触发此方法。
        /// 持久化页面通常不会走到这里，除非整个 Region 被移除。
        /// </summary>
        public void Destroy()
        {
            _log.Warn($"[{nameof(RealTimeDataViewModel)}] Destroy — ViewModel 被销毁");
        }
    }
}