using System.Collections.Generic;
using Allinone.Services;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Pipeline
{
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
}
