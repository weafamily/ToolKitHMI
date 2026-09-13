using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// NRC 0x78 (ResponsePending) 等待策略（ISO 14229-2 标准语义）。
    /// <para>
    /// 值对象：封装 ISO 14229-2 对 0x78 的客户端时序语义——
    /// <list type="bullet">
    /// <item>收到 0x78 → 停止 P2 计时器，切换到 P2* 继续等待；</item>
    /// <item>等待期间<b>不重发请求</b>（重发会打断服务器处理）；</item>
    /// <item>ECU 连发 0x78（0x27/0x31/0x34/0x36 长处理的合法行为）→
    ///     每次重启 P2* 计时器继续等待，<b>不设次数上限</b>；</item>
    /// <item>唯一超时护栏：<b>P2* 窗口内未收到任何响应（含后续 0x78）</b> →
    ///     传输层窗口超时，本次请求以超时失败结束；</item>
    /// <item>等待全程可取消（调用方传递 CancellationToken）。</item>
    /// </list>
    /// 由 <see cref="UdsProtocolStack"/> 在 0x78 分支消费，可独立单元测试。
    /// </para>
    /// </summary>
    public sealed class ResponsePendingRetryPolicy
    {
        /// <summary>每次收到 0x78 后的 P2* 等待窗口时长（ms），ISO 14229-2 默认 5000。
        /// 窗口内 ECU 未发任何响应（含后续 0x78）→ 传输层超时结束本次请求</summary>
        public int WindowTimeoutMs { get; }

        /// <summary>默认策略（P2* 窗口 = 5000ms）。
        /// 连接打开后被 <c>UdsConnectionConfig.P2StarTimeoutMs</c> 构建值取代（UdsProtocolStack.OpenAsync），
        /// 收到 0x50 正响应后按 ECU 广播的 P2*ServerMax 重建（UdsProtocolStack Phase 5.1）</summary>
        public static ResponsePendingRetryPolicy Default { get; } = new(UdsTiming.ExtendedP2Ms);

        /// <summary>
        /// 由 P2* 等待窗口时长创建策略实例。
        /// </summary>
        /// <param name="windowTimeoutMs">P2* 等待窗口时长 ms（必须 &gt; 0）</param>
        public static ResponsePendingRetryPolicy Create(int windowTimeoutMs) => new(windowTimeoutMs);

        private ResponsePendingRetryPolicy(int windowTimeoutMs)
        {
            if (windowTimeoutMs <= 0)
                throw new System.ArgumentOutOfRangeException(nameof(windowTimeoutMs), "P2* 等待窗口时长必须大于 0");

            WindowTimeoutMs = windowTimeoutMs;
        }
    }
}
