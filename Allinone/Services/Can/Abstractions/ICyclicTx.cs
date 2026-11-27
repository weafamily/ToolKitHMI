using System;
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
    /// 当前为软件调度（所有硬件驱动通用），硬件周期发送能力后续按驱动下沉。
    /// </para>
    /// </summary>
    public interface ICyclicTx
    {
        /// <summary>
        /// 启动/替换指定通道的周期发送（同一通道只保留一个周期任务）。
        /// </summary>
        /// <param name="frame">周期发送的报文（通道取自该报文）</param>
        /// <param name="period">发送周期，最小 1ms</param>
        Task StartCyclicAsync(CanMessage frame, TimeSpan period, CancellationToken cancellationToken = default);

        /// <summary>停止指定通道的周期发送。</summary>
        Task StopCyclicAsync(int channel);

        /// <summary>停止所有通道的周期发送（断开/释放时调用）。</summary>
        void StopAllCyclic();

        /// <summary>指定通道是否存在活动的周期任务。</summary>
        bool IsCyclicActive(int channel);
    }
}
