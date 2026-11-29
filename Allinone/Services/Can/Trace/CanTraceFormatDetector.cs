using System;
using System.IO;

namespace Allinone.Services.Can.Trace
{
    /// <summary>按文件扩展名推断 Trace 格式。</summary>
    public static class CanTraceFormatDetector
    {
        /// <summary>
        /// 推断格式：<c>.csv</c> → CSV；<c>.asc</c> → ASC；<c>.blf</c> → BLF；
        /// <c>.log/.txt/.candump</c> → candump；其余默认 CSV。
        /// </summary>
        public static CanTraceFormat FromPath(string filePath)
        {
            string extension = Path.GetExtension(filePath ?? string.Empty).ToLowerInvariant();
            return extension switch
            {
                ".asc" => CanTraceFormat.Asc,
                ".blf" => CanTraceFormat.Blf,
                ".log" or ".txt" or ".candump" => CanTraceFormat.Candump,
                _ => CanTraceFormat.Csv,
            };
        }
    }
}
