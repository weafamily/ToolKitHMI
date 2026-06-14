using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NLog;

namespace ToolKitHMI.Services
{
    public class LogService : ILogService
    {
        private const string LoggerName = "ToolKitHMI.Services.LogService";
        private static readonly Logger Logger = LogManager.GetLogger(LoggerName);

        public void Debug(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Debug, message, null, caller, file, line);

        public void Info(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Info, message, null, caller, file, line);

        public void Warn(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Warn, message, null, caller, file, line);

        public void Error(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Error, message, null, caller, file, line);

        public void Error(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Error, message ?? ex.Message, ex, caller, file, line);

        public void Fatal(string message, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Fatal, message, null, caller, file, line);

        public void Fatal(Exception ex, string? message = null, [CallerMemberName] string caller = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
            => Log(LogLevel.Fatal, message ?? ex.Message, ex, caller, file, line);

        /// <summary>
        /// 核心写入方法 — 通过 Task.Run 异步执行，不阻塞调用线程。
        /// </summary>
        private void Log(LogLevel level, string message, Exception? ex, string caller, string file, int line)
        {
            var capturedLevel = level;
            var capturedMessage = $"[{caller} @ {System.IO.Path.GetFileName(file)}:{line}] {message}";
            var capturedEx = ex;

            Task.Run(() =>
            {
                if (capturedEx != null)
                    Logger.Log(capturedLevel, capturedEx, capturedMessage);
                else
                    Logger.Log(capturedLevel, capturedMessage);
            });
        }
    }
}