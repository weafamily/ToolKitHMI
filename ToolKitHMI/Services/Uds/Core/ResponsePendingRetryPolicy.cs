using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// NRC 0x78 (ResponsePending) 重试策略（P1-12 ③ 修复）。
    /// <para>
    /// 值对象：封装 ISO 14229-1 对 0x78 的客户端时序语义——
    /// <list type="bullet">
    /// <item>收到 0x78 → 停止 P2 计时器，切换到 P2* 继续等待（每次 0x78 重置 P2*）；</item>
    /// <item>等待期间<b>不重发请求</b>（重发会打断服务器处理）；</item>
    /// <item>ISO 不设 0x78 次数上限，但工程上必须有护栏防止 ECU 挂死导致无限等待——
    ///     本策略提供"次数上限 + 总时间预算"双护栏，且均可由连接配置覆盖；</item>
    /// <item>等待全程可取消（调用方传递 CancellationToken）。</item>
    /// </list>
    /// 由 <see cref="UdsProtocolStack"/> 在 0x78 分支消费，可独立单元测试。
    /// </para>
    /// </summary>
    public sealed class ResponsePendingRetryPolicy
    {
        /// <summary>固定最大重试次数（用户定稿：不配置，固定 3 次）</summary>
        public const int DefaultMaxRetries = 3;

        /// <summary>最大重试次数（0x78 之后继续等待的次数上限）</summary>
        public int MaxRetries { get; }

        /// <summary>每次 0x78 后的 P2* 等待时长（ms），ISO 14229-1 默认 5000</summary>
        public int PerRetryTimeoutMs { get; }

        /// <summary>0x78 重试总时间预算（ms）——超预算即放弃，防止 ECU 挂死无限等待。
        /// 恒由 <c>MaxRetries × PerRetryTimeoutMs</c> 推导（总护栏 = 次数 × 单次 P2*）。</summary>
        public int TotalBudgetMs { get; }

        /// <summary>默认策略（MaxRetries=3，P2*=5000ms，预算 = 3 × 5000 = 15s 推导）</summary>
        public static ResponsePendingRetryPolicy Default { get; } =
            new(DefaultMaxRetries, UdsTiming.ExtendedP2Ms,
                DefaultMaxRetries * UdsTiming.ExtendedP2Ms);

        /// <summary>
        /// 创建策略实例。
        /// </summary>
        /// <param name="maxRetries">最大重试次数（必须 &gt; 0）</param>
        /// <param name="perRetryTimeoutMs">每次 P2* 等待时长 ms（必须 &gt; 0）</param>
        /// <param name="totalBudgetMs">总时间预算 ms（必须 &gt; 0）</param>
        public ResponsePendingRetryPolicy(int maxRetries, int perRetryTimeoutMs, int totalBudgetMs)
        {
            if (maxRetries <= 0)
                throw new System.ArgumentOutOfRangeException(nameof(maxRetries), "最大重试次数必须大于 0");
            if (perRetryTimeoutMs <= 0)
                throw new System.ArgumentOutOfRangeException(nameof(perRetryTimeoutMs), "P2* 等待时长必须大于 0");
            if (totalBudgetMs <= 0)
                throw new System.ArgumentOutOfRangeException(nameof(totalBudgetMs), "总时间预算必须大于 0");

            MaxRetries = maxRetries;
            PerRetryTimeoutMs = perRetryTimeoutMs;
            TotalBudgetMs = totalBudgetMs;
        }

        /// <summary>
        /// 判断重试预算是否已超限（次数超上限 或 累计耗时超总预算）。
        /// </summary>
        /// <param name="retryCount">已执行的重试次数（1 起）</param>
        /// <param name="elapsedMs">本次请求累计耗时（ms）</param>
        public bool IsExceeded(int retryCount, long elapsedMs)
        {
            return retryCount > MaxRetries || elapsedMs > TotalBudgetMs;
        }

        /// <summary>下一次 0x78 等待时长（ISO 14229-1：每次 0x78 重置 P2* 计时器）</summary>
        public int NextTimeoutMs() => PerRetryTimeoutMs;

        /// <summary>超限放弃时的错误信息（含 SID 与预算上下文）</summary>
        public string ExceededMessage(byte sid, int retryCount)
        {
            return $"NRC 0x78 (ResponsePending) 重试超过预算上限（{MaxRetries} 次 / {TotalBudgetMs}ms），" +
                   $"SID=0x{sid:X2}（第 {retryCount} 次）";
        }
    }
}
