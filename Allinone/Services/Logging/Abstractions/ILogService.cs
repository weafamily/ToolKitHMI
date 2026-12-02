using System;
using System.Runtime.CompilerServices;

namespace Allinone.Services.Logging.Abstractions
{
    /// <summary>
    /// 系统运行日志服务接口。
    /// Fatal/Error 级别同步写入，确保崩溃前日志不丢失；其他级别由 NLog 内部异步缓冲。
    /// </summary>
    public interface ILogService
    {
        /// <summary>
        /// Debug 级别是否会被实际写出（P1-7）。
        /// 供热路径在构造日志字符串/hex dump 之前判断，避免为被过滤的日志付出插值与分配开销；
        /// 空对象实现返回 false。
        /// </summary>
        bool IsDebugEnabled { get; }

        /// <summary>调试信息（仅开发环境关注）</summary>
        void Debug(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>一般运行信息</summary>
        void Info(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>警告信息</summary>
        void Warn(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>错误信息</summary>
        void Error(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>错误信息（含异常）</summary>
        void Error(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>致命错误</summary>
        void Fatal(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>致命错误（含异常）</summary>
        void Fatal(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0);

        /// <summary>立即刷新所有日志缓冲区</summary>
        void Flush();
    }
}
