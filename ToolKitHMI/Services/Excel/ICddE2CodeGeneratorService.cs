namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// CDD_E2_Cfg.c 源码生成服务接口。
    /// <para>
    /// 读取 <c>CDD_E2_Cfg_Generated.xlsx</c>（EPRM Sheet）中的 E2 端口配置行，
    /// 按原始 <c>CDD_E2_Cfg.c</c> 的字节级格式生成 C 源码，包含四个段：
    /// Struct Defined / ReadNvm / Function Declaration / Call Function。
    /// </para>
    /// <para>
    /// 占位行（Excel 中带删除线的行）在 ReadNvm 的 3 行代码、Function Declaration 的整个函数、
    /// Call Function 的调用语句均以 <c>//</c> 单行注释屏蔽，其余代码仍按源格式生成。
    /// </para>
    /// </summary>
    public interface ICddE2CodeGeneratorService
    {
        /// <summary>
        /// 从 Excel 文件生成 CDD_E2_Cfg.c 源码并写入指定路径。
        /// </summary>
        /// <param name="excelFilePath">输入 Excel 文件绝对路径（EPRM Sheet）。</param>
        /// <param name="outputCFilePath">输出 .c 文件绝对路径。</param>
        /// <returns>生成结果（行数统计、占位行数、字节数等）。</returns>
        Task<CddE2CodeResult> GenerateAsync(string excelFilePath, string outputCFilePath);

        /// <summary>
        /// 从 Excel 文件生成 CDD_E2_Cfg.c 源码字节（不写文件），供预览使用。
        /// </summary>
        /// <param name="excelFilePath">输入 Excel 文件绝对路径（EPRM Sheet）。</param>
        /// <returns>生成结果，<see cref="CddE2CodeResult"/> 的 OutputPath 为空，字节内容通过 <see cref="CddE2CodeGenBytes"/> 返回。</returns>
        Task<CddE2CodeGenBytes> GenerateBytesAsync(string excelFilePath);
    }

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
