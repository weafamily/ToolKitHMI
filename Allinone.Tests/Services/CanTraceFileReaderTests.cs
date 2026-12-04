using System;
using System.IO;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// P0：ASC / BLF 录制与统一 Trace 读取（格式推断、往返一致性）。
    /// </summary>
    public class CanTraceFileReaderTests
    {
        [Theory]
        [InlineData("trace.asc", CanTraceFormat.Asc)]
        [InlineData("trace.blf", CanTraceFormat.Blf)]
        [InlineData("trace.csv", CanTraceFormat.Csv)]
        [InlineData("trace.log", CanTraceFormat.Candump)]
        public void FormatDetector_MapsKnownExtensions(string path, CanTraceFormat expected)
        {
            CanTraceFormatDetector.FromPath(path).Should().Be(expected);
        }

        [Fact]
        public async Task Asc_RoundTrip_PreservesClassicAndFdFrames()
        {
            string path = CreateTempPath(".asc");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            try
            {
                using var recorder = new CanTraceRecorder();
                recorder.Start(path, CanTraceFormat.Asc);

                recorder.Enqueue(CreateMessage(0x123, new byte[] { 0x11, 0x22 }, nowUs, isExtended: false));
                recorder.Enqueue(CreateMessage(0x18FF50E5, new byte[] { 0x01, 0x02, 0x03, 0x04 }, nowUs + 5_000,
                    isExtended: true, isCanFd: true, bitRateSwitch: true));
                await recorder.AsyncStop();

                var frames = CanTraceFileReader.Read(path);

                frames.Should().HaveCount(2);
                frames[0].Id.Should().Be(0x123);
                frames[0].IsExtended.Should().BeFalse();
                frames[0].IsCanFd.Should().BeFalse();
                frames[0].Data.ToArray().Should().Equal(0x11, 0x22);
                frames[0].Channel.Should().Be(1);

                frames[1].Id.Should().Be(0x18FF50E5);
                frames[1].IsExtended.Should().BeTrue();
                frames[1].IsCanFd.Should().BeTrue();
                frames[1].BitRateSwitch.Should().BeTrue();
                frames[1].Data.ToArray().Should().Equal(0x01, 0x02, 0x03, 0x04);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task Blf_RoundTrip_PreservesClassicAndFdFrames()
        {
            string path = CreateTempPath(".blf");
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

            try
            {
                using var recorder = new CanTraceRecorder();
                recorder.Start(path, CanTraceFormat.Blf);

                recorder.Enqueue(CreateMessage(0x321, new byte[] { 0xAA, 0xBB }, nowUs, isExtended: false,
                    direction: CanDirectionType.Tx));
                recorder.Enqueue(CreateMessage(0x1ABCDEF, new byte[12], nowUs + 10_000,
                    isExtended: true, isCanFd: true));
                await recorder.AsyncStop();

                var frames = CanTraceFileReader.Read(path);

                frames.Should().HaveCount(2);
                frames[0].Id.Should().Be(0x321);
                frames[0].Direction.Should().Be(CanDirectionType.Tx);
                frames[0].Data.ToArray().Should().Equal(0xAA, 0xBB);
                frames[0].Channel.Should().Be(1);

                frames[1].Id.Should().Be(0x1ABCDEF);
                frames[1].IsExtended.Should().BeTrue();
                frames[1].IsCanFd.Should().BeTrue();
                frames[1].Data.Length.Should().Be(12);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public async Task CsvAndCandump_CanBeReadBack()
        {
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
            string csvPath = CreateTempPath(".csv");
            string logPath = CreateTempPath(".log");

            try
            {
                using (var recorder = new CanTraceRecorder())
                {
                    recorder.Start(csvPath, CanTraceFormat.Csv);
                    recorder.Enqueue(CreateMessage(0x100, new byte[] { 0x01 }, nowUs));
                    await recorder.AsyncStop();
                }

                using (var recorder = new CanTraceRecorder())
                {
                    recorder.Start(logPath, CanTraceFormat.Candump);
                    recorder.Enqueue(CreateMessage(0x200, new byte[] { 0x02, 0x03 }, nowUs));
                    await recorder.AsyncStop();
                }

                // .log 扩展名映射为 candump；.csv 扩展名映射为 CSV
                var csvFrames = CanTraceFileReader.Read(csvPath);
                csvFrames.Should().HaveCount(1);
                csvFrames[0].Id.Should().Be(0x100);
                csvFrames[0].Data.ToArray().Should().Equal(0x01);

                var logFrames = CanTraceFileReader.Read(logPath);
                logFrames.Should().HaveCount(1);
                logFrames[0].Id.Should().Be(0x200);
                logFrames[0].Data.ToArray().Should().Equal(0x02, 0x03);
            }
            finally
            {
                TryDelete(csvPath);
                TryDelete(logPath);
            }
        }

        [Fact]
        public async Task CsvAndCandump_RemoteFrameRoundTrip_PreservesRequestedDlc()
        {
            long nowUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
            string csvPath = CreateTempPath(".csv");
            string logPath = CreateTempPath(".log");

            try
            {
                var remote = new CanMessage(
                    timestampUs: 0,
                    channel: 1,
                    id: 0x456,
                    data: Array.Empty<byte>(),
                    direction: CanDirectionType.Rx,
                    isRemoteFrame: true,
                    dlc: 8,
                    systemTimestampUs: nowUs);

                using (var recorder = new CanTraceRecorder())
                {
                    recorder.Start(csvPath, CanTraceFormat.Csv);
                    recorder.Enqueue(remote);
                    await recorder.AsyncStop();
                }

                using (var recorder = new CanTraceRecorder())
                {
                    recorder.Start(logPath, CanTraceFormat.Candump);
                    recorder.Enqueue(remote);
                    await recorder.AsyncStop();
                }

                var csvFrames = CanTraceFileReader.Read(csvPath);
                csvFrames.Should().HaveCount(1);
                csvFrames[0].IsRemoteFrame.Should().BeTrue("CSV 新增 Remote 列必须可往返");
                csvFrames[0].Data.ToArray().Should().BeEmpty();
                csvFrames[0].Dlc.Should().Be(8, "远程帧 DLC 是请求长度，不随数据段丢失");

                var replay = CanTraceFrameMapper.CreateMessage(csvFrames[0], channelOverride: 0);
                replay.IsRemoteFrame.Should().BeTrue();
                replay.Dlc.Should().Be(8);
                replay.DataLength.Should().Be(0);

                var logFrames = CanTraceFileReader.Read(logPath);
                logFrames.Should().HaveCount(1);
                logFrames[0].IsRemoteFrame.Should().BeTrue("candump id#R<dlc> 必须可往返");
                logFrames[0].Data.ToArray().Should().BeEmpty();
                logFrames[0].Dlc.Should().Be(8);
            }
            finally
            {
                TryDelete(csvPath);
                TryDelete(logPath);
            }
        }

        [Fact]
        public void Mapper_RemoteFrameWithData_DropsDataAndPreservesRequestedDlc()
        {
            var frame = new CanTraceFrame(0, 0, 0x123, false, false, false, true,
                CanDirectionType.Rx, new byte[] { 1, 2, 3 }, Dlc: 8);

            var message = CanTraceFrameMapper.CreateMessage(frame, channelOverride: 0);

            message.IsRemoteFrame.Should().BeTrue();
            message.DataLength.Should().Be(0, "远程帧不携带数据段，映射层必须防御性丢弃");
            message.Dlc.Should().Be(8);
        }

        [Fact]
        public void Mapper_RemoteFrameDlcAbove8_ClampsToClassicLimit()
        {
            var frame = new CanTraceFrame(0, 0, 0x123, false, false, false, true,
                CanDirectionType.Rx, ReadOnlyMemory<byte>.Empty, Dlc: 12);

            var message = CanTraceFrameMapper.CreateMessage(frame, channelOverride: 0);

            message.IsRemoteFrame.Should().BeTrue();
            message.Dlc.Should().Be(8, "远程帧 DLC 上限为 8");
        }

        [Fact]
        public void Mapper_RemoteFdConflict_IgnoresRemoteAndKeepsFdData()
        {
            var frame = new CanTraceFrame(0, 0, 0x1ABCDEF, true, true, false, true,
                CanDirectionType.Rx, new byte[] { 0xAA, 0xBB });

            var message = CanTraceFrameMapper.CreateMessage(frame, channelOverride: 0);

            message.IsRemoteFrame.Should().BeFalse("FD 帧上的远程位非法，忽略远程位");
            message.IsCanFd.Should().BeTrue();
            message.Data.ToArray().Should().Equal(0xAA, 0xBB);
        }

        [Fact]
        public void BlfReader_RejectsNonBlfFile()
        {
            string path = CreateTempPath(".blf");

            try
            {
                File.WriteAllText(path, "not a blf file");

                var act = () => BlfTraceReader.ReadAll(path);

                act.Should().Throw<InvalidDataException>();
            }
            finally
            {
                TryDelete(path);
            }
        }

        private static CanMessage CreateMessage(
            uint id,
            byte[] data,
            long systemTimestampUs,
            bool isExtended = false,
            bool isCanFd = false,
            bool bitRateSwitch = false,
            CanDirectionType direction = CanDirectionType.Rx)
            => new CanMessage(
                timestampUs: 0,
                channel: 1,
                id: id,
                data: data,
                direction: direction,
                frameFormat: isCanFd ? CanFrameFormat.CANFD : CanFrameFormat.CAN,
                isCanFd: isCanFd,
                bitRateSwitch: bitRateSwitch,
                isExtended: isExtended,
                systemTimestampUs: systemTimestampUs);

        private static string CreateTempPath(string extension)
            => Path.Combine(Path.GetTempPath(), $"can_trace_reader_{Guid.NewGuid():N}{extension}");

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
