using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using NLog;
using NLog.Config;
using ToolKitHMI.Globals;

namespace ToolKitHMI.Services
{
    public class LogService : ILogService, IDisposable
    {
        private const string LoggerName = "ToolKitHMI.Services.LogService";
        private readonly Logger? _logger;
        private readonly bool _useNLog;
        private readonly string _fallbackLogPath;
        private readonly object _fallbackLock = new();
        private bool _disposed;

        public LogService()
        {
            _fallbackLogPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Logs",
                $"fallback_{DateTime.Now:yyyyMMdd}.log");

            try
            {
                var basePath = AppDomain.CurrentDomain.BaseDirectory;
                var nlogConfig = EmbeddedResourceHelper.ReadResourceAsString("NLog.config");
                if (!string.IsNullOrEmpty(nlogConfig))
                {
                    using var reader = new StringReader(nlogConfig);
                    LogManager.Configuration = new XmlLoggingConfiguration(reader, basePath);
                }
                else
                {
                    var configPath = Path.Combine(basePath, "NLog.config");
                    if (File.Exists(configPath))
                    {
                        LogManager.Configuration = new XmlLoggingConfiguration(configPath);
                    }
                }

                _logger = LogManager.GetLogger(LoggerName);
                _useNLog = _logger != null;
            }
            catch
            {
                _useNLog = false;
                _logger = null;
                WriteFallback("WARN", "NLog initialization failed, using fallback file logger.");
            }

            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        }

        private void OnProcessExit(object? sender, EventArgs e)
        {
            try
            {
                if (_useNLog)
                {
                    LogManager.Flush(TimeSpan.FromSeconds(2));
                    LogManager.Shutdown();
                }
            }
            catch { }
        }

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

        public void Flush()
        {
            try
            {
                if (_useNLog)
                    LogManager.Flush(TimeSpan.FromSeconds(2));
            }
            catch { }
        }

        private void Log(LogLevel level, string message, Exception? ex, string caller, string file, int line)
        {
            var formatted = $"[{caller} @ {GetFileName(file)}:{line}] {message}";

            bool isCritical = level == LogLevel.Fatal || level == LogLevel.Error;

            if (_useNLog && _logger != null)
            {
                try
                {
                    if (ex != null)
                        _logger.Log(level, ex, formatted);
                    else
                        _logger.Log(level, formatted);
                }
                catch
                {
                    WriteFallback(level.Name, formatted, ex);
                }
            }
            else
            {
                WriteFallback(level.Name, formatted, ex);
            }

            if (isCritical)
                Flush();
        }

        private static string GetFileName(string file)
        {
            try
            {
                return string.IsNullOrEmpty(file) ? "?" : Path.GetFileName(file);
            }
            catch
            {
                return file ?? "?";
            }
        }

        private void WriteFallback(string level, string message, Exception? ex = null)
        {
            try
            {
                var dir = Path.GetDirectoryName(_fallbackLogPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                sb.Append(" [").Append(level).Append("] ");
                sb.Append(message);
                if (ex != null)
                {
                    sb.AppendLine();
                    sb.Append("  Exception: ").Append(ex.GetType().Name);
                    sb.Append(" - ").Append(ex.Message);
                    sb.AppendLine();
                    sb.Append("  StackTrace: ").Append(ex.StackTrace);
                }
                sb.AppendLine();

                lock (_fallbackLock)
                {
                    // 显式指定 UTF-8（无 BOM）：避免在中文 Windows 上使用系统默认 GBK 导致含中文的日志乱码
                    File.AppendAllText(_fallbackLogPath, sb.ToString(), new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            try
            {
                if (_useNLog)
                {
                    LogManager.Flush(TimeSpan.FromSeconds(2));
                    LogManager.Shutdown();
                }
            }
            catch { }
        }
    }
}