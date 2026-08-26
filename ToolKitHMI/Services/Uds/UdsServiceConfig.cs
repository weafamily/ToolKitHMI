using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>单个 UDS 服务配置节点</summary>
    public class UdsServiceConfig
    {
        [JsonPropertyName("Sid")]
        public string Sid { get; set; } = "0x00";

        [JsonPropertyName("DisplayName")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonPropertyName("SubFunctionId")]
        public string? SubFunctionId { get; set; }

        [JsonPropertyName("Did")]
        public string? Did { get; set; }

        [JsonPropertyName("DataPayload")]
        public string? DataPayload { get; set; }

        /// <summary>
        /// 尝试把 <see cref="Sid"/>（"0x22"/"22"）解析为字节。
        /// 解析失败返回 false。
        /// </summary>
        public bool TryParseSid(out byte sid)
        {
            return TryParseHexByte(Sid, out sid);
        }

        /// <summary>
        /// 尝试把 <see cref="SubFunctionId"/>（"0x03"/"3"）解析为字节。
        /// 为空或解析失败返回 false，out 置 0。
        /// </summary>
        public bool TryParseSubFunction(out byte subFunction)
        {
            subFunction = 0;
            if (string.IsNullOrWhiteSpace(SubFunctionId)) return false;
            return TryParseHexByte(SubFunctionId, out subFunction);
        }

        /// <summary>十六进制字符串（可选 "0x" 前缀）解析为 byte。</summary>
        internal static bool TryParseHexByte([NotNullWhen(true)] string? hex, out byte value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            var sanitized = hex.Replace("0x", "", StringComparison.Ordinal)
                               .Replace("0X", "", StringComparison.Ordinal);
            return byte.TryParse(sanitized, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }
    }
}