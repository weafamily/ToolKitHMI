using System;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Services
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
            // 正响应格式（ISO 14229-1 §9.3.1.2）: 50 [会话类型] [P2_hi] [P2_lo] [P2*_hi] [P2*_lo]
            string sessionType = data.Length > 1
                ? $"{data[1]:X2}"
                : "Unknown";

            // 时序参数解码展示（原实现把字节 2-3 误标为 P2*，实为 P2ServerMax——已修正）
            string timing = TryExtractTimingParameters(data, out int p2Ms, out int p2StarMs)
                ? $"P2 = {p2Ms}ms, P2* = {p2StarMs}ms"
                : string.Empty;

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"会话已切换至 0x{sessionType}. {timing}",
                HexDump(data));
        }

        /// <summary>
        /// 从 0x50 正响应中提取 ECU 广播的时序参数（ISO 14229-1 §9.3.1.2）。
        /// <para>字节 2-3 = P2ServerMax（单位 ms）；字节 4-5 = P2*ServerMax（单位 10ms，输出已换算为 ms）。</para>
        /// </summary>
        /// <param name="positiveResponse">正响应净荷（首字节应为 0x50）</param>
        /// <param name="p2ServerMaxMs">输出：P2ServerMax（ms）</param>
        /// <param name="p2StarServerMaxMs">输出：P2*ServerMax（已换算为 ms）</param>
        /// <returns>净荷含完整时序参数（≥6 字节且 SID 匹配）时返回 true</returns>
        public static bool TryExtractTimingParameters(
            byte[] positiveResponse, out int p2ServerMaxMs, out int p2StarServerMaxMs)
        {
            p2ServerMaxMs = 0;
            p2StarServerMaxMs = 0;
            if (positiveResponse == null || positiveResponse.Length < 6 || positiveResponse[0] != 0x50)
                return false;

            p2ServerMaxMs = (positiveResponse[2] << 8) | positiveResponse[3];
            p2StarServerMaxMs = ((positiveResponse[4] << 8) | positiveResponse[5]) * 10;
            return true;
        }
    }
}
