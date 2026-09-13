using Allinone.Services;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Pipeline
{
    /// <summary>
    /// <b>责任链模式 (Chain of Responsibility)</b> — UDS 请求预处理管道。
    ///
    /// 统一编排 3 个校验处理器:
    ///   1. <see cref="ParameterValidationHandler"/>  — 参数合法性
    ///   2. <see cref="TimingCheckHandler"/>           — 定时参数 P2/P2*
    ///   3. <see cref="SessionCheckHandler"/>          — 会话模式
    ///
    /// 采用预构建链的方式，每次请求复用同一链实例，避免重复构建。
    /// </summary>
    public class UdsRequestPipeline
    {
        private readonly UdsRequestHandler _chainHead;
        private readonly ILogService? _log;

        public UdsRequestPipeline(ILogService? log = null)
        {
            _log = log;
            // 构建责任链: 参数 → 定时 → 会话
            var param = new ParameterValidationHandler(log);
            var timing = new TimingCheckHandler(log);
            var session = new SessionCheckHandler(log);

            param.SetNext(timing).SetNext(session);
            _chainHead = param;

            _log?.Debug("[Pipeline] 责任链已构建: 参数 → 定时 → 会话");
        }

        /// <summary>执行完整的请求预处理链</summary>
        /// <returns>null = 全部通过；非 null = 被某个处理器拦截的原因</returns>
        public string? Execute(UdsServiceContext context, UdsSessionStateMachine state)
        {
            _log?.Debug($"[Pipeline] 开始处理 SID=0x{context.Sid:X2}");
            var result = _chainHead.Handle(context, state);

            if (result != null)
                _log?.Debug($"[Pipeline] 被拦截: {result}");
            else
                _log?.Debug("[Pipeline] 全部通过");

            return result;
        }
    }
}
