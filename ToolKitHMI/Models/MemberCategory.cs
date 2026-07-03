namespace ToolKitHMI.Models
{
    /// <summary>
    /// 枚举成员分类 — 决定该成员的代码生成模式。
    ///   Input   → HWA_GetInput（位打包到 InputMonitor 数组）
    ///   Output  → HWA_GetOutputStatus / hwa_setoutput（位打包到 OutputMonitor 数组）
    ///   AdcMcu  → HWA_GetAnalogMcuData（每成员 1 字节槽，AdcMonitor 数组）
    ///   AdcMux  → HWA_GetAnalogMuxData（每成员 8 通道槽，AdcMonitor 数组）
    ///   Legacy  → 兜底
    /// GlobalIndex 在同一 Category 内独立计数，保证位打包各自独立。
    /// </summary>
    public enum MemberCategory
    {
        Input,
        Output,
        AdcMcu,
        AdcMux,
        Legacy
    }
}
