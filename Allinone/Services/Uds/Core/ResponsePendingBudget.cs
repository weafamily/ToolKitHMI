using System;
using System.Diagnostics;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// NRC 0x78 (ResponsePending) 的单请求等待预算（可选的次数 + 总时长双护栏）。
    /// <para>
    /// 与 <see cref="ResponsePendingRetryPolicy"/> 的分工：
    /// <list type="bullet">
    /// <item>策略是不可变配置（P2* 窗口时长等），可被多个请求共享、被 ECU 广播时序重建；</item>
    /// <item>预算由 <see cref="ResponsePendingRetryPolicy.Begin"/> 按策略配置生成，
    ///     <b>每次请求各自持有一份</b>，消费状态不共享、不写回策略；</item>
    /// <item>护栏取 <c>0</c> 表示<b>不限制</b>（默认，ISO 14229-2 语义：客户端仅以 P2* 窗口内
    ///     无响应作为自动终止条件，ECU 合法的连续 0x78 一律等待）；</item>
    /// <item>护栏为正数时：次数按次累计，总时长按<b>实际经过时间</b>累计（不是"名义窗口 × 次数"），
    ///     越界即拒绝，由调用方以明确原因的失败结果结束本次请求；首个窗口无条件放行
    ///     （ECU 声明的 P2* 可能大于总预算）。</item>
    /// </list>
    /// 消费状态仅在单个请求的执行流内读写（执行门内串行），无需额外同步。
    /// </para>
    /// </summary>
    public sealed class ResponsePendingBudget
    {
        private readonly int _maxRetryCount;
        private readonly long _totalBudgetMs;
        private readonly Func<long> _elapsedMsProvider;
        private readonly long _startElapsedMs;
        private int _consumedCount;

        /// <summary>每次收到 0x78 后的等待窗口时长（ms）</summary>
        public int WindowTimeoutMs { get; }

        /// <summary>已消费的 0x78 等待次数（用于诊断日志的"第 N 次"）</summary>
        public int ConsumedCount => _consumedCount;

        /// <summary>
        /// 创建单请求等待预算。
        /// </summary>
        /// <param name="windowTimeoutMs">每次 0x78 的等待窗口时长 ms（必须 &gt; 0）</param>
        /// <param name="maxRetryCount">允许的最大等待次数（&gt; 0 生效；0 = 不限制）</param>
        /// <param name="totalBudgetMs">允许的等待总时长预算 ms（&gt; 0 生效；0 = 不限制，按实际经过时间计）</param>
        /// <param name="elapsedMsProvider">单调递增的毫秒时钟（默认 <see cref="Environment.TickCount64"/>），供单测注入</param>
        /// <exception cref="ArgumentOutOfRangeException">窗口非正数，或护栏为负数</exception>
        public ResponsePendingBudget(
            int windowTimeoutMs,
            int maxRetryCount,
            int totalBudgetMs,
            Func<long>? elapsedMsProvider = null)
        {
            if (windowTimeoutMs <= 0)
                throw new ArgumentOutOfRangeException(nameof(windowTimeoutMs), "P2* 等待窗口时长必须大于 0");
            if (maxRetryCount < 0)
                throw new ArgumentOutOfRangeException(nameof(maxRetryCount), "0x78 等待次数上限不能为负数（0 = 不限制）");
            if (totalBudgetMs < 0)
                throw new ArgumentOutOfRangeException(nameof(totalBudgetMs), "0x78 等待总时长预算不能为负数（0 = 不限制）");

            WindowTimeoutMs = windowTimeoutMs;
            _maxRetryCount = maxRetryCount;
            _totalBudgetMs = totalBudgetMs;
            _elapsedMsProvider = elapsedMsProvider ?? (() => Environment.TickCount64);
            _startElapsedMs = _elapsedMsProvider();
        }

        /// <summary>
        /// 消费一次 0x78 等待额度。
        /// </summary>
        /// <param name="windowMs">额度可用时输出本次等待窗口时长；越界时为 0</param>
        /// <param name="exhaustedReason">额度越界时输出失败原因（含护栏类型与限值）；可用时为 null</param>
        /// <returns>true=额度可用（已消费）；false=护栏越界，调用方应结束本次请求</returns>
        public bool TryConsume(out int windowMs, out string? exhaustedReason)
        {
            if (_maxRetryCount > 0 && _consumedCount >= _maxRetryCount)
            {
                windowMs = 0;
                exhaustedReason = $"ECU 持续返回 NRC 0x78，等待次数已达上限（{_maxRetryCount} 次）";
                return false;
            }

            // 首个窗口无条件放行：ECU 广播的 P2*ServerMax（或配置的 P2StarTimeoutMs）可以大于总预算
            // （如擦写场景声明 200s > 预算），若一并拦截会退化为"收到首个 0x78 即 0 等待失败"，
            // 违背 ISO 14229-2 客户端须等待 ECU 声明窗口的义务。护栏约束的是"反复等待"的累计。
            // 总时长按实际经过时间计：ECU 每 2s 回一次 0x78 时不会被按 5s/次 的名义窗口提前截断。
            if (_consumedCount > 0 && _totalBudgetMs > 0)
            {
                long elapsedMs = _elapsedMsProvider() - _startElapsedMs;
                if (elapsedMs + WindowTimeoutMs > _totalBudgetMs)
                {
                    windowMs = 0;
                    exhaustedReason = $"ECU 持续返回 NRC 0x78，等待总时长已达上限（{_totalBudgetMs}ms，实际 {elapsedMs}ms）";
                    return false;
                }
            }

            _consumedCount++;
            windowMs = WindowTimeoutMs;
            exhaustedReason = null;
            return true;
        }
    }
}