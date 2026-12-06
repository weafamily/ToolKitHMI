using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x14 — 清除诊断信息 (ClearDiagnosticInformation)</b>
    /// </summary>
    public class ClearDiagnosticInfoHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x14;
        public override string ServiceName => "清除诊断信息 (0x14)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — ClearDiagnosticInformation 支持的 NRC:
        /// 通用 NRC 中去除 0x12/0x7E (本服务无子功能,故 ECU 不应返回 subFunction 相关 NRC)。
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new()
        {
            0x10, 0x11, 0x13, 0x22, 0x31, 0x78, 0x7F
        };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        /// <summary>
        /// ISO 14229-1:2020 — 0x14 请求格式固定为 <c>14 + groupOfDTC(3 字节)</c>。
        /// 缺少 DTC 组时不得默认为 0xFFFFFF（清除所有 DTC），多余字节也不得追加发送。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            int length = context.DataPayload?.Length ?? 0;
            if (length != 3)
            {
                return $"0x14 清除诊断信息请求必须包含且仅包含 3 字节 DTC 组（当前 {length} 字节）；" +
                       "已拒绝发送，不会默认清除全部 DTC";
            }

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            var request = new byte[4];
            request[0] = SupportedSid;
            Array.Copy(context.DataPayload!, 0, request, 1, 3);
            return request;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "诊断信息已清除", HexDump(data));
    }
}
