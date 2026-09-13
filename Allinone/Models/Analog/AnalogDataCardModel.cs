using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Allinone.Models.Analog
{
    /// <summary>
    /// 模拟量数据列表行模型（DataGrid 绑定）。
    /// 列：EnumId | AdcType | 数据来源 | AD 值 | 备注 | 状态
    ///
    /// 状态列动画策略：
    ///   监控 AD 值的百位/十位/个位变化，每位变化触发不同颜色的圆环动画。
    ///   圆环从空到满绘制一圈，同时淡出消失。
    ///   - 百位变化 → 红色圆环
    ///   - 十位变化 → 橙色圆环
    ///   - 个位变化 → 绿色圆环
    /// </summary>
    public class AnalogDataCardModel : INotifyPropertyChanged
    {
        /// <summary>圆环半径（Ellipse Width=20 → 半径=10）</summary>
        public const double RingRadius = 10.0;

        /// <summary>圆环周长 = 2πr ≈ 62.83</summary>
        public static readonly double RingCircumference = 2.0 * System.Math.PI * RingRadius;

        private string _title = string.Empty;
        private string _adcType = string.Empty;
        private string _canInfo = string.Empty;
        private string _description = string.Empty;
        private string _adValue = "--";
        private bool _isRunning;

        // ── 圆环动画属性 ──
        private Brush _ringColor = Brushes.Transparent;
        private double _ringOpacity;
        private double _ringDashOffset = RingCircumference;

        /// <summary>信号枚举名（MCU: AIN_VBAT_B_EN；MUX: AN_MUX_1,MUX_CH0）</summary>
        public string Title
        {
            get => _title;
            set { if (_title != value) { _title = value; OnPropertyChanged(); } }
        }

        /// <summary>ADC 类型（MCU / MUX）</summary>
        public string AdcType
        {
            get => _adcType;
            set { if (_adcType != value) { _adcType = value; OnPropertyChanged(); } }
        }

        /// <summary>CAN 数据来源（如 "0x7FF Byte2"）</summary>
        public string CanInfo
        {
            get => _canInfo;
            set { if (_canInfo != value) { _canInfo = value; OnPropertyChanged(); } }
        }

        /// <summary>描述信息（来自 JSON Description 字段）</summary>
        public string Description
        {
            get => _description;
            set { if (_description != value) { _description = value; OnPropertyChanged(); } }
        }

        /// <summary>原始 AD 值（0-255），未收到时显示 "--"</summary>
        public string AdValue
        {
            get => _adValue;
            set { if (_adValue != value) { _adValue = value; OnPropertyChanged(); } }
        }

        /// <summary>信号是否活跃（收到 Rx 报文时置 true）</summary>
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
                }
            }
        }

        /// <summary>中心状态点颜色（活跃=绿色 / 空闲=灰色）</summary>
        public Brush StatusDotBrush => IsRunning
            ? new SolidColorBrush(Color.FromRgb(0x00, 0xA8, 0x6B))
            : new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xA6));

        // ── 圆环动画 ──

        /// <summary>圆环颜色（百位=红 / 十位=橙 / 个位=绿）</summary>
        public Brush RingColor
        {
            get => _ringColor;
            set { if (_ringColor != value) { _ringColor = value; OnPropertyChanged(); } }
        }

        /// <summary>圆环透明度（0=透明 / 1=不透明）</summary>
        public double RingOpacity
        {
            get => _ringOpacity;
            set
            {
                if (System.Math.Abs(_ringOpacity - value) > 0.001)
                {
                    _ringOpacity = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>圆环虚线偏移（周长=空环 / 0=满环）</summary>
        public double RingDashOffset
        {
            get => _ringDashOffset;
            set
            {
                if (System.Math.Abs(_ringDashOffset - value) > 0.01)
                {
                    _ringDashOffset = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>上一次 AD 值（用于检测位变化，-1 表示尚未收到数据）</summary>
        internal int PreviousAdValue { get; set; } = -1;

        /// <summary>当前是否正在播放圆环动画（防止重叠）</summary>
        internal bool IsRingAnimating;

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
