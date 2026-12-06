using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x2E — 按标识符写入数据 (WriteDataByIdentifier)</b>
    /// </summary>
    public class WriteDataByIdentifierHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x2E;
        public override string ServiceName => "按标识符写入数据 (0x2E)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — WriteDataByIdentifier 支持的 NRC:
        /// 通用 NRC + 0x72 generalProgrammingFailure (Flash 写入失败)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new(CommonNrcs) { 0x72 };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x72 => "Flash 编程失败,数据未写入 (generalProgrammingFailure)",
            _ => null
        };

        /// <summary>
        /// ISO 14229-1:2020 Table A.1 — DID 固定 2 字节且 0x0000 为保留值；
        /// 写入请求必须附带非空数据负载。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (context.DataIdentifier == null)
                return "0x2E 按标识符写入数据需要提供 DID";

            if (context.DataIdentifier.Length != 2)
            {
                return $"0x2E DID 必须为 2 字节" +
                       $"（当前 {context.DataIdentifier.Length} 字节）";
            }

            if (context.DataIdentifier[0] == 0x00 && context.DataIdentifier[1] == 0x00)
                return "0x2E DID=0x0000 为保留值，校验无效";

            if (context.DataPayload == null || context.DataPayload.Length == 0)
                return "0x2E 按标识符写入数据必须提供数据负载";

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            int len = 1 + context.DataIdentifier!.Length + context.DataPayload!.Length;
            byte[] req = new byte[len];
            req[0] = SupportedSid;
            Array.Copy(context.DataIdentifier, 0, req, 1, context.DataIdentifier.Length);
            Array.Copy(context.DataPayload, 0, req, 1 + context.DataIdentifier.Length, context.DataPayload.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string didHex = context.DataIdentifier != null
                ? BitConverter.ToString(context.DataIdentifier).Replace("-", "")
                : "??";
            return UdsServiceResult.SuccessResult(SupportedSid,
                $"DID 0x{didHex} 写入成功",
                HexDump(data));
        }
    }
}
