namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// ISO-TP 帧类型（包含标准类型 + ECU 非标准类型）。
    /// </summary>
    public enum IsoTpFrameKind : byte
    {
        /// <summary>经典 CAN 单帧 (PCI=0x0L, L=1-7)</summary>
        ClassicSingleFrame,
        /// <summary>CAN FD 单帧 escape (PCI=0x00, [0x00, len, data...])</summary>
        CanFdSingleFrameEscape,
        /// <summary>CAN FD 单帧 (PCI=len, 1-62, 帧>8字节)</summary>
        CanFdSingleFrame,
        /// <summary>标准首帧 (PCI高4位=0x1)</summary>
        FirstFrame,
        /// <summary>连续帧 (PCI高4位=0x2)</summary>
        ConsecutiveFrame,
        /// <summary>流控帧 (PCI高4位=0x3)</summary>
        FlowControl,
        /// <summary>未知/无效帧</summary>
        Unknown
    }
}
