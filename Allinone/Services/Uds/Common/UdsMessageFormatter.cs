using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Allinone.Services.Uds.Core;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// UDS 报文格式化与解析的纯函数集合。
    /// 提取自 <see cref="Allinone.ViewModels.UdsToolViewModel"/>,便于单元测试覆盖。
    /// 所有方法均为静态、无副作用、线程安全。
    /// </summary>
    public static class UdsMessageFormatter
    {
        /// <summary>
        /// 将日志显示的 HEX 字符串(含空格、换行)解析为字节数组。
        /// 空字符串、null、含非法字符均返回空数组(防御性,与原 HexDisplayToBytes 行为一致)。
        /// </summary>
        public static byte[] HexDisplayToBytes(string? hexDisplay)
        {
            if (string.IsNullOrWhiteSpace(hexDisplay)) return Array.Empty<byte>();
            var cleaned = hexDisplay.Replace('\n', ' ').Replace('\r', ' ');
            var parts = cleaned.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var bytes = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                    return Array.Empty<byte>();
            }
            return bytes;
        }

        /// <summary>
        /// 判断是否为有效的 UDS 服务 ID。
        /// 正响应 SID 范围: 0x40-0x7F(含负响应 0x7F)。
        /// 请求 SID 范围: 0x00-0x3F,返回 false。
        /// </summary>
        public static bool IsValidUdsSid(byte sid) => sid >= 0x40 && sid <= 0x7F;

        /// <summary>
        /// 剥离 ISO-TP PCI,提取 UDS 净荷数据(不含填充字节)。
        /// 支持以下格式:
        ///   - 经典 SF (PCI=0x01-0x07): 低 4 位 = 数据长度
        ///   - CAN FD SF escape (PCI=[0x00, dataLen]): 声明长度不能大于实际可用字节数
        ///   - 首帧 FF (PCI=[0x1X, 0xXX]): 日志可能只含首帧
        ///   - 异常帧 fallback: 跳过 CAN FD SF escape,从第 3 字节提取有效数据(去除尾部 0xCC 填充)
        /// </summary>
        public static byte[] StripIsoTpPci(byte[]? rawFrame)
        {
            if (rawFrame == null || rawFrame.Length < 1) return Array.Empty<byte>();
            byte pci = rawFrame[0];

            // CAN FD SF escape: PCI = [0x00, dataLen]
            if (pci == 0x00 && rawFrame.Length >= 3)
            {
                int dataLen = rawFrame[1];
                int available = rawFrame.Length - 2;

                if (dataLen <= available)
                {
                    var result = new byte[dataLen];
                    Array.Copy(rawFrame, 2, result, 0, dataLen);
                    return result;
                }
            }

            // 经典 SF: PCI = 0x0L (低 4 位 = 数据长度)
            if (pci >= 0x01 && pci <= 0x07)
            {
                int dataLen = pci & 0x0F;
                int available = rawFrame.Length - 1;
                int take = Math.Min(dataLen, available);
                var result = new byte[take];
                Array.Copy(rawFrame, 1, result, 0, take);
                return result;
            }

            // FF (First Frame): PCI = [0x1X, 0xXX] — 日志可能只含首帧
            if ((pci & 0xF0) == 0x10 && rawFrame.Length >= 2)
            {
                int totalLen = ((pci & 0x0F) << 8) | rawFrame[1];
                int available = rawFrame.Length - 2;
                int take = Math.Min(totalLen, available);
                var result = new byte[take];
                Array.Copy(rawFrame, 2, result, 0, take);
                return result;
            }

            // Fallback: 当无法匹配任何标准格式时,尝试提取有效的 UDS 数据
            // 异常帧示例: 00 12 67 01 CC CC CC CC CC
            // - PCI=0x00,但声明长度远大于实际数据,跳过 CAN FD SF escape
            // - 从第 3 字节开始提取有效数据(只去除尾部 0xCC 填充)
            if (rawFrame.Length >= 3 && IsValidUdsSid(rawFrame[2]))
            {
                int startIndex = 2;
                int endIndex = rawFrame.Length;

                // 只去除尾部的 0xCC 填充(从末尾向前扫描)
                while (endIndex > startIndex && rawFrame[endIndex - 1] == 0xCC)
                {
                    endIndex--;
                }

                if (endIndex > startIndex)
                {
                    int length = endIndex - startIndex;
                    var result = new byte[length];
                    Array.Copy(rawFrame, startIndex, result, 0, length);
                    return result;
                }
            }

            return Array.Empty<byte>();
        }

        /// <summary>
        /// 根据请求 SID 返回正响应中 SID 之后的回显字节数(DID 或子功能)。
        /// 响应格式: [ResponseSID] [echo...] [payload...]
        /// </summary>
        public static int GetResponseEchoLength(byte requestSid)
        {
            return requestSid switch
            {
                0x22 or 0x2E => 2,    // DID (2 字节)
                0x2F => 3,             // DID (2B) + controlOption (1B)
                0x31 => 3,             // subFunction (1B) + routineId (2B)
                0x27 or 0x10 or 0x11 or 0x19 or 0x28 or 0x85 => 1, // subFunction
                0x14 or 0x3E => 0,     // 无回显
                0x23 => 1,             // addressAndLengthFormatIdentifier
                _ => 1                 // 默认: subFunction
            };
        }

        /// <summary>
        /// 将字节数组转换为 ASCII 显示。
        /// 可打印字符 (0x20-0x7E) 原样显示,不可打印字符用 '.' 替代。
        /// </summary>
        public static string BytesToAscii(byte[]? bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            var sb = new StringBuilder(bytes.Length);
            foreach (var b in bytes)
                sb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
            return sb.ToString();
        }

        /// <summary>
        /// 将字节数组转换为空格分隔的十六进制字符串。
        /// 例: [0x12, 0x34, 0xFF] → "12 34 FF"
        /// </summary>
        public static string BytesToHex(byte[]? bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            var sb = new StringBuilder(bytes.Length * 3);
            for (int i = 0; i < bytes.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>
        /// 将十六进制字符串解析为 uint(用于 CAN ID 解析)。
        /// 支持 "0x"/"0X" 前缀(大小写不敏感)、空格、空字符串、null。
        /// 解析失败返回 0,与原 ParseHexToUInt 行为一致。
        /// </summary>
        public static uint ParseHexToUInt(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0;
            var clean = hex.Replace("0x", "").Replace("0X", "").Replace(" ", "");
            return uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var val) ? val : 0;
        }

        /// <summary>
        /// 根据 ISO-TP 帧类型 + PCI 计算显示用的有效数据长度（去除 CAN 帧物理填充字节）。
        /// <para>
        /// 支持所有 ISO-TP 帧类型:
        ///   - 单帧（ClassicSingleFrame / CanFdSingleFrameEscape / CanFdSingleFrame）:
        ///     以 PCI 声明长度为下限，向后延伸到最后一个非零字节，
        ///     保留 ECU 在物理填充区写入的非零数据（如 FE 01），同时不误删声明长度内的有效 0x00。
        ///   - FirstFrame / ConsecutiveFrame / FlowControl: 返回物理帧长度
        /// </para>
        /// </summary>
        /// <param name="kind">ISO-TP 帧类型</param>
        /// <param name="rawData">原始 CAN 帧数据（含 PCI 头）</param>
        /// <returns>显示用有效数据长度（含 PCI 头），最小 0</returns>
        public static int CalculateIsoTpFrameEffectiveLength(IsoTpFrameKind kind, byte[]? rawData)
        {
            if (rawData == null || rawData.Length == 0)
                return 0;

            byte pci = rawData[0];

            switch (kind)
            {
                case IsoTpFrameKind.ClassicSingleFrame:
                {
                    int sfDl = pci & 0x0F;
                    int declaredLen = Math.Min(rawData.Length, 1 + sfDl);
                    return ExtendToLastNonZero(rawData, declaredLen);
                }

                case IsoTpFrameKind.CanFdSingleFrameEscape:
                {
                    if (rawData.Length < 2) return rawData.Length;
                    int sfDl = rawData[1];
                    int declaredLen = Math.Min(rawData.Length, 2 + sfDl);
                    return ExtendToLastNonZero(rawData, declaredLen);
                }

                case IsoTpFrameKind.CanFdSingleFrame:
                {
                    int sfDl = pci;
                    if (sfDl < 1 || sfDl > UdsTiming.CanFdSingleFrameMaxData)
                        sfDl = rawData.Length - 1;
                    int declaredLen = Math.Min(rawData.Length, 1 + sfDl);
                    return ExtendToLastNonZero(rawData, declaredLen);
                }

                case IsoTpFrameKind.FirstFrame:
                {
                    if (rawData.Length >= 7 && (pci & 0x0F) == 0x00 && rawData[1] == 0x00)
                        return rawData.Length;
                    return rawData.Length;
                }

                case IsoTpFrameKind.ConsecutiveFrame:
                case IsoTpFrameKind.FlowControl:
                    return rawData.Length;

                default:
                    return rawData.Length;
            }
        }

        /// <summary>
        /// 在 PCI 声明长度的基础上向后延伸到最后一个非零字节。
        /// 用于单帧有效长度计算：ECU 可能在 CAN 物理填充区写入非零数据（如 FE 01），
        /// 这些字节需要被显示；同时保证不会低于声明长度，避免误删声明数据内的有效 0x00。
        /// </summary>
        private static int ExtendToLastNonZero(byte[] rawData, int declaredLen)
        {
            int lastNonZero = declaredLen - 1;
            for (int i = declaredLen; i < rawData.Length; i++)
            {
                if (rawData[i] != 0x00)
                    lastNonZero = i;
            }
            return lastNonZero + 1;
        }

        /// <summary>
        /// 从帧日志提取指定方向的实际帧字节流 hex 显示（空格分隔，连续流）：
        /// 按帧顺序串联各帧 RawData（跳过流控帧），不做任何显示层加工——
        /// 不截断尾部填充、不合成填充字节、不分行（换行由 UI 按列宽自然处理）。
        ///
        /// 这是诊断日志请求/响应列的统一数据入口（Single Source of Truth）：
        /// 帧日志（状态机 LogFrame 记录）即帧级证据的唯一来源（FrameLogs）。
        /// CAN FD 短帧含编码器 0xAA 物理填充、经典 CAN 发送帧为编码器有效字节、
        /// 接收帧为 ECU 实际发送字节（含其真实填充）——所见即总线所传。
        ///
        /// 方向差异（2026-09-04 0x78 显示缺陷修复）：
        /// - 发送方向：超时重试会累计多次相同发送帧，仅取<b>首次传输尝试</b>的帧
        ///   （SF/FF 起始一次尝试，再次出现 SF/FF 即下一轮重发，截止）——
        ///   重发次数由传输层错误信息注明，帧级证据（全部重发帧）保留在 FrameLogs。
        /// - 接收方向：新 SF/FF 开启<b>新一段响应</b>（0x78 中间响应、首负后正等合法多响应序列），
        ///   <b>重置累加器只保留最后一段</b> = 最终有效响应——与 result.ResponseData、状态列
        ///   语义一致；与 UdsProtocolStack.SumFrameLengths 接收方向的"最后一段"逻辑同构（DLC 对齐）。
        ///   中间响应的帧级证据保留在 FrameLogs。
        /// </summary>
        /// <param name="frameLogs">本次请求的帧日志（收发双向）</param>
        /// <param name="direction">提取方向（Send=请求列，Receive=响应列）</param>
        /// <returns>发送方向=首次传输尝试 / 接收方向=最后一段响应的连续 hex 流；该方向无任何帧时返回空串（调用方走推测兜底）</returns>
        public static string BuildFrameStreamHex(IReadOnlyList<IsoTpFrameLog>? frameLogs, IsoTpFrameDirection direction)
        {
            if (frameLogs == null || frameLogs.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            bool attemptStarted = false;
            foreach (IsoTpFrameLog frame in frameLogs)
            {
                if (frame.Direction != direction || frame.Kind == IsoTpFrameKind.FlowControl)
                    continue;

                if (frame.Kind != IsoTpFrameKind.ConsecutiveFrame)
                {
                    if (direction == IsoTpFrameDirection.Send)
                    {
                        // 发送方向：SF/FF 开启新一轮传输尝试——超时重发必重发完整帧序，
                        // 仅取首次尝试（再次出现 SF/FF 即下一轮重发，截止）
                        if (attemptStarted)
                            break;
                    }
                    else
                    {
                        // 接收方向：新 SF/FF 开启新一段响应（0x78 中间响应、首负后正等），
                        // 重置累加器只保留最后一段 = 最终有效响应（与响应 DLC 同源对齐）
                        sb.Clear();
                    }
                    attemptStarted = true;
                }

                byte[] raw = frame.RawData ?? Array.Empty<byte>();
                for (int i = 0; i < raw.Length; i++)
                {
                    if (sb.Length > 0)
                        sb.Append(' ');
                    sb.Append(raw[i].ToString("X2"));
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 构建响应列的“完整交换流” hex 显示：最终有效响应段的接收帧 + 测试端流控帧，
        /// 按帧日志的真实时间顺序串联（含各帧 PCI 与物理填充），与标准总线数据流逐帧一致。
        ///
        /// 段起点 = 最后一次接收方向非 CF/非 FC 帧（即最终有效响应的 SF/FF）；
        /// 该段之后的接收帧（FF/CF）与发送方向流控帧（TX 30 xx）全部按序输出，
        /// 0x78 等中间响应段及其流控帧不计入（与 result.ResponseData 的最终响应语义一致）。
        /// 发送方向的请求帧（SF/FF/CF）不属于响应交换流，不输出（请求列已单独展示）。
        /// </summary>
        /// <param name="frameLogs">本次请求的帧日志（收发双向）</param>
        /// <returns>最终响应段的“RX 帧 + TX 流控帧”连续 hex 流；无接收帧时返回空串（调用方走推测兜底）</returns>
        public static string BuildExchangeStreamHex(IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            IReadOnlyList<IsoTpFrameLog> frames = SelectExchangeFrames(frameLogs);
            if (frames.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            foreach (IsoTpFrameLog frame in frames)
            {
                byte[] raw = frame.RawData ?? Array.Empty<byte>();
                for (int b = 0; b < raw.Length; b++)
                {
                    if (sb.Length > 0)
                        sb.Append(' ');
                    sb.Append(raw[b].ToString("X2"));
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 从帧日志中筛选“请求流”的帧：发送方向的请求帧（SF/FF/CF），
        /// 以及接收方向的流控帧（ECU 对多帧请求回应的 30 xx，按时间顺序夹在请求帧之间展示）；
        /// 不含发送方向流控帧（接收多帧响应时测试端发出的 30 xx，已在响应列展示）。
        /// 供请求列逐帧显示使用，与响应列保持同一行格式（CAN ID + 帧长 + 帧数据）。
        /// </summary>
        public static IReadOnlyList<IsoTpFrameLog> SelectRequestFrames(IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (frameLogs == null || frameLogs.Count == 0)
                return Array.Empty<IsoTpFrameLog>();

            var frames = new List<IsoTpFrameLog>();
            foreach (IsoTpFrameLog frame in frameLogs)
            {
                bool isSendRequest = frame.Direction == IsoTpFrameDirection.Send
                    && frame.Kind != IsoTpFrameKind.FlowControl;
                // 多帧请求时 ECU 回应的流控帧（RX 30 xx），按总线真实顺序显示在请求帧之间
                bool isEcuFlowControl = frame.Direction == IsoTpFrameDirection.Receive
                    && frame.Kind == IsoTpFrameKind.FlowControl;

                if (isSendRequest || isEcuFlowControl)
                    frames.Add(frame);
            }
            return frames;
        }

        /// <summary>
        /// 从帧日志中筛选“响应交换流”的帧：最终有效响应段（最后一次接收方向的 SF/FF 起）
        /// 之后的接收帧 + 发送方向流控帧（TX 30 xx），按真实时间顺序返回。
        /// 供响应列 hex 串与逐帧显示行共用同一选取口径。
        /// </summary>
        public static IReadOnlyList<IsoTpFrameLog> SelectExchangeFrames(IReadOnlyList<IsoTpFrameLog>? frameLogs)
        {
            if (frameLogs == null || frameLogs.Count == 0)
                return Array.Empty<IsoTpFrameLog>();

            // 定位最终有效响应段的起点：最后一次接收方向的 SF/FF
            int segmentStart = -1;
            for (int i = 0; i < frameLogs.Count; i++)
            {
                IsoTpFrameLog frame = frameLogs[i];
                if (frame.Direction == IsoTpFrameDirection.Receive
                    && frame.Kind != IsoTpFrameKind.ConsecutiveFrame
                    && frame.Kind != IsoTpFrameKind.FlowControl)
                    segmentStart = i;
            }

            if (segmentStart < 0)
                return Array.Empty<IsoTpFrameLog>();

            var frames = new List<IsoTpFrameLog>();
            for (int i = segmentStart; i < frameLogs.Count; i++)
            {
                IsoTpFrameLog frame = frameLogs[i];
                // 保留接收帧（响应对端）与发送方向流控帧（测试端 30 xx），其余发送帧不输出
                bool isResponseFrame = frame.Direction == IsoTpFrameDirection.Receive;
                bool isFlowControl = frame.Kind == IsoTpFrameKind.FlowControl;
                if (isResponseFrame || isFlowControl)
                    frames.Add(frame);
            }
            return frames;
        }

        /// <summary>
        /// 构造 ISO-TP 消息的"有效字节流"hex 显示（空格分隔）：包含各帧 PCI 头与全部净荷，
        /// 不含物理层填充字节、不强制 8 字节分行（换行由 UI 按列宽自然处理）。
        ///
        /// 帧结构与 <see cref="Core.IsoTpFrameEncoder"/> 编码规则一致：
        ///   净荷 ≤ 7B:  [SF PCI: 0x0L] [payload]                 —— 经典 SF（FD 模式短净荷同样用 1 字节 PCI）
        ///   净荷 8-62B: [SF escape: 00 LL] [payload]             —— 仅 CAN FD
        ///   净荷 > 上限: [FF PCI: 1H LL] [首帧净荷] [CF PCI: 2i] [后续净荷]…
        ///
        /// 例: [10 03](2B) → "02 10 03"（02 为 SF PCI 长度声明）。
        ///
        /// 仅作无帧日志时的兜底推测路径（如 VM 校验失败条目、TesterPresent）；
        /// 有帧日志时必须用 <see cref="BuildFrameStreamHex"/> 实测路径，保证与响应列一致。
        /// </summary>
        /// <param name="data">UDS 净荷（不含 PCI）</param>
        /// <param name="useCanFd">CAN FD 帧格式（true=62B 单帧上限/64B 多帧，false=经典 8 字节帧）</param>
        public static string BuildIsoTpMessageHex(byte[]? data, bool useCanFd)
        {
            if (data == null || data.Length == 0)
                return string.Empty;

            int sfMax = useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;

            var bytes = new List<byte>(data.Length + 8);

            if (data.Length <= sfMax)
            {
                if (useCanFd && data.Length > UdsTiming.SingleFrameMaxData)
                {
                    // CAN FD SF escape（净荷 8-62B）：2 字节 PCI
                    bytes.Add(0x00);
                    bytes.Add((byte)data.Length);
                }
                else
                {
                    // 经典 SF PCI（FD 模式短净荷同样使用 1 字节 PCI）
                    bytes.Add((byte)data.Length);
                }
                bytes.AddRange(data);
            }
            else
            {
                // 多帧：FF PCI + 首帧净荷 + 逐 CF PCI + 后续净荷
                int ffMax = useCanFd ? UdsTiming.CanFdFirstFrameMaxData : UdsTiming.FirstFrameMaxData;
                int cfMax = useCanFd ? UdsTiming.CanFdConsecutiveFrameMaxData : UdsTiming.ConsecutiveFrameMaxData;

                bytes.Add((byte)(0x10 | ((data.Length >> 8) & 0x0F)));
                bytes.Add((byte)(data.Length & 0xFF));
                int offset = Math.Min(ffMax, data.Length);
                bytes.AddRange(data.AsSpan(0, offset));

                byte seq = 1;
                while (offset < data.Length)
                {
                    int len = Math.Min(cfMax, data.Length - offset);
                    bytes.Add((byte)(0x20 | (seq & 0x0F)));
                    bytes.AddRange(data.AsSpan(offset, len));
                    offset += len;
                    seq = (byte)((seq + 1) & 0x0F);
                }
            }

            return BitConverter.ToString(bytes.ToArray()).Replace("-", " ");
        }

        /// <summary>
        /// 统一 CAN 帧格式化引擎：先构建完整字节序列，再按每行 8 字节切分输出。
        /// 请求/响应帧的填充字节统一取 UdsTiming.CanFdPaddingByte。
        /// </summary>
        /// <param name="data">原始 UDS 净荷数据</param>
        /// <param name="padByte">填充字节（取 UdsTiming.CanFdPaddingByte）</param>
        /// <param name="includePci">是否包含 ISO-TP PCI 头</param>
        /// <param name="useCanFd">是否使用 CAN FD 格式</param>
        public static string FormatIsoTpFrames(byte[]? data, byte padByte, bool includePci, bool useCanFd)
        {
            if (data == null || data.Length == 0)
                return string.Empty;

            const int LINE_SIZE = 8;
            int sfMax = useCanFd ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;

            var bytes = new System.Collections.Generic.List<byte>(data.Length + 16);

            if (data.Length <= sfMax && includePci)
            {
                if (useCanFd && data.Length > UdsTiming.SingleFrameMaxData)
                {
                    // SF escape：补齐到合法 CAN FD 数据长度（如 34B 净荷 → 36B 帧 → 48B），
                    // 与编码器/实测帧长度规则保持一致，避免兜底显示 0x28 这类非法 DLC
                    bytes.Add(0x00);
                    bytes.Add((byte)data.Length);
                    bytes.AddRange(data);
                    int frameSize = UdsTiming.GetValidCanFdLength(bytes.Count);
                    while (bytes.Count < frameSize)
                        bytes.Add(padByte);
                }
                else
                {
                    bytes.Add((byte)data.Length);
                    bytes.AddRange(data);
                    while (bytes.Count % LINE_SIZE != 0)
                        bytes.Add(padByte);
                }
            }
            else
            {
                if (includePci)
                {
                    byte ffPciHigh = (byte)(0x10 | ((data.Length >> 8) & 0x0F));
                    byte ffPciLow = (byte)(data.Length & 0xFF);
                    bytes.Add(ffPciHigh);
                    bytes.Add(ffPciLow);
                }
                bytes.AddRange(data);
                while (bytes.Count % LINE_SIZE != 0)
                    bytes.Add(padByte);

                if (padByte == 0xAA)
                {
                    for (int i = 0; i < LINE_SIZE; i++)
                        bytes.Add(0xAA);
                }
            }

            var sb = new StringBuilder(bytes.Count * 3);
            for (int i = 0; i < bytes.Count; i++)
            {
                if (i > 0)
                {
                    if (i % LINE_SIZE == 0)
                        sb.AppendLine();
                    else
                        sb.Append(' ');
                }
                sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
