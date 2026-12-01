using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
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
