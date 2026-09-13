using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x11 — ECU 复位 (EcuReset)</b>
    ///
    /// 执行 ECU 复位操作（硬复位/软复位/KeyOffOn），
    /// 需要在扩展会话 + 安全访问解锁后才能执行。
    /// </summary>
    public class EcuResetHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x11;
        public override string ServiceName => "ECU 复位 (0x11)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — ECUReset 支持的 NRC:
        /// 通用 NRC + 0x72 generalProgrammingFailure (Flash 复位失败时返回)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new(CommonNrcs) { 0x72 };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x72 => "Flash 编程失败,ECU 复位未完成 (generalProgrammingFailure)",
            _ => null
        };

        /// <summary>
        /// ISO 14229-1:2020 Annex A (0x11) 合法子功能由 EcuResetType 枚举声明：
        /// HardReset=0x01 / KeyOffOnReset=0x02 / SoftReset=0x03。
        /// </summary>
        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("ECU 复位需要指定复位类型");

            if (!Enum.IsDefined(typeof(EcuResetType), context.SubFunctionId.Value))
                throw new InvalidOperationException(
                    $"复位类型子功能无效: 0x{context.SubFunctionId.Value:X2}（ISO 14229-1 合法值: 01/02/03）");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string resetType = data.Length > 1
                ? data[1] switch { 0x01 => "硬复位", 0x02 => "KeyOffOn", 0x03 => "软复位", _ => $"0x{data[1]:X2}" }
                : "Unknown";

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"ECU 复位完成: {resetType}",
                HexDump(data));
        }
    }
}
