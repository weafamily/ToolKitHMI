using System;
using System.Runtime.CompilerServices;

namespace ToolKitHMI.Services
{
    /// <summary>
    /// 系统运行日志服务接口。
    /// 所有公开方法均使用 Task.Run 投递到线程池，避免阻塞 UI 线程。
    /// </summary>
    public interface ILogService
    {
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
    }
}
