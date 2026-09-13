using System;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>协议栈错误信息</summary>
    public class UdsStackError : EventArgs
    {
        public string Message { get; init; } = string.Empty;
        public Exception? Exception { get; init; }
        public DateTime Timestamp { get; init; } = DateTime.Now;

        /// <summary>
        /// 错误类别——呈现层据此路由：ChannelError 仅记文件日志，
        /// DiagnosticError 同时写入诊断日志 DataGrid（默认诊断执行相关）。
        /// </summary>
        public UdsErrorKind Kind { get; init; } = UdsErrorKind.DiagnosticError;
    }
}
