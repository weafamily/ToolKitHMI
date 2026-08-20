using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x10 — 诊断会话控制 (DiagnosticSessionControl)</b>
    /// 
    /// 切换到目标诊断会话（默认/编程/扩展）。
    /// 本服务可在任意状态下发起，但需注意会话超时机制。
    /// </summary>
    public class SessionControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x10;
        public override string ServiceName => "诊断会话控制 (0x10)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("会话控制需要指定会话类型子功能");

            // ISO 14229-1:2020 Annex A (0x10) 合法子功能由 SessionType 枚举声明
            // （Default=0x01 / Programming=0x02 / Extended=0x03 / SafetySystem=0x04）
            if (!Enum.IsDefined(typeof(SessionType), context.SubFunctionId.Value))
                throw new InvalidOperationException(
                    $"会话类型子功能无效: 0x{context.SubFunctionId.Value:X2}（ISO 14229-1 合法值: 01/02/03/04）");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // 正响应格式: 50 [会话类型] [P2*_high] [P2*_low]
            string sessionType = data.Length > 1
                ? $"{data[1]:X2}"
                : "Unknown";

            string timing = data.Length >= 4
                ? $"P2* = {data[2]:X2}{data[3]:X2}h"
                : string.Empty;

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"会话已切换至 0x{sessionType}. {timing}",
                HexDump(data));
        }
    }
}
