using System;

namespace Allinone.Services.Can.Common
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

        /// <summary>错误域：用于解释 <see cref="ErrorCode"/> 的厂商语义。</summary>
        public CanErrorDomain Domain { get; }

        /// <summary>
        /// 已确定的发送状态（可选）。设置后优先于 <see cref="Domain"/> + <see cref="ErrorCode"/> 映射。
        /// </summary>
        public CanSendStatus? SendStatus { get; }

        public CanServiceException(
            string message,
            int errorCode = 0,
            string? hardwareType = null,
            CanErrorDomain domain = CanErrorDomain.Unknown,
            CanSendStatus? sendStatus = null)
            : base(message)
        {
            ErrorCode = errorCode;
            HardwareType = hardwareType;
            Domain = domain;
            SendStatus = sendStatus;
        }

        public CanServiceException(
            string message,
            Exception innerException,
            int errorCode = 0,
            string? hardwareType = null,
            CanErrorDomain domain = CanErrorDomain.Unknown,
            CanSendStatus? sendStatus = null)
            : base(message, innerException)
        {
            ErrorCode = errorCode;
            HardwareType = hardwareType;
            Domain = domain;
            SendStatus = sendStatus;
        }
    }
}
