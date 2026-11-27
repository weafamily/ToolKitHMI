using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 驱动错误码到 <see cref="CanSendStatus"/> 的中央映射器。
    /// <para>
    /// 归因优先级固定为：
    /// 1) <see cref="CanServiceException.SendStatus"/>（调用点已明确）；
    /// 2) <c>Domain + ErrorCode</c> 映射表；
    /// 3) 异常类型兜底；
    /// 4) <see cref="CanSendStatus.DriverError"/>。
    /// </para>
    /// <para>
    /// 不再依赖异常文本，厂商文案变化不会影响归因结果。
    /// </para>
    /// </summary>
    public static class CanDriverErrorMapper
    {
        /// <summary>按错误域选择映射表。</summary>
        public static CanSendStatus Map(CanErrorDomain domain, int code) => domain switch
        {
            CanErrorDomain.Kvaser => MapKvaser(code),
            CanErrorDomain.Tosun => MapTosun(code),
            _ => CanSendStatus.DriverError,
        };

        /// <summary>
        /// Kvaser CANlib 错误码映射。
        /// 仅覆盖已确认语义的码；未列出的码保守归为 DriverError。
        /// </summary>
        public static CanSendStatus MapKvaser(int code) => code switch
        {
            0 => CanSendStatus.Ok,
            -1 => CanSendStatus.InvalidFrame,    // canERR_PARAM
            -2 => CanSendStatus.DriverError,     // canERR_NOMSG（非发送错误）
            -3 => CanSendStatus.NotConnected,    // canERR_NOTFOUND
            -4 => CanSendStatus.DriverError,     // canERR_NOMEM
            -5 => CanSendStatus.NotConnected,    // canERR_NOCHANNELS
            -7 => CanSendStatus.Timeout,         // canERR_TIMEOUT
            -8 => CanSendStatus.NotConnected,    // canERR_NOTINITIALIZED
            -9 => CanSendStatus.NotConnected,    // canERR_NOHANDLES
            -10 => CanSendStatus.NotConnected,   // canERR_INVHANDLE
            -11 => CanSendStatus.DriverError,    // canERR_INIFILE
            -12 => CanSendStatus.NotConnected,   // canERR_DRIVER
            -13 => CanSendStatus.QueueFull,      // canERR_TXBUFOFL
            _ => CanSendStatus.DriverError,
        };

        /// <summary>
        /// TSMaster 返回码映射（与 TosunCanService.GetTsMasterErrorDescription 的内置表一致）。
        /// 未列出的码保守归为 DriverError。
        /// </summary>
        public static CanSendStatus MapTosun(int code) => code switch
        {
            0 => CanSendStatus.Ok,
            1 => CanSendStatus.DriverError,      // General error
            2 => CanSendStatus.InvalidFrame,     // Argument invalid
            3 => CanSendStatus.NotConnected,     // Channel not exist
            4 => CanSendStatus.NotSupported,     // Channel not support
            5 => CanSendStatus.NotConnected,     // Device not exist
            6 => CanSendStatus.NotSupported,     // Device not support
            7 => CanSendStatus.NotConnected,     // Device not connected
            8 => CanSendStatus.NotConnected,     // Channel occupied
            9 => CanSendStatus.NotConnected,     // Channel not occupied
            10 => CanSendStatus.NotConnected,    // Channel init failed
            81 => CanSendStatus.NotSupported,    // Invalid application channel mapping
            97 => CanSendStatus.NotConnected,    // Not initialized
            _ => CanSendStatus.DriverError,
        };

        /// <summary>把发送路径异常映射为结果分类（保留原异常对象）。</summary>
        public static CanSendResult Classify(Exception ex, long elapsedUs)
        {
            if (ex is CanServiceException cse)
            {
                CanSendStatus status;
                if (cse.SendStatus.HasValue)
                {
                    status = cse.SendStatus.Value;
                }
                else if (cse.ErrorCode != 0)
                {
                    status = Map(cse.Domain, cse.ErrorCode);
                }
                else
                {
                    status = MapByType(ex);
                }

                if (status == CanSendStatus.Ok)
                    status = MapByType(ex);
                if (status == CanSendStatus.Ok)
                    status = CanSendStatus.DriverError;

                return CanSendResult.Fail(
                    status, cse.Message, cse.ErrorCode, elapsedUs, ex);
            }

            var fallback = MapByType(ex);
            if (fallback == CanSendStatus.Ok)
                fallback = CanSendStatus.DriverError;

            return CanSendResult.Fail(fallback, ex.Message, 0, elapsedUs, ex);
        }

        /// <summary>异常类型兜底（不依赖文本）。</summary>
        private static CanSendStatus MapByType(Exception ex) => ex switch
        {
            OperationCanceledException => CanSendStatus.Canceled,
            TimeoutException => CanSendStatus.Timeout,
            ObjectDisposedException or InvalidOperationException => CanSendStatus.NotConnected,
            ArgumentException or FormatException or OverflowException => CanSendStatus.InvalidFrame,
            _ => CanSendStatus.DriverError,
        };
    }
}
