using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x3E — 测试仪在线 (TesterPresent)</b>
    /// </summary>
    public class TesterPresentHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x3E;
        public override string ServiceName => "测试仪在线 (0x3E)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte subFn = context.SuppressPositiveResponse
                ? (byte)((context.SubFunctionId ?? 0x00) | 0x80)
                : context.SubFunctionId ?? 0x00;
            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "在线保活确认", HexDump(data));
    }
}
