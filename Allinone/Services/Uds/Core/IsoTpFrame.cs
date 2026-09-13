using System;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// ISO-TP 帧的强类型表示 — 由 <see cref="IsoTpFrameParser"/> 从原始字节解析得到。
    /// 所有帧类型共用此结构，通过 <see cref="Kind"/> 区分。
    /// </summary>
    public readonly struct IsoTpFrame
    {
        /// <summary>帧类型</summary>
        public IsoTpFrameKind Kind { get; }

        /// <summary>原始 PCI 字节</summary>
        public byte Pci { get; }

        /// <summary>帧数据载荷（不含 PCI 头），已根据帧类型提取</summary>
        public byte[] Data { get; }

        /// <summary>多帧总长度（仅 FF 有效）</summary>
        public int TotalLen { get; }

        /// <summary>CF 序列号（仅 CF 有效）</summary>
        public int SequenceNumber { get; }

        /// <summary>FC 流控状态（仅 FC 有效）</summary>
        public FlowStatus FlowStatus { get; }

        /// <summary>FC 块大小（仅 FC 有效）</summary>
        public byte BlockSize { get; }

        /// <summary>FC STmin（仅 FC 有效）</summary>
        public byte STmin { get; }

        /// <summary>原始帧长度（用于判断 CAN FD vs 经典 CAN）</summary>
        public int RawLength { get; }

        public IsoTpFrame(IsoTpFrameKind kind, byte pci, byte[] data,
            int totalLen = 0, int seqNum = 0,
            FlowStatus fs = FlowStatus.ContinueToSend, byte bs = 0, byte stMin = 0,
            int rawLength = 0)
        {
            Kind = kind;
            Pci = pci;
            Data = data;
            TotalLen = totalLen;
            SequenceNumber = seqNum;
            FlowStatus = fs;
            BlockSize = bs;
            STmin = stMin;
            RawLength = rawLength;
        }

        public bool IsSingleFrame => Kind is IsoTpFrameKind.ClassicSingleFrame
            or IsoTpFrameKind.CanFdSingleFrameEscape
            or IsoTpFrameKind.CanFdSingleFrame;

        public bool IsFirstFrame => Kind is IsoTpFrameKind.FirstFrame;

        public bool IsMultiFrameData => IsFirstFrame || Kind == IsoTpFrameKind.ConsecutiveFrame;
    }
}
