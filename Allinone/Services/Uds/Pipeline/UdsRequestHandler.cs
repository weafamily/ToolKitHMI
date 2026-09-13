using Allinone.Services;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Pipeline
{
    /// <summary>
    /// <b>责任链处理器抽象基类</b>
    /// </summary>
    public abstract class UdsRequestHandler
    {
        protected UdsRequestHandler? Next { get; private set; }

        /// <summary>日志服务（可空：单测/无 DI 场景静默，规则 6.4 统一日志通道）</summary>
        protected readonly ILogService? Log;

        protected UdsRequestHandler(ILogService? log = null) => Log = log;

        /// <summary>设置下一个处理器（构建责任链）</summary>
        public UdsRequestHandler SetNext(UdsRequestHandler next)
        {
            Next = next;
            return next;
        }

        /// <summary>处理请求或转发给下一个处理器</summary>
        /// <returns>验证失败消息；null = 通过</returns>
        public virtual string? Handle(UdsServiceContext context, UdsSessionStateMachine state)
        {
            var result = Process(context, state);
            if (result != null) return result;       // 当前处理器拦截
            return Next?.Handle(context, state);     // 转发给下一个
        }

        /// <summary>子类实现具体处理逻辑</summary>
        /// <returns>null = 通过；非 null = 拦截原因</returns>
        protected abstract string? Process(UdsServiceContext context, UdsSessionStateMachine state);
    }
}
