using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Services;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>DTC 条目：0x19 请求且正响应时解析 DTC 信息。</summary>
    internal sealed class DtcDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
        {
            var reqUds = UdsMessageFormatter.StripIsoTpPci(UdsMessageFormatter.HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length < 2 || reqUds[0] != 0x19) return null;

            var respUds = UdsMessageFormatter.HexDisplayToBytes(entry.ResponsePayload);
            if (respUds.Length == 0 || respUds[0] == 0x7F) return null;

            string dtcInfo = ReadDtcInfoHandler.ParseDtcInfoForDisplay(respUds);
            return string.IsNullOrEmpty(dtcInfo)
                ? null
                : new LogDetailItem { Label = "DTC", Value = dtcInfo };
        }
    }
}
