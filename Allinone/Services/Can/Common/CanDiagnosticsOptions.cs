using System;
using System.Threading;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 运行期实验开关（诊断 / TOSUN 适配）。
    /// </summary>
    public static class CanDiagnosticsOptions
    {
        /// <summary>TOSUN 映射应用名默认值（TSMaster GUI 的映射默认位于该应用下）。</summary>
        public const string DefaultTosunMappingAppName = "TSMaster";

        private const string MappingAppNameEnvVar = "ALLINONE_TOSUN_MAPPING_APP_NAME";
        private const string RequireFullMappingEnvVar = "ALLINONE_TOSUN_REQUIRE_FULL_MAPPING";

        /// <summary>FAppName 为 char[32]，有效字符上限 31。</summary>
        private const int MappingAppNameMaxLength = 31;

        /// <summary>UI 会话值（不持久化）；环境变量存在时以环境变量为准。</summary>
        private static string s_tosunMappingAppName = DefaultTosunMappingAppName;
        private static bool s_requireFullChannelMapping = true;

        /// <summary>
        /// TOSUN <c>tsapp_get_mapping</c> 查询使用的应用名（有效值）。
        /// <para>
        /// 官方文档要求查询前必须指定 <c>FAppName</c>，且不同 application 的映射相互独立；
        /// TSMaster GUI 的映射默认位于 <c>"TSMaster"</c> 应用下。
        /// 取值优先级：环境变量 <c>ALLINONE_TOSUN_MAPPING_APP_NAME</c> &gt;
        /// UI 会话值（<see cref="SetTosunMappingSessionValues"/>） &gt; 默认 <c>"TSMaster"</c>。
        /// 环境变量每次访问时读取，便于部署/现场覆盖。
        /// </para>
        /// </summary>
        public static string TosunMappingSourceAppName
            => ReadMappingAppNameFromEnvironment() ?? Volatile.Read(ref s_tosunMappingAppName);

        /// <summary>应用名是否被环境变量覆盖（UI 应禁用输入并提示）。</summary>
        public static bool TosunMappingAppNameIsEnvironmentOverride
            => ReadMappingAppNameFromEnvironment() != null;

        /// <summary>
        /// 是否要求逻辑通道 0..N 的映射必须完整（有效值）。
        /// <para>
        /// 默认开启：不允许稀疏映射（例如只有 CH0+CH2 时连接会快速失败并提示缺少通道）。
        /// 若现场确需稀疏映射，设置环境变量 <c>ALLINONE_TOSUN_REQUIRE_FULL_MAPPING=0</c> 关闭。
        /// 取值优先级：环境变量 &gt; 进程内会话值 &gt; 默认 <c>true</c>。
        /// </para>
        /// </summary>
        public static bool RequireFullChannelMapping
            => ReadBoolOrNull(RequireFullMappingEnvVar) ?? Volatile.Read(ref s_requireFullChannelMapping);

        /// <summary>全量映射开关是否被环境变量覆盖。</summary>
        public static bool RequireFullChannelMappingIsEnvironmentOverride
            => ReadBoolOrNull(RequireFullMappingEnvVar).HasValue;

        /// <summary>
        /// 写入 UI 会话值（仅当前进程有效，不持久化）。
        /// <para>
        /// 环境变量存在时仍以环境变量为准，本方法只更新后备值。
        /// 应用名为空表示恢复默认 <c>"TSMaster"</c>；超过 31 字符或含非 ASCII 字符时抛出
        /// <see cref="ArgumentException"/>，避免把非法值传给官方 <c>char[32]</c> 字段。
        /// </para>
        /// </summary>
        public static void SetTosunMappingSessionValues(string? appName, bool requireFullChannelMapping)
        {
            string normalized = NormalizeMappingAppName(appName);
            Volatile.Write(ref s_tosunMappingAppName, normalized);
            Volatile.Write(ref s_requireFullChannelMapping, requireFullChannelMapping);
        }

        private static string NormalizeMappingAppName(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return DefaultTosunMappingAppName;

            string trimmed = raw.Trim();
            if (trimmed.Length > MappingAppNameMaxLength)
            {
                throw new ArgumentException(
                    $"TOSUN 映射应用名最长 {MappingAppNameMaxLength} 个字符（FAppName 为 char[32]），当前 {trimmed.Length} 个");
            }

            foreach (char c in trimmed)
            {
                if (c > 0x7F)
                    throw new ArgumentException("TOSUN 映射应用名只能包含 ASCII 字符");
            }

            return trimmed;
        }

        private static string? ReadMappingAppNameFromEnvironment()
        {
            var raw = Environment.GetEnvironmentVariable(MappingAppNameEnvVar);
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }

        private static bool ReadBool(string name) => ReadBoolOrNull(name) ?? false;

        private static bool? ReadBoolOrNull(string name)
        {
            var raw = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            if (string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(raw, "0", StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, "false", StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, "no", StringComparison.OrdinalIgnoreCase))
                return false;

            return null;
        }

        /// <summary>
        /// TOSUN 错误帧“仅日志”模式。
        /// <para>
        /// 默认关闭；设置环境变量 <c>ALLINONE_TOSUN_ERROR_LOG_ONLY=1</c> 后，
        /// 错误帧仍按采样写 Warn 日志并累计通道指标/统计，但不通过 <c>BusError</c>
        /// 事件通知 UI。对应 TSMaster 官方“测量过滤器”只过滤显示、统计仍累计的口径。
        /// </para>
        /// </summary>
        public static bool TosunErrorLogOnly { get; } =
            ReadBool("ALLINONE_TOSUN_ERROR_LOG_ONLY");

        /// <summary>
        /// TOSUN 错误帧统计采样追踪开关（现场校准用）。
        /// <para>
        /// 设置环境变量 <c>ALLINONE_TOSUN_STAT_TRACE=1</c> 后，以 Info 级别输出
        /// <c>[TOSUN][STATTRACE]</c> 结构化日志：原始 cbsAllErrorFrame、基线、增量、来源、
        /// TEC/REC。默认关闭，避免正常运行时刷日志；采样结束后关闭即可。
        /// </para>
        /// </summary>
        public static bool TosunStatTraceEnabled { get; } =
            ReadBool("ALLINONE_TOSUN_STAT_TRACE");

        /// <summary>
        /// Kvaser 事件驱动接收开关（崩溃对照实验用）。
        /// <para>
        /// 默认启用事件唤醒；设置环境变量
        /// <c>ALLINONE_KVASER_DISABLE_RX_NOTIFY=1</c> 后跳过事件注册，回退 1ms 轮询。
        /// 用于排查 Kvaser 驱动崩溃是否与事件路径相关，不影响收发语义。
        /// </para>
        /// </summary>
        public static bool KvaserRxNotifyDisabled { get; } =
            ReadBool("ALLINONE_KVASER_DISABLE_RX_NOTIFY");

        /// <summary>Kvaser RX 唤醒模式：驱动事件句柄（默认）。</summary>
        public const string KvaserRxModeEvent = "event";
        /// <summary>Kvaser RX 唤醒模式：kvSetNotifyCallback 托管回调。</summary>
        public const string KvaserRxModeCallback = "callback";
        /// <summary>Kvaser RX 唤醒模式：1ms 轮询。</summary>
        public const string KvaserRxModePoll = "poll";

        /// <summary>
        /// Kvaser RX 唤醒模式选择，环境变量 <c>ALLINONE_KVASER_RX_MODE</c>：
        /// <c>event</c>（默认，<c>canIOCTL_GET_EVENTHANDLE</c> + <c>WaitForSingleObject</c>，
        /// 驱动高优先级线程不进入托管代码）、<c>callback</c>（<c>kvSetNotifyCallback</c>）、
        /// <c>poll</c>（1ms 轮询）。非法值按 <c>event</c> 处理。
        /// </summary>
        public static string KvaserRxMode { get; } = ReadRxMode();

        private static string ReadRxMode()
        {
            var raw = Environment.GetEnvironmentVariable("ALLINONE_KVASER_RX_MODE")?.Trim().ToLowerInvariant();
            return raw is KvaserRxModeEvent or KvaserRxModeCallback or KvaserRxModePoll
                ? raw
                : KvaserRxModeEvent;
        }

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

        /// <summary>
        /// TOSUN RX 存活看门狗超时（毫秒）。默认 <c>10000</c>（10 秒）。
        /// <para>
        /// 启用后，仅对“已收到过首帧”的通道计时：超过该时长无新帧即上报 Faulted，
        /// 用于发现厂商回调停止触发 / 驱动静默失联。完全空闲的总线不会误报；
        /// 但若总线在有过流量后正常停止，也会被判为失联，请按测试台场景设置足够大的超时。
        /// </para>
        /// 环境变量 <c>ALLINONE_TOSUN_RX_WATCHDOG_MS</c> 覆盖（范围 0~600000）。
        /// </summary>
        public static int TosunRxWatchdogTimeoutMs { get; } = ReadWatchdogTimeout();

        private static int ReadWatchdogTimeout()
        {
            var raw = Environment.GetEnvironmentVariable("ALLINONE_TOSUN_RX_WATCHDOG_MS");
            return int.TryParse(raw, out var value)
                ? Math.Clamp(value, 0, 600_000)
                : 10_000;
        }
    }
}
