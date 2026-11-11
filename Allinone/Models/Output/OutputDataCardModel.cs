using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Allinone.Models.Output
{
    /// <summary>
    /// 输出数据瀑布流卡片数据模型。
    /// 字段语义：
    ///   EnumId       — 枚举成员名（如 PWM_01）
    ///   CanInfo      — CAN信息（如 "Out 01"）
    ///   Description  — 状态描述（如 "1.234A"，支持多行显示）
    ///   IsRunning    — 是否运行中（来自监控帧 Rx 反馈，控制卡片绿色状态）
    ///   IsSelected   — 用户点击切换状态（控制卡片蓝色边框，表示已下发测试帧）
    ///
    /// 测试帧发送信息（点击卡片时构造 CAN Tx 报文使用）：
    ///   TestCanId    — 测试帧 CAN ID
    ///   TestByteIdx  — 测试帧中的字节索引
    ///   TestBitOffset— 测试帧中的位偏移
    ///   IsPwm        — 是否为 PWM 信号（PWM 按字节控制，DIG 按位控制）
    ///   TestDataLen  — 测试帧数据长度
    ///   IsCanFd      — 测试帧是否为 CAN FD
    /// </summary>
    public class OutputDataCardModel : INotifyPropertyChanged
    {
        private string _enumId = string.Empty;
        private string _canInfo = string.Empty;
        private string _description = "--";
        private bool _isRunning;
        private bool _isSelected;
        private int _pwmDutyCycle;

        // ── 测试帧发送信息 ──
        public uint TestCanId { get; set; }
        public int TestByteIdx { get; set; }
        public int TestBitOffset { get; set; }
        public bool IsPwm { get; set; }
        public int TestDataLen { get; set; } = 64;
        public bool IsCanFdFrame { get; set; }

        /// <summary>
        /// SA5290x 内部 PWM H 桥：正/反转共用占空比字节；-1 表示不适用。
        /// 适用时 <see cref="OutputDataCardModel.TestByteIdx"/>/<see cref="OutputDataCardModel.TestBitOffset"/>
        /// 表示方向位，点击时同时写入该占空比字节。
        /// </summary>
        public int TestDutyByteIdx { get; set; } = -1;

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

        /// <summary>
        /// 信号是否活跃（来自监控帧 Rx 反馈）。
        /// 卡片边框颜色映射由 <c>Styles/OutputDataCardStyles.xaml</c> 的 DataTrigger + 冻结画刷资源完成
        /// ——外观不下沉到 Model（AGENTS §13.5.2）。
        /// </summary>
        public bool IsRunning
        {
            get => _isRunning;
            set
            {
                if (_isRunning != value)
                {
                    _isRunning = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// 用户点击切换状态（已下发测试帧=ON）。
        /// 右上角状态点颜色映射同上，由 XAML DataTrigger 完成（AGENTS §13.5.2）。
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// PWM 占空比（0~100）。点击发送时填充实际随机值，关闭时置 0。
        /// 仅 IsPwm=true 的卡片在 UI 右下角显示。
        /// </summary>
        public int PwmDutyCycle
        {
            get => _pwmDutyCycle;
            set
            {
                if (_pwmDutyCycle != value)
                {
                    _pwmDutyCycle = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(PwmDutyText));
                }
            }
        }

        /// <summary>PWM 占空比显示文本（如 "50%"、"0%"）</summary>
        public string PwmDutyText => $"{_pwmDutyCycle}%";

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}