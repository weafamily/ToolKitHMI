using System;

namespace ToolKitHMI.Services.Uds.Core
{
    // ═══════════════════════════════════════════════════════════════
    //  帧模型 (Frame Model)
    // ═══════════════════════════════════════════════════════════════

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
        /// <summary>ECU 非标准首帧 (prefix 0x30/0x00, [prefix, lenHi, lenLo, data...])</summary>
        EcuFirstFrame,
        /// <summary>连续帧 (PCI高4位=0x2)</summary>
        ConsecutiveFrame,
        /// <summary>流控帧 (PCI高4位=0x3)</summary>
        FlowControl,
        /// <summary>未知/无效帧</summary>
        Unknown
    }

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

        public bool IsFirstFrame => Kind is IsoTpFrameKind.FirstFrame
            or IsoTpFrameKind.EcuFirstFrame;

        public bool IsMultiFrameData => IsFirstFrame || Kind == IsoTpFrameKind.ConsecutiveFrame;
    }

    // ═══════════════════════════════════════════════════════════════
    //  帧解析器 (Frame Parser) — 纯函数，无状态
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// ISO-TP 帧解析器 — 将原始字节解析为 <see cref="IsoTpFrame"/>。
    ///
    /// 解析优先级:
    ///   1. CAN FD SF escape (PCI=0x00, [0x00, len, SID, data...])
    ///   2. ECU 非标准 FF (prefix=0x30/0x00, [prefix, lenHi, lenLo, SID, data...])
    ///   3. CAN FD SF (PCI=len 1-62, 帧>8字节)
    ///   4. 标准 PCI 分派 (SF/FF/CF/FC)
    ///
    /// FF/SF 冲突消解:
    ///   PCI 高4位=0x1 时，若 FF 总长度合理且需要更多帧 → FF；否则 → CAN FD SF。
    /// </summary>
    public static class IsoTpFrameParser
    {
        /// <summary>解析原始帧字节</summary>
        /// <param name="raw">原始帧数据</param>
        /// <param name="useCanFd">是否使用 CAN FD 格式（来自 UdsConnectionConfig.FdFrame）</param>
        public static IsoTpFrame Parse(byte[] raw, bool useCanFd)
        {
            if (raw == null || raw.Length < 2)
                return new IsoTpFrame(IsoTpFrameKind.Unknown, 0, Array.Empty<byte>(), rawLength: raw?.Length ?? 0);

            byte pci = raw[0];
            int pciType = pci >> 4;

            if (useCanFd)
            {
                return ParseCanFdFrame(raw, pci, pciType);
            }
            else
            {
                return ParseClassicCanFrame(raw, pci, pciType);
            }
        }

        /// <summary>解析 CAN FD 帧</summary>
        private static IsoTpFrame ParseCanFdFrame(byte[] raw, byte pci, int pciType)
        {
            // ── CAN FD SF escape (PCI=0x00) ──
            //    格式: [0x00, len, SID, data...]
            //    当 CAN_DL > 8 时，Byte #1低4位固定为0作为转义标志，真正的 SF_DL 值被放到Byte #2中
            //    标准: ISO 15765-2:2016
            if (pci == 0x00 && raw.Length >= 3)
            {
                int sfDataLen = raw[1];
                int availableLen = raw.Length - 2;
                
                if (sfDataLen >= 1 && sfDataLen <= UdsTiming.CanFdSingleFrameMaxData)
                {
                    byte possibleSid = raw[2];
                    if (IsValidUdsSid(possibleSid))
                    {
                        int extractLen = Math.Min(sfDataLen, availableLen);
                        var data = new byte[extractLen];
                        Array.Copy(raw, 2, data, 0, extractLen);
                        return new IsoTpFrame(IsoTpFrameKind.CanFdSingleFrameEscape, pci, data, rawLength: raw.Length);
                    }
                }
            }

            // ── CAN FD SF (PCI=len 1-62) ──
            //    格式: [len, SID, data...]，len=数据长度(1-62)
            if (pci >= 1 && pci <= UdsTiming.CanFdSingleFrameMaxData)
            {
                // 排除 CF(高4位=2)和 FC(高4位=3)
                if (pciType == (int)IsoTpPciType.ConsecutiveFrame)
                    return ParseConsecutiveFrame(raw, pci);

                if (pciType == (int)IsoTpPciType.FlowControl)
                    return ParseFlowControl(raw, pci);

                // FF/SF 冲突消解: PCI 高4位=1 → 可能是 FF
                if (pciType == (int)IsoTpPciType.FirstFrame)
                {
                    // 检查是否为 CAN FD FF 转义格式
                    // P1-11 ②：FD 路径保留 8 字节 escape 检测（DLC=8 的 FD 帧合法，
                    // 经典 FF_DL=(pci低4位<<8)|raw[1] 解码为 0 时仅 escape 解释有意义）；
                    // 经典路径的防护在 ParseFirstFrame（allowFdEscape=false）。
                    if (raw.Length >= 7 && (pci & 0x0F) == 0x00 && raw[1] == 0x00)
                    {
                        // CAN FD FF 转义: FF_DL 在 Byte #3-#6
                        int ffTotalLen = (raw[2] << 24) | (raw[3] << 16) | (raw[4] << 8) | raw[5];
                        int ffDataLen = Math.Min(raw.Length - 6, ffTotalLen);
                        var ffData = new byte[ffDataLen];
                        Array.Copy(raw, 6, ffData, 0, ffDataLen);
                        return new IsoTpFrame(IsoTpFrameKind.FirstFrame, pci, ffData,
                            totalLen: ffTotalLen, rawLength: raw.Length);
                    }

                    // 经典 FF
                    int classicFfTotalLen = ((pci & 0x0F) << 8) | (raw.Length > 1 ? raw[1] : 0);
                    if (classicFfTotalLen > 0 && classicFfTotalLen <= UdsTiming.MaxPduSize
                        && classicFfTotalLen > raw.Length - 2)
                    {
                        return ParseFirstFrame(raw, pci, allowFdEscape: true);
                    }
                }

                // 是 CAN FD SF
                int extractLen = Math.Min(pci, raw.Length - 1);
                var data = new byte[extractLen];
                Array.Copy(raw, 1, data, 0, extractLen);
                return new IsoTpFrame(IsoTpFrameKind.CanFdSingleFrame, pci, data, rawLength: raw.Length);
            }

            // ── 标准 PCI 分派（FF/CF/FC）──
            return pciType switch
            {
                (int)IsoTpPciType.FirstFrame => ParseFirstFrame(raw, pci, allowFdEscape: true),
                (int)IsoTpPciType.ConsecutiveFrame => ParseConsecutiveFrame(raw, pci),
                (int)IsoTpPciType.FlowControl => ParseFlowControl(raw, pci),
                _ => new IsoTpFrame(IsoTpFrameKind.Unknown, pci, raw, rawLength: raw.Length)
            };
        }

        /// <summary>解析经典 CAN 帧</summary>
        private static IsoTpFrame ParseClassicCanFrame(byte[] raw, byte pci, int pciType)
        {
            // ── 经典 SF (PCI=0x0L，L=1-7) ──
            //    格式: [0x0L, SID, data...]，L=数据长度(1-7)
            if (pciType == (int)IsoTpPciType.SingleFrame)
            {
                int sfDataLen = pci & 0x0F;
                if (sfDataLen > 0 && sfDataLen <= UdsTiming.SingleFrameMaxData)
                {
                    if (raw.Length > 1 && IsValidUdsSid(raw[1]))
                    {
                        return ParseClassicSingleFrame(raw, pci);
                    }
                }
            }

            // ── 标准 PCI 分派 ──
            return pciType switch
            {
                // P1-11 ②：经典路径永远不允许 FD escape（经典帧最长 8 字节，
                // (pci低4位<<8)|raw[1] 可能解码出 0x000/0x100 等形态，但绝无 escape 语义）
                (int)IsoTpPciType.FirstFrame => ParseFirstFrame(raw, pci, allowFdEscape: false),
                (int)IsoTpPciType.ConsecutiveFrame => ParseConsecutiveFrame(raw, pci),
                (int)IsoTpPciType.FlowControl => ParseFlowControl(raw, pci),
                _ => new IsoTpFrame(IsoTpFrameKind.Unknown, pci, raw, rawLength: raw.Length)
            };
        }

        // ── 私有解析方法 ──

        private static IsoTpFrame ParseClassicSingleFrame(byte[] raw, byte pci)
        {
            int dataLen = pci & 0x0F;
            if (dataLen > 0 && dataLen <= UdsTiming.SingleFrameMaxData)
            {
                int extractLen = Math.Min(dataLen, raw.Length - 1);
                var data = new byte[extractLen];
                Array.Copy(raw, 1, data, 0, extractLen);
                return new IsoTpFrame(IsoTpFrameKind.ClassicSingleFrame, pci, data, rawLength: raw.Length);
            }
            return new IsoTpFrame(IsoTpFrameKind.Unknown, pci, raw, rawLength: raw.Length);
        }

        private static IsoTpFrame ParseFirstFrame(byte[] raw, byte pci, bool allowFdEscape)
        {
            // 检查是否为 CAN FD FF 转义格式
            // 当 FF_DL > 4095 时，Byte #1低4位=0且Byte #2=0作为转义标志
            // 真正的 FF_DL 放到 Byte #3 至 Byte #6 共4个字节中（大端序）
            // 标准: ISO 15765-2:2016
            // P1-11 ②：escape 分支仅允许在 CAN FD 路径（allowFdEscape=true）命中——
            // 经典 CAN 路径（useCanFd=false）的 8 字节 FF 即使 pci 低 4 位=0 且 raw[1]=0
            // 也绝不进入 escape 分支，否则会把 raw[2..5] 拼成 4 字节大端长度，
            // 产生远超 MaxPduSize 的异常长度 → "多帧响应长度异常"。
            if (allowFdEscape && raw.Length >= 7 && (pci & 0x0F) == 0x00 && raw[1] == 0x00)
            {
                int totalLen = (raw[2] << 24) | (raw[3] << 16) | (raw[4] << 8) | raw[5];
                // CAN FD FF转义: 数据从 byte6 开始
                int dataLen = Math.Min(raw.Length - 6, totalLen);
                var data = new byte[dataLen];
                Array.Copy(raw, 6, data, 0, dataLen);
                return new IsoTpFrame(IsoTpFrameKind.FirstFrame, pci, data,
                    totalLen: totalLen, rawLength: raw.Length);
            }

            // 经典 CAN FF: Byte #1低4位 + Byte #2 = FF_DL (最大4095)
            int classicTotalLen = ((pci & 0x0F) << 8) | (raw.Length > 1 ? raw[1] : 0);
            int classicDataLen = Math.Min(raw.Length - 2, classicTotalLen);
            var classicData = new byte[classicDataLen];
            Array.Copy(raw, 2, classicData, 0, classicDataLen);
            return new IsoTpFrame(IsoTpFrameKind.FirstFrame, pci, classicData,
                totalLen: classicTotalLen, rawLength: raw.Length);
        }

        private static IsoTpFrame ParseConsecutiveFrame(byte[] raw, byte pci)
        {
            int seqNum = pci & 0x0F;
            int dataLen = raw.Length - 1;
            var data = new byte[dataLen];
            Array.Copy(raw, 1, data, 0, dataLen);
            return new IsoTpFrame(IsoTpFrameKind.ConsecutiveFrame, pci, data,
                seqNum: seqNum, rawLength: raw.Length);
        }

        private static IsoTpFrame ParseFlowControl(byte[] raw, byte pci)
        {
            var fs = (FlowStatus)(pci & 0x0F);
            byte bs = raw.Length > 1 ? raw[1] : (byte)0;
            byte stMin = raw.Length > 2 ? raw[2] : (byte)0;
            return new IsoTpFrame(IsoTpFrameKind.FlowControl, pci, Array.Empty<byte>(),
                fs: fs, bs: bs, stMin: stMin, rawLength: raw.Length);
        }

        /// <summary>验证字节是否为有效 UDS SID (请求 SID 0x00-0x3F, 正响应 0x40-0x7F)</summary>
        private static bool IsValidUdsSid(byte b) =>
            b <= 0x7F;
    }

    // ═══════════════════════════════════════════════════════════════
    //  帧编码器 (Frame Encoder) — 根据 FdFrame 标志生成原始字节
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// ISO-TP 帧编码器 — 根据 <see cref="FdFrame"/> 标志生成帧字节。
    /// FdFrame=true: CAN FD 格式（SF escape, 64字节多帧）
    /// FdFrame=false: 经典 CAN 格式（8字节帧）
    /// </summary>
    public enum IsoTpFrameDirection
{
    Send,
    Receive
}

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
        IsoTpFrameKind.EcuFirstFrame => "FF",
        IsoTpFrameKind.ConsecutiveFrame => "CF",
        IsoTpFrameKind.FlowControl => "FC",
        _ => "Unknown"
    };

    public string RawDataHex => BitConverter.ToString(RawData).Replace("-", " ");

    public string FrameSummary => $"{Timestamp} {DirectionDisplay} 0x{CanId:X} [{KindDisplay}] PCI=0x{Pci:X2} {RawDataHex}";
}

public static class IsoTpFrameEncoder
    {
        /// <summary>获取单帧最大数据长度</summary>
        public static int GetSingleFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;

        /// <summary>获取首帧最大数据长度</summary>
        public static int GetFirstFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdFirstFrameMaxData : UdsTiming.FirstFrameMaxData;

        /// <summary>获取连续帧最大数据长度</summary>
        public static int GetConsecutiveFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdConsecutiveFrameMaxData : UdsTiming.ConsecutiveFrameMaxData;

        /// <summary>获取帧总大小</summary>
        public static int GetFrameSize(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdFrameSize : 8;

        /// <summary>编码单帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeSingleFrame(byte[] data, bool fdFrame)
        {
            if (data.Length <= UdsTiming.SingleFrameMaxData)
            {
                // 短数据（≤7字节）：使用经典 CAN SF 格式
                //   格式: [0x0L, data...]  (PCI=0x0L, L=数据长度)
                if (fdFrame)
                {
                    // CAN FD 模式：填充到至少 8 字节（ISO 15765-2:2016 要求 CAN FD 帧最小 8 字节）
                    //   有效 DLC 最小为 8，不足部分用 0xAA 填充
                    const int minCanFdFrameSize = 8;
                    var frame = new byte[minCanFdFrameSize];
                    frame[0] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, 1, data.Length);
                    // 填充剩余字节为 0xAA（ISO 15765-2 推荐的填充值）
                    for (int i = data.Length + 1; i < minCanFdFrameSize; i++)
                        frame[i] = 0xAA;
                    return (frame, true);
                }
                else
                {
                    // 经典 CAN 模式：按实际长度返回（CAN 控制器会填充到 8 字节）
                    var frame = new byte[data.Length + 1];
                    frame[0] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, 1, data.Length);
                    return (frame, false);
                }
            }

            // 长数据（8-62字节）：使用 CAN FD SF escape
            //   格式: [0x00, len, data...]
            //   仅当配置支持 CAN FD 时才使用此路径
            if (!fdFrame)
                throw new InvalidOperationException("经典 CAN 不支持超过 7 字节的单帧，数据长度: " + data.Length);

            var fdFrameData = new byte[data.Length + 2];
            fdFrameData[0] = 0x00;
            fdFrameData[1] = (byte)(data.Length & 0xFF);
            Array.Copy(data, 0, fdFrameData, 2, data.Length);
            return (fdFrameData, true);
        }

        /// <summary>编码首帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeFirstFrame(byte[] data, int totalLen, bool fdFrame)
        {
            int frameSize = GetFrameSize(fdFrame);
            int ffMaxData = GetFirstFrameMaxData(fdFrame);
            var frame = new byte[frameSize];
            frame[0] = (byte)(((byte)IsoTpPciType.FirstFrame << 4) | ((totalLen >> 8) & 0x0F));
            frame[1] = (byte)(totalLen & 0xFF);
            int firstDataLen = Math.Min(data.Length, ffMaxData);
            Array.Copy(data, 0, frame, 2, firstDataLen);
            return (frame, fdFrame);
        }

        /// <summary>编码连续帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeConsecutiveFrame(byte[] data, int offset, int len,
            byte seqNum, bool fdFrame)
        {
            int frameSize = GetFrameSize(fdFrame);
            var frame = new byte[frameSize];
            frame[0] = (byte)(((byte)IsoTpPciType.ConsecutiveFrame << 4) | (seqNum & 0x0F));
            Array.Copy(data, offset, frame, 1, len);
            return (frame, fdFrame);
        }

        /// <summary>编码流控帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeFlowControl(FlowStatus fs, byte blockSize, byte stMin, bool fdFrame)
        {
            // FC 帧固定 3 字节有效数据（PCI + BS + STmin），
            // 无论 CAN FD 还是经典 CAN，均以 8 字节经典 CAN 帧发送（ISO 15765-2:2016），
            // 与单帧短数据（≤7 字节）规则一致，不带 FD/BRS 标志。
            // fdFrame 参数保留用于接口兼容，FC 编码不再依赖它。
            var frame = new byte[8];
            frame[0] = (byte)(((byte)IsoTpPciType.FlowControl << 4) | (byte)fs);
            frame[1] = blockSize;
            frame[2] = stMin;
            return (frame, false);
        }
    }
}
