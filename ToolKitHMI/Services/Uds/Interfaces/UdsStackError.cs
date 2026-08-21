using System;

namespace ToolKitHMI.Services.Uds.Interfaces
{
    /// <summary>协议栈错误信息</summary>
    public class UdsStackError : EventArgs
    {
        public string Message { get; init; } = string.Empty;
        public Exception? Exception { get; init; }
        public DateTime Timestamp { get; init; } = DateTime.Now;
    }
}
