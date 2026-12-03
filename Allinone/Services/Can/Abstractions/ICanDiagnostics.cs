using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 错误帧计数的数据来源，用于区分官方统计与回调事件两种口径。
    /// </summary>
    public enum CanErrorFrameCountSource
    {
        /// <summary>来源未声明（默认实现 / 虚拟驱动）。</summary>
        Unknown = 0,

        /// <summary>连接后统计基线尚未建立，当前返回 0。</summary>
        Pending = 1,

        /// <summary>官方总线统计计数器（TOSUN <c>cbsAllErrorFrame</c>、Kvaser <c>canBusStatistics.errFrame</c>）。</summary>
        Statistics = 2,

        /// <summary>官方统计不可用时的接收回调兜底（TOSUN <c>FIsError</c>），与统计口径不可直接比较。</summary>
        FallbackEvents = 3,
    }

    /// <summary>
    /// 错误帧计数及其来源。仅声明数据口径，不表示两种口径数值等价。
    /// </summary>
    /// <param name="Count">累计错误帧数；未连接 / 不支持为 -1。</param>
    /// <param name="Source">本次取值的实际来源。</param>
    public readonly record struct CanErrorFrameCount(long Count, CanErrorFrameCountSource Source);

    /// <summary>
    /// 驱动诊断能力（可选接口）。
    /// <para>
    /// 实现该接口表示驱动**具备**获取诊断信息的通道，但某能力是否可用仍以
    /// <see cref="CanCapabilities.BusState"/> / <see cref="CanCapabilities.ErrorCounters"/> 为准：
    /// 未声明能力位时调用方不应发起查询（与阶段 1 的能力模型保持一致）。
    /// 未实现该接口的驱动由 Manager 统一返回 <see cref="CanBusState.Unknown"/> / <c>null</c>。
    /// </para>
    /// </summary>
    public interface ICanDiagnostics
    {
        /// <summary>
        /// 获取通道当前 CAN 控制器状态。
        /// 不支持时返回 <see cref="CanBusState.Unknown"/>；可能为缓存快照（非实时）。
        /// </summary>
        Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取通道错误计数器快照。
        /// 不支持时返回 <c>null</c>；可能为缓存快照（非实时）。
        /// </summary>
        Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// </summary>
        /// <returns>总线负载率（0.0 ~ 100.0），-1 表示不支持或无法获取。</returns>
        Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数。
        /// </summary>
        /// <returns>累计错误帧数；未连接 / 不支持返回 -1。</returns>
        Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取错误帧计数及其实际来源（官方统计 / 回调兜底 / 待建立 / 未知）。
        /// <para>默认实现返回旧计数并标记 <see cref="CanErrorFrameCountSource.Unknown"/>。</para>
        /// </summary>
        Task<CanErrorFrameCount> GetErrorFrameCountDetailAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道自本次连接起累计的本节点发送错误事件数（TXERR 上升沿等，单位是"事件"而非"帧"）。
        /// </summary>
        /// <returns>累计事件数；未连接 / 不支持返回 -1。</returns>
        Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 强制刷新通道诊断缓存（错误事件后立即取新快照；不支持时为空操作）。
        /// </summary>
        Task RefreshDiagnosticsAsync(int channel, CancellationToken cancellationToken = default);
    }
}
