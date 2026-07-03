using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// 实时数据瀑布流卡片数据模型 — 模拟"测试设备通道"实时数据展示。
    /// 字段语义：
    ///   Title       — 卡片左侧小标识（可选，预留扩展）
    ///   SubTitle    — 卡片中部灰色小字（如 "Cell 04" 通道名）
    ///   Value       — 卡片中部大号黑字（如 "3.450V" 测量值）
    ///   IsRunning   — 是否运行中（控制电池图标填充色 / 右上角圆点颜色）
    ///   AccentBrush — 状态信号图标主色（绿/灰/红 等，区分通道状态）
    /// 后续接入真实数据时，把 IsRunning/SubTitle/Value 改为绑定到设备采集服务即可。
    /// </summary>
    public class InputDataCardModel : INotifyPropertyChanged
    {
        private string _title = string.Empty;
        private string _subTitle = string.Empty;
        private string _value = "--";
        private bool _isRunning;
        private Brush? _accentBrush;

        public string Title
        {
            get => _title;
            set { if (_title != value) { _title = value; OnPropertyChanged(); } }
        }

        /// <summary>中部小字（灰色），如 "Cell 04"</summary>
        public string SubTitle
        {
            get => _subTitle;
            set { if (_subTitle != value) { _subTitle = value; OnPropertyChanged(); } }
        }

        /// <summary>中部主显示值（大号黑字），如 "3.450V"</summary>
        public string Value
        {
            get => _value;
            set { if (_value != value) { _value = value; OnPropertyChanged(); } }
        }

        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (_isRunning != value)
                {
                    _isRunning = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StatusDotBrush));
                    OnPropertyChanged(nameof(BatteryBrush));
                }
            }
        }

        /// <summary>右上角状态点：运行中绿色 / 停止灰色。由 IsRunning 自动派生。</summary>
        public Brush StatusDotBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>电池填充色：运行中绿色 / 停止灰色。由 IsRunning 自动派生。</summary>
        public Brush BatteryBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>电池外框颜色（恒定为深灰）</summary>
        public Brush BatteryBorderBrush => new SolidColorBrush(Color.FromRgb(0x6B, 0x70, 0x7B));

        /// <summary>卡片顶部高亮色（保留扩展位，当前未使用，预留按需启用）。</summary>
        public Brush? AccentBrush
        {
            get => _accentBrush;
            set { if (_accentBrush != value) { _accentBrush = value; OnPropertyChanged(); } }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
