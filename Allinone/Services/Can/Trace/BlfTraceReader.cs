using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Vector Binary Logging Format（.blf）读取器。
    /// <para>
    /// 支持 <c>LOG_CONTAINER</c>（无压缩 / zlib）以及 <c>CAN_MESSAGE</c>、<c>CAN_MESSAGE2</c>、
    /// <c>CAN_FD_MESSAGE</c>、<c>CAN_FD_MESSAGE_64</c> 对象；其余对象类型静默跳过。
    /// 通道号从 Vector 的 1 基转换为内部 0 基。
    /// </para>
    /// </summary>
    public static class BlfTraceReader
    {
        private const int FileHeaderSize = 144;
        private const int FileHeaderStructSize = 72;
        private const int ObjectHeaderSize = 16;
        private const int ObjectHeaderV1Size = 16;

        private const uint LogContainerType = 10;
        private const uint CanMessageType = 1;
        private const uint CanMessage2Type = 86;
        private const uint CanFdMessageType = 100;
        private const uint CanFdMessage64Type = 101;

        private const uint CanIdExtendedFlag = 0x80000000;
        private const byte MessageFlagTx = 0x01;
        private const byte MessageFlagRemote = 0x80;
        private const byte FdFlagEdl = 0x01;
        private const byte FdFlagBrs = 0x02;

        /// <summary>读取整个 BLF 文件。</summary>
        /// <exception cref="InvalidDataException">文件不是有效 BLF 或结构损坏</exception>
        /// <exception cref="IOException">文件读取失败</exception>
        public static IReadOnlyList<CanTraceFrame> ReadAll(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Trace 文件路径不能为空", nameof(filePath));

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var header = new byte[FileHeaderStructSize];
            if (!TryReadExactly(stream, header, header.Length))
                throw new InvalidDataException("BLF 文件头不完整");

            if (Encoding.ASCII.GetString(header, 0, 4) != "LOGG")
                throw new InvalidDataException("不是有效的 BLF 文件（缺少 LOGG 标识）");

            int headerSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
            long baseUnixUs = ReadSystemTime(header.AsSpan(40, 16));

            if (headerSize > FileHeaderStructSize)
                stream.Seek(headerSize, SeekOrigin.Begin);

            var frames = new List<CanTraceFrame>();
            var objectHeader = new byte[ObjectHeaderSize];

            while (TryReadObjectHeader(stream, objectHeader))
            {
                uint objectSize = BinaryPrimitives.ReadUInt32LittleEndian(objectHeader.AsSpan(8));
                uint objectType = BinaryPrimitives.ReadUInt32LittleEndian(objectHeader.AsSpan(12));

                if (objectSize < ObjectHeaderSize)
                    throw new InvalidDataException($"BLF 对象长度非法：{objectSize}");

                var payload = new byte[objectSize - ObjectHeaderSize];
                if (!TryReadExactly(stream, payload, payload.Length))
                    throw new InvalidDataException("BLF 对象数据不完整");

                // 不按 objectSize 做固定对齐：真实 Vector/TSMaster 文件的对象间填充长度不固定，
                // 由 TryReadObjectHeader 在后续 64 字节内搜索下一个 LOBJ 处理。
                if (objectType == LogContainerType)
                    ParseContainer(payload, baseUnixUs, frames);
            }

            return frames;
        }

        /// <summary>
        /// 读取下一个对象头；允许对象之间存在少量填充或文件尾部扩展数据。
        /// 在最多 64 字节范围内向前搜索 <c>LOBJ</c>，找不到则视为文件结束。
        /// </summary>
        private static bool TryReadObjectHeader(Stream stream, byte[] header)
        {
            var buffer = new byte[ObjectHeaderSize + 64];
            int read = 0;

            while (read < buffer.Length)
            {
                int count = stream.Read(buffer, read, buffer.Length - read);
                if (count <= 0)
                    return false;

                read += count;
                int index = buffer.AsSpan(0, read).IndexOf("LOBJ"u8);
                if (index < 0)
                    continue;

                if (read - index < ObjectHeaderSize)
                    continue;

                int consumed = index + ObjectHeaderSize;
                if (read > consumed)
                {
                    if (!stream.CanSeek)
                        return false;

                    stream.Seek(-(read - consumed), SeekOrigin.Current);
                }

                buffer.AsSpan(index, ObjectHeaderSize).CopyTo(header);
                return true;
            }

            return false;
        }

        private static void ParseContainer(byte[] payload, long baseUnixUs, List<CanTraceFrame> frames)
        {
            const int containerHeaderSize = 16;
            if (payload.Length < containerHeaderSize)
                return;

            // 容器对象只有 16 字节基头，payload 起始即容器头（与 python-can 读取逻辑一致）
            ushort method = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(0));
            byte[] body = payload.AsSpan(containerHeaderSize).ToArray();

            byte[] raw;
            if (method == 0)
            {
                raw = body;
            }
            else if (method == 2)
            {
                try
                {
                    using var input = new MemoryStream(body);
                    using var decompressor = new ZLibStream(input, CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    decompressor.CopyTo(output);
                    raw = output.ToArray();
                }
                catch (InvalidDataException)
                {
                    // 单个容器损坏不影响其余容器（录制中途断电等场景）
                    return;
                }
            }
            else
            {
                return;
            }

            ParseObjects(raw, baseUnixUs, frames);
        }

        private static void ParseObjects(byte[] raw, long baseUnixUs, List<CanTraceFrame> frames)
        {
            int position = 0;
            ReadOnlySpan<byte> signature = "LOBJ"u8;

            while (position + ObjectHeaderSize <= raw.Length)
            {
                int found = raw.AsSpan(position).IndexOf(signature);
                if (found < 0)
                    return;

                position += found;
                if (position + ObjectHeaderSize > raw.Length)
                    return;

                uint objectSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(position + 8));
                uint objectType = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(position + 12));
                ushort headerVersion = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(position + 6));

                if (objectSize < ObjectHeaderSize || position + objectSize > raw.Length)
                    return;

                int dataStart = position + ObjectHeaderSize;
                long ticks = 0;
                uint timeFlags = 0;

                if (headerVersion == 1)
                {
                    if (dataStart + ObjectHeaderV1Size > position + objectSize)
                        return;

                    timeFlags = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart));
                    ticks = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(dataStart + 8));
                    dataStart += ObjectHeaderV1Size;
                }
                else if (headerVersion == 2)
                {
                    const int v2Size = 24;
                    if (dataStart + v2Size > position + objectSize)
                        return;

                    timeFlags = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart));
                    ticks = (long)BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(dataStart + 8));
                    dataStart += v2Size;
                }
                else
                {
                    position += (int)objectSize;
                    continue;
                }

                long unixTimeUs = baseUnixUs + (timeFlags == 2 ? ticks / 100 : ticks * 10);
                int objectEnd = position + (int)objectSize;

                TryParseMessage(raw, dataStart, objectEnd, objectType, unixTimeUs, frames);
                position = objectEnd;
            }
        }

        private static void TryParseMessage(
            byte[] raw,
            int dataStart,
            int objectEnd,
            uint objectType,
            long unixTimeUs,
            List<CanTraceFrame> frames)
        {
            int available = objectEnd - dataStart;

            if (objectType == CanMessageType || objectType == CanMessage2Type)
            {
                if (available < 16)
                    return;

                int channel = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(dataStart));
                byte flags = raw[dataStart + 2];
                int dlc = raw[dataStart + 3];
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart + 4));
                bool isRemote = (flags & MessageFlagRemote) != 0;
                // 远程帧不携带数据段：BLF 数据区内容不可信，读取时置空，仅保留请求 DLC
                int length = isRemote ? 0 : Math.Clamp(dlc, 0, CanDlc.MaxClassicLength);

                var data = new byte[length];
                if (length > 0)
                    raw.AsSpan(dataStart + 8, length).CopyTo(data);

                frames.Add(new CanTraceFrame(
                    unixTimeUs,
                    Math.Max(0, channel - 1),
                    id & 0x1FFFFFFF,
                    (id & CanIdExtendedFlag) != 0,
                    false,
                    false,
                    isRemote,
                    (flags & MessageFlagTx) != 0 ? CanDirectionType.Tx : CanDirectionType.Rx,
                    data,
                    Dlc: dlc <= CanDlc.MaxClassicLength ? dlc : -1));
                return;
            }

            if (objectType == CanFdMessageType)
            {
                // Vector sCanFdMessage：20 字节头（含 5 字节填充）+ 64 字节数据区
                const int fdHeaderSize = 20;
                if (available < fdHeaderSize)
                    return;

                int channel = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(dataStart));
                byte flags = raw[dataStart + 2];
                int dlc = raw[dataStart + 3];
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart + 4));
                byte fdFlags = raw[dataStart + 13];
                int validBytes = Math.Clamp((int)raw[dataStart + 14], 0, CanDlc.MaxFdLength);
                validBytes = Math.Min(validBytes, Math.Max(0, available - fdHeaderSize));

                var data = new byte[validBytes];
                raw.AsSpan(dataStart + fdHeaderSize, validBytes).CopyTo(data);

                frames.Add(new CanTraceFrame(
                    unixTimeUs,
                    Math.Max(0, channel - 1),
                    id & 0x1FFFFFFF,
                    (id & CanIdExtendedFlag) != 0,
                    (fdFlags & FdFlagEdl) != 0,
                    (fdFlags & FdFlagBrs) != 0,
                    // RTR 仅适用于经典 CAN，FD 帧上的远程位忽略，避免生成非法组合
                    false,
                    (flags & MessageFlagTx) != 0 ? CanDirectionType.Tx : CanDirectionType.Rx,
                    data,
                    Dlc: dlc <= CanDlc.MaxDlc && CanDlc.DlcToLength(dlc) == validBytes ? dlc : -1));
                return;
            }

            if (objectType == CanFdMessage64Type)
            {
                const int headerSize = 40;
                if (available < headerSize)
                    return;

                int channel = raw[dataStart];
                int validBytes = Math.Clamp((int)raw[dataStart + 2], 0, CanDlc.MaxFdLength);
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart + 4));
                uint fdFlags = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(dataStart + 12));
                byte direction = raw[dataStart + 34];

                var data = new byte[validBytes];
                int copyable = Math.Min(validBytes, Math.Max(0, objectEnd - (dataStart + headerSize)));
                if (copyable > 0)
                    raw.AsSpan(dataStart + headerSize, copyable).CopyTo(data);

                frames.Add(new CanTraceFrame(
                    unixTimeUs,
                    Math.Max(0, channel - 1),
                    id & 0x1FFFFFFF,
                    (id & CanIdExtendedFlag) != 0,
                    (fdFlags & 0x1000) != 0,
                    (fdFlags & 0x2000) != 0,
                    // RTR 仅适用于经典 CAN，FD 帧上的远程位忽略
                    false,
                    direction != 0 ? CanDirectionType.Tx : CanDirectionType.Rx,
                    data));
            }
        }

        private static long ReadSystemTime(ReadOnlySpan<byte> span)
        {
            int year = BinaryPrimitives.ReadUInt16LittleEndian(span);
            if (year < 1970)
                return 0;

            int month = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(2));
            int day = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(6));
            int hour = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(8));
            int minute = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(10));
            int second = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(12));
            int millisecond = BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(14));

            try
            {
                var utc = new DateTime(year, month, day, hour, minute, second, millisecond, DateTimeKind.Utc);
                return (utc.Ticks - DateTime.UnixEpoch.Ticks) / 10;
            }
            catch (ArgumentOutOfRangeException)
            {
                return 0;
            }
        }

        private static bool TryReadExactly(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = stream.Read(buffer, offset, count - offset);
                if (read <= 0)
                    return false;

                offset += read;
            }

            return true;
        }
    }
}
