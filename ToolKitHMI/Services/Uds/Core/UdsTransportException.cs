using System;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>UDS 传输层异常</summary>
    public class UdsTransportException : Exception
    {
        public UdsTransportException(string message) : base(message) { }
        public UdsTransportException(string message, Exception inner) : base(message, inner) { }
    }
}
