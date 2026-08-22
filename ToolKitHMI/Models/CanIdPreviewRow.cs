namespace ToolKitHMI.Models
{
    /// <summary>
    /// CAN ID 配置面板帧映射预览行（右侧面板 DataGrid 显示模型）。
    /// </summary>
    /// <param name="FunctionName">监控功能名（InputMonitor / OutputMonitor / AdcMonitor）。</param>
    /// <param name="FrameIdsDisplay">帧 CAN ID 映射展示文本（如 "帧0=0x5FF  帧1=0x5FE"）。</param>
    public sealed record CanIdPreviewRow(string FunctionName, string FrameIdsDisplay);
}
