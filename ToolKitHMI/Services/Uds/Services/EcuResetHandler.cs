using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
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

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("ECU 复位需要指定复位类型");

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
