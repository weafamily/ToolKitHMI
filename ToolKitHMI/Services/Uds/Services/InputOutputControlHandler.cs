using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x2F — 输入输出控制 (InputOutputControlByIdentifier)</b>
    /// </summary>
    public class InputOutputControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x2F;
        public override string ServiceName => "输入输出控制 (0x2F)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("输入输出控制需要指定控制参数");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            if (context.DataIdentifier == null || context.DataIdentifier.Length < 2)
                throw new InvalidOperationException("输入输出控制需要提供 DID");

            int len = 2 + context.DataIdentifier.Length + (context.DataPayload?.Length ?? 0);
            byte[] req = new byte[len];
            req[0] = SupportedSid;
            req[1] = subFn;
            Array.Copy(context.DataIdentifier, 0, req, 2, context.DataIdentifier.Length);
            if (context.DataPayload != null)
                Array.Copy(context.DataPayload, 0, req, 2 + context.DataIdentifier.Length, context.DataPayload.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "输入输出控制执行成功", HexDump(data));
    }
}
