using System;
using System.Globalization;
using System.IO;
using System.Text;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Vector ASCII（.asc）Trace 写入器。
    /// <para>
    /// 输出结构：日期/版本头 + <c>Begin Triggerblock</c> + 每帧一行 + <c>End TriggerBlock</c>。
    /// 通道号按 Vector 习惯使用 1 基（内部 0 基 + 1）；时间列相对录制开始时刻，单位秒（6 位小数）。
    /// 扩展帧 ID 追加 <c>x</c>；CAN FD 行以 <c>CANFD</c> 标记，开启比特率切换时在数据关键字前带 <c>BRS</c>。
    /// </para>
    /// </summary>
    public sealed class AscTraceWriter : IDisposable
    {
        private readonly StreamWriter _writer;
        private readonly long _startUnixUs;
        private bool _disposed;

        /// <summary>
        /// 创建写入器并写入文件头。
        /// </summary>
        /// <param name="filePath">目标文件路径</param>
        /// <param name="startUnixUs">录制开始时刻（Unix 微秒），用于相对时间与日期头</param>
        public AscTraceWriter(string filePath, long startUnixUs)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("录制文件路径不能为空", nameof(filePath));

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            _startUnixUs = startUnixUs;
            _writer = new StreamWriter(
                new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = false,
            };

            WriteHeader(startUnixUs);
        }

        /// <summary>写入一帧。</summary>
        public void Write(CanTraceFrame frame)
        {
            if (frame == null)
                return;

            _writer.WriteLine(FormatFrame(frame, _startUnixUs));
        }

        /// <summary>
        /// 写入丢帧间隔注释（P1-2）：队列溢出导致的缺失帧以 <c>//</c> 注释行记录，
        /// 避免 Trace 看起来连续；注释行不参与帧解析，兼容 CANalyzer / python-can 等读取器。
        /// </summary>
        /// <param name="droppedFrames">本次间隔中丢失的帧数（≤0 时忽略）</param>
        public void WriteGap(long droppedFrames)
        {
            if (droppedFrames <= 0)
                return;

            long deltaUs = Math.Max(0, CanTime.NowUnixMicroseconds() - _startUnixUs);
            _writer.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"// {deltaUs / 1_000_000.0:F6}s {droppedFrames} frame(s) dropped (trace queue overflow)"));
        }

        /// <summary>刷盘（由录制器周期性调用）。</summary>
        public void Flush() => _writer.Flush();

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                _writer.WriteLine("End TriggerBlock");
                _writer.Flush();
            }
            finally
            {
                _writer.Dispose();
            }
        }

        private void WriteHeader(long startUnixUs)
        {
            DateTime date = DateTimeOffset.FromUnixTimeMilliseconds(startUnixUs / 1000).UtcDateTime;
            string dateText = date.ToString("ddd MMM d hh:mm:ss.fff tt yyyy", CultureInfo.InvariantCulture);

            _writer.WriteLine($"date {dateText}");
            _writer.WriteLine("base hex  timestamps absolute");
            _writer.WriteLine("internal events logged");
            _writer.WriteLine("// version 13.0.0");
            _writer.WriteLine($"Begin Triggerblock {dateText}");
            _writer.WriteLine("   0.000000 Start of measurement");
        }

        private static string FormatFrame(CanTraceFrame frame, long startUnixUs)
        {
            long deltaUs = Math.Max(0, frame.UnixTimeUs - startUnixUs);
            string timestamp = (deltaUs / 1_000_000.0).ToString("F6", CultureInfo.InvariantCulture);
            string channel = (frame.Channel + 1).ToString(CultureInfo.InvariantCulture);
            string id = frame.Id.ToString("X", CultureInfo.InvariantCulture) + (frame.IsExtended ? "x" : string.Empty);
            string direction = frame.Direction == CanDirectionType.Rx ? "Rx" : "Tx";
            string data = frame.Data.Length == 0
                ? string.Empty
                : " " + BitConverter.ToString(frame.Data.ToArray()).Replace('-', ' ');

            if (frame.IsRemoteFrame)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"   {timestamp} {channel}  {id,-15} {direction,-4} r {(frame.Dlc >= 0 ? frame.Dlc : 0)}");
            }

            if (frame.IsCanFd)
            {
                int dlc = frame.Dlc >= 0 ? frame.Dlc : CanDlc.LengthToDlc(frame.Data.Length, isCanFd: true);
                string brs = frame.BitRateSwitch ? "BRS " : string.Empty;
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"   {timestamp} CANFD   {channel}  {direction,-4} {id,-15} {brs}d {dlc}{data}");
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"   {timestamp} {channel}  {id,-15} {direction,-4} d {frame.Data.Length}{data}");
        }
    }
}
