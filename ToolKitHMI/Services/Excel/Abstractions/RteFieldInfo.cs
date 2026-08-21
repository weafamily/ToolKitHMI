namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// Rte 结构体字段信息。
    /// </summary>
    public sealed class RteFieldInfo
    {
        /// <summary>字段类型（如 UInt8、UInt16、SInt16、Boolean、LEARNSTS_E 等）。</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>字段名称（如 WR_E2LockSts、Cnt）。</summary>
        public string Name { get; set; } = string.Empty;
    }
}
