using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// Trace 录制的时间戳保真度：驱动给出的微秒级时间戳必须原样落盘，
    /// 不能被毫秒量化（回归 CanTime.NowUnixMicroseconds 的旧实现）。
    /// </summary>
    public class CanTraceRecorderTimestampTests
    {
        private const int DeltaUs = 150;

        private static (CanTraceRecorder Recorder, CanMessage First, CanMessage Second, long BaseUs) CreateFrames()
        {
            long baseUs = CanTime.NowUnixMicroseconds() + 1_000_000;
            var first = new CanMessage(
                timestampUs: 0, channel: 0, id: 0x100, data: new byte[] { 0x01 },
                direction: CanDirectionType.Rx, systemTimestampUs: baseUs);
            var second = new CanMessage(
                timestampUs: 0, channel: 0, id: 0x101, data: new byte[] { 0x02 },
                direction: CanDirectionType.Rx, systemTimestampUs: baseUs + DeltaUs);
            return (new CanTraceRecorder(), first, second, baseUs);
        }

        [Fact]
        public async Task Csv_ExportsRawTimestampTicksAndCorrectedFlag()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can-ts-{Guid.NewGuid():N}.csv");
            var recorder = new CanTraceRecorder();
            try
            {
                recorder.Start(path, CanTraceFormat.Csv);
                recorder.Enqueue(new CanMessage(
                    timestampUs: 0, channel: 0, id: 0x123, data: new byte[] { 0xAA },
                    direction: CanDirectionType.Rx, systemTimestampUs: 1_000_000,
                    rawTimestampTicks: 123_456, timestampCorrected: true));
                await recorder.AsyncStop();
                recorder.Dispose();

                string[] lines = File.ReadAllLines(path);
                lines[0].Should().EndWith("TsRawTicks,Corrected");
                lines[1].Should().EndWith(",123456,1",
                    "原始驱动时间戳与“是否到达时刻修正”必须可取证，不能被修正后的时间掩盖");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Blf_PreservesMicrosecondDelta()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can-ts-{Guid.NewGuid():N}.blf");
            var (recorder, first, second, _) = CreateFrames();
            try
            {
                recorder.Start(path, CanTraceFormat.Blf);
                recorder.Enqueue(first);
                recorder.Enqueue(second);
                await recorder.AsyncStop();
                recorder.Dispose();

                IReadOnlyList<CanTraceFrame> frames = BlfTraceReader.ReadAll(path);

                frames.Should().HaveCount(2);
                var ordered = frames.OrderBy(f => f.Id).ToArray();
                (ordered[1].UnixTimeUs - ordered[0].UnixTimeUs).Should().Be(DeltaUs);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Asc_PreservesMicrosecondDelta()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can-ts-{Guid.NewGuid():N}.asc");
            var (recorder, first, second, _) = CreateFrames();
            try
            {
                recorder.Start(path, CanTraceFormat.Asc);
                recorder.Enqueue(first);
                recorder.Enqueue(second);
                await recorder.AsyncStop();
                recorder.Dispose();

                string[] lines = File.ReadAllLines(path);
                var timestamps = new List<double>();
                var frameLine = new Regex(@"^\s+(\d+\.\d{6})\s+\d+\s+10[01]x?\s+Rx", RegexOptions.CultureInvariant);
                foreach (string line in lines)
                {
                    Match match = frameLine.Match(line);
                    if (match.Success)
                    {
                        timestamps.Add(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
                    }
                }

                timestamps.Should().HaveCount(2);
                (timestamps[1] - timestamps[0]).Should().BeApproximately(DeltaUs / 1_000_000.0, 1e-9);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Csv_PreservesMicrosecondDelta()
        {
            string path = Path.Combine(Path.GetTempPath(), $"can-ts-{Guid.NewGuid():N}.csv");
            var (recorder, first, second, _) = CreateFrames();
            try
            {
                recorder.Start(path, CanTraceFormat.Csv);
                recorder.Enqueue(first);
                recorder.Enqueue(second);
                await recorder.AsyncStop();
                recorder.Dispose();

                string[] rows = File.ReadAllLines(path);
                // 第 0 行为表头；后两行为帧，第 1 列为 "yyyy-MM-dd HH:mm:ss.ffffff"。
                var parsed = rows.Skip(1)
                    .Where(r => r.Length > 0)
                    .Select(r => DateTime.ParseExact(
                        r.Split(',')[0], "yyyy-MM-dd HH:mm:ss.ffffff",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal))
                    .OrderBy(t => t)
                    .ToArray();

                parsed.Should().HaveCount(2);
                (parsed[1] - parsed[0]).TotalMilliseconds.Should().BeApproximately(DeltaUs / 1000.0, 0.001);
            }
            finally
            {
                TryDelete(path);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // 临时文件清理失败不影响断言结果
            }
        }
    }
}
