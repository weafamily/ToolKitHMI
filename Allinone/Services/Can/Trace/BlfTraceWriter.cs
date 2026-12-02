using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Trace
{
    /// <summary>
    /// Vector Binary Logging Format（.blf）写入器。
    /// <para>
    /// 结构与 python-can / Vector CANoe 兼容：144 字节文件头 + 若干 <c>LOG_CONTAINER</c> 对象，
    /// 容器内为 zlib 压缩的 <c>CAN_MESSAGE</c>（经典帧）或 <c>CAN_FD_MESSAGE</c>（FD 帧）对象。
    /// 对象时间戳以 10 微秒为单位、相对文件头 <c>SYSTEMTIME</c> 起始时刻；通道号按 Vector 习惯 1 基。
    /// </para>
    /// </summary>
    public sealed class BlfTraceWriter : IDisposable
    {
        private const int FileHeaderSize = 144;
        private const int ObjectHeaderSize = 32;
        private const int ContainerHeaderSize = 16;
        private const int MaxContainerSize = 128 * 1024;

        private const uint LogContainerType = 10;
        private const uint CanMessageType = 1;
        private const uint CanFdMessageType = 100;

        private const ushort CompressionNone = 0;
        private const ushort CompressionZlib = 2;

        private const uint CanIdExtendedFlag = 0x80000000;
        private const byte MessageFlagTx = 0x01;
        private const byte MessageFlagRemote = 0x80;
        private const byte FdFlagEdl = 0x01;
        private const byte FdFlagBrs = 0x02;

        private readonly FileStream _stream;
        private readonly MemoryStream _buffer = new();
        private readonly long _startUnixUs;

        private long _bytesWritten = FileHeaderSize;
        private long _uncompressedSize;
        private long _lastUnixUs;
        /// <summary>已落盘容器内的对象数（文件头统计，随容器落盘回写）。</summary>
        private uint _objectCount;
        /// <summary>仍在内存缓冲区、尚未落盘的对象数。</summary>
        private uint _pendingObjectCount;
        private bool _disposed;

        /// <summary>
        /// 创建写入器并预留文件头。
        /// </summary>
        /// <param name="filePath">目标文件路径</param>
        /// <param name="startUnixUs">录制开始时刻（Unix 微秒），作为对象时间戳基准</param>
        public BlfTraceWriter(string filePath, long startUnixUs)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("录制文件路径不能为空", nameof(filePath));

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            _startUnixUs = startUnixUs > 0 ? startUnixUs : CanTime.NowUnixMicroseconds();
            _lastUnixUs = _startUnixUs;
            _stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
            _stream.Write(new byte[FileHeaderSize]);
        }

        private static readonly byte[] PaddingBytes = new byte[3];

        /// <summary>写入一帧。</summary>
        public void Write(CanTraceFrame frame)
        {
            if (frame == null)
                return;

            byte[] obj = BuildMessageObject(frame, _startUnixUs);
            _buffer.Write(obj, 0, obj.Length);

            // 对象间填充长度与 python-can 一致：等于 objectSize % 4（填充不含在 objectSize 内）
            int padding = obj.Length % 4;
            if (padding > 0)
                _buffer.Write(PaddingBytes, 0, padding);

            _pendingObjectCount++;
            if (frame.UnixTimeUs > _lastUnixUs)
                _lastUnixUs = frame.UnixTimeUs;

            if (_buffer.Length >= MaxContainerSize)
                FlushContainer();
        }

        /// <summary>
        /// 把当前缓冲区落盘为一个容器并刷新到操作系统缓冲。
        /// <b>不保证掉电持久</b>：录制过程中的周期性刷新刻意不做 FlushToDisk，
        /// 否则每 256 帧一次磁盘同步会拖慢录制写循环并放大丢帧；
        /// 录制正常结束时由 <see cref="Dispose"/> 执行 FlushToDisk。
        /// </summary>
        public void Flush()
        {
            FlushContainer();
            _stream.Flush();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                FlushContainer();
                WriteFileHeader();
                // 成品文件持久化：正常停止录制时保证内容真正落到磁盘（掉电/系统崩溃后仍可读）。
                _stream.Flush(flushToDisk: true);
            }
            finally
            {
                _stream.Dispose();
                _buffer.Dispose();
            }
        }

        private void FlushContainer()
        {
            if (_buffer.Length == 0)
                return;

            byte[] raw = _buffer.ToArray();
            _buffer.SetLength(0);
            _uncompressedSize += raw.Length;

            byte[] compressed = Compress(raw);
            ushort method;
            byte[] body;

            if (compressed.Length < raw.Length)
            {
                method = CompressionZlib;
                body = compressed;
            }
            else
            {
                method = CompressionNone;
                body = raw;
            }

            // 容器对象与 python-can/Vector 一致：仅 16 字节对象基头，随后直接是容器头（无 V1 扩展头）
            int objectSize = 16 + ContainerHeaderSize + body.Length;
            var obj = new byte[objectSize];

            WriteObjectHeader(obj, LogContainerType, (uint)objectSize, headerSize: 16, headerVersion: 0);
            BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(16), method);
            BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(24), (uint)raw.Length);
            body.CopyTo(obj, 32);

            _stream.Write(obj, 0, obj.Length);
            int padding = objectSize % 4;
            if (padding > 0)
                _stream.Write(PaddingBytes, 0, padding);

            _bytesWritten += objectSize + padding;
            _objectCount += _pendingObjectCount;
            _pendingObjectCount = 0;

            // 每落盘一个容器就回写文件头：保证文件头统计与已写入内容一致。
            // 注意这是操作系统缓冲级一致——进程崩溃（OS 未重启）后文件仍完整可读；
            // 断电一致性由 Dispose 的 FlushToDisk 保证，运行期不做同步刷盘。
            WriteFileHeader();
        }

        private void WriteFileHeader()
        {
            var header = new byte[FileHeaderSize];
            Encoding.ASCII.GetBytes("LOGG", 0, 4, header, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)FileHeaderSize);
            header[8] = 5; // 应用标识（与 python-can 写入器一致）
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), (ulong)_bytesWritten);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), (ulong)_uncompressedSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), _objectCount);
            WriteSystemTime(header.AsSpan(40, 16), _startUnixUs);
            WriteSystemTime(header.AsSpan(56, 16), _lastUnixUs);

            _stream.Seek(0, SeekOrigin.Begin);
            _stream.Write(header, 0, header.Length);
            _stream.Seek(0, SeekOrigin.End);
        }

        private static byte[] BuildMessageObject(CanTraceFrame frame, long startUnixUs)
        {
            byte[] payload = frame.IsCanFd ? BuildFdPayload(frame) : BuildClassicPayload(frame);
            uint objectType = frame.IsCanFd ? CanFdMessageType : CanMessageType;

            long ticks = Math.Max(0, frame.UnixTimeUs - startUnixUs) / 10;
            int objectSize = ObjectHeaderSize + payload.Length;
            var obj = new byte[objectSize];

            WriteObjectHeader(obj, objectType, (uint)objectSize);
            // V1 头：flags=1 表示时间戳单位 10µs
            BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(16), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(obj.AsSpan(24), (ulong)ticks);

            payload.CopyTo(obj, ObjectHeaderSize);
            return obj;
        }

        private static byte[] BuildClassicPayload(CanTraceFrame frame)
        {
            var payload = new byte[16];
            int length = Math.Min(frame.Data.Length, CanDlc.MaxClassicLength);

            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0), (ushort)(frame.Channel + 1));

            byte flags = 0;
            if (frame.Direction == CanDirectionType.Tx)
                flags |= MessageFlagTx;
            if (frame.IsRemoteFrame)
                flags |= MessageFlagRemote;
            payload[2] = flags;
            payload[3] = (byte)(frame.Dlc >= 0 ? frame.Dlc : length);

            uint id = frame.Id;
            if (frame.IsExtended)
                id |= CanIdExtendedFlag;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), id);

            frame.Data.Span.Slice(0, length).CopyTo(payload.AsSpan(8, 8));
            return payload;
        }

        private static byte[] BuildFdPayload(CanTraceFrame frame)
        {
            // Vector sCanFdMessage（python-can CAN_FD_MSG_STRUCT："<HBBLLBBB5x64s"）：
            // 20 字节头（15 字节字段 + 5 字节填充）+ 64 字节数据区，共 84 字节
            var payload = new byte[84];
            int length = Math.Min(frame.Data.Length, CanDlc.MaxFdLength);

            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0), (ushort)(frame.Channel + 1));

            byte flags = frame.Direction == CanDirectionType.Tx ? MessageFlagTx : (byte)0;
            payload[2] = flags;
            payload[3] = (byte)(frame.Dlc >= 0 ? frame.Dlc : CanDlc.LengthToDlc(length, isCanFd: true));

            uint id = frame.Id;
            if (frame.IsExtended)
                id |= CanIdExtendedFlag;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), id);

            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), (uint)(length * 8));
            payload[12] = 0; // bitCount（读取方忽略）
            payload[13] = (byte)(FdFlagEdl | (frame.BitRateSwitch ? FdFlagBrs : 0));
            payload[14] = (byte)length;
            payload[15] = 0; // reserved 起始；15-19 为 5 字节填充

            frame.Data.Span.Slice(0, length).CopyTo(payload.AsSpan(20, 64));
            return payload;
        }

        private static byte[] Compress(byte[] data)
        {
            using var output = new MemoryStream();
            using (var compressor = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
            {
                compressor.Write(data, 0, data.Length);
            }

            return output.ToArray();
        }

        private static void WriteObjectHeader(
            byte[] buffer,
            uint objectType,
            uint objectSize,
            int headerSize = ObjectHeaderSize,
            ushort headerVersion = 1)
        {
            Encoding.ASCII.GetBytes("LOBJ", 0, 4, buffer, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)headerSize);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), headerVersion);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), objectSize);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), objectType);
        }

        private static void WriteSystemTime(Span<byte> destination, long unixUs)
        {
            DateTime utc;
            try
            {
                utc = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(0, unixUs) / 1000).UtcDateTime;
            }
            catch (ArgumentOutOfRangeException)
            {
                utc = DateTime.UnixEpoch;
            }

            BinaryPrimitives.WriteUInt16LittleEndian(destination, (ushort)utc.Year);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2), (ushort)utc.Month);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4), (ushort)utc.DayOfWeek);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6), (ushort)utc.Day);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(8), (ushort)utc.Hour);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(10), (ushort)utc.Minute);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(12), (ushort)utc.Second);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(14), (ushort)utc.Millisecond);
        }
    }
}
