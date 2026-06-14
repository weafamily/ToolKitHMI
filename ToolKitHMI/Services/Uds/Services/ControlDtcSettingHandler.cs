using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x85 — DTC 设置控制 (ControlDTCSetting)</b>
    /// </summary>
    public class ControlDtcSettingHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x85;
        public override string ServiceName => "DTC 设置控制 (0x85)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte subFn = context.SuppressPositiveResponse
                ? (byte)((context.SubFunctionId ?? 0x01) | 0x80)
                : context.SubFunctionId ?? 0x01;

            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string action = data.Length > 1 ? data[1] switch
            {
                0x01 => "DTC 记录已启用",
                0x02 => "DTC 记录已禁用",
                _ => $"0x{data[1]:X2}"
            } : "操作完成";

            return UdsServiceResult.SuccessResult(SupportedSid, action, HexDump(data));
        }
    }
}
