using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using NLog;
using NLog.Config;
using NLog.Targets.Wrappers;
using Allinone.Globals;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Logging
{
    public class LogService : ILogService, IDisposable
    {
        private const string LoggerName = "Allinone.Services.LogService";
        private readonly Logger? _logger;
        private readonly bool _useNLog;
        private readonly string _fallbackLogPath;
        private readonly object _fallbackLock = new();
        private bool _disposed;
        private AsyncTargetWrapper? _fileAsyncWrapper;
        private long _droppedLogEventCount;

        /// <summary>
        /// 因异步日志队列溢出被丢弃的日志条数（P1-2 可观测）。
        /// 配置为 overflowAction="Discard" 保护热路径，但丢弃不再静默：事件回调限频写 fallback 文件。
        /// </summary>
        public long DroppedLogEventCount => Interlocked.Read(ref _droppedLogEventCount);

        /// <summary>
        /// 当前配置是否写出 Debug（P1-7）：NLog 过滤前置到调用方之前，
        /// 热路径据此跳过字符串插值与 hex dump 构造。
        /// </summary>
        public bool IsDebugEnabled => _useNLog && _logger?.IsEnabled(LogLevel.Debug) == true;

        /// <summary>
        /// 静态兜底实例（规则 6.4）：供无构造注入通道的基础设施类
        /// （如 BatchObservableCollection）统一走 ILogService 日志通道。
        /// DI 单例构造时自注册；null（未构造）时调用方静默跳过。
        /// </summary>
        public static ILogService? DefaultInstance { get; private set; }

        public LogService()
        {
            DefaultInstance = this;

            // 本类在 Debug 构建或 Release 诊断模式（--diagnostics / ALLINONE_LOG=1）由组合根注册，专注 NLog 文件日志适配。
            // 每次启动生成独立会话日志文件（文件名含启动时间 + 进程号），便于按"每一次打开应用"
            // 单独保留日志、互不覆盖（需求：每打开一次应用单独一份 log，文件名含时间信息）。
            // 必须在加载 NLog.config 之前写入 GlobalDiagnosticContext，文件目标 fileName 引用该值。
            string sessionId = $"{DateTime.Now:yyyyMMdd_HHmmssfff}_p{Environment.ProcessId}";
            NLog.GlobalDiagnosticsContext.Set("sessionId", sessionId);

            _fallbackLogPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Logs",
                $"fallback_{sessionId}.log");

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
                AttachOverflowWatcher();
            }
            catch (Exception) // 日志兜底：故障源即日志通道自身（NLog 初始化失败），无日志可写（AGENTS §5.2.1-4）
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
                DetachOverflowWatcher();
                if (_useNLog)
                {
                    LogManager.Flush(TimeSpan.FromSeconds(2));
                    LogManager.Shutdown();
                }
            }
            catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
        }

        /// <summary>
        /// 订阅异步日志队列丢弃事件（P1-2）：overflowAction="Discard" 保护热路径不阻塞，
        /// 但队列满时不再静默——限频写 fallback 文件（不写回 NLog，避免满队列上递归放大）。
        /// </summary>
        private void AttachOverflowWatcher()
        {
            var wrapper = LogManager.Configuration?.FindTargetByName<AsyncTargetWrapper>("fileLog");
            if (wrapper == null)
                return;

            _fileAsyncWrapper = wrapper;
            wrapper.LogEventDropped += OnLogEventDropped;
        }

        private void DetachOverflowWatcher()
        {
            var wrapper = _fileAsyncWrapper;
            if (wrapper == null)
                return;

            wrapper.LogEventDropped -= OnLogEventDropped;
            _fileAsyncWrapper = null;
        }

        private void OnLogEventDropped(object? sender, LogEventDroppedEventArgs e)
        {
            long dropped = Interlocked.Increment(ref _droppedLogEventCount);

            // 限频：日志队列已满时逐条写 fallback 会放大 I/O，只保留首次与每 1000 条一次
            if (dropped != 1 && dropped % 1000 != 0)
                return;

            WriteFallback("WARN", $"[NLog] 异步日志队列已满（queueLimit=5000），已累计丢弃 {dropped} 条日志");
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
            catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
        }

        private void Log(LogLevel level, string message, Exception? ex, string caller, string file, int line)
        {
            // P2-6：NLog 级别过滤前置——被过滤级别跳过字符串格式化与写入
            //（原实现无条件构造 formatted 插值字符串，高频调用（每帧日志）产生大量无效分配）
            if (_useNLog && _logger != null && !_logger.IsEnabled(level))
                return;

            var formatted = $"[{caller} @ {GetFileName(file)}:{line}] {message}";

            if (_useNLog && _logger != null)
            {
                try
                {
                    if (ex != null)
                        _logger.Log(level, ex, formatted);
                    else
                        _logger.Log(level, formatted);
                }
                catch (Exception) // 日志兜底：NLog 写入失败（磁盘满/杀软锁等），降级写 fallback 文件（AGENTS §5.2.1-4）
                {
                    WriteFallback(level.Name, formatted, ex);
                }
            }
            else
            {
                WriteFallback(level.Name, formatted, ex);
            }

            // P1-21：按级别区分 Flush 策略——
            //   Fatal：同步 Flush（程序即将终止/崩溃，崩溃前日志必须落盘——ILogService 设计意图）；
            //   Error：异步 Flush（操作失败但程序继续——日志后端故障（磁盘满/杀软锁）时
            //          LogManager.Flush 可能阻塞 2s，同步调用会冻结 UI 命令回调线程；
            //          异步化把阻塞移出调用线程；Flush 内部已有 try/catch 隔离异常）。
            if (level == LogLevel.Fatal)
            {
                Flush();
            }
            else if (level == LogLevel.Error)
            {
                Task.Run(Flush);
            }
        }

        private static string GetFileName(string file)
        {
            try
            {
                return string.IsNullOrEmpty(file) ? "?" : Path.GetFileName(file);
            }
            catch (Exception) // 日志兜底：路径格式化失败（异常类型不可预知），降级原始串（AGENTS §5.2.1-4）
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
            catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            DetachOverflowWatcher();
            try
            {
                if (_useNLog)
                {
                    LogManager.Flush(TimeSpan.FromSeconds(2));
                    LogManager.Shutdown();
                }
            }
            catch (Exception) { } // 日志兜底：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
        }
    }
}