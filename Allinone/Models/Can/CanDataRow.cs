using System.Collections.ObjectModel;

namespace Allinone.Models.Can
{
    /// <summary>
    /// CAN 报文 Data 矩阵的一行（固定 8 个字节格子）。
    /// 8 行 x 8 列共 64 字节，覆盖 STD(≤8B) 与 FD 最大 64B。
    /// </summary>
    public sealed class CanDataRow
    {
        public CanDataRow(string header, ObservableCollection<CanDataCell> cells)
        {
            Header = header;
            Cells = cells;
        }

        /// <summary>行头显示文本（如 "Byte 00-07"）。</summary>
        public string Header { get; }

        /// <summary>本行的字节格子集合。</summary>
        public ObservableCollection<CanDataCell> Cells { get; }
    }
}