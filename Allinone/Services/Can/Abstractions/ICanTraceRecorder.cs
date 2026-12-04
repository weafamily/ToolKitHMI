using System;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// CAN Trace 录制器：把收发报文异步落盘，避免阻塞报文派发线程。
    /// <para>
    /// 生命周期：<see cref="Start"/> → 多次 <see cref="Enqueue"/> → <see cref="AsyncStop"/>；
    /// 停止后可再次 Start 复用同一实例。<see cref="Dispose"/> 会尽力刷盘。
    /// </para>
    /// </summary>
    public interface ICanTraceRecorder : IDisposable
    {
        /// <summary>当前是否正在录制。</summary>
        bool IsRecording { get; }

        /// <summary>已成功写入文件的帧数。</summary>
        long RecordedCount { get; }

        /// <summary>因队列满被丢弃的帧数。</summary>
        long DroppedCount { get; }

        /// <summary>当前录制文件路径；未录制时为 null。</summary>
        string? FilePath { get; }

        /// <summary>当前录制格式。</summary>
        CanTraceFormat Format { get; }

        /// <summary>
        /// 开始录制。已处于录制状态时抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        void Start(string filePath, CanTraceFormat format);

        /// <summary>
        /// 入队一帧（非阻塞）。未录制时直接忽略；队列满时计入丢弃数。
        /// </summary>
        /// <param name="message">报文（内部会复制数据段）</param>
        /// <param name="decodedSignals">可选的 DBC 解码文本（CSV 的 Signals 列）</param>
        void Enqueue(CanMessage message, string? decodedSignals = null);

        /// <summary>停止录制并等待落盘完成，返回统计。</summary>
        Task<CanTraceStatistics> AsyncStop();
    }
}
