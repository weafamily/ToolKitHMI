using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x14 — 清除诊断信息 (ClearDiagnosticInformation)</b>
    /// </summary>
    public class ClearDiagnosticInfoHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x14;
        public override string ServiceName => "清除诊断信息 (0x14)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            // 0x14 [DTC组高] [DTC组中] [DTC组低]
            // 0xFFFFFF = 清除所有 DTC
            byte[] dtcGroup = context.DataPayload != null && context.DataPayload.Length == 3
                ? context.DataPayload
                : new byte[] { 0xFF, 0xFF, 0xFF };

            byte[] req = new byte[4];
            req[0] = SupportedSid;
            Array.Copy(dtcGroup, 0, req, 1, 3);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "诊断信息已清除", HexDump(data));
    }
}
