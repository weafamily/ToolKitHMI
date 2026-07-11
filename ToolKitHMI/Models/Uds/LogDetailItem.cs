namespace ToolKitHMI.Models.Uds
{
    /// <summary>
    /// 诊断日志详细信息条目（键值对），用于右侧 ListBox 显示。
    /// </summary>
    public class LogDetailItem
    {
        /// <summary>字段标签（如"时间"、"请求"）</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>字段值</summary>
        public string Value { get; set; } = string.Empty;
    }
}
