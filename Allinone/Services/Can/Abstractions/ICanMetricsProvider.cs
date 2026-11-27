using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 指标提供者（P1-0）：返回驱动层通道计数快照。
    /// 实现方应保证查询无原生调用、无锁等待，可在 UI 线程低频调用。
    /// </summary>
    public interface ICanMetricsProvider
    {
        /// <summary>获取当前通道指标快照（连接生命周期内累计）。</summary>
        CanMetricsSnapshot GetMetricsSnapshot();
    }
}
