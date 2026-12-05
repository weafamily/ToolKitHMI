using System;
using System.Collections.Generic;
using System.Linq;

namespace Allinone.Globals
{
    /// <summary>
    /// Release 诊断日志开关解析：支持启动参数 <c>--diagnostics</c>
    /// 或环境变量 <c>ALLINONE_LOG=1/true/yes/on</c>。
    /// </summary>
    public static class DiagnosticsMode
    {
        /// <summary>
        /// 判断是否开启诊断日志。
        /// </summary>
        /// <param name="args">进程启动参数（可为 null，通常含可执行文件路径）。</param>
        /// <param name="environmentValue">环境变量 <c>ALLINONE_LOG</c> 的值（可为 null）。</param>
        /// <returns>命中任一开关时返回 true。</returns>
        public static bool IsEnabled(IEnumerable<string>? args, string? environmentValue)
        {
            if (args != null && args.Any(a => string.Equals(a, "--diagnostics", StringComparison.OrdinalIgnoreCase)))
                return true;

            if (string.IsNullOrWhiteSpace(environmentValue))
                return false;

            var value = environmentValue.Trim();
            return string.Equals(value, "1", StringComparison.Ordinal)
                || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);
        }
    }
}
