using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>JSON 诊断服务配置根对象</summary>
    public class UdsServiceRootConfig
    {
        [JsonPropertyName("Connection")]
        public UdsConnectionConfig Connection { get; set; } = new();

        [JsonPropertyName("Services")]
        public List<UdsServiceConfig> Services { get; set; } = new();

        [JsonPropertyName("ParameterPreset")]
        public UdsParameterPresetConfig ParameterPreset { get; set; } = new();

        /// <summary>
        /// 命令序列预设列表，每个元素为 "$Cmd:..." 格式字符串。
        /// 格式：$Cmd:{cmd1},{cmd2},...,{name}，其中 cmd 为连续十六进制字节流，
        /// 最后一个字段为命令序列名称（如 "$Cmd:1003,31011234,3101FFFF,boot热身"）。
        /// </summary>
        [JsonPropertyName("CmdPresets")]
        public List<string> CmdPresets { get; set; } = new();

        [JsonPropertyName("Version")]
        public string Version { get; set; } = "1.0";

        [JsonPropertyName("LastModified")]
        public string LastModified { get; set; } = string.Empty;

        [JsonPropertyName("Description")]
        public string Description { get; set; } = "UDS 诊断服务配置";
    }

    /// <summary>UDS 连接配置（CAN ID + 安全算法）</summary>
    public class UdsConnectionConfig
    {
        /// <summary>物理寻址请求 CAN ID（Tester → ECU）</summary>
        [JsonPropertyName("RequestCanId")]
        public string RequestCanId { get; set; } = "0x7E4";

        /// <summary>物理寻址响应 CAN ID（ECU → Tester）</summary>
        [JsonPropertyName("ResponseCanId")]
        public string ResponseCanId { get; set; } = "0x7EC";

        /// <summary>功能寻址 CAN ID（默认 0x7DF，用于 TesterPresent 广播）</summary>
        [JsonPropertyName("FunctionCanId")]
        public string FunctionCanId { get; set; } = "0x7DF";

        /// <summary>安全算法类型（对应 OemType 枚举名，如 B70KSVDC / B70KSVIU / Avatr / Supplier）</summary>
        [JsonPropertyName("SecurityAlgorithm")]
        public string SecurityAlgorithm { get; set; } = "B70KSVDC";

        /// <summary>S3 会话超时时间（秒），ISO 14229-1 默认 5 秒</summary>
        [JsonPropertyName("SessionTimeoutSeconds")]
        public int SessionTimeoutSeconds { get; set; } = 5;

        /// <summary>是否使用 CAN FD 帧格式（默认 true）。
        /// true: 所有帧使用 CAN FD 格式（最大 64 字节，SF escape 编码）
        /// false: 所有帧使用经典 CAN 格式（最大 8 字节）</summary>
        [JsonPropertyName("FdFrame")]
        public bool FdFrame { get; set; } = true;

        /// <summary>CAN FD 帧是否启用比特率切换（BRS, Bit Rate Switch），默认 true。
        /// 仅在 FdFrame=true 时有效。
        /// true: FD 帧在数据段使用高比特率传输
        /// false: FD 帧始终使用标称比特率（无 BRS）</summary>
        [JsonPropertyName("FdBrs")]
        public bool FdBrs { get; set; } = true;

        /// <summary>P2_CAN — 服务响应超时 (ms)，ISO 14229-1 默认 50ms</summary>
        [JsonPropertyName("P2TimeoutMs")]
        public int P2TimeoutMs { get; set; } = 50;

        /// <summary>P2*_CAN — 扩展响应超时 (ms)，ISO 14229-1 默认 5000ms</summary>
        [JsonPropertyName("P2StarTimeoutMs")]
        public int P2StarTimeoutMs { get; set; } = 5000;

        /// <summary>N_Bs — 发送方等待流控帧超时 (ms)，ISO 15765-2 默认 75ms</summary>
        [JsonPropertyName("N_BsTimeoutMs")]
        public int N_BsTimeoutMs { get; set; } = 75;

        /// <summary>N_Cr — 接收方等待连续帧超时 (ms)，ISO 15765-2 默认 75ms</summary>
        [JsonPropertyName("N_CrTimeoutMs")]
        public int N_CrTimeoutMs { get; set; } = 75;

        /// <summary>STmin — 连续帧最小间隔时间 (ms)，ISO 15765-2 默认 10ms，取值引用 <see cref="UdsTiming.STminMs"/> 常量</summary>
        [JsonPropertyName("STminMs")]
        public int STminMs { get; set; } = UdsTiming.STminMs;

        /// <summary>BS (Block Size) — 流控帧允许的连续帧数量，0 表示不限制，取值引用 <see cref="UdsTiming.BlockSize"/> 常量</summary>
        [JsonPropertyName("BlockSize")]
        public int BlockSize { get; set; } = UdsTiming.BlockSize;

        /// <summary>启用的 UDS 服务列表（用于运行时服务过滤）</summary>
        [JsonPropertyName("EnabledServices")]
        public List<string>? EnabledServices { get; set; }

        public bool IsServiceEnabled(byte sid)
        {
            if (EnabledServices == null || EnabledServices.Count == 0)
                return true;
            string sidHex = $"0x{sid:X2}";
            return EnabledServices.Any(s => s.Equals(sidHex, StringComparison.OrdinalIgnoreCase));
        }
    }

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
    }

    /// <summary>参数预设总配置</summary>
    public class UdsParameterPresetConfig
    {
        [JsonPropertyName("0x22")]
        public List<UdsParameterPresetJson>? Service0x22 { get; set; }

        [JsonPropertyName("0x2E")]
        public List<UdsWriteParameterPresetJson>? Service0x2E { get; set; }

        [JsonPropertyName("0x2F")]
        public List<UdsWriteParameterPresetJson>? Service0x2F { get; set; }

        [JsonPropertyName("0x31")]
        public List<UdsWriteParameterPresetJson>? Service0x31 { get; set; }

        public List<UdsParameterPresetJson> GetForService(byte sid) => sid switch
        {
            0x22 => Service0x22 ?? new(),
            0x2E => Service0x2E?.ToList<UdsParameterPresetJson>() ?? new(),
            0x2F => Service0x2F?.ToList<UdsParameterPresetJson>() ?? new(),
            0x31 => Service0x31?.ToList<UdsParameterPresetJson>() ?? new(),
            _ => new()
        };
    }

    public static class UdsConfigExtensions
    {
        public static UdsServiceConfig? GetServiceBySid(this UdsServiceRootConfig config, byte sid)
        {
            string sidHex = $"0x{sid:X2}";
            return config.Services.FirstOrDefault(s => s.Sid.Equals(sidHex, StringComparison.OrdinalIgnoreCase));
        }

        public static byte? ParseSubFunction(this UdsServiceConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.SubFunctionId))
                return null;
            if (byte.TryParse(config.SubFunctionId.TrimStart('0', 'x', 'X'), System.Globalization.NumberStyles.HexNumber, null, out byte result))
                return result;
            return null;
        }

        public static byte[]? ParseDid(this UdsServiceConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.Did))
                return null;
            try
            {
                string did = config.Did.Replace("0x", "").Replace("X", "").Replace(" ", "");
                if (did.Length != 4)
                    return null;
                return new[] { Convert.ToByte(did.Substring(0, 2), 16), Convert.ToByte(did.Substring(2, 2), 16) };
            }
            // P1-20：限定捕获 Convert.ToByte 实际抛出的两种解析异常（AGENTS 5.2 禁止裸 catch）
            catch (FormatException)
            {
                return null;
            }
            catch (OverflowException)
            {
                return null;
            }
        }

        public static byte[]? ParseDataPayload(this UdsServiceConfig config)
        {
            if (string.IsNullOrWhiteSpace(config.DataPayload))
                return null;
            try
            {
                string[] parts = config.DataPayload.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                return parts.Select(p => Convert.ToByte(p.TrimStart('0', 'x', 'X'), 16)).ToArray();
            }
            // P1-20：限定捕获 Convert.ToByte 实际抛出的两种解析异常（AGENTS 5.2 禁止裸 catch）
            catch (FormatException)
            {
                return null;
            }
            catch (OverflowException)
            {
                return null;
            }
        }
    }

    /// <summary>JSON 参数预设基类（读/写服务通用：IsDefault + DataIdentifier）</summary>
    public class UdsParameterPresetJson
    {
        [JsonPropertyName("IsDefault"), JsonPropertyOrder(0)]
        public bool IsDefault { get; set; }

        [JsonPropertyName("DataIdentifier"), JsonPropertyOrder(1)]
        public UdsDataIdentifierJson DataIdentifier { get; set; } = new();
    }

    /// <summary>JSON 写服务参数预设（0x2E/0x2F/0x31）：在基类基础上增加 DefaultValue</summary>
    public class UdsWriteParameterPresetJson : UdsParameterPresetJson
    {
        [JsonPropertyName("DefaultValue"), JsonPropertyOrder(2)]
        public string DefaultValue { get; set; } = string.Empty;
    }

    /// <summary>JSON DataIdentifier 定义</summary>
    public class UdsDataIdentifierJson
    {
        [JsonPropertyName("DataIdentifier")]
        public string DataIdentifier { get; set; } = string.Empty;

        [JsonPropertyName("DidDescription")]
        public string DidDescription { get; set; } = string.Empty;
    }

    /// <summary>
    /// 命令序列预设（由 "$Cmd:..." 配置字符串解析得到）。
    /// 表示一组按顺序执行的诊断命令，例如 boot 热身：进入扩展会话 + 依次启动多个例程。
    /// </summary>
    public class UdsCmdPreset
    {
        /// <summary>命令序列名称（$Cmd: 字符串最后一个字段，如 "boot热身"）</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>命令序列中的各命令原始字节（首字节为 SID），如 [0x10,0x03]、[0x31,0x01,0x12,0x34]</summary>
        public List<byte[]> Commands { get; set; } = new();

        /// <summary>ComboBox 显示文本</summary>
        public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(未命名命令)" : Name;

        private const string CmdPrefix = "$Cmd:";

        /// <summary>
        /// 解析 "$Cmd:{cmd1},{cmd2},...,{name}" 格式字符串。
        /// 规则：最后一个逗号分隔字段为名称，其余字段均为连续十六进制字节流（偶数长度）。
        /// </summary>
        /// <returns>解析成功返回预设；前缀缺失、字段不足或名称缺失时返回 null。</returns>
        public static UdsCmdPreset? TryParse(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var trimmed = raw.Trim();
            if (!trimmed.StartsWith(CmdPrefix, StringComparison.OrdinalIgnoreCase))
                return null;

            var body = trimmed.Substring(CmdPrefix.Length).Trim();
            var parts = body.Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Trim())
                            .Where(p => p.Length > 0)
                            .ToArray();

            // 至少需要 1 条命令 + 1 个名称
            if (parts.Length < 2)
                return null;

            var preset = new UdsCmdPreset { Name = parts[^1] };
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var bytes = ParseHexBytes(parts[i]);
                if (bytes != null)
                    preset.Commands.Add(bytes);
            }

            return preset.Commands.Count > 0 ? preset : null;
        }

        private static byte[]? ParseHexBytes(string hex)
        {
            if (hex.Length == 0 || hex.Length % 2 != 0)
                return null;

            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, null, out bytes[i]))
                    return null;
            }
            return bytes;
        }
    }
}
