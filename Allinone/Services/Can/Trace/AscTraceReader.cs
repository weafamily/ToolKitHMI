using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Vector ASCII（.asc）Trace 读取器。
    /// <para>
    /// 容忍 CANoe/CANalyzer 与常见工具导出的文本差异：忽略注释/事件行，识别
    /// <c>时间 [CANFD] 通道 方向 ID [BRS] d/r DLC 数据...</c> 结构；扩展帧 ID 以 <c>x</c> 结尾。
    /// </para>
    /// </summary>
    public static class AscTraceReader
    {
        /// <summary>读取整个 ASC 文件。</summary>
        /// <exception cref="IOException">文件读取失败</exception>
        public static IReadOnlyList<CanTraceFrame> ReadAll(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Trace 文件路径不能为空", nameof(filePath));

            var frames = new List<CanTraceFrame>();
            long baseUnixUs = 0;

            foreach (string rawLine in File.ReadLines(filePath))
            {
                string line = rawLine.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("date ", StringComparison.OrdinalIgnoreCase))
                {
                    baseUnixUs = TryParseDate(line.Substring(5).Trim());
                    continue;
                }

                if (line.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase))
                {
                    if (baseUnixUs == 0)
                        baseUnixUs = TryParseDate(line.Substring("Begin Triggerblock".Length).Trim());
                    continue;
                }

                if (TryParseFrame(line, baseUnixUs, out var frame))
                    frames.Add(frame);
            }

            return frames;
        }

        private static bool TryParseFrame(string line, long baseUnixUs, out CanTraceFrame frame)
        {
            frame = null!;

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 6)
                return false;

            if (!double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                return false;

            int index = 1;
            bool isCanFd = false;
            if (string.Equals(tokens[index], "CANFD", StringComparison.OrdinalIgnoreCase))
            {
                isCanFd = true;
                index++;
                if (tokens.Length <= index)
                    return false;
            }

            if (!int.TryParse(tokens[index++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channel))
                return false;

            if (tokens.Length <= index)
                return false;

            // 两种列序都存在：经典帧为「通道 ID 方向」，CAN FD 行为「通道 方向 ID」
            string idToken;
            string directionText;
            if (IsDirectionToken(tokens[index]))
            {
                directionText = tokens[index++];
                if (tokens.Length <= index)
                    return false;
                idToken = tokens[index++];
            }
            else
            {
                idToken = tokens[index++];
                if (tokens.Length <= index)
                    return false;
                directionText = tokens[index++];
            }

            if (!IsDirectionToken(directionText))
                return false;

            bool isExtended = idToken.EndsWith("x", StringComparison.OrdinalIgnoreCase);
            if (isExtended)
                idToken = idToken.Substring(0, idToken.Length - 1);

            if (!uint.TryParse(idToken, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id))
                return false;

            bool bitRateSwitch = false;
            if (tokens.Length > index && string.Equals(tokens[index], "BRS", StringComparison.OrdinalIgnoreCase))
            {
                bitRateSwitch = true;
                index++;
            }

            if (tokens.Length <= index)
                return false;

            string frameType = tokens[index++];
            if (!string.Equals(frameType, "d", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(frameType, "r", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool isRemote = string.Equals(frameType, "r", StringComparison.OrdinalIgnoreCase);

            if (tokens.Length <= index
                || !int.TryParse(tokens[index++], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dlc))
            {
                return false;
            }

            var data = new List<byte>(Math.Min(dlc, CanDlc.MaxFdLength));
            for (; index < tokens.Length && data.Count < CanDlc.MaxFdLength; index++)
            {
                string hex = tokens[index];
                if (hex.Length == 0 || hex.Length > 2
                    || !byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                {
                    break;
                }

                data.Add(value);
            }

            long unixTimeUs = baseUnixUs + (long)Math.Round(seconds * 1_000_000.0);
            byte[] payload = isRemote ? Array.Empty<byte>() : data.ToArray();

            frame = new CanTraceFrame(
                unixTimeUs,
                Math.Max(0, channel - 1),
                id,
                isExtended,
                isCanFd,
                bitRateSwitch && isCanFd,
                isRemote,
                directionText.StartsWith("T", StringComparison.OrdinalIgnoreCase)
                    ? CanDirectionType.Tx
                    : CanDirectionType.Rx,
                payload,
                Dlc: dlc <= CanDlc.MaxDlc
                     && (isRemote || CanDlc.DlcToLength(dlc) == payload.Length)
                    ? dlc
                    : -1);

            return true;
        }

        private static bool IsDirectionToken(string token)
            => token.StartsWith("R", StringComparison.OrdinalIgnoreCase)
               || token.StartsWith("T", StringComparison.OrdinalIgnoreCase);

        private static long TryParseDate(string text)
        {
            string[] formats =
            {
                "ddd MMM d hh:mm:ss.fff tt yyyy",
                "ddd MMM dd hh:mm:ss.fff tt yyyy",
                "ddd MMM d HH:mm:ss.fff yyyy",
            };

            if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out DateTime date))
            {
                return new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc))
                    .ToUnixTimeMilliseconds() * 1000L;
            }

            return 0;
        }
    }
}
