using System;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// ISO-TP 帧编码器 — 根据 FdFrame 标志生成帧字节。
    /// FdFrame=true: CAN FD 格式（SF escape；SF/FF/CF 均按最小合法 DLC 编码并统一 0xCC 填充）
    /// FdFrame=false: 经典 CAN 格式（8字节帧）
    /// </summary>
    public static class IsoTpFrameEncoder
    {
        /// <summary>获取单帧最大数据长度</summary>
        public static int GetSingleFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;

        /// <summary>获取首帧最大数据长度</summary>
        public static int GetFirstFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdFirstFrameMaxData : UdsTiming.FirstFrameMaxData;

        /// <summary>
        /// 按 PDU 总长获取首帧净荷容量：FF_DL &gt; 4095 时使用 32 位转义首帧，
        /// PCI 占 6 字节（0x10,0x00 + 4 字节 FF_DL），净荷从 byte6 开始。
        /// 经典 CAN 8 字节帧仅剩 2 字节净荷，CAN FD 64 字节帧剩 58 字节。
        /// </summary>
        public static int GetFirstFrameMaxData(bool fdFrame, int totalLen)
        {
            if (totalLen <= UdsTiming.MaxPduSize)
                return GetFirstFrameMaxData(fdFrame);
            return fdFrame ? UdsTiming.CanFdFrameSize - 6 : 2;
        }

        /// <summary>获取连续帧最大数据长度</summary>
        public static int GetConsecutiveFrameMaxData(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdConsecutiveFrameMaxData : UdsTiming.ConsecutiveFrameMaxData;

        /// <summary>获取帧总大小</summary>
        public static int GetFrameSize(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdFrameSize : 8;

        /// <summary>编码单帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeSingleFrame(byte[] data, bool fdFrame)
        {
            if (data.Length <= UdsTiming.SingleFrameMaxData)
            {
                // 短数据（≤7字节）：使用经典 CAN SF 格式
                //   格式: [0x0L, data...]  (PCI=0x0L, L=数据长度)
                if (fdFrame)
                {
                    // CAN FD 模式：填充到至少 8 字节（ISO 15765-2:2016 要求 CAN FD 帧最小 8 字节）
                    //   有效 DLC 最小为 8，不足部分用 UdsTiming.CanFdPaddingByte 填充
                    const int minCanFdFrameSize = 8;
                    var frame = new byte[minCanFdFrameSize];
                    frame[0] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, 1, data.Length);
                    // 填充剩余字节（ISO 15765-2 推荐的填充值）
                    for (int i = data.Length + 1; i < minCanFdFrameSize; i++)
                        frame[i] = UdsTiming.CanFdPaddingByte;
                    return (frame, true);
                }
                else
                {
                    // 经典 CAN 模式：按实际长度返回（CAN 控制器会填充到 8 字节）
                    var frame = new byte[data.Length + 1];
                    frame[0] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, 1, data.Length);
                    return (frame, false);
                }
            }

            // 长数据（8-62字节）：使用 CAN FD SF escape
            //   格式: [0x00, len, data...]
            //   仅当配置支持 CAN FD 时才使用此路径
            if (!fdFrame)
                throw new InvalidOperationException("经典 CAN 不支持超过 7 字节的单帧，数据长度: " + data.Length);

            // 帧长必须落在合法 CAN FD 数据长度上（如 34B 密钥 → 36 字节非法 → 补到 48），
            // 否则控制器会截断/拒发；补齐值见 UdsTiming.CanFdPaddingByte，ECU 依 SF_DL 取数、忽略填充。
            // 在编码层补齐使帧日志 / 显示与实际总线帧长度一致（标准数据流同为 0x30）。
            int frameSize = UdsTiming.GetValidCanFdLength(data.Length + 2);
            var fdFrameData = new byte[frameSize];
            fdFrameData[0] = 0x00;
            fdFrameData[1] = (byte)(data.Length & 0xFF);
            Array.Copy(data, 0, fdFrameData, 2, data.Length);
            for (int i = data.Length + 2; i < frameSize; i++)
                fdFrameData[i] = UdsTiming.CanFdPaddingByte;
            return (fdFrameData, true);
        }

        /// <summary>
        /// 编码首帧。
        /// <para>
        /// CAN FD 首帧与 SF/CF 采用同一口径（P2-1）：按“2 字节 PCI + 首帧净荷”取最小合法 DLC，
        /// 未用字节填 <see cref="UdsTiming.CanFdPaddingByte"/>；不再固定 64 字节 + 0 填充。
        /// 首帧携带满 62 字节净荷时 DLC 仍为 64（与原先一致）。
        /// </para>
        /// </summary>
        public static (byte[] frame, bool isCanFd) EncodeFirstFrame(byte[] data, int totalLen, bool fdFrame)
        {
            // FF_DL > 4095（仅 CAN FD 合法）：使用 32 位转义首帧
            //   [0x10, 0x00, FF_DL(4B 大端), data...]，数据从 byte6 开始。
            // 12 位 FF_DL 无法表达该长度；经典 CAN 仍由状态机按 MaxPduSize 拒绝。
            bool escape = totalLen > UdsTiming.MaxPduSize;
            int ffMaxData = GetFirstFrameMaxData(fdFrame, totalLen);
            int firstDataLen = Math.Min(data.Length, ffMaxData);
            int pciLen = escape ? 6 : 2;
            int needed = pciLen + firstDataLen;
            int frameSize = fdFrame
                ? Math.Max(8, UdsTiming.GetValidCanFdLength(needed))
                : GetFrameSize(fdFrame);

            var frame = new byte[frameSize];
            if (escape)
            {
                frame[0] = (byte)((byte)IsoTpPciType.FirstFrame << 4); // 低 4 位 = 0
                frame[1] = 0x00;
                frame[2] = (byte)(totalLen >> 24);
                frame[3] = (byte)(totalLen >> 16);
                frame[4] = (byte)(totalLen >> 8);
                frame[5] = (byte)totalLen;
                Array.Copy(data, 0, frame, 6, firstDataLen);
            }
            else
            {
                frame[0] = (byte)(((byte)IsoTpPciType.FirstFrame << 4) | ((totalLen >> 8) & 0x0F));
                frame[1] = (byte)(totalLen & 0xFF);
                Array.Copy(data, 0, frame, 2, firstDataLen);
            }
            if (fdFrame)
            {
                for (int i = needed; i < frameSize; i++)
                    frame[i] = UdsTiming.CanFdPaddingByte;
            }
            return (frame, fdFrame);
        }

        /// <summary>编码连续帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeConsecutiveFrame(byte[] data, int offset, int len,
            byte seqNum, bool fdFrame)
        {
            // 末帧按实际剩余数据裁剪到最小合法 CAN FD 长度，避免整帧 64 字节填充导致部分 ECU 丢弃请求；
            // 但 CAN FD 帧最小 8 字节（ISO 15765-2:2016，与单帧补齐口径一致）——若剩余 6 字节时裁成
            // 7 字节 FD 帧，ECU 会丢弃该 CF，多帧请求因此不完整、ECU 始终不响应。
            int needed = len + 1;
            int frameSize = fdFrame ? Math.Max(8, UdsTiming.GetValidCanFdLength(needed)) : GetFrameSize(fdFrame);
            var frame = new byte[frameSize];
            frame[0] = (byte)(((byte)IsoTpPciType.ConsecutiveFrame << 4) | (seqNum & 0x0F));
            Array.Copy(data, offset, frame, 1, len);
            if (fdFrame)
            {
                for (int i = needed; i < frameSize; i++)
                    frame[i] = UdsTiming.CanFdPaddingByte;
            }
            return (frame, fdFrame);
        }

        /// <summary>编码流控帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeFlowControl(FlowStatus fs, byte blockSize, byte stMin, bool fdFrame)
        {
            // FC 帧固定 3 字节有效数据（PCI + BS + STmin），
            // 无论 CAN FD 还是经典 CAN，均以 8 字节经典 CAN 帧发送（ISO 15765-2:2016），
            // 与单帧短数据（≤7 字节）规则一致，不带 FD/BRS 标志。
            // fdFrame 参数保留用于接口兼容，FC 编码不再依赖它。
            var frame = new byte[8];
            frame[0] = (byte)(((byte)IsoTpPciType.FlowControl << 4) | (byte)fs);
            frame[1] = blockSize;
            frame[2] = stMin;
            return (frame, false);
        }
    }
}
