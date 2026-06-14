using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x19 — 读取 DTC 信息 (ReadDTCInformation)</b>
    /// </summary>
    public class ReadDtcInfoHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x19;
        public override string ServiceName => "读取 DTC 信息 (0x19)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte subFn = (context.SubFunctionId ?? 0x02);
            if (context.SuppressPositiveResponse) subFn |= 0x80;

            return new byte[] { SupportedSid, subFn, 0x00 };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string dtcCount = data.Length >= 3
                ? $"共 {(data[1] << 8 | data[2])} 个 DTC"
                : "DTC 信息已返回";

            return UdsServiceResult.SuccessResult(SupportedSid, dtcCount, HexDump(data));
        }
    }
}
