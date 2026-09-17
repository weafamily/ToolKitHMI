namespace Allinone.Models.Can
{
    /// <summary>
    /// 帧 ID 校验结果列表条目（右侧面板校验结果区 ListBox 显示模型），
    /// 携带所属校验的结果状态，用于追加显示时按条各自独立着色（通过=绿/失败=红），
    /// 避免历史条目颜色被后一次校验结果覆盖。
    /// </summary>
    public sealed class CanIdValidationEntry
    {
        /// <summary>
        /// 构造校验结果条目。
        /// </summary>
        /// <param name="text">条目文本（校验时间戳行头或报告行）。</param>
        /// <param name="isPassed">该条目所属校验是否通过（true=绿字，false=红字）。</param>
        public CanIdValidationEntry(string text, bool isPassed)
        {
            Text = text;
            IsPassed = isPassed;
        }

        /// <summary>条目文本（校验时间戳行头或报告行）。</summary>
        public string Text { get; }

        /// <summary>该条目所属校验是否通过（true=绿字，false=红字）。</summary>
        public bool IsPassed { get; }
    }
}