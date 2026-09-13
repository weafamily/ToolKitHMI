using Allinone.Services;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Pipeline
{
    /// <summary>
    /// <b>责任链: 第2关 — 定时参数检查 (P2/P2*)</b>
    /// </summary>
    public class TimingCheckHandler : UdsRequestHandler
    {
        public TimingCheckHandler(ILogService? log = null) : base(log) { }

        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            if (context.TimeoutMs < 10)
                return $"超时时间过短: {context.TimeoutMs}ms（最小 10ms）";
            if (context.TimeoutMs > 60000)
                return $"超时时间过长: {context.TimeoutMs}ms（最大 60s）";

            Log?.Debug($"[Pipeline] 定时参数 OK: {context.TimeoutMs}ms");
            return null;
        }
    }
}
