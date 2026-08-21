using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services;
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

    /// <summary>
    /// <b>责任链: 第1关 — 参数合法性校验</b>
    /// </summary>
    public class ParameterValidationHandler : UdsRequestHandler
    {
        public ParameterValidationHandler(ILogService? log = null) : base(log) { }

        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            if (context.Sid == 0) return "SID 不能为空";

            // 子功能范围检查
            if (context.SubFunctionId.HasValue && context.SubFunctionId.Value > 0xFE)
                return $"子功能值非法: 0x{context.SubFunctionId.Value:X2}";

            Log?.Debug($"[Pipeline] 参数校验通过 SID=0x{context.Sid:X2}");
            return null;
        }
    }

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

    /// <summary>
    /// <b>责任链: 第3关 — 会话模式校验</b>
    /// 根据 SID 与会话类型的映射关系校验当前会话是否满足要求。
    /// 需要 Extended 会话的服务（0x2E/0x31 等）依赖用户先手动切会话（Phase 2 自动切换已取消），
    /// 需要 Programming 会话的刷写服务（0x34/0x36/0x37/0x38）不拦截，依赖 ECU NRC 反馈。
    /// 本处理器所有分支仅记录日志，不再做硬性校验拦截。
    /// </summary>
    public class SessionCheckHandler : UdsRequestHandler
    {
        public SessionCheckHandler(ILogService? log = null) : base(log) { }

        /// <summary>需要 Programming 会话的服务（刷写相关）</summary>
        private static readonly HashSet<byte> RequiresProgramming = new()
        {
            0x34, 0x36, 0x37, 0x38  // 请求下载/上传、传输数据、退出传输
        };

        /// <summary>可在 Default 会话执行的服务</summary>
        private static readonly HashSet<byte> AllowedInDefault = new()
        {
            0x10, 0x22, 0x19, 0x3E  // 会话控制、读数据、读DTC、TesterPresent
        };

        protected override string? Process(UdsServiceContext context, UdsSessionStateMachine state)
        {
            byte sid = context.Sid;
            SessionType current = state.CurrentSession;

            // 需要 Programming 会话的刷写服务 — 不拦截，依赖 ECU NRC 反馈（取消硬性校验门槛）
            if (RequiresProgramming.Contains(sid))
            {
                Log?.Debug($"[Pipeline] SID=0x{sid:X2} 需要 Programming 会话，当前={current}，不拦截（依赖 ECU NRC 反馈）");
                return null;
            }

            // 需要 Extended 会话的服务 — 依赖用户先手动切会话，此处仅记录日志不拦截
            if (UdsSessionRequirements.ExtendedSessionServices.Contains(sid))
            {
                if (current == SessionType.Default)
                {
                    Log?.Debug($"[Pipeline] SID=0x{sid:X2} 需要 Extended 会话，当前=Default，请先发送 10 03 切换会话");
                }
                else
                {
                    Log?.Debug($"[Pipeline] 会话校验通过: SID=0x{sid:X2} 当前={current}");
                }
                return null;
            }

            // 可在 Default 会话执行的服务
            if (AllowedInDefault.Contains(sid))
            {
                Log?.Debug($"[Pipeline] 会话校验通过: SID=0x{sid:X2} 当前={current}（允许 Default）");
                return null;
            }

            // 未识别的 SID，默认放行并记录日志
            Log?.Debug($"[Pipeline] 会话校验跳过: SID=0x{sid:X2} 无会话要求映射");
            return null;
        }
    }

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
