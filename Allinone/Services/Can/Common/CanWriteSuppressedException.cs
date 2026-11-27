using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 通道处于只听模式（ListenOnly），发送被拒绝。
    /// 上层（如 UDS TesterPresent）据此立即停止周期发送，而不是每拍记录一次失败。
    /// </summary>
    public sealed class CanWriteSuppressedException : InvalidOperationException
    {
        public CanWriteSuppressedException(string message) : base(message) { }

        public CanWriteSuppressedException(string message, Exception innerException)
            : base(message, innerException) { }
    }
}
