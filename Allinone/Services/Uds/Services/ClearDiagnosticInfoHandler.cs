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

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            // 0x14 [DTC组高] [DTC组中] [DTC组低] [可选追加数据...]
            // 0xFFFFFF = 清除所有 DTC。
            // UI 层通过下拉选择 DTC 组（固定 3 字节），并允许用户在 DataPayload 框追加额外字节，
            // 因此 DataPayload 长度可能大于 3：前 3 字节作为 DTC 组，后续字节原样追加。
            byte[] dtcGroup = context.DataPayload != null && context.DataPayload.Length >= 3
                ? new[] { context.DataPayload[0], context.DataPayload[1], context.DataPayload[2] }
                : new byte[] { 0xFF, 0xFF, 0xFF };

            int extraLength = context.DataPayload != null && context.DataPayload.Length > 3
                ? context.DataPayload.Length - 3
                : 0;

            byte[] req = new byte[4 + extraLength];
            req[0] = SupportedSid;
            Array.Copy(dtcGroup, 0, req, 1, 3);
            if (extraLength > 0)
            {
                Array.Copy(context.DataPayload!, 3, req, 4, extraLength);
            }
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "诊断信息已清除", HexDump(data));
    }
}
