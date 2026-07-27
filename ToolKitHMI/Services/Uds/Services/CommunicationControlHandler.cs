using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x28 — 通讯控制 (CommunicationControl)</b>
    /// </summary>
    public class CommunicationControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x28;
        public override string ServiceName => "通讯控制 (0x28)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("通讯控制需要指定控制类型");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            byte commType = (byte)(context.DataPayload != null && context.DataPayload.Length > 0
                ? context.DataPayload[0]
                : 0x01);

            var request = new System.Collections.Generic.List<byte> { SupportedSid, subFn, commType };

            if (context.DataPayload != null && context.DataPayload.Length > 1)
            {
                request.AddRange(context.DataPayload[1..]);
            }

            return request.ToArray();
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string ctrlType = data.Length > 1 ? data[1] switch
            {
                0x00 => "启用收发",
                0x01 => "禁发启收",
                0x02 => "禁收启发",
                0x03 => "禁用收发",
                _ => $"0x{data[1]:X2}"
            } : "Unknown";

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"通讯控制: {ctrlType}", HexDump(data));
        }
    }
}
