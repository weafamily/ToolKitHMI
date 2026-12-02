using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 驱动层周期发送（阶段 4）。
    /// <para>
    /// 与 ViewModel 的周期发送解耦：调度器位于服务层，不依赖 UI 线程；
    /// 关闭页面或窗口不会隐式停止，必须显式 Stop 或断开/释放。
    /// 当前为软件调度（所有硬件驱动通用，能力位 <see cref="CanCapabilities.PeriodicTx"/>）；
    /// 硬件/固件周期发送能力按驱动单独下沉，对应能力位 <see cref="CanCapabilities.HardwarePeriodicTx"/>。
    /// </para>
    /// </summary>
    public interface ICyclicTx
    {
        /// <summary>
        /// 启动/替换指定报文（通道 + ID + 帧格式）的周期发送。
        /// 同一通道允许并存多条不同报文的周期任务；标识相同则替换旧任务。
        /// </summary>
        /// <param name="frame">周期发送的报文（通道取自该报文）</param>
        /// <param name="period">
        /// 发送周期，最小 1ms。当前为软件调度：低于 10ms 时只能尽力而为
        /// （1ms 定时器分辨率 + 线程调度延迟），严格节拍需依赖硬件周期能力。
        /// </param>
        Task StartCyclicAsync(CanMessage frame, TimeSpan period, CancellationToken cancellationToken = default);

        /// <summary>停止指定通道上的全部周期发送。</summary>
        Task StopCyclicAsync(int channel);

        /// <summary>停止指定报文的周期发送（其它报文不受影响）。</summary>
        Task StopCyclicAsync(CyclicTxKey key);

        /// <summary>停止所有通道的周期发送（断开/释放时调用）。</summary>
        void StopAllCyclic();

        /// <summary>指定通道是否存在活动的周期任务。</summary>
        bool IsCyclicActive(int channel);

        /// <summary>指定报文是否存在活动的周期任务。</summary>
        bool IsCyclicActive(CyclicTxKey key);

        /// <summary>当前所有活动的周期任务标识快照。</summary>
        IReadOnlyList<CyclicTxKey> GetActiveCyclicKeys();
    }
}
