using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// 统一的 Trace 文件读取入口：按扩展名（并嗅探 BLF 魔数）分派到 CSV / candump / ASC / BLF 解析器。
    /// <para>读取结果为按文件顺序排列的 <see cref="CanTraceFrame"/> 列表，供回放服务使用。</para>
    /// </summary>
    public static class CanTraceFileReader
    {
        /// <summary>读取 Trace 文件。</summary>
        /// <exception cref="ArgumentException">路径为空</exception>
        /// <exception cref="IOException">文件读取失败</exception>
        /// <exception cref="InvalidDataException">文件格式与扩展名不符且无法解析</exception>
        public static IReadOnlyList<CanTraceFrame> Read(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Trace 文件路径不能为空", nameof(filePath));

            CanTraceFormat format = DetectFormat(filePath);
            return format switch
            {
                CanTraceFormat.Blf => BlfTraceReader.ReadAll(filePath),
                CanTraceFormat.Asc => AscTraceReader.ReadAll(filePath),
                CanTraceFormat.Candump => ReadCandump(filePath),
                _ => ReadCsv(filePath),
            };
        }

        private static CanTraceFormat DetectFormat(string filePath)
        {
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                Span<byte> signature = stackalloc byte[4];
                if (stream.Read(signature) == 4 && signature.SequenceEqual("LOGG"u8))
                    return CanTraceFormat.Blf;
            }
            catch (IOException)
            {
                // 交由后续实际读取抛出更具体的异常
            }

            return CanTraceFormatDetector.FromPath(filePath);
        }

        private static IReadOnlyList<CanTraceFrame> ReadCsv(string filePath)
        {
            var frames = new List<CanTraceFrame>();

            foreach (string rawLine in File.ReadLines(filePath))
            {
                string line = rawLine.Trim();
                if (line.Length == 0)
                    continue;

                if (line.StartsWith("Timestamp", StringComparison.OrdinalIgnoreCase))
                    continue;

                string[] fields = SplitCsvLine(line);
                if (fields.Length < 9)
                    continue;

                if (!TryParseTimestamp(fields[0], out long unixTimeUs))
                    continue;

                if (!int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int channel))
                    channel = 0;

                if (!uint.TryParse(fields[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id))
                    continue;

                bool isExtended = fields[3].Trim() == "1";
                bool isCanFd = string.Equals(fields[4].Trim(), "CANFD", StringComparison.OrdinalIgnoreCase);
                bool brs = fields[5].Trim() == "1";
                bool isTx = string.Equals(fields[6].Trim(), "Tx", StringComparison.OrdinalIgnoreCase);
                bool isRemote = fields.Length > 10 && fields[10].Trim() == "1";
                // 远程位与 CAN FD 冲突时忽略远程位，优先保留有效的 FD 数据段
                if (isRemote && isCanFd)
                    isRemote = false;
                byte[] data = isRemote ? Array.Empty<byte>() : ParseHexBytes(fields[8]);

                int dlc = -1;
                if (int.TryParse(fields[7].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out int parsedDlc)
                    && parsedDlc >= 0 && parsedDlc <= CanDlc.MaxDlc
                    && (isRemote
                        ? parsedDlc <= CanDlc.MaxClassicLength
                        : CanDlc.DlcToLength(parsedDlc) == data.Length))
                {
                    dlc = parsedDlc;
                }

                long rawTicks = 0;
                if (fields.Length > 11)
                    long.TryParse(fields[11].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rawTicks);
                bool corrected = fields.Length > 12 && fields[12].Trim() == "1";

                frames.Add(new CanTraceFrame(
                    unixTimeUs,
                    channel,
                    id,
                    isExtended,
                    isCanFd,
                    brs && isCanFd,
                    IsRemoteFrame: isRemote,
                    isTx ? CanDirectionType.Tx : CanDirectionType.Rx,
                    data,
                    fields.Length > 9 ? fields[9] : null,
                    Dlc: dlc,
                    RawTimestampTicks: rawTicks,
                    TimestampCorrected: corrected));
            }

            return frames;
        }

        private static IReadOnlyList<CanTraceFrame> ReadCandump(string filePath)
        {
            var frames = new List<CanTraceFrame>();

            foreach (string rawLine in File.ReadLines(filePath))
            {
                if (TryParseCandump(rawLine.Trim(), out var frame))
                    frames.Add(frame);
            }

            return frames;
        }

        private static bool TryParseCandump(string line, out CanTraceFrame frame)
        {
            frame = null!;
            if (line.Length == 0 || line[0] != '(')
                return false;

            int close = line.IndexOf(')');
            if (close < 0)
                return false;

            if (!decimal.TryParse(line.AsSpan(1, close - 1), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out decimal seconds))
            {
                return false;
            }

            string rest = line.Substring(close + 1).Trim();
            int space = rest.IndexOf(' ');
            if (space <= 0 || space == rest.Length - 1)
                return false;

            string interfaceName = rest.Substring(0, space);
            string payloadText = rest.Substring(space + 1).Trim();

            int channel = 0;
            string digits = new string(interfaceName.Where(char.IsDigit).ToArray());
            if (digits.Length > 0)
                int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out channel);

            int hash = payloadText.IndexOf('#');
            if (hash <= 0)
                return false;

            string idText = payloadText.Substring(0, hash);
            if (!uint.TryParse(idText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id))
                return false;

            bool isExtended = idText.Length > 3;
            string body = payloadText.Substring(hash + 1);

            bool isCanFd = body.StartsWith("#", StringComparison.Ordinal);
            bool brs = false;

            if (isCanFd)
            {
                body = body.Substring(1);
                if (body.Length > 0)
                {
                    if (!int.TryParse(body.Substring(0, 1), NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out int fdFlags))
                    {
                        return false;
                    }

                    brs = (fdFlags & 0x1) != 0;
                    body = body.Substring(1);
                }
            }

            if (body.Length > 0 && (body[0] == 'R' || body[0] == 'r'))
            {
                // 远程请求帧：id#R 或 id#R<dlc>（dlc 为请求的数据长度）
                int remoteDlc = -1;
                if (body.Length > 1
                    && int.TryParse(body.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out int parsedDlc)
                    && parsedDlc >= 0 && parsedDlc <= CanDlc.MaxClassicLength)
                {
                    remoteDlc = parsedDlc;
                }

                frame = new CanTraceFrame(
                    (long)Math.Round(seconds * 1_000_000m),
                    channel,
                    id,
                    isExtended,
                    false,
                    false,
                    true,
                    CanDirectionType.Rx,
                    Array.Empty<byte>(),
                    Dlc: remoteDlc);
                return true;
            }

            byte[] data = ParseHexBytes(body);
            frame = new CanTraceFrame(
                (long)Math.Round(seconds * 1_000_000m),
                channel,
                id,
                isExtended,
                isCanFd,
                brs,
                IsRemoteFrame: false,
                CanDirectionType.Rx,
                data);
            return true;
        }

        private static bool TryParseTimestamp(string text, out long unixTimeUs)
        {
            unixTimeUs = 0;
            if (DateTime.TryParseExact(text.Trim(),
                    new[] { "yyyy-MM-dd HH:mm:ss.ffffff", "yyyy-MM-dd HH:mm:ss.fff" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime utc))
            {
                unixTimeUs = (utc.Ticks - DateTime.UnixEpoch.Ticks) / 10;
                return true;
            }

            return false;
        }

        private static byte[] ParseHexBytes(string text)
        {
            string compact = text.Replace(" ", string.Empty).Replace("-", string.Empty).Trim();
            if (compact.Length == 0)
                return Array.Empty<byte>();

            if (compact.Length % 2 != 0)
                compact = "0" + compact;

            try
            {
                return Convert.FromHexString(compact);
            }
            catch (FormatException)
            {
                return Array.Empty<byte>();
            }
        }

        /// <summary>按逗号拆分一行 CSV，支持双引号包裹（解码信号文本可能含逗号）。</summary>
        private static string[] SplitCsvLine(string line)
        {
            var fields = new List<string>();
            var builder = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        builder.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (ch == ',' && !inQuotes)
                {
                    fields.Add(builder.ToString());
                    builder.Clear();
                }
                else
                {
                    builder.Append(ch);
                }
            }

            fields.Add(builder.ToString());
            return fields.ToArray();
        }
    }
}
