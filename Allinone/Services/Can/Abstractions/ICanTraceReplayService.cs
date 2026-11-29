using System;
using System.Threading.Tasks;
using Allinone.Services.Can.Trace;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// Trace 回放服务：加载 CSV / candump / ASC / BLF 文件，并按原始时间轴把帧重新发送到总线。
    /// <para>
    /// 生命周期：<see cref="Load"/> → <see cref="Start"/> →（<see cref="Pause"/>/<see cref="Resume"/>）→
    /// <see cref="StopAsync"/>；停止后可用同一实例再次回放。回放循环在后台线程运行，
    /// 发送失败只计入 <see cref="FailedFrames"/>，不中断其余帧。
    /// </para>
    /// </summary>
    public interface ICanTraceReplayService : IDisposable
    {
        /// <summary>是否已加载 Trace 文件。</summary>
        bool IsLoaded { get; }

        /// <summary>当前加载的文件路径；未加载时为 null。</summary>
        string? LoadedPath { get; }

        /// <summary>已加载文件中的总帧数（不受过滤影响）。</summary>
        int LoadedFrames { get; }

        /// <summary>当前回放选择（应用过滤后）的帧总数；加载后默认等于文件帧数。</summary>
        int TotalFrames { get; }

        /// <summary>本次回放已处理的帧数（含发送失败）。</summary>
        int PlayedFrames { get; }

        /// <summary>当前循环内已处理的帧数（用于进度显示，每次循环从 0 重新计数）。</summary>
        int CurrentLoopPlayedFrames { get; }

        /// <summary>本次回放发送失败的帧数。</summary>
        int FailedFrames { get; }

        /// <summary>是否正在回放。</summary>
        bool IsPlaying { get; }

        /// <summary>是否处于暂停状态。</summary>
        bool IsPaused { get; }

        /// <summary>
        /// 加载 Trace 文件并返回帧数。回放进行中调用抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        int Load(string filePath);

        /// <summary>
        /// 开始在线回放：按原始时间轴把帧发送到总线（立即返回，循环在后台执行）。
        /// 未加载文件、已在回放或过滤后无帧时抛
        /// <see cref="InvalidOperationException"/>；倍速非法时抛 <see cref="ArgumentOutOfRangeException"/>。
        /// </summary>
        void Start(CanTraceReplayOptions options);

        /// <summary>
        /// 以指定输出端开始回放（立即返回，循环在后台执行）。
        /// 输出端决定帧的去向：总线发送（在线回放）或 UI 渲染（离线预览）。
        /// 其余异常语义与 <see cref="Start(CanTraceReplayOptions)"/> 一致。
        /// </summary>
        void Start(CanTraceReplayOptions options, ICanTraceReplayOutput output);

        /// <summary>暂停回放（保留当前时间轴位置）。</summary>
        void Pause();

        /// <summary>从暂停处继续。</summary>
        void Resume();

        /// <summary>停止回放并等待后台循环退出。</summary>
        Task StopAsync();

        /// <summary>回放自然结束或被停止后触发（可能来自后台线程）。</summary>
        event EventHandler? PlaybackStopped;
    }
}
