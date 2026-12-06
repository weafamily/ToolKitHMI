using System;
using System.Collections.Generic;
using System.Linq;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x22 — 按标识符读取数据 (ReadDataByIdentifier)</b>
    ///
    /// 通过 DID（数据标识符）从 ECU 读取特定数据。
    /// 安全相关的 DID（F1xx）需要安全访问解锁。
    /// </summary>
    public class ReadDataByIdentifierHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x22;
        public override string ServiceName => "按标识符读取数据 (0x22)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — ReadDataByIdentifier 支持的 NRC:
        /// 通用 NRC + 0x14 responseTooLong (响应数据超过单帧上限)
        ///           + 0x4A tooManyDidsRequested (请求的 DID 数量超过 ECU 支持上限)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new(CommonNrcs) { 0x14, 0x4A };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x14 => "响应数据过长,无法在单帧中返回 (responseTooLong)",
            0x4A => "请求的 DID 数量超过 ECU 支持上限 (tooManyDidsRequested)",
            _ => null
        };

        /// <summary>
        /// ISO 14229-1 Table A.1：DID 固定 2 字节，且 0x0000 为保留值（与 VM 层 AC-23 校验一致）。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (context.DataIdentifier == null || context.DataIdentifier.Length == 0)
                return "按标识符读取数据需要提供 DID";

            if (context.DataIdentifier.Length != 2)
            {
                return $"DID 必须为 2 字节" +
                       $"（当前 {context.DataIdentifier.Length} 字节）";
            }

            if (context.DataIdentifier[0] == 0x00 && context.DataIdentifier[1] == 0x00)
                return "DID=0x0000为保留值，校验无效";

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte[] req = new byte[3];
            req[0] = SupportedSid;
            Array.Copy(context.DataIdentifier!, 0, req, 1, 2);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // 正响应格式: 62 [DID高] [DID低] [数据...]
            if (data.Length < 3)
                return UdsServiceResult.SuccessResult(SupportedSid, "读取成功", string.Empty);

            string didHex = context.DataIdentifier != null
                ? BitConverter.ToString(context.DataIdentifier).Replace("-", "")
                : "??";

            int didHeaderLen = (context.DataIdentifier?.Length ?? 2) + 1;
            string dataHex = data.Length > didHeaderLen
                ? BitConverter.ToString(data, didHeaderLen,
                    data.Length - didHeaderLen).Replace("-", " ")
                : string.Empty;

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"DID 0x{didHex}: {dataHex}",
                HexDump(data));
        }
    }
}
