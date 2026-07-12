using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// 输出数据瀑布流卡片数据模型。
    /// 字段语义：
    ///   EnumId      — 枚举成员名（如 PWM_01）
    ///   CanInfo     — CAN信息（如 "Out 01"）
    ///   Description — 状态描述（如 "1.234A"，支持多行显示）
    ///   IsRunning   — 是否运行中（控制卡片边框颜色）
    /// </summary>
    public class OutputDataCardModel : INotifyPropertyChanged
    {
        private string _enumId = string.Empty;
        private string _canInfo = string.Empty;
        private string _description = "--";
        private bool _isRunning;

        /// <summary>枚举成员名（如 PWM_01）</summary>
        public string EnumId
        {
            get => _enumId;
            set { if (_enumId != value) { _enumId = value; OnPropertyChanged(); } }
        }

        /// <summary>CAN信息（如 "Out 01"）</summary>
        public string CanInfo
        {
            get => _canInfo;
            set { if (_canInfo != value) { _canInfo = value; OnPropertyChanged(); } }
        }

        /// <summary>状态描述（如 "1.234A"，支持多行显示）</summary>
        public string Description
        {
            get => _description;
            set { if (_description != value) { _description = value; OnPropertyChanged(); } }
        }

        /// <summary>信号是否活跃（控制卡片边框颜色）</summary>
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

        /// <summary>右上角状态点颜色</summary>
        public Brush StatusDotBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>卡片边框颜色：运行中绿色高亮 / 停止浅灰</summary>
        public Brush CardBorderBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEC));

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}