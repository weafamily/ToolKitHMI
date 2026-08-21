namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// C 代码生成结果。
    /// </summary>
    public sealed class CddE2CodeResult
    {
        /// <summary>是否成功。</summary>
        public bool Success { get; set; }

        /// <summary>错误信息（失败时）。</summary>
        public string ErrorMessage { get; set; } = string.Empty;

        /// <summary>有效行总数（BaseType + StructType）。</summary>
        public int TotalRows { get; set; }

        /// <summary>BaseType 行数（进入 NVM_Block1 结构体）。</summary>
        public int BaseTypeCount { get; set; }

        /// <summary>StructType 行数（NV_SWC_* 端口）。</summary>
        public int StructTypeCount { get; set; }

        /// <summary>占位行数（带删除线）。</summary>
        public int PlaceholderCount { get; set; }

        /// <summary>生成文件字节数。</summary>
        public int ByteCount { get; set; }

        /// <summary>输出文件路径。</summary>
        public string OutputPath { get; set; } = string.Empty;
    }
}
