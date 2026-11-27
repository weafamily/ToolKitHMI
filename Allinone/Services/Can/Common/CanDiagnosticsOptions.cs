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

        /// <summary>
        /// 诊断快照缓存 TTL（毫秒）。默认 1000ms，可通过环境变量
        /// <c>ALLINONE_CAN_DIAG_INTERVAL_MS</c> 覆盖（范围 50~60000）。
        /// <para>
        /// TTL 内的重复查询直接复用快照；过期后的并发查询共享同一次采样。
        /// UI 不再轮询时自然停止采样（按需采样），无需额外暂停开关。
        /// </para>
        /// </summary>
        public static int SampleIntervalMs { get; } = ReadInterval();

        private static int ReadInterval()
        {
            var raw = Environment.GetEnvironmentVariable("ALLINONE_CAN_DIAG_INTERVAL_MS");
            return int.TryParse(raw, out var value)
                ? Math.Clamp(value, 50, 60_000)
                : 1000;
        }
    }
}
