using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// ASC（Vector ASCII）格式单元测试：写入结构、读取容错、时间基准与往返一致性。
    /// </summary>
    public class AscTraceFormatTests
    {
        [Fact]
        public async Task Writer_ProducesVectorHeaderAndCanonicalLines()
        {
            string path = CreateTempPath(".asc");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            try
            {
                using (var recorder = new CanTraceRecorder())
                {
                    recorder.Start(path, CanTraceFormat.Asc);
                    recorder.Enqueue(Classic(0x123, new byte[] { 0x11, 0x22 }, nowUs));
                    recorder.Enqueue(FdExtended(0x18FF50E5, new byte[] { 0x01, 0x02, 0x03, 0x04 },
                        nowUs + 5_000, bitRateSwitch: true, CanDirectionType.Tx));
                    recorder.Enqueue(Remote(0x456, nowUs + 8_000));
                    await recorder.AsyncStop();
                }

                string[] lines = await File.ReadAllLinesAsync(path);

                lines[0].Should().StartWith("date ");
                lines.Should().Contain(l => l.StartsWith("base hex", StringComparison.OrdinalIgnoreCase));
                lines.Should().Contain(l => l.StartsWith("Begin Triggerblock", StringComparison.OrdinalIgnoreCase));
                lines[^1].Should().StartWith("End TriggerBlock");

                string classic = lines.First(l => l.Contains("123") && l.Contains(" d 2 "));
                classic.Should().Contain(" Rx ");
                classic.Should().Contain("11 22");

                string fd = lines.First(l => l.Contains("CANFD") && l.Contains("18FF50E5x"));
                fd.Should().Contain(" Tx ");
                fd.Should().Contain("BRS d 4");
                fd.Should().Contain("01 02 03 04");

                string remote = lines.First(l => l.Contains("456") && l.Contains(" r 8"));
                remote.Should().Contain(" Rx ");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Reader_ParsesRealWorldAscWithEventsAndBothColumnOrders()
        {
            string path = CreateTempPath(".asc");
            long expectedBaseUs = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero)
                .ToUnixTimeMilliseconds() * 1000L;

            try
            {
                File.WriteAllText(path,
                    "date Sun Nov 29 10:00:00.000 am 2026\n" +
                    "base hex  timestamps absolute\n" +
                    "internal events logged\n" +
                    "// version 13.0.0\n" +
                    "Begin Triggerblock Sun Nov 29 10:00:00.000 am 2026\n" +
                    "   0.000000 Start of measurement\n" +
                    "   0.001000 1  123             Rx   d 8 00 11 22 33 44 55 66 77\n" +
                    "   0.002000 1  18FF50E5x       Tx   d 2 AA BB\n" +
                    "   0.003000 CANFD   1  Rx      1ABCDEFx        BRS d 15 00 01 02 03 04 05 06 07 08 09 0A 0B\n" +
                    "   0.004000 1  456             Rx   r 0\n" +
                    "   this line is not a frame\n" +
                    "End TriggerBlock\n");

                var frames = AscTraceReader.ReadAll(path);

                frames.Should().HaveCount(4);

                frames[0].UnixTimeUs.Should().Be(expectedBaseUs + 1_000);
                frames[0].Id.Should().Be(0x123);
                frames[0].Channel.Should().Be(0);
                frames[0].Data.ToArray().Should().Equal(new byte[] { 0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77 });

                frames[1].Id.Should().Be(0x18FF50E5);
                frames[1].IsExtended.Should().BeTrue();
                frames[1].Direction.Should().Be(CanDirectionType.Tx);
                frames[1].Data.ToArray().Should().Equal(new byte[] { 0xAA, 0xBB });

                frames[2].Id.Should().Be(0x1ABCDEF);
                frames[2].IsExtended.Should().BeTrue();
                frames[2].IsCanFd.Should().BeTrue();
                frames[2].BitRateSwitch.Should().BeTrue();
                frames[2].Data.Length.Should().Be(12);

                frames[3].Id.Should().Be(0x456);
                frames[3].IsRemoteFrame.Should().BeTrue();
                frames[3].Data.ToArray().Should().BeEmpty();
                frames[3].Dlc.Should().Be(0, "源文件 r 0 表示请求 0 字节");
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Reader_SkipsMalformedFramesWithoutFailingWholeFile()
        {
            string path = CreateTempPath(".asc");

            try
            {
                File.WriteAllText(path,
                    "   0.000000 1  100             Rx   d 1 01\n" +
                    "   0.001000 not-a-frame\n" +
                    "   0.002000 1  200             Rx   d 1 02\n");

                var frames = AscTraceReader.ReadAll(path);

                frames.Should().HaveCount(2);
                frames.Select(f => f.Id).Should().Equal(0x100u, 0x200u);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Writer_ReaderRoundTripPreservesDirectionDataAndRelativeTime()
        {
            string path = CreateTempPath(".asc");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new AscTraceWriter(path, startUs))
                {
                    writer.Write(Frame(0x101, new byte[] { 0x01 }, startUs, CanDirectionType.Tx));
                    writer.Write(Frame(0x102, new byte[] { 0x02 }, startUs + 20_000, CanDirectionType.Rx));
                }

                var frames = CanTraceFileReader.Read(path);

                frames.Should().HaveCount(2);
                frames[0].Id.Should().Be(0x101);
                frames[0].Direction.Should().Be(CanDirectionType.Tx);
                frames[1].Id.Should().Be(0x102);
                frames[1].Direction.Should().Be(CanDirectionType.Rx);
                (frames[1].UnixTimeUs - frames[0].UnixTimeUs).Should().Be(20_000);
            }
            finally
            {
                TryDelete(path);
            }
        }

        private static CanTraceFrame Frame(
            uint id, byte[] data, long timestampUs, CanDirectionType direction)
            => new CanTraceFrame(
                timestampUs,
                Channel: 0,
                id,
                IsExtended: false,
                IsCanFd: false,
                BitRateSwitch: false,
                IsRemoteFrame: false,
                direction,
                data);

        private static CanMessage Classic(
            uint id, byte[] data, long timestampUs, CanDirectionType direction = CanDirectionType.Rx)
            => new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: id,
                data: data,
                direction: direction,
                systemTimestampUs: timestampUs);

        private static CanMessage FdExtended(
            uint id, byte[] data, long timestampUs, bool bitRateSwitch, CanDirectionType direction)
            => new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: id,
                data: data,
                direction: direction,
                frameFormat: CanFrameFormat.CANFD,
                isCanFd: true,
                bitRateSwitch: bitRateSwitch,
                isExtended: true,
                systemTimestampUs: timestampUs);

        private static CanMessage Remote(uint id, long timestampUs)
            => new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: id,
                data: Array.Empty<byte>(),
                direction: CanDirectionType.Rx,
                isRemoteFrame: true,
                dlc: 8,
                systemTimestampUs: timestampUs);

        private static string CreateTempPath(string extension)
            => Path.Combine(Path.GetTempPath(), $"asc_trace_test_{Guid.NewGuid():N}{extension}");

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
