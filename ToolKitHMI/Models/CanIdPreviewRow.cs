using System.Collections.Generic;
using System.Globalization;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// CAN ID 配置面板帧映射预览行（右侧面板 ListBox 显示模型）。
    /// </summary>
    /// <param name="FunctionName">监控功能名（InputMonitor / OutputMonitor / AdcMonitor / 接收回调函数名）。</param>
    /// <param name="FrameCount">该函数实际分配的帧数目（错误占位行为 0）。</param>
    /// <param name="FrameCells">帧 CAN ID 定宽单元格集合（如 "帧00=0x5FF"），UI 逐单元格布局——WrapPanel 整体换行，单元格不会被拆断。</param>
    /// <param name="IsLastRow">是否为预览列表最后一行（true 时容器样式去掉底部分隔线，避免与预览区域外框重复）。</param>
    public sealed record CanIdPreviewRow(
        string FunctionName,
        int FrameCount,
        IReadOnlyList<string> FrameCells,
        bool IsLastRow = false)
    {
        /// <summary>标题行显示文本：函数名 + 帧数目统计（如 "InputMonitor（3 帧）"；错误占位行仅显示函数名）。</summary>
        public string DisplayName => FrameCount > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}（{1} 帧）", FunctionName, FrameCount)
            : FunctionName;
    }
}
