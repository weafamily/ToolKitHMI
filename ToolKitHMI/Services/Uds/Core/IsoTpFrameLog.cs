using System;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// ISO-TP 帧日志条目 — 记录单帧的收发方向、CAN ID、帧类型与原始字节，
    /// 用于 UI 帧级日志展示。
    /// </summary>
    public class IsoTpFrameLog
    {
        public IsoTpFrameDirection Direction { get; init; }
        public uint CanId { get; init; }
        public IsoTpFrameKind Kind { get; init; }
        public byte Pci { get; init; }
        public byte[] RawData { get; init; } = Array.Empty<byte>();
        public string Timestamp { get; init; } = string.Empty;

        public string DirectionDisplay => Direction == IsoTpFrameDirection.Send ? ">>>" : "<<<";

        public string KindDisplay => Kind switch
        {
            IsoTpFrameKind.ClassicSingleFrame => "SF",
            IsoTpFrameKind.CanFdSingleFrameEscape => "SF",
            IsoTpFrameKind.CanFdSingleFrame => "SF",
            IsoTpFrameKind.FirstFrame => "FF",
            IsoTpFrameKind.ConsecutiveFrame => "CF",
            IsoTpFrameKind.FlowControl => "FC",
            _ => "Unknown"
        };

        public string RawDataHex => BitConverter.ToString(RawData).Replace("-", " ");

        public string FrameSummary => $"{Timestamp} {DirectionDisplay} 0x{CanId:X} [{KindDisplay}] PCI=0x{Pci:X2} {RawDataHex}";
    }
}
