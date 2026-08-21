using System;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// 响应净荷分析结果：供 Payload/ASCII 策略共用的中间表示。
    /// </summary>
    internal sealed record UdsResponsePayloadInfo(bool IsParseable, bool IsNegativeResponse, byte[] Payload, int Length);

    /// <summary>
    /// 响应净荷提取器：从日志条目中解析请求 SID 与响应 UDS 净荷。
    /// 语义逐字节等价于原 UdsToolViewModel 的 BuildResponsePayloadLength/Hex/Ascii 三方法：
    ///   - 请求或响应净荷不可解析 → IsParseable=false, Length=-1
    ///   - 负响应 (0x7F) → IsParseable=true, IsNegativeResponse=true, Length=0, Payload=空
    ///   - 正响应但净荷 ≤ 1+回显字节 → IsParseable=true, Length=0, Payload=空
    ///   - 否则 → IsParseable=true, Length=净荷长, Payload=净荷
    /// </summary>
    internal static class UdsResponsePayloadExtractor
    {
        public static UdsResponsePayloadInfo Analyze(UdsLogEntry entry)
        {
            var reqUds = UdsMessageFormatter.StripIsoTpPci(UdsMessageFormatter.HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length == 0)
                return new UdsResponsePayloadInfo(false, false, Array.Empty<byte>(), -1);

            byte requestSid = reqUds[0];

            var respUds = UdsMessageFormatter.HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0)
                return new UdsResponsePayloadInfo(false, false, Array.Empty<byte>(), -1);

            if (respUds[0] == 0x7F)
                return new UdsResponsePayloadInfo(true, true, Array.Empty<byte>(), 0);

            int headerLen = 1 + UdsMessageFormatter.GetResponseEchoLength(requestSid);
            if (respUds.Length <= headerLen)
                return new UdsResponsePayloadInfo(true, false, Array.Empty<byte>(), 0);

            var payload = new byte[respUds.Length - headerLen];
            Array.Copy(respUds, headerLen, payload, 0, payload.Length);
            return new UdsResponsePayloadInfo(true, false, payload, payload.Length);
        }
    }
}
