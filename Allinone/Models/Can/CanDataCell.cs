using System;
using Prism.Mvvm;

namespace Allinone.Models.Can
{
    /// <summary>
    /// CAN 报文 Data 矩阵中的单个字节格子。
    /// 对应 CAN 数据域中的某一个字节（byte index），在大端序下 Index 直接映射到 byte[] 下标。
    /// </summary>
    public sealed class CanDataCell : BindableBase
    {
        private readonly Action<int, string> _onChanged;
        private string _value = string.Empty;
        private bool _isActive = true;

        public CanDataCell(int index, Action<int, string> onChanged)
        {
            Index = index;
            _onChanged = onChanged;
        }

        /// <summary>绝对字节序号（0-63），直接对应发送数据 byte[] 的下标。</summary>
        public int Index { get; }

        /// <summary>该字节是否处于当前 DLC 有效范围内；超出则置灰且不可编辑。</summary>
        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }

        /// <summary>十六进制字节值（大写，如 "3F"；无效字节为空串）。</summary>
        public string Value
        {
            get => _value;
            set
            {
                if (SetProperty(ref _value, value))
                    _onChanged?.Invoke(Index, value);
            }
        }
    }
}