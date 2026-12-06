using System;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x85 — DTC 设置控制 (ControlDTCSetting)</b>
    /// </summary>
    public class ControlDtcSettingHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x85;
        public override string ServiceName => "DTC 设置控制 (0x85)";

        /// <summary>
        /// ISO 14229-1:2020 — 0x85 请求必须包含 DTCSettingType（0x01 启用 / 0x02 禁用），
        /// 可选 DTCGroup 固定 3 字节。缺少设置类型时不再默认 0x01。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                return "0x85 DTC 设置控制必须指定设置类型（0x01 启用 / 0x02 禁用）";

            byte settingType = (byte)(context.SubFunctionId.Value & 0x7F);
            if (settingType != 0x01 && settingType != 0x02)
                return $"0x85 DTC 设置类型 0x{settingType:X2} 无效（有效值 0x01-0x02）";

            int payloadLength = context.DataPayload?.Length ?? 0;
            if (payloadLength != 0 && payloadLength != 3)
                return $"0x85 DTC 组必须为 3 字节或缺省（当前 {payloadLength} 字节）";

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

            var request = new System.Collections.Generic.List<byte> { SupportedSid, subFn };
            if (context.DataPayload is { Length: 3 })
                request.AddRange(context.DataPayload!);

            return request.ToArray();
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
