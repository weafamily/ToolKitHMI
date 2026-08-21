namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// C 代码生成字节结果（用于预览，不写文件）。
    /// </summary>
    public sealed class CddE2CodeGenBytes
    {
        /// <summary>是否成功。</summary>
        public bool Success { get; set; }

        /// <summary>错误信息（失败时）。</summary>
        public string ErrorMessage { get; set; } = string.Empty;

        /// <summary>生成的 C 代码字节（UTF-8 无 BOM）。</summary>
        public byte[] Content { get; set; } = Array.Empty<byte>();

        /// <summary>有效行总数（BaseType + StructType）。</summary>
        public int TotalRows { get; set; }

        /// <summary>BaseType 行数。</summary>
        public int BaseTypeCount { get; set; }

        /// <summary>StructType 行数。</summary>
        public int StructTypeCount { get; set; }

        /// <summary>占位行数（带删除线）。</summary>
        public int PlaceholderCount { get; set; }
    }
}
