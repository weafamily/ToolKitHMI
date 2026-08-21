using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolKitHMI.Services.Uds
{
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
