using Allinone.Services.Can.Common;
using Allinone.Services.Can.J1939;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// J1939 传输协议（TP.CM / TP.DT）重组器：把多帧消息还原为完整 PGN 数据。
    /// <para>
    /// 支持 BAM 广播与 RTS/CTS 点对点传输的被动观察；按（通道、源地址、目标地址）维护会话，
    /// 序号错误或超时（2.5 秒）时丢弃整个消息并计入 <see cref="AbortedCount"/>。
    /// </para>
    /// </summary>
    public interface IJ1939TransportReassembler
    {
        /// <summary>成功重组完成的消息数。</summary>
        long CompletedCount { get; }

        /// <summary>因序号错误、超时或显式中止而丢弃的消息数。</summary>
        long AbortedCount { get; }

        /// <summary>当前进行中的会话数。</summary>
        int ActiveSessionCount { get; }

        /// <summary>
        /// 处理一帧。若该帧属于 J1939 传输协议（TP.CM/TP.DT）则返回 true；
        /// 当一帧 TP.DT 使消息完整时，<paramref name="completed"/> 返回重组结果。
        /// </summary>
        bool TryProcess(CanMessage message, out J1939Message? completed);

        /// <summary>
        /// 周期性维护：按墙钟空闲时间清理超时会话。
        /// 与 <see cref="TryProcess"/> 的消息时间戳超时互补——总线上暂无 TP 流量时，
        /// 由 UI 节拍调用本方法，避免"进行中会话数"长期停留在过期值。
        /// </summary>
        /// <param name="nowUnixUs">当前墙钟时间（Unix 纪元微秒）。</param>
        void Maintain(long nowUnixUs);

        /// <summary>清空所有会话与统计（切换硬件/总线重新打开时调用）。</summary>
        void Reset();
    }
}
