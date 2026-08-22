using System.Collections.Generic;
using System.Globalization;

namespace ToolKitHMI.Models
{
    /// <summary>
    /// 帧映射手动修正行（右侧面板 ListBox 显示模型）。
    /// 正常行持有可编辑的 <see cref="FrameCells"/>；错误占位行（<see cref="IsErrorRow"/>）
    /// 仅显示 <see cref="ErrorMessage"/>。
    /// </summary>
    public sealed class CanIdPreviewRow
    {
        /// <summary>
        /// 构造正常行。
        /// </summary>
        /// <param name="functionName">监控功能名（InputMonitor / OutputMonitor / AdcMonitor / 接收回调函数名）。</param>
        /// <param name="frameCount">该函数实际分配的帧数目。</param>
        /// <param name="frameCells">可编辑帧单元格集合（帧序号 + CAN ID 文本）。</param>
        /// <param name="isLastRow">是否为列表最后一行（true 时容器样式去掉底部分隔线）。</param>
        public CanIdPreviewRow(string functionName, int frameCount, IReadOnlyList<CanIdFrameCell> frameCells, bool isLastRow = false)
        {
            FunctionName = functionName;
            FrameCount = frameCount;
            FrameCells = frameCells;
            IsLastRow = isLastRow;
        }

        /// <summary>
        /// 构造错误占位行（基址输入非法时替代 4 个正常行）。
        /// </summary>
        /// <param name="errorMessage">具体错误描述。</param>
        public CanIdPreviewRow(string errorMessage)
        {
            FunctionName = "⚠ 输入无效";
            FrameCount = 0;
            FrameCells = new CanIdFrameCell[0];
            IsErrorRow = true;
            IsLastRow = true;
            ErrorMessage = errorMessage;
        }

        /// <summary>监控功能名（InputMonitor / OutputMonitor / AdcMonitor / 接收回调函数名；错误行为 "⚠ 输入无效"）。</summary>
        public string FunctionName { get; }

        /// <summary>该函数实际分配的帧数目（错误占位行为 0）。</summary>
        public int FrameCount { get; }

        /// <summary>可编辑帧单元格集合；WrapPanel 逐单元格布局——整帧作为原子元素换行。</summary>
        public IReadOnlyList<CanIdFrameCell> FrameCells { get; }

        /// <summary>是否为预览列表最后一行（true 时容器样式去掉底部分隔线，避免与预览区域外框重复）。</summary>
        public bool IsLastRow { get; }

        /// <summary>是否为错误占位行（基址非法；此时仅显示 ErrorMessage，无可编辑单元格）。</summary>
        public bool IsErrorRow { get; }

        /// <summary>错误占位行的错误描述（正常行为 null）。</summary>
        public string? ErrorMessage { get; }

        /// <summary>标题行显示文本：函数名 + 帧数目统计（如 "InputMonitor(3)"；错误占位行仅显示函数名）。</summary>
        public string DisplayName => FrameCount > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}({1})", FunctionName, FrameCount)
            : FunctionName;
    }
}
