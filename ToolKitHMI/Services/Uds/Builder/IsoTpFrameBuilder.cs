using System;
using System.Collections.Generic;

namespace ToolKitHMI.Services.Uds.Builder
{
    /// <summary>
    /// <b>建造者模式 (Builder Pattern)</b> — ISO-TP 帧构造器。
    /// 
    /// 将复杂的 CAN 多帧传输构建过程分离为独立步骤:
    ///   1. <see cref="SetData"/>          — 设置完整负载数据
    ///   2. <see cref="SetTargetAddress"/> — 设置目标地址
    ///   3. <see cref="BuildSingleFrame"/> — 构建单帧 (CAN-FD: 最大 64 字节)
    ///   4. <see cref="BuildMultiFrames"/> — 构建多帧 (FF + CF 序列)
    ///
    /// 参考 ISO 15765-2 协议:
    ///   - SF (Single Frame):      字节 0 高 4 位 = 0, 低 4 位 = 数据长度
    ///   - FF (First Frame):       字节 0 高 4 位 = 1, 低 4 位+字节 1 = 12位数据长度
    ///   - CF (Consecutive Frame): 字节 0 高 4 位 = 2, 低 4 位 = 序列号 (0-15)
    ///   - FC (Flow Control):      字节 0 高 4 位 = 3, 低 4 位 = FS, 字节 1 = BS, 字节 2 = STmin
    /// </summary>
    public class IsoTpFrameBuilder
    {
        private byte[]? _data;
        private uint _txId;
        private uint _rxId;
        private byte _blockSize = 8; // 默认 BS (流控块大小)
        private byte _stMin = 10;    // 默认 STmin (最小帧间隔 ms)
        private int _maxFrameSize = 8; // 经典 CAN 每帧 8 字节

        /// <summary>设置待传输的完整负载数据</summary>
        public IsoTpFrameBuilder SetData(byte[] data)
        {
            _data = data ?? throw new ArgumentNullException(nameof(data));
            return this;
        }

        /// <summary>设置目标地址（用于日志）</summary>
        public IsoTpFrameBuilder SetTargetAddress(uint txId, uint rxId)
        {
            _txId = txId;
            _rxId = rxId;
            return this;
        }

        /// <summary>设置流控参数</summary>
        public IsoTpFrameBuilder SetFlowControl(byte blockSize, byte stMin)
        {
            _blockSize = blockSize;
            _stMin = stMin;
            return this;
        }

        /// <summary>设置最大帧大小 (CAN-FD: 64; 经典 CAN: 8)</summary>
        public IsoTpFrameBuilder SetMaxFrameSize(int size)
        {
            _maxFrameSize = size;
            return this;
        }

        /// <summary>构建单帧（数据 ≤ 7 字节）</summary>
        public List<CanFrame> BuildSingleFrame()
        {
            if (_data == null) throw new InvalidOperationException("未设置数据负载");
            if (_data.Length > _maxFrameSize - 1)
                throw new InvalidOperationException($"数据长度 {_data.Length} 超过单帧最大 {_maxFrameSize - 1} 字节");

            var frame = new CanFrame
            {
                CanId = _txId,
                Data = new byte[8]
            };
            frame.Data[0] = (byte)(_data.Length & 0x0F); // SF: 高4位=0, 低4位=长度
            Array.Copy(_data, 0, frame.Data, 1, _data.Length);

            return new List<CanFrame> { frame };
        }

        /// <summary>构建多帧序列（首帧 + 连续帧 + 流控帧模板）</summary>
        public List<CanFrame> BuildMultiFrames()
        {
            if (_data == null) throw new InvalidOperationException("未设置数据负载");

            // 修复 P2：检查 PDU 上限 4095 字节
            if (_data.Length > 4095)
                throw new InvalidOperationException($"PDU 长度 {_data.Length} 超过 ISO-TP 上限 4095 字节");

            var frames = new List<CanFrame>();
            int totalLen = _data.Length;
            int payloadPerFrame = _maxFrameSize - 1; // 每帧去掉 PCI 字节后的有效负载

            // 首帧 (FF): PCI 2字节 + 数据
            int ffPayload = _maxFrameSize - 2;
            var firstFrame = new CanFrame { CanId = _txId, Data = new byte[_maxFrameSize] };
            firstFrame.Data[0] = (byte)(0x10 | ((totalLen >> 8) & 0x0F)); // FF PCI: 1xxx + len高4位
            firstFrame.Data[1] = (byte)(totalLen & 0xFF);                   // 长度低8位
            int ffDataLen = Math.Min(ffPayload, totalLen);
            Array.Copy(_data, 0, firstFrame.Data, 2, ffDataLen);
            frames.Add(firstFrame);

            // 连续帧 (CF): PCI 1字节 + 数据
            int remaining = totalLen - ffDataLen;
            int seqNum = 1; // 序列号从 1 开始
            int offset = ffDataLen;

            while (remaining > 0)
            {
                var cf = new CanFrame { CanId = _txId, Data = new byte[_maxFrameSize] };
                cf.Data[0] = (byte)(0x20 | (seqNum & 0x0F)); // CF PCI: 2xxx + 序列号
                int cfDataLen = Math.Min(payloadPerFrame, remaining);
                Array.Copy(_data, offset, cf.Data, 1, cfDataLen);
                frames.Add(cf);

                offset += cfDataLen;
                remaining -= cfDataLen;
                seqNum = (seqNum + 1) % 16;
            }

            return frames;
        }

        /// <summary>构建流控帧 (FC) — 发送端发送 FF 后，接收端回复此帧</summary>
        public static CanFrame BuildFlowControlFrame(uint rxId, byte flowStatus, byte blockSize, byte stMin)
        {
            return new CanFrame
            {
                CanId = rxId,
                Data = new byte[] { (byte)(0x30 | flowStatus), blockSize, stMin, 0x00, 0x00, 0x00, 0x00, 0x00 }
            };
        }

        /// <summary>构建 FC=ClearToSend 帧</summary>
        public CanFrame BuildClearToSendFrame()
            => BuildFlowControlFrame(_rxId, 0, _blockSize, _stMin);

        /// <summary>构建 FC=Wait 帧</summary>
        public CanFrame BuildWaitFrame()
            => BuildFlowControlFrame(_rxId, 1, _blockSize, _stMin);
    }

    /// <summary>CAN 帧数据结构</summary>
    public class CanFrame
    {
        public uint CanId { get; set; }
        public byte[] Data { get; set; } = new byte[8];
        public bool IsExtended { get; set; }
        public bool IsRemote { get; set; }

        public IsoTpPciType GetPciType()
        {
            if (Data.Length == 0) return IsoTpPciType.SingleFrame;
            byte pci = (byte)(Data[0] >> 4);
            return pci switch
            {
                0 => IsoTpPciType.SingleFrame,
                1 => IsoTpPciType.FirstFrame,
                2 => IsoTpPciType.ConsecutiveFrame,
                3 => IsoTpPciType.FlowControl,
                _ => IsoTpPciType.SingleFrame
            };
        }

        public override string ToString() => $"CAN ID=0x{CanId:X} [{string.Join(" ", Data)}]";
    }

    /// <summary>ISO-TP PCI 类型</summary>
    public enum IsoTpPciType
    {
        SingleFrame = 0,
        FirstFrame = 1,
        ConsecutiveFrame = 2,
        FlowControl = 3
    }
}
