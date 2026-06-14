using System;

namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// CAN 服务自定义异常。
    /// 封装底层驱动错误、硬件故障等场景。
    /// </summary>
    public class CanServiceException : Exception
    {
        /// <summary>错误码（驱动层返回的原始错误码）</summary>
        public int ErrorCode { get; }

        /// <summary>硬件类型</summary>
        public string? HardwareType { get; }

        public CanServiceException(string message, int errorCode = 0, string? hardwareType = null)
            : base(message)
        {
            ErrorCode = errorCode;
            HardwareType = hardwareType;
        }

        public CanServiceException(string message, Exception innerException, int errorCode = 0, string? hardwareType = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
            HardwareType = hardwareType;
        }
    }
}
