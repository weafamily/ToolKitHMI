using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// <see cref="ICanTraceRecorder"/> 的默认实现。
    /// <para>
    /// 单写者模型：<see cref="Enqueue"/> 只做数据复制与入队，格式化/写文件全部在后台任务完成；
    /// 有界队列满时丢弃新帧并计数，避免把总线接收线程拖慢。
    /// </para>
    /// <para>
    /// 支持 CSV / candump 文本、Vector ASC 文本与 Vector BLF 二进制四种落盘格式；
    /// ASC/BLF 的通道号按 Vector 习惯写为 1 基，读取时再转回 0 基。
    /// </para>
    /// </summary>
    public sealed class CanTraceRecorder : ICanTraceRecorder
    {
        /// <summary>录制队列容量（约 16K 帧，覆盖数秒的高负载突发）。</summary>
        private const int QueueCapacity = 16 * 1024;

        /// <summary>每写入多少行刷一次盘（降低 IO 次数，同时控制断电丢数据窗口）。</summary>
        private const int FlushEveryLines = 256;

        private const int StateIdle = 0;
        private const int StateRecording = 1;
        private const int StateStopping = 2;

        private static readonly char[] CsvSpecialChars = { ',', '"', '\r', '\n' };

        private readonly object _sync = new();
        private Channel<CanTraceFrame>? _channel;
        private Task? _writerTask;
        private StreamWriter? _textWriter;
        private AscTraceWriter? _ascWriter;
        private BlfTraceWriter? _blfWriter;
        private long _startUnixUs;
        private string? _filePath;
        private CanTraceFormat _format;
        private int _state;
        private long _recordedCount;
        private long _droppedCount;

        /// <summary>
        /// 尚未写入文件的丢帧数（P1-2）：队列满丢弃时累加，下一条成功写盘前以注释形式记录，
        /// 使 Trace 文件本身可看出缺口，而不是只在统计里体现。
        /// </summary>
        private long _pendingGapFrames;
        private Exception? _lastError;

        /// <inheritdoc />
        public bool IsRecording => Volatile.Read(ref _state) == StateRecording;

        /// <inheritdoc />
        public long RecordedCount => Interlocked.Read(ref _recordedCount);

        /// <inheritdoc />
        public long DroppedCount => Interlocked.Read(ref _droppedCount);

        /// <inheritdoc />
        public string? FilePath => Volatile.Read(ref _filePath);

        /// <inheritdoc />
        public CanTraceFormat Format => _format;

        /// <inheritdoc />
        public void Start(string filePath, CanTraceFormat format)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("录制文件路径不能为空", nameof(filePath));

            lock (_sync)
            {
                if (Volatile.Read(ref _state) != StateIdle)
                    throw new InvalidOperationException("Trace 录制已启动，请先停止后再开始新的录制。");

                Volatile.Write(ref _state, StateRecording);
                _filePath = filePath;
                _format = format;
                _lastError = null;
                _startUnixUs = CanTime.NowUnixMicroseconds();
                Interlocked.Exchange(ref _recordedCount, 0);
                Interlocked.Exchange(ref _droppedCount, 0);
                Interlocked.Exchange(ref _pendingGapFrames, 0);

                try
                {
                    string? directory = Path.GetDirectoryName(filePath);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);

                    switch (format)
                    {
                        case CanTraceFormat.Blf:
                            _blfWriter = new BlfTraceWriter(filePath, _startUnixUs);
                            break;

                        case CanTraceFormat.Asc:
                            _ascWriter = new AscTraceWriter(filePath, _startUnixUs);
                            break;

                        default:
                            _textWriter = new StreamWriter(
                                new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024),
                                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                            {
                                AutoFlush = false,
                            };

                            WriteHeader(_textWriter, format);
                            break;
                    }

                    var channel = Channel.CreateBounded<CanTraceFrame>(
                        new BoundedChannelOptions(QueueCapacity)
                        {
                            FullMode = BoundedChannelFullMode.Wait,
                            SingleReader = true,
                            SingleWriter = false,
                        });

                    _channel = channel;
                    _writerTask = Task.Run(() => AsyncWriteLoop(channel.Reader));
                }
                catch
                {
                    // 启动失败路径：保留原始异常，忽略释放异常
                    DisposeWriters();
                    _channel = null;
                    _writerTask = null;

                    Volatile.Write(ref _state, StateIdle);
                    _filePath = null;
                    throw;
                }
            }
        }

        /// <inheritdoc />
        public void Enqueue(CanMessage message, string? decodedSignals = null)
        {
            if (message == null || Volatile.Read(ref _state) != StateRecording)
                return;

            var channel = _channel;
            if (channel == null)
                return;

            long unixTimeUs = message.SystemTimestampUs > 0
                ? message.SystemTimestampUs
                : CanTime.NowUnixMicroseconds();

            var frame = CreateFrame(message, unixTimeUs, decodedSignals);

            if (!channel.Writer.TryWrite(frame))
            {
                Interlocked.Increment(ref _droppedCount);
                Interlocked.Increment(ref _pendingGapFrames);
            }
        }

        /// <summary>
        /// 构建 Trace 记录。
        /// <para>P1-3：数据段零拷贝——直接复用 <see cref="CanMessage.Data"/>（报文构造后只读），
        /// 不再每帧 <c>ToArray()</c>；公开以便单测与回放复用同一构造逻辑。</para>
        /// </summary>
        public static CanTraceFrame CreateFrame(
            CanMessage message, long unixTimeUs, string? decodedSignals = null)
            => new(
                unixTimeUs,
                message.Channel,
                message.Id,
                message.IsExtended,
                message.IsCanFd,
                message.BitRateSwitch,
                message.IsRemoteFrame,
                message.Direction,
                message.Data,
                decodedSignals,
                message.Dlc,
                message.RawTimestampTicks,
                message.TimestampCorrected);

        /// <inheritdoc />
        public async Task<CanTraceStatistics> AsyncStop()
        {
            Task? writerTask;
            string? filePath;
            CanTraceFormat format;

            lock (_sync)
            {
                // 正常空闲（从未启动或已完全收尾）直接返回；
                // 但写盘异常路径会把 state 置回 Idle 且保留 _channel，仍需走收尾流程，
                // 以便释放资源并把具体错误返回给 UI。
                if (Volatile.Read(ref _state) == StateIdle && _channel == null)
                    return Snapshot();

                Volatile.Write(ref _state, StateStopping);
                _channel?.Writer.TryComplete();
                writerTask = _writerTask;
                filePath = _filePath;
                format = _format;
            }

            if (writerTask != null)
            {
                try
                {
                    await writerTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _lastError = ex;
                }
            }

            var stats = new CanTraceStatistics(
                Interlocked.Read(ref _recordedCount),
                Interlocked.Read(ref _droppedCount),
                filePath,
                format,
                _lastError);

            lock (_sync)
            {
                _channel = null;
                _writerTask = null;
                _filePath = null;
                _lastError = null;
                Volatile.Write(ref _state, StateIdle);
            }

            return stats;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            try
            {
                // 异常停止后 state 已回到 Idle 但 _channel 仍在，也需走一次收尾释放
                if (IsRecording || _channel != null)
                    AsyncStop().GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // 释放路径容忍：刷盘失败无日志通道可用，文件尾部可能缺失（AGENTS §5.2.1）
            }
        }

        private CanTraceStatistics Snapshot()
        {
            return new CanTraceStatistics(
                Interlocked.Read(ref _recordedCount),
                Interlocked.Read(ref _droppedCount),
                _filePath,
                _format,
                _lastError);
        }

        private static void WriteHeader(StreamWriter writer, CanTraceFormat format)
        {
            if (format == CanTraceFormat.Csv)
                writer.WriteLine("Timestamp,Channel,Id,Extended,Format,BRS,Direction,Dlc,Data,Signals,Remote,TsRawTicks,Corrected");
        }

        private async Task AsyncWriteLoop(ChannelReader<CanTraceFrame> reader)
        {
            int pendingFlush = 0;
            try
            {
                while (await reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (reader.TryRead(out var frame))
                    {
                        WritePendingGap();
                        WriteFrame(frame);
                        Interlocked.Increment(ref _recordedCount);

                        if (++pendingFlush >= FlushEveryLines)
                        {
                            FlushWriters();
                            pendingFlush = 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _lastError = ex;
                // 写盘循环异常终止时主动回到空闲态：否则 IsRecording 长期为 true，
                // Enqueue 持续向无人消费的有界队列写入（最终只剩丢弃计数），UI 也显示"假录制"。
                Volatile.Write(ref _state, StateIdle);
            }
            finally
            {
                try { WritePendingGap(); }
                catch (Exception ex) { _lastError ??= ex; }

                try { FlushWriters(); }
                catch (Exception ex) { _lastError ??= ex; }

                DisposeWriters();
            }
        }

        private void WriteFrame(CanTraceFrame frame)
        {
            if (_blfWriter != null)
                _blfWriter.Write(frame);
            else if (_ascWriter != null)
                _ascWriter.Write(frame);
            else
                _textWriter!.WriteLine(FormatEntry(frame, _format));
        }

        /// <summary>
        /// 把累计丢帧数写成格式允许的缺口标记（P1-2）。
        /// 仅 ASC 文本支持注释行；CSV/candump/BLF 保持格式兼容，丢帧由
        /// <see cref="DroppedCount"/>、状态栏与日志告警体现，不破坏文件可解析性。
        /// </summary>
        private void WritePendingGap()
        {
            long gap = Interlocked.Exchange(ref _pendingGapFrames, 0);
            if (gap > 0)
                _ascWriter?.WriteGap(gap);
        }

        private void FlushWriters()
        {
            _blfWriter?.Flush();
            _ascWriter?.Flush();
            _textWriter?.Flush();
        }

        private void DisposeWriters()
        {
            try { _blfWriter?.Dispose(); }
            catch (Exception ex) { _lastError ??= ex; }
            finally { _blfWriter = null; }

            try { _ascWriter?.Dispose(); }
            catch (Exception ex) { _lastError ??= ex; }
            finally { _ascWriter = null; }

            try { _textWriter?.Dispose(); }
            catch (Exception ex) { _lastError ??= ex; }
            finally { _textWriter = null; }
        }

        private static string FormatEntry(CanTraceFrame frame, CanTraceFormat format)
            => format == CanTraceFormat.Csv
                ? FormatCsv(frame)
                : FormatCandump(frame);

        private static string FormatCsv(CanTraceFrame frame)
        {
            string timestamp = FormatTimestamp(frame.UnixTimeUs);
            string id = frame.Id.ToString("X", CultureInfo.InvariantCulture);
            string frameFormat = frame.IsCanFd ? "CANFD" : "CAN";
            string brs = frame.BitRateSwitch ? "1" : "0";
            string direction = frame.Direction == CanDirectionType.Rx ? "Rx" : "Tx";
            string data = BitConverter.ToString(frame.Data.ToArray()).Replace('-', ' ');
            string dlc = (frame.Dlc >= 0 ? frame.Dlc : frame.Data.Length)
                .ToString(CultureInfo.InvariantCulture);

            return string.Join(',',
                timestamp,
                frame.Channel.ToString(CultureInfo.InvariantCulture),
                id,
                frame.IsExtended ? "1" : "0",
                frameFormat,
                brs,
                direction,
                dlc,
                data,
                CsvEscape(frame.DecodedSignals),
                frame.IsRemoteFrame ? "1" : "0",
                frame.RawTimestampTicks.ToString(CultureInfo.InvariantCulture),
                frame.TimestampCorrected ? "1" : "0");
        }

        private static string FormatCandump(CanTraceFrame frame)
        {
            long seconds = frame.UnixTimeUs / 1_000_000;
            long micros = frame.UnixTimeUs % 1_000_000;
            if (micros < 0)
            {
                seconds -= 1;
                micros += 1_000_000;
            }

            string idText = frame.IsExtended
                ? frame.Id.ToString("X8", CultureInfo.InvariantCulture)
                : frame.Id.ToString("X", CultureInfo.InvariantCulture);
            string payload = Convert.ToHexString(frame.Data.Span);

            // candump -L：经典帧 id#data；FD 帧 id##<flags><data>，flags bit0=BRS；
            // 远程请求帧 id#R（带请求长度时 id#R<dlc>）
            string frameText;
            if (frame.IsRemoteFrame)
            {
                int remoteDlc = frame.Dlc >= 0 ? frame.Dlc : 0;
                frameText = remoteDlc > 0 ? $"{idText}#R{remoteDlc}" : $"{idText}#R";
            }
            else if (frame.IsCanFd)
            {
                frameText = $"{idText}##{(frame.BitRateSwitch ? 1 : 0):X1}{payload}";
            }
            else
            {
                frameText = $"{idText}#{payload}";
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"({seconds}.{micros:D6}) can{frame.Channel} {frameText}");
        }

        private static string FormatTimestamp(long unixTimeUs)
        {
            long seconds = unixTimeUs / 1_000_000;
            long micros = unixTimeUs % 1_000_000;
            if (micros < 0)
            {
                seconds -= 1;
                micros += 1_000_000;
            }

            return DateTimeOffset.FromUnixTimeSeconds(seconds)
                .AddTicks(micros * 10)
                .ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);
        }

        private static string CsvEscape(string? value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            if (value.IndexOfAny(CsvSpecialChars) < 0)
                return value;

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
