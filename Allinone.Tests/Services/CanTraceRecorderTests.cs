using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P0：Trace 录制（CSV 表头/解码列、candump 兼容格式、统计与刷盘）。
    /// </summary>
    public class CanTraceRecorderTests
    {
        [Fact]
        public void CreateFrame_SharesMessageDataBuffer_WithoutCopying()
        {
            var data = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 };
            var message = new CanMessage(0, 0, 0x123, data, CanDirectionType.Rx);

            var frame = CanTraceRecorder.CreateFrame(message, unixTimeUs: 1_700_000_000_000_000);

            MemoryMarshal.TryGetArray(frame.Data, out ArraySegment<byte> frameSegment).Should().BeTrue();
            MemoryMarshal.TryGetArray(message.Data, out ArraySegment<byte> messageSegment).Should().BeTrue();
            frameSegment.Array.Should().BeSameAs(messageSegment.Array,
                "P1-3：录制路径不得每帧复制数据段，应直接引用 CanMessage.Data");
            frame.Data.Span.ToArray().Should().Equal(data);
            frame.Dlc.Should().Be(8);
        }

        [Fact]
        public async Task Csv_RecordsHeaderAndMessageWithDecodedSignals()
        {
            string path = CreateTempPath(".csv");

            try
            {
                using var recorder = new CanTraceRecorder();
                recorder.Start(path, CanTraceFormat.Csv);

                var message = new CanMessage(0, 1, 0x123,
                    new byte[] { 0x11, 0x22 },
                    CanDirectionType.Rx,
                    systemTimestampUs: 1_700_000_000_123_456);

                recorder.Enqueue(message, "Speed=1 km/h");
                var stats = await recorder.AsyncStop();

                stats.RecordedCount.Should().Be(1);
                stats.DroppedCount.Should().Be(0);
                stats.HasError.Should().BeFalse();

                string[] lines = await File.ReadAllLinesAsync(path);
                lines.Should().HaveCount(2);
                lines[0].Should().Contain("Timestamp,Channel,Id");
                lines[1].Should().Contain(",1,123,0,CAN,0,Rx,2,11 22,Speed=1 km/h");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Candump_ProducesCanplayerCompatibleLine()
        {
            string path = CreateTempPath(".log");

            try
            {
                using var recorder = new CanTraceRecorder();
                recorder.Start(path, CanTraceFormat.Candump);

                var message = new CanMessage(0, 1, 0x123,
                    new byte[] { 0x11, 0x22 },
                    CanDirectionType.Tx,
                    systemTimestampUs: 1_700_000_000_500_000);

                recorder.Enqueue(message);
                await recorder.AsyncStop();

                string line = await File.ReadAllTextAsync(path);
                line.Trim().Should().Match("(1700000000.500000) can1 123#1122");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task StopAsync_WhenNotRecording_ReturnsEmptyStatistics()
        {
            using var recorder = new CanTraceRecorder();

            var stats = await recorder.AsyncStop();

            stats.RecordedCount.Should().Be(0);
            stats.FilePath.Should().BeNull();
        }

        [Fact]
        public void Start_WhenAlreadyRecording_Throws()
        {
            string path = CreateTempPath(".csv");

            try
            {
                using var recorder = new CanTraceRecorder();
                recorder.Start(path, CanTraceFormat.Csv);

                var act = () => recorder.Start(path, CanTraceFormat.Csv);

                act.Should().Throw<InvalidOperationException>();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Asc_WriteGap_EmitsCommentMarker_AndKeepsFrameLinesParseable()
        {
            // P1-2：队列溢出丢帧必须在 ASC 文件里留下缺口标记，避免 Trace 看起来连续。
            string path = CreateTempPath(".asc");
            const long start = 1_700_000_000_000_000;

            try
            {
                using (var writer = new AscTraceWriter(path, start))
                {
                    writer.WriteGap(5);
                    writer.Write(new CanTraceFrame(
                        start + 1_000_000, 0, 0x123, false, false, false, false,
                        CanDirectionType.Rx, new byte[] { 0x11, 0x22 }));
                }

                string[] lines = File.ReadAllLines(path);
                lines.Should().Contain(line => line.Contains("//") && line.Contains("5 frame(s) dropped"),
                    "丢帧应以注释行标注缺口");
                lines.Should().Contain(line => line.Contains("123") && line.Contains("Rx") && line.Contains("11 22"),
                    "注释行不得影响正常帧行格式");
                lines.Last().Should().Be("End TriggerBlock");
            }
            finally
            {
                TryDelete(path);
            }
        }

        private static string CreateTempPath(string extension)
            => Path.Combine(Path.GetTempPath(), $"can_trace_test_{Guid.NewGuid():N}{extension}");

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
