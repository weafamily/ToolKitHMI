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
        /// TSMaster 返回码映射。数值与本地帮助 <c>ReturnCode/ReturnCode.html</c> 对齐
        /// （表首列为序号，实际值 = 序号 - 1）。
        /// 仅覆盖本适配层会遇到的码；未列出的码保守归为 <see cref="CanSendStatus.DriverError"/>。
        /// </summary>
        public static CanSendStatus MapTosun(int code) => code switch
        {
            0 => CanSendStatus.Ok,               // IDX_ERR_OK
            1 => CanSendStatus.DriverError,      // Index out of range
            2 => CanSendStatus.NotConnected,     // Connect failed
            3 => CanSendStatus.NotConnected,     // Device not found
            4 => CanSendStatus.InvalidFrame,     // Error code not valid
            5 => CanSendStatus.NotConnected,     // HID device already connected
            6 => CanSendStatus.DriverError,      // HID write data failed
            7 => CanSendStatus.DriverError,      // HID read data failed
            8 => CanSendStatus.QueueFull,        // HID TX buffer overrun
            9 => CanSendStatus.InvalidFrame,     // HID TX buffer too large
            10 => CanSendStatus.DriverError,     // HID RX packet report ID invalid
            11 => CanSendStatus.DriverError,     // HID RX packet length invalid
            31 => CanSendStatus.Timeout,         // Transmit timed out
            41 => CanSendStatus.InvalidFrame,    // HW API parameter invalid
            49 => CanSendStatus.InvalidFrame,    // Software API parameter invalid
            52 => CanSendStatus.InvalidFrame,    // Index out of bounds
            58 => CanSendStatus.DriverError,     // CAN message transmit failed
            59 => CanSendStatus.NotConnected,    // No response from hardware
            61 => CanSendStatus.DriverError,     // User CAN receive buffer empty
            62 => CanSendStatus.DriverError,     // CAN total receive count <> desired count
            67 => CanSendStatus.NotConnected,    // TSMaster environment not ready
            78 => CanSendStatus.NotSupported,    // Feature not supported
            80 => CanSendStatus.DriverError,     // read parameter overflow
            81 => CanSendStatus.NotSupported,    // Invalid application channel mapping
            82 => CanSendStatus.DriverError,     // libTSMaster generic operation failed
            83 => CanSendStatus.DriverError,     // item already exists
            84 => CanSendStatus.DriverError,     // item not found
            85 => CanSendStatus.NotConnected,    // logical channel invalid
            87 => CanSendStatus.NotSupported,    // no init access, cannot set baudrate
            88 => CanSendStatus.NotConnected,    // the channel is inactive
            89 => CanSendStatus.NotConnected,    // the channel is not created
            90 => CanSendStatus.InvalidFrame,    // length of the appname is out of range
            94 => CanSendStatus.NotConnected,    // TSMaster is not installed
            95 => CanSendStatus.NotConnected,    // Library load failed
            96 => CanSendStatus.NotConnected,    // Library function not found
            97 => CanSendStatus.NotConnected,    // cannot find libTSMaster.dll
            98 => CanSendStatus.DriverError,     // PCAN generic operation error
            99 => CanSendStatus.DriverError,     // Kvaser generic operation error
            100 => CanSendStatus.DriverError,    // ZLG generic operation error
            103 => CanSendStatus.DriverError,    // System variable not found
            104 => CanSendStatus.DriverError,    // Incorrect system variable type
            106 => CanSendStatus.NotSupported,   // Specified baudrate not available
            107 => CanSendStatus.NotSupported,   // Device does not support sync. transmit
            109 => CanSendStatus.NotConnected,   // Cannot operate while app is connected
            114 => CanSendStatus.NotConnected,   // Cannot operate while application is connected
            117 => CanSendStatus.NotSupported,   // FIFO not enabled
            118 => CanSendStatus.NotConnected,   // Invalid handle
            _ => CanSendStatus.DriverError,
        };

        /// <summary>
        /// TSMaster 返回码官方描述（用于 <c>tsapp_get_error_description</c> 失败时的兜底）。
        /// 只列本适配层会遇到的码；未知码返回 <c>null</c>，由调用方决定如何展示。
        /// </summary>
        public static string? GetTosunDescription(int code) => code switch
        {
            0 => "OK",
            1 => "Index out of range",
            2 => "Connect failed",
            3 => "Device not found",
            4 => "Error code not valid",
            5 => "HID device already connected",
            6 => "HID write data failed",
            7 => "HID read data failed",
            8 => "HID TX buffer overrun",
            9 => "HID TX buffer too large",
            10 => "HID RX packet report ID invalid",
            11 => "HID RX packet length invalid",
            12 => "Internal test failed",
            13 => "RX packet lost",
            31 => "Transmit timed out",
            41 => "HW API parameter invalid",
            49 => "Software API parameter invalid",
            52 => "Index out of bounds",
            58 => "CAN message transmit failed",
            59 => "No response from hardware",
            61 => "User CAN receive buffer empty",
            62 => "CAN total receive count <> desired count",
            67 => "TSMaster environment not ready",
            78 => "Feature not supported",
            80 => "read parameter overflow",
            81 => "Invalid application channel mapping",
            82 => "libTSMaster generic operation failed",
            83 => "item already exists",
            84 => "item not found",
            85 => "logical channel invalid",
            87 => "no init access, cannot set baudrate",
            88 => "the channel is inactive",
            89 => "the channel is not created",
            90 => "length of the appname is out of range",
            94 => "TSMaster is not installed",
            95 => "Library load failed",
            96 => "Library function not found",
            97 => "cannot find libTSMaster.dll, use \"set_libtsmaster_location\" to set its location before calling initialize_lib_tsmaster",
            98 => "PCAN generic operation error",
            99 => "Kvaser generic operation error",
            100 => "ZLG generic operation error",
            103 => "System variable not found",
            104 => "Incorrect system variable type",
            106 => "Specified baudrate not available",
            107 => "Device does not support sync. transmit",
            109 => "Cannot operate while app is connected",
            114 => "Cannot operate while application is connected, please stop application first",
            117 => "FIFO not enabled",
            118 => "Invalid handle",
            _ => null,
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
