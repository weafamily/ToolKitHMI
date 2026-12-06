using System;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Core
{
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
        /// <summary>
        /// SID 校验方向（P2-2）。解析器同时服务收发两侧，调用方必须显式声明方向：
        /// 发送帧首字节是请求 SID（0x00-0x3F），接收帧首字节是响应 SID（0x40-0xFF）。
        /// 响应 SID = 请求 SID + 0x40，故 0x85/0x87 等服务的正响应为 0xC5/0xC7，不能按 0x7F 截断。
        /// 不再提供"不区分方向"的 Any 值——它会放过回显请求帧被误判为响应单帧的情况。
        /// </summary>
        public enum SidScope
        {
            /// <summary>发送方向：请求 SID 0x00-0x3F。</summary>
            Request = 1,
            /// <summary>接收方向：响应 SID 0x40-0xFF（含负响应 0x7F；0x85/0x87 的正响应为 0xC5/0xC7）。</summary>
            Response = 2,
        }

        /// <summary>解析原始帧字节</summary>
        /// <param name="raw">原始帧数据</param>
        /// <param name="useCanFd">是否使用 CAN FD 格式（来自 UdsConnectionConfig.FdFrame）</param>
        /// <param name="sidScope">
        /// SID 校验方向；调用方必须显式传入 <see cref="SidScope.Request"/> /
        /// <see cref="SidScope.Response"/>，避免把回显请求帧误判为响应单帧。
        /// </param>
        /// <param name="addressExtension">
        /// 扩展寻址的地址字节 N_TA；非空时要求 <c>raw[0]</c> 与之匹配，
        /// 匹配后剥离该字节再按普通寻址解析（SF/FF/CF/FC 净荷相应少 1 字节）。
        /// 地址不匹配返回 Unknown，避免同 CAN ID 下其他地址的帧被误当作本连接响应。
        /// </param>
        public static IsoTpFrame Parse(byte[] raw, bool useCanFd, SidScope sidScope,
            byte? addressExtension = null)
        {
            if (addressExtension.HasValue)
            {
                if (raw == null || raw.Length < 2 || raw[0] != addressExtension.Value)
                    return new IsoTpFrame(IsoTpFrameKind.Unknown, 0, Array.Empty<byte>(),
                        rawLength: raw?.Length ?? 0);

                var inner = new byte[raw.Length - 1];
                Array.Copy(raw, 1, inner, 0, inner.Length);
                return Parse(inner, useCanFd, sidScope);
            }

            if (raw == null || raw.Length < 2)
                return new IsoTpFrame(IsoTpFrameKind.Unknown, 0, Array.Empty<byte>(), rawLength: raw?.Length ?? 0);

            byte pci = raw[0];
            int pciType = pci >> 4;

            if (useCanFd)
            {
                return ParseCanFdFrame(raw, pci, pciType, sidScope);
            }
            else
            {
                return ParseClassicCanFrame(raw, pci, pciType, sidScope);
            }
        }

        /// <summary>解析 CAN FD 帧</summary>
        private static IsoTpFrame ParseCanFdFrame(byte[] raw, byte pci, int pciType, SidScope sidScope)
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
                    if (IsValidUdsSid(possibleSid, sidScope))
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
                        int ffTotalLen = (raw[2] << 24) | (raw[3] << 16) | (raw[4] << 8) | (raw[5]);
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
        private static IsoTpFrame ParseClassicCanFrame(byte[] raw, byte pci, int pciType, SidScope sidScope)
        {
            // ── 经典 SF (PCI=0x0L，L=1-7) ──
            //    格式: [0x0L, SID, data...]，L=数据长度(1-7)
            if (pciType == (int)IsoTpPciType.SingleFrame)
            {
                int sfDataLen = pci & 0x0F;
                if (sfDataLen > 0 && sfDataLen <= UdsTiming.SingleFrameMaxData)
                {
                    if (raw.Length > 1 && IsValidUdsSid(raw[1], sidScope))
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
                int totalLen = (raw[2] << 24) | (raw[3] << 16) | (raw[4] << 8) | (raw[5]);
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

        /// <summary>
        /// 验证字节是否为指定方向下的有效 UDS SID（P2-2）。
        /// 请求方向：0x00-0x3F；响应方向：0x40-0xFF（响应 SID = 请求 SID + 0x40，
        /// 0x85/0x87 的正响应 0xC5/0xC7 必须被识别）。
        /// </summary>
        private static bool IsValidUdsSid(byte b, SidScope sidScope) => sidScope switch
        {
            SidScope.Request => b <= 0x3F,
            SidScope.Response => b >= 0x40,
            // 未定义的方向值一律判无效（防御非法枚举转换，不放行任意 SID）
            _ => false,
        };
    }
}
