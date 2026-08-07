using System.Text;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// E2 端口导出行模型（按 GroupName 分组后的每一行）。
    /// </summary>
    public sealed class E2PortRow
    {
        public int No { get; set; }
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

        /// <summary>
        /// 是否为占位行（基准有、当前输入已删除的信号）。
        /// <para>仅用于导出时应用删除线样式，不导出为 Excel 列。</para>
        /// </summary>
        public bool IsPlaceholder { get; set; }
    }
}
