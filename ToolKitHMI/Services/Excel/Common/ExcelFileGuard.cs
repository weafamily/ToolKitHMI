using System;
using System.IO;

namespace ToolKitHMI.Services.Excel.Common
{
    /// <summary>
    /// Excel 文件大小守卫（P0-7 修复）。
    /// 横切关注点封装：AGENTS.md §9.1 要求"Excel 解析文件上限 10 MB"——
    /// 超大 xlsx 会被 ClosedXML 全量载入内存导致 OutOfMemoryException（进程崩溃）。
    /// 各 Excel 读取服务在"打开流之前"统一调用 <see cref="ThrowIfTooLarge"/> 前置拦截。
    /// </summary>
    public static class ExcelFileGuard
    {
        /// <summary>Excel 解析文件大小上限（10 MB，AGENTS.md §9.1）</summary>
        public const long MaxExcelFileBytes = 10 * 1024 * 1024;

        /// <summary>
        /// 校验 Excel 文件大小，超限抛出业务异常（含路径/大小/上限/上下文）。
        /// 文件不存在时抛出 <see cref="FileNotFoundException"/>（与各服务现有行为一致）。
        /// </summary>
        /// <param name="filePath">Excel 文件绝对路径</param>
        /// <param name="maxBytes">大小上限（默认 10 MB；参数化便于测试与特殊场景覆盖）</param>
        /// <param name="context">操作上下文描述（如"EPRM 信号解析"），用于错误提示</param>
        /// <exception cref="ArgumentException">文件路径为空</exception>
        /// <exception cref="FileNotFoundException">文件不存在</exception>
        /// <exception cref="InvalidOperationException">文件超过大小上限</exception>
        public static void ThrowIfTooLarge(string filePath, long maxBytes = MaxExcelFileBytes, string? context = null)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Excel 文件路径不能为空。", nameof(filePath));

            var info = new FileInfo(filePath);
            if (!info.Exists)
                throw new FileNotFoundException("Excel 文件不存在。", filePath);
            if (info.Length > maxBytes)
            {
                var ctx = string.IsNullOrWhiteSpace(context) ? "Excel 解析" : context;
                throw new InvalidOperationException(
                    $"{ctx}失败：文件过大（{info.Length / 1024.0 / 1024.0:F1} MB 超过上限 {maxBytes / 1024.0 / 1024.0:F1} MB）：{filePath}。请精简文件后重试。");
            }
        }
    }
}
