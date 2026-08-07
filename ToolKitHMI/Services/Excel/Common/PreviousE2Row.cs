using System.Text;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// 上次导出表的一行（仅用于读取与占位保留，不含 No）。
    /// </summary>
    public sealed class PreviousE2Row
    {
        public string SwcE2PortDataType { get; set; } = string.Empty;
        public string SwcE2ValueMember { get; set; } = string.Empty;
        public string SwcE2ValueMemberDataType { get; set; } = string.Empty;
        public string Block { get; set; } = string.Empty;
        public string NvDataTypeClass { get; set; } = string.Empty;
        public string SwcE2WritePort { get; set; } = string.Empty;
        public string SwcE2ReadPort { get; set; } = string.Empty;
        public string NvDataPort { get; set; } = string.Empty;
        public string SwcE2InitValue { get; set; } = string.Empty;
        public string Remark { get; set; } = string.Empty;
    }
}
