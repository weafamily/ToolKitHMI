using System;
using System.Globalization;
using System.Text;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 报文格式化与解析的纯函数集合。
    /// 提取自 <see cref="Allinone.ViewModels.CanToolViewModel"/>,便于单元测试覆盖。
    /// 所有方法均为静态、无副作用、线程安全。
    /// </summary>
    public static class CanMessageFormatter
    {
        /// <summary>
        /// 格式化原始数据,超过 16 字节时每 16 字节一组换行显示。
        /// 例: [0x12,0x34] → "12 34"
        ///     [0x12,...,0x34(17 字节)] → "12 ... 34\n12"
        /// </summary>
        public static string FormatRawData(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;

            var sb = new StringBuilder(data.Length * 3);
            for (int i = 0; i < data.Length; i += 16)
            {
                if (i > 0) sb.AppendLine();

                var chunkEnd = Math.Min(i + 16, data.Length);
                for (int j = i; j < chunkEnd; j++)
                {
                    if (j > i) sb.Append(' ');
                    sb.Append(data[j].ToString("X2", CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// 格式化时间戳为 HH:mm:ss.fff。
        /// </summary>
        public static string FormatTimestamp(DateTime dt) => dt.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        /// <summary>
        /// 按显式扩展标志格式化 CAN ID，支持"低 ID 扩展帧"（ID ≤ 0x7FF 但使用 29 位格式）。
        /// </summary>
        public static string FormatIdentifier(uint id, bool isExtended) =>
            isExtended ? $"0x{id:X8}" : $"0x{id:X3}";

        /// <summary>
        /// 协议格式显示：CAN FD → <c>CANFD</c>，经典 CAN → <c>CAN</c>。
        /// 标准/扩展 ID 格式由 <see cref="FormatIdFormatDisplay"/> 单独表达。
        /// </summary>
        public static string FormatFrameFormatDisplay(bool isCanFd) =>
            isCanFd ? "CANFD" : "CAN";

        /// <summary>
        /// ID 格式显示：29 位扩展帧 → <c>EXT</c>，11 位标准帧 → <c>STD</c>。
        /// </summary>
        public static string FormatIdFormatDisplay(bool isExtended) =>
            isExtended ? "EXT" : "STD";

        /// <summary>
        /// 将 CAN FD DLC 编码值映射为实际字节数。
        /// DLC 0-8 直接对应 0-8 字节;DLC 9-15 对应 CAN FD 编码(12,16,20,24,32,48,64 字节)。
        /// 超出标准范围的值按原值返回(防御性处理,与原 CanToolViewModel 行为一致)。
        /// </summary>
        public static int DlcToByteLength(int dlc)
        {
            if (dlc <= 8) return dlc;
            return dlc switch
            {
                9 => 12,
                10 => 16,
                11 => 20,
                12 => 24,
                13 => 32,
                14 => 48,
                15 => 64,
                _ => dlc
            };
        }

        /// <summary>
        /// 将数据调整为指定 DLC 对应的实际字节长度:不足补 0x00,超出则截取。
        /// 并通过 <paramref name="truncatedBytes"/> 返回被截掉的字节数（0 表示未截断），
        /// 供调用方对"数据超出 DLC 对应长度"给出显式提示，避免静默丢数据。
        /// </summary>
        public static byte[] NormalizeDataLength(byte[] data, int dlc, out int truncatedBytes)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            var targetLength = DlcToByteLength(dlc);
            if (data.Length == targetLength)
            {
                truncatedBytes = 0;
                return data;
            }

            if (data.Length > targetLength)
            {
                truncatedBytes = data.Length - targetLength;
                var truncated = new byte[targetLength];
                Array.Copy(data, truncated, targetLength);
                return truncated;
            }

            truncatedBytes = 0;
            var padded = new byte[targetLength];
            Array.Copy(data, padded, data.Length);
            return padded;
        }

        /// <summary>
        /// 解析十六进制字符串为 uint。
        /// 支持 "0x" 前缀(大小写不敏感)、无前缀、空字符串、null。
        /// 解析失败返回 0,与原 CanToolViewModel.ParseHexId 行为一致。
        /// 支持最高 29 位 CAN ID(0x1FFFFFFF)。
        /// </summary>
        public static uint ParseHexId(string? hex)
        {
            if (string.IsNullOrEmpty(hex)) return 0;
            hex = hex.Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                hex = hex[2..];

            return uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) ? id : 0;
        }

        /// <summary>
        /// 解析空格分隔的十六进制字符串为字节数组。
        /// 例: "12 34 FF" → [0x12, 0x34, 0xFF]
        /// 空字符串、null、含非法字符均返回空数组(防御性,与原 ParseHexData 行为一致)。
        /// </summary>
        public static byte[] ParseHexData(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<byte>();

            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var result = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                    return Array.Empty<byte>();

                result[i] = b;
            }
            return result;
        }

        /// <summary>
        /// 根据 DLC 生成默认数据字符串(空格分隔的 "00")。
        /// 例: DLC=8 → "00 00 00 00 00 00 00 00"
        ///     DLC=9 → 12 字节(CAN FD 编码映射)
        /// </summary>
        public static string GenerateDefaultData(int dlc)
        {
            if (dlc < 0) return string.Empty;

            var byteLength = DlcToByteLength(dlc);
            if (byteLength <= 0) return string.Empty;

            var parts = new string[byteLength];
            for (int i = 0; i < byteLength; i++)
                parts[i] = "00";

            return string.Join(' ', parts);
        }
    }
}
