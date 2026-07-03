using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// 模拟量数据瀑布流卡片模型。
    /// 与 InputDataCardModel 区别：
    ///   - 新增 AdValue 属性（原始 AD 值 0-255）
    ///   - SubTitle 显示 "AdcType | ByteXX"
    ///   - Value 显示换算后的物理量（占位，后续可接入 DBC 标定）
    ///
    /// 卡片布局示意：
    ///   ┌─────────────────────────────────────┐
    ///   │ ◉  AIN_VBAT_B_AN                 •  │
    ///   │    MCU | Byte2                       │
    ///   │    AD: 128    →   2.500V             │
    ///   └─────────────────────────────────────┘
    /// </summary>
    public class AnalogDataCardModel : INotifyPropertyChanged
    {
        private string _title = string.Empty;
        private string _subTitle = string.Empty;
        private string _value = "--";
        private string _adValue = "--";
        private bool _isRunning;

        /// <summary>信号枚举名（如 AIN_VBAT_B_AN）</summary>
        public string Title
        {
            get => _title;
            set { if (_title != value) { _title = value; OnPropertyChanged(); } }
        }

        /// <summary>副标题（如 "MCU | Byte2"）</summary>
        public string SubTitle
        {
            get => _subTitle;
            set { if (_subTitle != value) { _subTitle = value; OnPropertyChanged(); } }
        }

        /// <summary>物理值显示（如 "2.500V"，当前为占位 "--"）</summary>
        public string Value
        {
            get => _value;
            set { if (_value != value) { _value = value; OnPropertyChanged(); } }
        }

        /// <summary>原始 AD 值 0-255</summary>
        public string AdValue
        {
            get => _adValue;
            set { if (_adValue != value) { _adValue = value; OnPropertyChanged(); } }
        }

        /// <summary>信号是否活跃（控制左侧指示灯和右上角状态点）</summary>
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
                    OnPropertyChanged(nameof(LedBrush));
                }
            }
        }

        /// <summary>右上角状态点颜色</summary>
        public Brush StatusDotBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>左侧指示灯填充色</summary>
        public Brush LedBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        /// <summary>左侧指示灯外框色（恒定深灰）</summary>
        public Brush LedBorderBrush => new SolidColorBrush(Color.FromRgb(0x6B, 0x70, 0x7B));

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
