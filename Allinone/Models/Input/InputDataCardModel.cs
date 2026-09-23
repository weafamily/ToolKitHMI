using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Allinone.Models.Input
{
    /// <summary>
    /// 实时数据瀑布流卡片数据模型 — 模拟"测试设备通道"实时数据展示。
    /// 字段语义：
    ///   EnumId      — 枚举成员名（如 SI_DOWN_TRUNK_RESET_1_IN）
    ///   CanInfo     — CAN信息（CAN ID + 位位置，如 "0x5FF Byte0.0"）
    ///   Description — 中文描述（如 "下行李箱复位1"）
    ///   IsRunning   — 是否运行中（驱动卡片边框与状态点外观，样式见 Styles/InputDataCardStyles.xaml）
    /// </summary>
    public class InputDataCardModel : INotifyPropertyChanged
    {
        private string _enumId = string.Empty;
        private string _canInfo = string.Empty;
        private string _description = "--";
        private bool _isRunning;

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

        /// <summary>
        /// 信号位状态：true 表示该位当前为 1（卡片点亮）。
        /// 边框与状态点的颜色映射由 <c>Styles/InputDataCardStyles.xaml</c> 的
        /// DataTrigger + 冻结画刷资源完成——外观不下沉到 Model（AGENTS §13.5.2）。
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

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
