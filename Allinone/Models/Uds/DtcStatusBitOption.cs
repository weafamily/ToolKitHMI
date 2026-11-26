using Prism.Mvvm;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// 0x19 状态掩码多选下拉中的单个状态位选项。
    /// <see cref="IsChecked"/> 由 UI 双向绑定驱动，变更后由 ViewModel 合成 1 字节掩码。
    /// </summary>
    public sealed class DtcStatusBitOption : BindableBase
    {
        private bool _isChecked;

        public DtcStatusBitOption(byte value, string displayName, bool isChecked)
        {
            Value = value;
            DisplayName = displayName;
            _isChecked = isChecked;
        }

        /// <summary>该位的掩码值（0x01/0x02/…/0x80）。</summary>
        public byte Value { get; }

        /// <summary>下拉项显示文本，如「0x08 - 已确认DTC (confirmedDTC)」。</summary>
        public string DisplayName { get; }

        public bool IsChecked
        {
            get => _isChecked;
            set => SetProperty(ref _isChecked, value);
        }
    }
}
