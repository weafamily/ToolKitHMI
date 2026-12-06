using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x36 — 数据传输 (TransferData)</b>
    ///
    /// 请求：blockSequenceCounter(1) + transferRequestParameterRecord(0~n)。
    /// 正响应：SID|0x40 + blockSequenceCounter(1) + transferResponseParameterRecord(0~n)。
    /// 块序号由 0x01 开始，0xFF 之后回绕到 0x00（ISO 14229-1:2020 §16）。
    /// </summary>
    public class TransferDataHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x36;
        public override string ServiceName => "数据传输 (0x36)";

        /// <summary>
        /// 校验请求：至少包含 1 字节块序号。上传场景的 TransferData 不含数据字节，故不要求数据非空。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (context.DataPayload == null || context.DataPayload.Length < 1)
                return "0x36 数据传输至少需要 1 字节块序号 blockSequenceCounter";
            return null;
        }

        /// <summary>正响应回显块序号 —— 取自请求第 1 字节 blockSequenceCounter。</summary>
        protected override byte[]? GetExpectedPositiveEcho(UdsServiceContext context)
            => context.DataPayload is { Length: >= 1 } payload ? new[] { payload[0] } : null;

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte[] payload = context.DataPayload!;
            var request = new byte[1 + payload.Length];
            request[0] = SupportedSid;
            Array.Copy(payload, 0, request, 1, payload.Length);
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
                    ValidationError = "0x36 正响应缺少块序号回显"
                };

            int recordLength = data.Length - 2;
            return UdsServiceResult.SuccessResult(SupportedSid,
                $"块序号 0x{data[1]:X2} 传输成功（响应数据 {recordLength} 字节）", HexDump(data));
        }

        /// <summary>
        /// 本服务特有 NRC：0x71 transferDataSuspended / 0x72 generalProgrammingFailure /
        /// 0x73 wrongBlockSequenceCounter / 0x92 voltageTooHigh / 0x93 voltageTooLow。
        /// </summary>
        protected override IReadOnlySet<byte> GetSupportedNrcs()
            => new HashSet<byte>(CommonNrcs) { 0x71, 0x72, 0x73, 0x92, 0x93 };
    }
}
