using System.ComponentModel;

namespace ToolKitHMI.Models.ExcelParser
{
    public class SignalRecord
    {
        [DisplayName("信号类型")]
        public SignalType SignalType { get; set; }

        [DisplayName("接口名")]
        public string InterfaceName { get; set; } = string.Empty;

        [DisplayName("数据类型")]
        public string DataType { get; set; } = string.Empty;

        [DisplayName("特殊接口处理")]
        public string SpecialProcessing { get; set; } = string.Empty;

        [DisplayName("类型一致")]
        public DataTypeConsistency DataTypeConsistent { get; set; }

        public string GroupName { get; set; } = string.Empty;
    }
}