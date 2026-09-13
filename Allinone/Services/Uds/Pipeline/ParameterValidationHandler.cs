using Allinone.Services;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Uds.Pipeline
{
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
}
