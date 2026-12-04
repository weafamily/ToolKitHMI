using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Trace;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// Trace 回放输出端：回放内核逐帧调用，决定帧的去向。
    /// <para>
    /// 在线回放把帧发送到总线（<c>BusReplayOutput</c>）；离线预览只把帧回传给 UI 渲染
    /// （<c>PreviewReplayOutput</c>）。内核只负责时间轴、倍速、循环、暂停与过滤，
    /// 不感知具体输出方式。
    /// </para>
    /// </summary>
    public interface ICanTraceReplayOutput
    {
        /// <summary>
        /// 输出一帧（在回放后台线程逐帧调用）。
        /// </summary>
        /// <param name="frame">原始 Trace 帧</param>
        /// <param name="channelOverride">可选的通道覆盖（null = 使用帧记录通道）</param>
        /// <param name="cancellationToken">取消令牌（停止回放时触发）</param>
        /// <returns>true 表示输出成功；false 计入失败帧数但不中断回放。</returns>
        Task<bool> AsyncEmit(CanTraceFrame frame, int? channelOverride, CancellationToken cancellationToken);
    }
}
