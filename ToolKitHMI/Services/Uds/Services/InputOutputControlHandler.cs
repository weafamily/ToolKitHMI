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
            Array.Copy(context.DataIdentifier, 0, req, 1, context.DataIdentifier.Length);
            req[1 + context.DataIdentifier.Length] = subFn;
            if (context.DataPayload != null)
                Array.Copy(context.DataPayload, 0, req, 1 + context.DataIdentifier.Length + 1, context.DataPayload.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // 响应格式: 6F [DID_H] [DID_L] [controlParameter] [controlState#1] [controlState#2]...
            if (data.Length < 4)
                return UdsServiceResult.SuccessResult(SupportedSid, "输入输出控制执行成功 (响应数据不完整)", HexDump(data));

            string did = $"{data[1]:X2}{data[2]:X2}";
            byte controlParam = (byte)(data[3] & 0x7F); // 去掉 SPR 位
            string paramDesc = controlParam switch
            {
                0x00 => "归还控制权 (ReturnControlToECU)",
                0x01 => "重置默认值 (ResetToDefault)",
                0x02 => "冻结当前状态 (FreezeCurrentState)",
                0x03 => "短期调整 (ShortTermAdjustment)",
                _ => $"0x{controlParam:X2}"
            };

            // 控制状态数据 (ECU 回显实际使用的值)
            int stateLen = data.Length - 4;
            string stateHex = stateLen > 0
                ? BitConverter.ToString(data, 4, stateLen).Replace("-", " ")
                : "无";

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"DID: 0x{did} | 控制参数: {paramDesc} | 控制状态: {stateHex}",
                HexDump(data));
        }
    }
}
