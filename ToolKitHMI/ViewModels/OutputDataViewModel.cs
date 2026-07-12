using System.Collections.ObjectModel;
using Prism.Mvvm;
using Prism.Navigation.Regions;
using ToolKitHMI.Models;
using ToolKitHMI.Services;

namespace ToolKitHMI.ViewModels
{
    /// <summary>
    /// 实时输出数据页面 ViewModel
    /// 持久化页面：切换视图时不销毁，保持数据采集持续运行。
    /// 瀑布流展示"输出通道"实时状态卡片，每张卡片对应一个 PWM/DIG/HBRIDGE 通道。
    /// 卡片布局：左侧电池图标 + 中部 Out XX / 频率值 + 右上角状态点。
    /// </summary>
    public class OutputDataViewModel : BindableBase, INavigationAware, IDestructible
    {
        private readonly ILogService _log;

        /// <summary>瀑布流卡片集合（DataTemplate 中 WrapPanel 自适应列数）</summary>
        public ObservableCollection<OutputDataCardModel> Cards { get; } = new();

        public OutputDataViewModel(ILogService log)
        {
            _log = log;
            _log.Debug($"[{nameof(OutputDataViewModel)}] 构造函数");
            LoadSampleCards();
        }

        /// <summary>加载示例卡片数据（接入真实数据时替换为设备采集服务）</summary>
        private void LoadSampleCards()
        {
            // 输出通道示例：PWM / DIG / HBRIDGE
            var samples = new[]
            {
                ("PWM_01", "Out 01", "1.234A\n频率: 100Hz",  true),
                ("DIG_01", "Out 02", "ON",                    true),
                ("HBR_01", "Out 03", "0.000A\n方向: STOP",   false),
                ("PWM_02", "Out 04", "0.987A\n频率: 200Hz",  true),
                ("DIG_02", "Out 05", "OFF",                   true),
                ("PWM_03", "Out 06", "1.500A",               true),
                ("HBR_02", "Out 07", "0.000A",               true),
                ("DIG_03", "Out 08", "ON",                    false),
                ("PWM_04", "Out 09", "0.456A",               true),
                ("DIG_04", "Out 10", "ON",                    true),
                ("PWM_05", "Out 11", "1.234A",               true),
                ("DIG_05", "Out 12", "OFF",                   true),
                ("HBR_03", "Out 13", "0.000A",               true),
                ("PWM_06", "Out 14", "0.000A",               false),
                ("DIG_06", "Out 15", "ON",                    true),
                ("PWM_07", "Out 16", "1.345A\n频率: 150Hz",  true),
                ("HBR_04", "Out 17", "0.000A",               true),
                ("DIG_07", "Out 18", "ON",                    true),
            };
            foreach (var (title, sub, val, running) in samples)
            {
                Cards.Add(new OutputDataCardModel
                {
                    EnumId = title,
                    CanInfo = sub,
                    Description = val,
                    IsRunning = running,
                });
            }
        }

        /// <summary>导航到此页面时调用</summary>
        public void OnNavigatedTo(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(OutputDataViewModel)}] OnNavigatedTo — 页面激活，共 {Cards.Count} 张卡片");
        }

        /// <summary>始终允许导航到此页面</summary>
        public bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>导航离开此页面时调用（持久化页面不销毁 VM 实例）</summary>
        public void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _log.Info($"[{nameof(OutputDataViewModel)}] OnNavigatedFrom — 页面失活（不销毁）");
        }

        /// <summary>ViewModel 被 Region 销毁时调用</summary>
        public void Destroy()
        {
            _log.Warn($"[{nameof(OutputDataViewModel)}] Destroy — ViewModel 被销毁");
        }
    }
}
