using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Allinone.Models.Input
{
    /// <summary>
    /// 实时数据瀑布流卡片数据模型 — 模拟"测试设备通道"实时数据展示。
    /// 字段语义：
    ///   EnumId      — 枚举成员名（如 SI_DOWN_TRUNK_RESET_1_IN）
    ///   CanInfo     — CAN信息（CAN ID + 位位置，如 "0x5FF Byte0.0"）
    ///   Description — 中文描述（如 "下行李箱复位1"）
    ///   IsRunning   — 是否运行中（控制卡片边框颜色）
    ///   AccentBrush — 状态信号图标主色（绿/灰/红 等，区分通道状态）
    /// </summary>
    public class InputDataCardModel : INotifyPropertyChanged
    {
        private string _enumId = string.Empty;
        private string _canInfo = string.Empty;
        private string _description = "--";
        private bool _isRunning;
        private Brush? _accentBrush;

        /// <summary>枚举成员名（如 SI_DOWN_TRUNK_RESET_1_IN）</summary>
        public string EnumId
        {
            get => _enumId;
            set { if (_enumId != value) { _enumId = value; OnPropertyChanged(); } }
        }

        /// <summary>CAN信息（CAN ID + 位位置，如 "0x5FF Byte0.0"）</summary>
        public string CanInfo
        {
            get => _canInfo;
            set { if (_canInfo != value) { _canInfo = value; OnPropertyChanged(); } }
        }

        /// <summary>中文描述（如 "下行李箱复位1"）</summary>
        public string Description
        {
            get => _description;
            set { if (_description != value) { _description = value; OnPropertyChanged(); } }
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
                    OnPropertyChanged(nameof(CardBorderBrush));
                }
            }
        }

        /// <summary>右上角状态点：运行中绿色 / 停止灰色。由 IsRunning 自动派生。</summary>
        public Brush StatusDotBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>卡片边框颜色：运行中绿色高亮 / 停止浅灰。由 IsRunning 自动派生。</summary>
        public Brush CardBorderBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEC));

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
