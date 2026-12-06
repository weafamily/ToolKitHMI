using System;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x87 — 链路控制 (LinkControl)</b>
    ///
    /// 请求：linkControlType(1) + linkControlRecord(0~n，可选)。
    /// 正响应：SID|0x40 + linkControlType(1) + linkControlParameterRecord(0~n，可选)。
    /// linkControlType 有效值见 <see cref="LinkControlType"/>。
    /// </summary>
    public class LinkControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x87;
        public override string ServiceName => "链路控制 (0x87)";

        /// <summary>校验 linkControlType 必须存在且为 0x01-0x03；linkControlRecord 可选。</summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                return "0x87 链路控制必须指定 linkControlType（0x01-0x03）";

            byte linkControlType = (byte)(context.SubFunctionId.Value & 0x7F);
            if (linkControlType is < 1 or > 3)
                return $"0x87 linkControlType 0x{linkControlType:X2} 无效（有效值 0x01-0x03）";

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte linkControlType = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId!.Value | 0x80)
                : context.SubFunctionId!.Value;

            byte[] record = context.DataPayload ?? Array.Empty<byte>();
            var request = new byte[2 + record.Length];
            request[0] = SupportedSid;
            request[1] = linkControlType;
            Array.Copy(record, 0, request, 2, record.Length);
            return request;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            if (data.Length < 2)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = "0x87 正响应缺少 linkControlType 回显"
                };

            string typeName = data[1] switch
            {
                (byte)LinkControlType.VerifyModeTransitionWithFixedParameter => "固定参数验证模式切换",
                (byte)LinkControlType.VerifyModeTransitionWithSpecificParameter => "特定参数验证模式切换",
                (byte)LinkControlType.TransitionMode => "切换模式",
                _ => $"0x{data[1]:X2}"
            };

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"链路控制: {typeName}", HexDump(data));
        }
    }
}
