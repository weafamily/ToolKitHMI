using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x31 — 路试控制 (RoutineControl)</b>
    /// </summary>
    public class RoutineControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x31;
        public override string ServiceName => "路试控制 (0x31)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("路试控制需要指定控制类型");
            if (context.DataIdentifier == null || context.DataIdentifier.Length < 2)
                throw new InvalidOperationException("路试控制需要指定例程标识符");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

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
        {
            string routineId = context.DataIdentifier != null
                ? BitConverter.ToString(context.DataIdentifier).Replace("-", "")
                : "??";
            return UdsServiceResult.SuccessResult(SupportedSid,
                $"例程 0x{routineId} 执行成功", HexDump(data));
        }
    }
}
