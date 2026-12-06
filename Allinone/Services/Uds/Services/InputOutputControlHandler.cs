using System;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x2F — 输入输出控制 (InputOutputControlByIdentifier)</b>
    /// </summary>
    public class InputOutputControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x2F;
        public override string ServiceName => "输入输出控制 (0x2F)";

        /// <summary>
        /// ISO 14229-1:2020 — 0x2F 请求格式为 <c>2F + DID(2 字节) + controlParameter(1 字节) + 控制状态</c>。
        /// controlParameter 有效值为 0x00-0x03，DID 固定 2 字节且 0x0000 为保留值。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                return "0x2F 输入输出控制必须指定控制参数";

            byte controlParameter = (byte)(context.SubFunctionId.Value & 0x7F);
            if (controlParameter > 0x03)
            {
                return $"0x2F 控制参数 0x{controlParameter:X2} 无效" +
                       "（有效值 0x00-0x03）";
            }

            if (context.DataIdentifier == null || context.DataIdentifier.Length != 2)
            {
                return $"0x2F DID 必须为 2 字节" +
                       $"（当前 {context.DataIdentifier?.Length ?? 0} 字节）";
            }

            if (context.DataIdentifier[0] == 0x00 && context.DataIdentifier[1] == 0x00)
                return "0x2F DID=0x0000 为保留值，校验无效";

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId!.Value | 0x80)
                : context.SubFunctionId!.Value;

            int payloadLength = context.DataPayload?.Length ?? 0;
            int len = 2 + 2 + payloadLength;
            byte[] req = new byte[len];
            req[0] = SupportedSid;
            Array.Copy(context.DataIdentifier!, 0, req, 1, 2);
            req[3] = subFn;
            if (payloadLength > 0)
                Array.Copy(context.DataPayload!, 0, req, 4, payloadLength);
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
