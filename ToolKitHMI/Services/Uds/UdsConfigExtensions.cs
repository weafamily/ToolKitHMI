using System;
using System.Linq;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>UDS 配置模型扩展方法（SID 查找与字段解析）</summary>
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
}
