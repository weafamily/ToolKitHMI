using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// <see cref="ICanTraceReplayService"/> 的默认实现。
    /// <para>
    /// 按帧间时间差（相对首帧）驱动 <see cref="Task.Delay"/>，按倍速缩放；
    /// 暂停通过 <see cref="ManualResetEventSlim"/> 阻塞后台循环，不占用线程池线程之外的资源。
    /// 发送委托由调用方注入（生产环境为 <c>ICanServiceManager.SendAsync</c>），便于单元测试替换。
    /// </para>
    /// </summary>
    public sealed class CanTraceReplayService : ICanTraceReplayService
    {
        private readonly Func<CanMessage, CancellationToken, Task<bool>> _sendAsync;
        private readonly object _sync = new();

        private IReadOnlyList<CanTraceFrame> _frames = Array.Empty<CanTraceFrame>();
        private IReadOnlyList<CanTraceFrame> _playbackFrames = Array.Empty<CanTraceFrame>();
        private string? _loadedPath;
        private CancellationTokenSource? _cts;
        private ManualResetEventSlim? _resumeGate;
        private Task? _loopTask;
        private volatile bool _isPlaying;
        private volatile bool _isPaused;
        private int _playedFrames;
        private int _currentLoopPlayedFrames;
        private int _failedFrames;

        /// <summary>
        /// 创建回放服务。
        /// </summary>
        /// <param name="sendAsync">帧发送委托（返回是否发送成功）</param>
        public CanTraceReplayService(Func<CanMessage, CancellationToken, Task<bool>> sendAsync)
        {
            _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
        }

        /// <inheritdoc />
        public bool IsLoaded
        {
            get
            {
                lock (_sync)
                    return _frames.Count > 0;
            }
        }

        /// <inheritdoc />
        public string? LoadedPath
        {
            get
            {
                lock (_sync)
                    return _loadedPath;
            }
        }

        /// <inheritdoc />
        public int LoadedFrames
        {
            get
            {
                lock (_sync)
                    return _frames.Count;
            }
        }

        /// <inheritdoc />
        public int TotalFrames
        {
            get
            {
                lock (_sync)
                    return _playbackFrames.Count;
            }
        }

        /// <inheritdoc />
        public int PlayedFrames => Volatile.Read(ref _playedFrames);

        /// <inheritdoc />
        public int CurrentLoopPlayedFrames => Volatile.Read(ref _currentLoopPlayedFrames);

        /// <inheritdoc />
        public int FailedFrames => Volatile.Read(ref _failedFrames);

        /// <inheritdoc />
        public bool IsPlaying => _isPlaying;

        /// <inheritdoc />
        public bool IsPaused => _isPaused;

        /// <inheritdoc />
        public event EventHandler? PlaybackStopped;

        /// <inheritdoc />
        public int Load(string filePath)
        {
            lock (_sync)
            {
                if (_isPlaying)
                    throw new InvalidOperationException("回放进行中，无法加载新的 Trace 文件。");
            }

            var frames = CanTraceFileReader.Read(filePath);

            lock (_sync)
            {
                _frames = frames;
                _playbackFrames = frames;
                _loadedPath = filePath;
                Interlocked.Exchange(ref _playedFrames, 0);
                Interlocked.Exchange(ref _currentLoopPlayedFrames, 0);
                Interlocked.Exchange(ref _failedFrames, 0);
            }

            return frames.Count;
        }

        /// <inheritdoc />
        public void Start(CanTraceReplayOptions options)
            => Start(options, new BusReplayOutput(_sendAsync));

        /// <inheritdoc />
        public void Start(CanTraceReplayOptions options, ICanTraceReplayOutput output)
        {
            options ??= new CanTraceReplayOptions();
            if (output == null)
                throw new ArgumentNullException(nameof(output));

            if (!(options.SpeedFactor > 0) || double.IsInfinity(options.SpeedFactor))
                throw new ArgumentOutOfRangeException(nameof(options), "回放倍速必须为正的有限数值");

            lock (_sync)
            {
                if (_isPlaying)
                    throw new InvalidOperationException("回放已在进行中。");

                var frames = _frames;
                if (frames.Count == 0)
                    throw new InvalidOperationException("没有可回放的帧，请先加载 Trace 文件。");

                IReadOnlyList<CanTraceFrame> playbackFrames = ApplyFilter(frames, options);
                if (playbackFrames.Count == 0)
                    throw new InvalidOperationException("过滤后没有可回放的帧。");

                _playbackFrames = playbackFrames;
                _cts = new CancellationTokenSource();
                _resumeGate = new ManualResetEventSlim(initialState: true);
                Interlocked.Exchange(ref _playedFrames, 0);
                Interlocked.Exchange(ref _currentLoopPlayedFrames, 0);
                Interlocked.Exchange(ref _failedFrames, 0);
                _isPaused = false;
                _isPlaying = true;

                var gate = _resumeGate;
                var cts = _cts;
                _loopTask = Task.Run(
                    () => AsyncPlayLoop(playbackFrames, options, output, gate, cts),
                    CancellationToken.None);
            }
        }

        /// <inheritdoc />
        public void Pause()
        {
            if (!_isPlaying || _isPaused)
                return;

            _isPaused = true;
            try { _resumeGate?.Reset(); }
            catch (ObjectDisposedException) { } // 停止竞态：已释放视为无需暂停
        }

        /// <inheritdoc />
        public void Resume()
        {
            if (!_isPlaying || !_isPaused)
                return;

            _isPaused = false;
            try { _resumeGate?.Set(); }
            catch (ObjectDisposedException) { } // 停止竞态：已释放视为无需恢复
        }

        /// <inheritdoc />
        public async Task AsyncStop()
        {
            Task? loopTask;
            CancellationTokenSource? cts;
            ManualResetEventSlim? gate;

            lock (_sync)
            {
                if (!_isPlaying && _loopTask == null)
                    return;

                loopTask = _loopTask;
                cts = _cts;
                gate = _resumeGate;
                _isPlaying = false;
                _isPaused = false;
            }

            try { cts?.Cancel(); }
            catch (ObjectDisposedException) { }

            // 释放暂停门，确保后台循环能从 Wait 中退出（取消令牌同样会唤醒）
            try { gate?.Set(); }
            catch (ObjectDisposedException) { }

            if (loopTask != null)
            {
                try { await loopTask.ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception) { /* 循环内部已兜底，避免停止路径把异常抛给 UI */ }
            }

            lock (_sync)
            {
                cts?.Dispose();
                gate?.Dispose();

                if (ReferenceEquals(_cts, cts))
                    _cts = null;
                if (ReferenceEquals(_resumeGate, gate))
                    _resumeGate = null;
                if (ReferenceEquals(_loopTask, loopTask))
                    _loopTask = null;

                _isPlaying = false;
                _isPaused = false;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            // 不阻塞等待后台循环：取消 + 释放等待门后由循环 finally 自行回收
            CancellationTokenSource? cts;
            ManualResetEventSlim? gate;

            lock (_sync)
            {
                cts = _cts;
                gate = _resumeGate;
            }

            try { cts?.Cancel(); }
            catch (ObjectDisposedException) { }

            try { gate?.Set(); }
            catch (ObjectDisposedException) { }
        }

        private async Task AsyncPlayLoop(
            IReadOnlyList<CanTraceFrame> frames,
            CanTraceReplayOptions options,
            ICanTraceReplayOutput output,
            ManualResetEventSlim gate,
            CancellationTokenSource cts)
        {
            CancellationToken cancellationToken = cts.Token;
            try
            {
                double speed = options.SpeedFactor;

                do
                {
                    Interlocked.Exchange(ref _currentLoopPlayedFrames, 0);
                    long baseUnixUs = frames[0].UnixTimeUs;
                    long previousOffsetUs = 0;

                    foreach (var frame in frames)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        gate.Wait(cancellationToken);

                        // 时间戳乱序（offset 回退）时不得让基线倒退：否则当前帧立即连发，
                        // 且下一帧会以更小基线计算延迟，造成额外突发。这里钳制为单调不减。
                        long offsetUs = Math.Max(frame.UnixTimeUs - baseUnixUs, previousOffsetUs);
                        long delayUs = offsetUs - previousOffsetUs;
                        previousOffsetUs = offsetUs;

                        if (delayUs > 0)
                        {
                            double delayMs = delayUs / 1000.0 / speed;
                            if (delayMs >= 1.0)
                                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken)
                                    .ConfigureAwait(false);
                        }

                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            bool sent = await output
                                .AsyncEmit(frame, options.ChannelOverride, cancellationToken)
                                .ConfigureAwait(false);
                            if (!sent)
                                Interlocked.Increment(ref _failedFrames);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception)
                        {
                            // 单帧发送异常不影响后续帧（例如通道暂时不可用）
                            Interlocked.Increment(ref _failedFrames);
                        }
                        finally
                        {
                            Interlocked.Increment(ref _playedFrames);
                            Interlocked.Increment(ref _currentLoopPlayedFrames);
                        }
                    }
                }
                while (options.Loop && !cancellationToken.IsCancellationRequested);
            }
            catch (OperationCanceledException)
            {
                // 用户停止：正常退出
            }
            finally
            {
                _isPaused = false;
                _isPlaying = false;

                try { RaisePlaybackStopped(); }
                catch (Exception) { /* 订阅方异常不得影响回放线程收尾 */ }

                // 自然结束路径同样回收等待门与取消源（与 AsyncStop 的释放互为幂等）
                try { gate.Dispose(); }
                catch (Exception) { }
                try { cts.Dispose(); }
                catch (Exception) { }
            }
        }

        private int _playbackStoppedSubscriberFailures;

        /// <summary>发布回放结束事件；逐订阅者隔离，单个订阅者异常不阻断其它订阅者。</summary>
        private void RaisePlaybackStopped()
        {
            int failures = SafeEventInvoker.Invoke(PlaybackStopped, this, EventArgs.Empty, ex =>
            {
                int count = Interlocked.Increment(ref _playbackStoppedSubscriberFailures);
                if (count == 1 || count % 256 == 0)
                    LogService.DefaultInstance?.Warn(
                        $"[TraceReplay] PlaybackStopped 订阅者异常累计 {count} 次: {ex.Message}");
            });
        }

        private static IReadOnlyList<CanTraceFrame> ApplyFilter(
            IReadOnlyList<CanTraceFrame> frames,
            CanTraceReplayOptions options)
        {
            bool hasChannelFilter = options.ChannelFilter.HasValue;
            bool hasIdFilter = options.IdFilter is { Count: > 0 };

            if (!hasChannelFilter && !hasIdFilter)
                return frames;

            int channel = options.ChannelFilter ?? -1;
            IReadOnlySet<uint>? idFilter = options.IdFilter;
            var filtered = new List<CanTraceFrame>(frames.Count);

            foreach (CanTraceFrame frame in frames)
            {
                if (hasChannelFilter && frame.Channel != channel)
                    continue;
                if (hasIdFilter && !idFilter!.Contains(frame.Id))
                    continue;

                filtered.Add(frame);
            }

            return filtered;
        }
    }
}
