using System;
using System.Collections.Generic;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x3E — 测试仪在线 (TesterPresent)</b>
    /// </summary>
    public class TesterPresentHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x3E;
        public override string ServiceName => "测试仪在线 (0x3E)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — TesterPresent 支持的 NRC:
        /// 最简服务,仅支持基本 NRC:
        ///   0x10/0x11/0x12/0x13 通用错误
        ///   0x78 responseCorrectlyReceivedResponsePending
        ///   0x7E/0x7F 会话相关错误
        /// 其余条件性 NRC (0x22/0x24/0x31/0x33) 不适用。
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new()
        {
            0x10, 0x11, 0x12, 0x13, 0x78, 0x7E, 0x7F
        };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte subFn = context.SuppressPositiveResponse
                ? (byte)((context.SubFunctionId ?? 0x00) | 0x80)
                : context.SubFunctionId ?? 0x00;
            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
            => UdsServiceResult.SuccessResult(SupportedSid, "在线保活确认", HexDump(data));
    }
}
