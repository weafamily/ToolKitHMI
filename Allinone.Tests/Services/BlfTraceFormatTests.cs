using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Trace;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// BLF（Vector Binary Logging Format）单元测试：文件头、对象往返、压缩/无压缩容器与多容器分片。
    /// </summary>
    public class BlfTraceFormatTests
    {
        [Fact]
        public void Writer_ProducesLoggHeaderWithFileSizeAndObjectCount()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    writer.Write(Frame(0x100, new byte[] { 0x01 }, startUs));
                    writer.Write(Frame(0x101, new byte[] { 0x02 }, startUs + 10_000));
                }

                byte[] bytes = File.ReadAllBytes(path);

                Encoding.ASCII.GetString(bytes, 0, 4).Should().Be("LOGG");
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)).Should().Be(144);
                BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(16))
                    .Should().Be((ulong)bytes.Length);
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(32)).Should().Be(2);
                bytes.Length.Should().BeGreaterThan(144);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Writer_RewritesHeaderOnFlushWhileRecording()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    writer.Write(Frame(0x100, new byte[] { 0x01 }, startUs));
                    writer.Write(Frame(0x101, new byte[] { 0x02 }, startUs + 10_000));
                    writer.Flush();

                    // 录制尚未结束时读取文件头：统计必须与已写入内容一致
                    // （进程级崩溃后仍可读；掉电持久由 Dispose 的 FlushToDisk 保证）
                    byte[] live = ReadWhileWriting(path);
                    Encoding.ASCII.GetString(live, 0, 4).Should().Be("LOGG");
                    BinaryPrimitives.ReadUInt32LittleEndian(live.AsSpan(32)).Should().Be(2);
                    BinaryPrimitives.ReadUInt64LittleEndian(live.AsSpan(16)).Should().Be((ulong)live.Length);

                    writer.Write(Frame(0x102, new byte[] { 0x03 }, startUs + 20_000));
                    writer.Flush();

                    live = ReadWhileWriting(path);
                    BinaryPrimitives.ReadUInt32LittleEndian(live.AsSpan(32)).Should().Be(3);
                    BinaryPrimitives.ReadUInt64LittleEndian(live.AsSpan(16)).Should().Be((ulong)live.Length);
                }
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Writer_EmitsCanonicalCanFdMessageLayout()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;
            byte[] payload = Enumerable.Range(1, 12).Select(i => (byte)i).ToArray();

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    writer.Write(new CanTraceFrame(startUs, 0, 0x18FF50E5,
                        IsExtended: true, IsCanFd: true, BitRateSwitch: true, IsRemoteFrame: false,
                        CanDirectionType.Rx, payload));
                }

                byte[] file = File.ReadAllBytes(path);
                const int containerOffset = 144;
                const int containerHeaderOffset = 16;

                BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(containerOffset + 12))
                    .Should().Be(10); // LOG_CONTAINER
                BinaryPrimitives.ReadUInt16LittleEndian(
                        file.AsSpan(containerOffset + containerHeaderOffset))
                    .Should().BeOneOf((ushort)0, (ushort)2);

                int objectSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(
                    file.AsSpan(containerOffset + 8));
                byte[] body = file.AsSpan(containerOffset + 32, objectSize - 32).ToArray();
                ushort method = BinaryPrimitives.ReadUInt16LittleEndian(
                    file.AsSpan(containerOffset + containerHeaderOffset));
                byte[] raw = method == 2 ? Decompress(body) : body;

                Encoding.ASCII.GetString(raw, 0, 4).Should().Be("LOBJ");
                BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(12)).Should().Be(100); // CAN_FD_MESSAGE
                BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8)).Should().Be(116); // 32 + 84

                const int messagePayload = 32;
                BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(messagePayload)).Should().Be(1);
                raw[messagePayload + 13].Should().Be(0x03); // EDL | BRS
                raw[messagePayload + 14].Should().Be((byte)payload.Length);
                raw.AsSpan(messagePayload + 15, 5).ToArray().Should().OnlyContain(b => b == 0);
                raw.AsSpan(messagePayload + 20, payload.Length).ToArray().Should().Equal(payload);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Reader_ResynchronizesWhenObjectsHaveExtraPadding()
        {
            string path = CreateTempPath(".blf");
            string patchedPath = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    for (int i = 0; i < 3000; i++)
                    {
                        writer.Write(new CanTraceFrame(startUs + i * 100L, 0, 0x100,
                            IsExtended: false, IsCanFd: false, BitRateSwitch: false,
                            IsRemoteFrame: false, CanDirectionType.Rx, new byte[] { (byte)i }));
                    }
                }

                int originalCount = BlfTraceReader.ReadAll(path).Count;
                byte[] file = File.ReadAllBytes(path);
                int firstSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(144 + 8));
                int searchStart = 144 + firstSize;
                int relative = file.AsSpan(searchStart, 64).IndexOf("LOBJ"u8);
                relative.Should().BeGreaterThanOrEqualTo(0);

                // 在容器之间插入 3 字节填充，模拟真实工具不固定的对象间对齐
                var patched = new byte[file.Length + 3];
                file.AsSpan(0, searchStart + relative).CopyTo(patched);
                file.AsSpan(searchStart + relative).CopyTo(patched.AsSpan(searchStart + relative + 3));
                BinaryPrimitives.WriteUInt64LittleEndian(patched.AsSpan(16), (ulong)patched.Length);
                File.WriteAllBytes(patchedPath, patched);

                BlfTraceReader.ReadAll(patchedPath).Count.Should().Be(originalCount);
            }
            finally
            {
                TryDelete(path);
                TryDelete(patchedPath);
            }
        }

        private static byte[] Decompress(byte[] body)
        {
            using var input = new MemoryStream(body);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            return output.ToArray();
        }

        [Fact]
        public void Writer_ReaderRoundTripPreservesClassicRemoteAndFdFrames()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    writer.Write(new CanTraceFrame(startUs, 0, 0x1ABCDEF,
                        IsExtended: true, IsCanFd: false, BitRateSwitch: false, IsRemoteFrame: false,
                        CanDirectionType.Tx, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
                    writer.Write(new CanTraceFrame(startUs + 50_000, 0, 0x456,
                        IsExtended: false, IsCanFd: false, BitRateSwitch: false, IsRemoteFrame: true,
                        CanDirectionType.Rx, Array.Empty<byte>(), Dlc: 8));
                    writer.Write(new CanTraceFrame(startUs + 70_000, 0, 0x1FFFF,
                        IsExtended: true, IsCanFd: true, BitRateSwitch: true, IsRemoteFrame: false,
                        CanDirectionType.Rx, Enumerable.Repeat((byte)0x5A, 12).ToArray()));
                }

                var frames = BlfTraceReader.ReadAll(path);

                frames.Should().HaveCount(3);

                frames[0].Id.Should().Be(0x1ABCDEF);
                frames[0].IsExtended.Should().BeTrue();
                frames[0].Direction.Should().Be(CanDirectionType.Tx);
                frames[0].Data.ToArray().Should().Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
                frames[0].Channel.Should().Be(0);

                frames[1].Id.Should().Be(0x456);
                frames[1].IsRemoteFrame.Should().BeTrue();
                frames[1].Data.ToArray().Should().BeEmpty();
                frames[1].Dlc.Should().Be(8, "远程帧请求长度必须在 BLF 往返中保留");

                frames[2].Id.Should().Be(0x1FFFF);
                frames[2].IsCanFd.Should().BeTrue();
                frames[2].BitRateSwitch.Should().BeTrue();
                frames[2].Data.Length.Should().Be(12);

                (frames[1].UnixTimeUs - frames[0].UnixTimeUs).Should().Be(50_000);
                (frames[2].UnixTimeUs - frames[1].UnixTimeUs).Should().Be(20_000);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Reader_ParsesUncompressedContainer()
        {
            string path = CreateTempPath(".blf");
            long expectedBaseUs = new DateTimeOffset(2026, 11, 29, 10, 0, 0, TimeSpan.Zero)
                .ToUnixTimeMilliseconds() * 1000L;

            try
            {
                File.WriteAllBytes(path, BuildSingleFrameUncompressedBlf());

                var frames = BlfTraceReader.ReadAll(path);

                frames.Should().HaveCount(1);
                frames[0].Id.Should().Be(0x123);
                frames[0].Channel.Should().Be(0);
                frames[0].Direction.Should().Be(CanDirectionType.Rx);
                frames[0].Data.ToArray().Should().Equal(new byte[] { 0x11, 0x22 });
                frames[0].UnixTimeUs.Should().Be(expectedBaseUs + 1_000);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Writer_SpansMultipleContainersAndReaderReturnsAllFrames()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;
            const int frameCount = 3000;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    for (int i = 0; i < frameCount; i++)
                    {
                        var data = new byte[8];
                        for (int j = 0; j < data.Length; j++)
                            data[j] = (byte)((i * 31 + j * 17) & 0xFF);

                        writer.Write(Frame((uint)(0x100 + i % 0x700), data, startUs + i * 1_000L));
                    }
                }

                byte[] bytes = File.ReadAllBytes(path);
                CountTopLevelContainers(bytes).Should().BeGreaterThanOrEqualTo(2);

                var frames = BlfTraceReader.ReadAll(path);

                frames.Should().HaveCount(frameCount);
                frames[0].Id.Should().Be(0x100);
                frames[^1].Id.Should().Be((uint)(0x100 + (frameCount - 1) % 0x700));
                (frames[^1].UnixTimeUs - frames[0].UnixTimeUs).Should().Be((frameCount - 1) * 1_000L);
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void Reader_EmptyBlfReturnsNoFrames()
        {
            string path = CreateTempPath(".blf");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                }

                byte[] bytes = File.ReadAllBytes(path);

                bytes.Length.Should().Be(144);
                Encoding.ASCII.GetString(bytes, 0, 4).Should().Be("LOGG");
                BlfTraceReader.ReadAll(path).Should().BeEmpty();
            }
            finally
            {
                TryDelete(path);
            }
        }

        [Fact]
        public void CanTraceFileReader_DetectsBlfByMagicEvenWithUnknownExtension()
        {
            string path = CreateTempPath(".bin");
            long startUs = 1_700_000_000_000_000L;

            try
            {
                using (var writer = new BlfTraceWriter(path, startUs))
                {
                    writer.Write(Frame(0x321, new byte[] { 0xAA }, startUs));
                }

                var frames = CanTraceFileReader.Read(path);

                frames.Should().HaveCount(1);
                frames[0].Id.Should().Be(0x321);
            }
            finally
            {
                TryDelete(path);
            }
        }

        private static CanTraceFrame Frame(uint id, byte[] data, long timestampUs)
            => new CanTraceFrame(
                timestampUs,
                Channel: 0,
                id,
                IsExtended: false,
                IsCanFd: false,
                BitRateSwitch: false,
                IsRemoteFrame: false,
                CanDirectionType.Rx,
                data);

        /// <summary>
        /// 手工构造 BLF：144 字节文件头 + 一个无压缩容器（内含一帧经典 CAN）。
        /// 用于验证读取器对 method=0 分支与固定字节布局的兼容性。
        /// </summary>
        private static byte[] BuildSingleFrameUncompressedBlf()
        {
            var bytes = new byte[144 + 80];

            Encoding.ASCII.GetBytes("LOGG", 0, 4, bytes, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 144);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), (ulong)bytes.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), 48);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32), 1);

            // 起始时间：2026-11-29 10:00:00 UTC（SYSTEMTIME 八字段）
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(40), 2026);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(42), 11);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(44), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(46), 29);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(48), 10);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(50), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(52), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(54), 0);

            const int container = 144;
            Encoding.ASCII.GetBytes("LOBJ", 0, 4, bytes, container);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(container + 4), 16);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(container + 6), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(container + 8), 80);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(container + 12), 10);

            // 容器头：method=0（无压缩），未压缩长度=48
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(container + 16), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(container + 24), 48);

            const int message = container + 32;
            Encoding.ASCII.GetBytes("LOBJ", 0, 4, bytes, message);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(message + 4), 32);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(message + 6), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(message + 8), 48);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(message + 12), 1);

            // V1 头：flags=1（10µs）、时间戳=100（即 1ms）
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(message + 16), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(message + 24), 100);

            // 经典 CAN 负载：channel=1（Vector 1 基）、flags=0（Rx）、dlc=2、id=0x123
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(message + 32), 1);
            bytes[message + 34] = 0;
            bytes[message + 35] = 2;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(message + 36), 0x123);
            bytes[message + 40] = 0x11;
            bytes[message + 41] = 0x22;

            return bytes;
        }

        private static int CountTopLevelContainers(byte[] bytes)
        {
            int position = 144;
            int containers = 0;

            while (position + 16 <= bytes.Length)
            {
                if (Encoding.ASCII.GetString(bytes, position, 4) != "LOBJ")
                    break;

                uint objectSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 8));
                uint objectType = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 12));

                if (objectSize < 16)
                    break;

                if (objectType == 10)
                    containers++;

                // 与 python-can 写入器一致：对象后的填充字节数 = objectSize % 4
                position += (int)objectSize + (int)(objectSize % 4);
            }

            return containers;
        }

        /// <summary>录制器仍持有写句柄时读取当前文件内容（共享读写）。</summary>
        private static byte[] ReadWhileWriting(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static string CreateTempPath(string extension)
            => Path.Combine(Path.GetTempPath(), $"blf_trace_test_{Guid.NewGuid():N}{extension}");

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
