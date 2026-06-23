using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Uds.Core;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Pipeline
{
    /// <summary>
    /// <b>责任链处理器抽象基类</b>
    /// </summary>
    public abstract class UdsRequestHandler
    {
        protected UdsRequestHandler? Next { get; private set; }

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

    /// <summary>
    /// <b>责任链: 第1关 — 参数合法性校验</b>
    /// </summary>
    public class ParameterValidationHandler : UdsRequestHandler
    {
        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            if (context.Sid == 0) return "SID 不能为空";

            // 子功能范围检查
            if (context.SubFunctionId.HasValue && context.SubFunctionId.Value > 0xFE)
                return $"子功能值非法: 0x{context.SubFunctionId.Value:X2}";

            Debug.WriteLine($"[Pipeline] 参数校验通过 SID=0x{context.Sid:X2}");
            return null;
        }
    }

    /// <summary>
    /// <b>责任链: 第2关 — 定时参数检查 (P2/P2*)</b>
    /// </summary>
    public class TimingCheckHandler : UdsRequestHandler
    {
        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            if (context.TimeoutMs < 10)
                return $"超时时间过短: {context.TimeoutMs}ms（最小 10ms）";
            if (context.TimeoutMs > 60000)
                return $"超时时间过长: {context.TimeoutMs}ms（最大 60s）";

            Debug.WriteLine($"[Pipeline] 定时参数 OK: {context.TimeoutMs}ms");
            return null;
        }
    }

    /// <summary>
    /// <b>责任链: 第3关 — 会话模式校验</b>
    /// 注意: 此处理器仅对非 Phase 2 自动切换覆盖的服务生效。
    /// 0x27/0x11/0x2E/0x2F/0x31/0x28/0x85/0x14/0x23 等服务的会话切换
    /// 已由 UdsProtocolStack.ExecuteAsync Phase 2 自动处理，此处不再拦截。
    /// </summary>
    public class SessionCheckHandler : UdsRequestHandler
    {
        /// <summary>
        /// 仅对不在 Phase 2 自动切换列表中的服务做会话校验。
        /// </summary>
        private static readonly HashSet<byte> SkipAutoSession = new()
        {
            0x11, 0x27, 0x2E, 0x2F, 0x31, 0x28, 0x85, 0x14, 0x23
        };

        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            // Phase 2 自动会话切换由 ExecuteAsync 处理，pipeline 不拦截
            if (SkipAutoSession.Contains(context.Sid))
                return null;

            // 其余服务无会话要求，直接放行
            return null;
        }
    }

    /// <summary>
    /// <b>责任链: 第4关 — 安全权限验证</b>
    /// </summary>
    public class SecurityCheckHandler : UdsRequestHandler
    {
        private static readonly HashSet<byte> RequiresSecurity = new()
        {
            0x2E, 0x2F, 0x31  // 写入/IO/路试需要安全访问
        };

        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            if (!RequiresSecurity.Contains(context.Sid))
            {
                Debug.WriteLine($"[Pipeline] 安全校验跳过 (SID=0x{context.Sid:X2} 无需安全访问)");
                return null;
            }

            if (state.IsAuthenticated)
            {
                Debug.WriteLine($"[Pipeline] 安全校验通过: Level {state.SecurityLevel}");
                return null;
            }

            return $"服务 0x{context.Sid:X2} 需要安全访问解锁";
        }
    }

    /// <summary>
    /// <b>责任链模式 (Chain of Responsibility)</b> — UDS 请求预处理管道。
    /// 
    /// 统一编排 4 个校验处理器:
    ///   1. <see cref="ParameterValidationHandler"/>  — 参数合法性
    ///   2. <see cref="TimingCheckHandler"/>           — 定时参数 P2/P2*
    ///   3. <see cref="SessionCheckHandler"/>          — 会话模式
    ///   4. <see cref="SecurityCheckHandler"/>         — 安全权限
    /// 
    /// 采用预构建链的方式，每次请求复用同一链实例，避免重复构建。
    /// </summary>
    public class UdsRequestPipeline
    {
        private readonly UdsRequestHandler _chainHead;

        public UdsRequestPipeline()
        {
            // 构建责任链: 参数 → 定时 → 会话 → 安全
            var param = new ParameterValidationHandler();
            var timing = new TimingCheckHandler();
            var session = new SessionCheckHandler();
            var security = new SecurityCheckHandler();

            param.SetNext(timing).SetNext(session).SetNext(security);
            _chainHead = param;

            Debug.WriteLine("[Pipeline] 责任链已构建: 参数 → 定时 → 会话 → 安全");
        }

        /// <summary>执行完整的请求预处理链</summary>
        /// <returns>null = 全部通过；非 null = 被某个处理器拦截的原因</returns>
        public string? Execute(UdsServiceContext context, UdsSessionStateMachine state)
        {
            Debug.WriteLine($"[Pipeline] 开始处理 SID=0x{context.Sid:X2}");
            var result = _chainHead.Handle(context, state);

            if (result != null)
                Debug.WriteLine($"[Pipeline] 被拦截: {result}");
            else
                Debug.WriteLine($"[Pipeline] 全部通过");

            return result;
        }
    }
}
