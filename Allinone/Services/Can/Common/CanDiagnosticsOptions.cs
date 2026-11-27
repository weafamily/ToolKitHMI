using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 诊断相关实验开关。
    /// </summary>
    public static class CanDiagnosticsOptions
    {
        /// <summary>
        /// TOSUN 内部系统变量桥接开关：连接后枚举 <c>StatisticsCAN&lt;n&gt;.*</c> 系统变量，
        /// 探测控制器状态 / TEC / REC。
        /// <para>
        /// 默认开启；设置环境变量 <c>ALLINONE_TOSUN_SYSVAR_DIAGNOSTICS=0</c> 可关闭。
        /// 探测失败会自动降级（不声明能力位、UI 显示占位），不影响收发与连接流程。
        /// </para>
        /// </summary>
        public static bool TosunSystemVariablesEnabled { get; } =
            !string.Equals(
                Environment.GetEnvironmentVariable("ALLINONE_TOSUN_SYSVAR_DIAGNOSTICS"),
                "0",
                StringComparison.OrdinalIgnoreCase);
    }
}
