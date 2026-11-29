using System;

namespace Allinone.Services.Can.Dbc
{
    /// <summary>
    /// 单条信号的解码结果（不可变）。
    /// <para>
    /// 同时保留原始值、物理值与值表文本，便于 UI 展示与后续回放/导出。
    /// </para>
    /// </summary>
    /// <param name="FrameName">所属帧名</param>
    /// <param name="SignalName">信号名</param>
    /// <param name="RawValue">原始值（未乘 Factor、未加 Offset）</param>
    /// <param name="PhysicalValue">物理值</param>
    /// <param name="Unit">单位（可为空）</param>
    /// <param name="ValueText">值表文本（无匹配时为 null）</param>
    public sealed record DecodedSignal(
        string FrameName,
        string SignalName,
        double RawValue,
        double PhysicalValue,
        string Unit,
        string? ValueText)
    {
        /// <summary>
        /// 生成 UI 展示文本：有值表时输出 <c>Signal=文本</c>，否则输出 <c>Signal=物理值 单位</c>。
        /// </summary>
        public string ToDisplayString()
        {
            if (!string.IsNullOrEmpty(ValueText))
                return $"{SignalName}={ValueText}";

            string value = DbcSignal.FormatNumber(PhysicalValue);
            return string.IsNullOrEmpty(Unit)
                ? $"{SignalName}={value}"
                : $"{SignalName}={value} {Unit}";
        }

        /// <summary>生成包含帧名的完整展示文本（日志/导出用）。</summary>
        public string ToFullDisplayString() => $"{FrameName}.{ToDisplayString()}";
    }
}
