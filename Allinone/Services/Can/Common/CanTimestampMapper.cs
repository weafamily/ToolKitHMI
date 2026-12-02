using System.Collections.Generic;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 把驱动硬件时间戳换算为进程相对微秒，并保留一条唯一的墙钟锚点。
    /// <para>
    /// 关键约束：<b>一个服务实例只允许一个锚点</b>。旧实现按通道（Kvaser）或按实例
    /// （TOSUN）在“首帧到达时”各自取进程时间作为锚点，锚点误差等于首帧的处理延迟，
    /// 导致同一条总线上的不同通道时间不可比。本类让所有通道共享同一硬件时基与同一锚点。
    /// </para>
    /// <para>
    /// 时基前提由驱动保证：Kvaser 打开通道时加入服务级 <c>kvTimeDomain</c> 并调用
    /// <c>kvTimeDomainResetTime</c>（跨设备持续同步取决于 MagiSync 硬件）；TOSUN 的
    /// <c>FTimeUS</c> 来自 TSMaster 的统一时间轴。
    /// </para>
    /// <para>
    /// 线程安全：接收任务可能来自不同通道，所有状态在锁内访问。
    /// </para>
    /// </summary>
    public sealed class CanTimestampMapper
    {
        private readonly object _sync = new();
        private readonly ICanTimeSource _clock;

        private bool _hasAnchor;
        private long _anchorHardwareUs;
        private long _anchorProcessUs;
        private long _anchorWallUs;

        /// <summary>
        /// 32 位硬件计数器解包状态（按时间戳刻度分组）。
        /// Kvaser 每通道刻度可能不同（10µs / 1000µs）：同一物理时刻两通道 raw 值相差 100 倍，
        /// 若共用一份 lastRaw，运行数小时后跨通道差值会超出 int 范围导致回绕误判、时间戳跳变。
        /// 同刻度通道仍共享状态（同一硬件时基，与既有跨通道可比契约一致）。
        /// </summary>
        private readonly Dictionary<int, TickUnwrapState> _tickStates = new();

        private sealed class TickUnwrapState
        {
            public bool HasRaw;
            public uint LastRaw;
            public long LastUnwrapped;
        }

        /// <param name="clock">时钟源；为空时使用 <see cref="SystemCanTimeSource"/>。</param>
        public CanTimestampMapper(ICanTimeSource? clock = null)
            => _clock = clock ?? SystemCanTimeSource.Instance;

        /// <summary>
        /// 由 32 位硬件计数换算进程相对微秒。
        /// 使用有符号差值解包，可同时容忍回绕与批量读取造成的轻微乱序。
        /// </summary>
        /// <param name="rawTicks">驱动返回的原始计数（低 32 位有效）。</param>
        /// <param name="tickScaleUs">每个计数代表多少微秒（Kvaser 通常为 10，回退值 1000）。</param>
        public long ToProcessUsFromTicks(long rawTicks, int tickScaleUs)
        {
            if (tickScaleUs <= 0)
                tickScaleUs = 1;

            lock (_sync)
            {
                if (!_tickStates.TryGetValue(tickScaleUs, out var state))
                {
                    state = new TickUnwrapState();
                    _tickStates[tickScaleUs] = state;
                }

                uint raw = unchecked((uint)rawTicks);
                long unwrapped;
                if (!state.HasRaw)
                {
                    state.HasRaw = true;
                    state.LastRaw = raw;
                    state.LastUnwrapped = raw;
                    unwrapped = raw;
                }
                else
                {
                    // 有符号差值覆盖 ±2^31 个计数（10µs 刻度下约 ±5.96h），
                    // 回绕与同刻度通道间的乱序都能得到正确解包。
                    int delta = unchecked((int)(raw - state.LastRaw));
                    unwrapped = state.LastUnwrapped + delta;
                    state.LastRaw = raw;
                    state.LastUnwrapped = unwrapped;
                }

                return MapLocked(unwrapped * tickScaleUs);
            }
        }

        /// <summary>由绝对微秒硬件时间戳（TOSUN FTimeUS）换算进程相对微秒。</summary>
        public long ToProcessUsFromMicroseconds(long hardwareUs)
        {
            lock (_sync)
                return MapLocked(hardwareUs);
        }

        /// <summary>把进程相对微秒换算为 Unix 墙钟微秒（与锚点同一时钟域）。</summary>
        public long ToWallClockUs(long processUs)
        {
            lock (_sync)
                return _hasAnchor
                    ? _anchorWallUs + (processUs - _anchorProcessUs)
                    : _clock.WallClockUs;
        }

        /// <summary>
        /// 硬件时基原点发生变化（例如 TSMaster server 重启后重连）时清零锚点，
        /// 下一帧重新以当前时刻为基准，避免时间戳整体跳变。
        /// </summary>
        public void Reset()
        {
            lock (_sync)
            {
                _hasAnchor = false;
                _tickStates.Clear();
            }
        }

        private long MapLocked(long hardwareUs)
        {
            if (!_hasAnchor)
            {
                _hasAnchor = true;
                _anchorHardwareUs = hardwareUs;
                // 进程相对时间不允许为负：首个映射发生在进程/时间源刚初始化时，
                // 不同线程读取高精度计数器可能存在微小负偏差（实测 -22µs）。
                // 若保留负锚点，所有映射结果都会被判为“时间戳无效”，
                // 后续帧只能逐个回退到到达时刻，跨帧间隔随之失真。
                long processUs = _clock.MonotonicUs;
                _anchorProcessUs = processUs > 0 ? processUs : 0;
                _anchorWallUs = _clock.WallClockUs;
            }

            return _anchorProcessUs + (hardwareUs - _anchorHardwareUs);
        }
    }
}
