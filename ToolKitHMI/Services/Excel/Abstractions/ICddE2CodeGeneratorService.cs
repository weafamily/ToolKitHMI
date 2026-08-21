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
}
