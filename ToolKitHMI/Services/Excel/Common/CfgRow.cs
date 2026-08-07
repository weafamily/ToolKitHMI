using System.Text;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// 只读配置信号导出行模型（无配对 Output 的 Input 信号，用于 CFG / CDD_IO / CDD_BSW Sheet）。
    /// </summary>
    public sealed class CfgRow
    {
        public int No { get; set; }
        public string SignalType { get; set; } = string.Empty;
        public string InterfaceName { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string DetailDescription { get; set; } = string.Empty;
        public string SpecialProcessing { get; set; } = string.Empty;
    }
}
