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
        /// <summary>获取单帧最大数据长度（扩展寻址时首字节被 N_TA 占用，能力减少 1 字节）</summary>
        public static int GetSingleFrameMaxData(bool fdFrame, bool extendedAddressing = false)
        {
            if (extendedAddressing)
                return fdFrame ? UdsTiming.CanFdFrameSize - 3 : UdsTiming.SingleFrameMaxData - 1;
            return fdFrame ? UdsTiming.CanFdSingleFrameMaxData : UdsTiming.SingleFrameMaxData;
        }

        /// <summary>获取首帧最大数据长度</summary>
        public static int GetFirstFrameMaxData(bool fdFrame, bool extendedAddressing = false)
        {
            if (extendedAddressing)
                return fdFrame ? UdsTiming.CanFdFirstFrameMaxData - 1 : UdsTiming.FirstFrameMaxData - 1;
            return fdFrame ? UdsTiming.CanFdFirstFrameMaxData : UdsTiming.FirstFrameMaxData;
        }

        /// <summary>
        /// 按 PDU 总长获取首帧净荷容量：FF_DL &gt; 4095 时使用 32 位转义首帧，
        /// PCI 占 6 字节（0x10,0x00 + 4 字节 FF_DL），净荷从 byte6 开始。
        /// 经典 CAN 8 字节帧仅剩 2 字节净荷，CAN FD 64 字节帧剩 58 字节；
        /// 扩展寻址再少 1 字节（N_TA）。
        /// </summary>
        public static int GetFirstFrameMaxData(bool fdFrame, int totalLen, bool extendedAddressing = false)
        {
            if (totalLen <= UdsTiming.MaxPduSize)
                return GetFirstFrameMaxData(fdFrame, extendedAddressing);
            int capacity = fdFrame ? UdsTiming.CanFdFrameSize - 6 : 2;
            return extendedAddressing ? capacity - 1 : capacity;
        }

        /// <summary>获取连续帧最大数据长度（扩展寻址时减少 1 字节）</summary>
        public static int GetConsecutiveFrameMaxData(bool fdFrame, bool extendedAddressing = false)
        {
            if (extendedAddressing)
                return fdFrame ? UdsTiming.CanFdConsecutiveFrameMaxData - 1 : UdsTiming.ConsecutiveFrameMaxData - 1;
            return fdFrame ? UdsTiming.CanFdConsecutiveFrameMaxData : UdsTiming.ConsecutiveFrameMaxData;
        }

        /// <summary>获取帧总大小</summary>
        public static int GetFrameSize(bool fdFrame) =>
            fdFrame ? UdsTiming.CanFdFrameSize : 8;

        /// <summary>
        /// 编码单帧。
        /// <paramref name="addressExtension"/> 非空时启用扩展寻址：首字节写入 N_TA，
        /// PCI 与净荷整体后移 1 字节（SF 容量相应减 1）。
        /// </summary>
        public static (byte[] frame, bool isCanFd) EncodeSingleFrame(byte[] data, bool fdFrame,
            byte? addressExtension = null)
        {
            int offset = addressExtension.HasValue ? 1 : 0;
            if (fdFrame)
            {
                int maxFdSf = GetSingleFrameMaxData(fdFrame: true, extendedAddressing: offset > 0);
                if (data.Length > maxFdSf)
                    throw new InvalidOperationException(
                        $"CAN FD 单帧数据 {data.Length} 超过上限 {maxFdSf}（扩展寻址={offset > 0}）");
            }

            if (data.Length <= UdsTiming.SingleFrameMaxData)
            {
                // 短数据（≤7字节）：使用经典 CAN SF 格式
                //   格式: [0x0L, data...]  (PCI=0x0L, L=数据长度)
                int needed = offset + 1 + data.Length;
                if (fdFrame)
                {
                    // CAN FD 模式：填充到至少 8 字节（ISO 15765-2:2016 要求 CAN FD 帧最小 8 字节）
                    //   扩展寻址下 7 字节净荷需要 9 字节，按合法 DLC（12）补齐
                    const int minCanFdFrameSize = 8;
                    int frameSize = Math.Max(minCanFdFrameSize, UdsTiming.GetValidCanFdLength(needed));
                    var frame = new byte[frameSize];
                    if (addressExtension.HasValue)
                        frame[0] = addressExtension.Value;
                    frame[offset] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, offset + 1, data.Length);
                    for (int i = needed; i < frameSize; i++)
                        frame[i] = UdsTiming.CanFdPaddingByte;
                    return (frame, true);
                }
                else
                {
                    // 经典 CAN 模式：按实际长度返回（CAN 控制器会填充到 8 字节）
                    var frame = new byte[needed];
                    if (addressExtension.HasValue)
                        frame[0] = addressExtension.Value;
                    frame[offset] = (byte)(data.Length & 0x0F);
                    Array.Copy(data, 0, frame, offset + 1, data.Length);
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
            int escapeNeeded = offset + 2 + data.Length;
            int escapeSize = Math.Max(8, UdsTiming.GetValidCanFdLength(escapeNeeded));
            var fdFrameData = new byte[escapeSize];
            if (addressExtension.HasValue)
                fdFrameData[0] = addressExtension.Value;
            fdFrameData[offset] = 0x00;
            fdFrameData[offset + 1] = (byte)(data.Length & 0xFF);
            Array.Copy(data, 0, fdFrameData, offset + 2, data.Length);
            for (int i = escapeNeeded; i < escapeSize; i++)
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
        public static (byte[] frame, bool isCanFd) EncodeFirstFrame(byte[] data, int totalLen, bool fdFrame,
            byte? addressExtension = null)
        {
            int offset = addressExtension.HasValue ? 1 : 0;

            // FF_DL > 4095（仅 CAN FD 合法）：使用 32 位转义首帧
            //   [0x10, 0x00, FF_DL(4B 大端), data...]，数据从 byte6 开始。
            // 12 位 FF_DL 无法表达该长度；经典 CAN 仍由状态机按 MaxPduSize 拒绝。
            bool escape = totalLen > UdsTiming.MaxPduSize;
            int ffMaxData = GetFirstFrameMaxData(fdFrame, totalLen, offset > 0);
            int firstDataLen = Math.Min(data.Length, ffMaxData);
            int pciLen = escape ? 6 : 2;
            int needed = offset + pciLen + firstDataLen;
            int frameSize = fdFrame
                ? Math.Max(8, UdsTiming.GetValidCanFdLength(needed))
                : GetFrameSize(fdFrame);

            var frame = new byte[frameSize];
            if (addressExtension.HasValue)
                frame[0] = addressExtension.Value;
            if (escape)
            {
                frame[offset] = (byte)((byte)IsoTpPciType.FirstFrame << 4); // 低 4 位 = 0
                frame[offset + 1] = 0x00;
                frame[offset + 2] = (byte)(totalLen >> 24);
                frame[offset + 3] = (byte)(totalLen >> 16);
                frame[offset + 4] = (byte)(totalLen >> 8);
                frame[offset + 5] = (byte)totalLen;
                Array.Copy(data, 0, frame, offset + 6, firstDataLen);
            }
            else
            {
                frame[offset] = (byte)(((byte)IsoTpPciType.FirstFrame << 4) | ((totalLen >> 8) & 0x0F));
                frame[offset + 1] = (byte)(totalLen & 0xFF);
                Array.Copy(data, 0, frame, offset + 2, firstDataLen);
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
            byte seqNum, bool fdFrame, byte? addressExtension = null)
        {
            int ntaOffset = addressExtension.HasValue ? 1 : 0;

            // 末帧按实际剩余数据裁剪到最小合法 CAN FD 长度，避免整帧 64 字节填充导致部分 ECU 丢弃请求；
            // 但 CAN FD 帧最小 8 字节（ISO 15765-2:2016，与单帧补齐口径一致）——若剩余 6 字节时裁成
            // 7 字节 FD 帧，ECU 会丢弃该 CF，多帧请求因此不完整、ECU 始终不响应。
            int needed = ntaOffset + len + 1;
            int frameSize = fdFrame ? Math.Max(8, UdsTiming.GetValidCanFdLength(needed)) : GetFrameSize(fdFrame);
            var frame = new byte[frameSize];
            if (addressExtension.HasValue)
                frame[0] = addressExtension.Value;
            frame[ntaOffset] = (byte)(((byte)IsoTpPciType.ConsecutiveFrame << 4) | (seqNum & 0x0F));
            Array.Copy(data, offset, frame, ntaOffset + 1, len);
            if (fdFrame)
            {
                for (int i = needed; i < frameSize; i++)
                    frame[i] = UdsTiming.CanFdPaddingByte;
            }
            return (frame, fdFrame);
        }

        /// <summary>编码流控帧</summary>
        public static (byte[] frame, bool isCanFd) EncodeFlowControl(FlowStatus fs, byte blockSize, byte stMin,
            bool fdFrame, byte? addressExtension = null)
        {
            // FC 帧固定 3 字节有效数据（PCI + BS + STmin），
            // 无论 CAN FD 还是经典 CAN，均以 8 字节经典 CAN 帧发送（ISO 15765-2:2016），
            // 与单帧短数据（≤7 字节）规则一致，不带 FD/BRS 标志。
            // fdFrame 参数保留用于接口兼容，FC 编码不再依赖它。
            // 扩展寻址时首字节为 N_TA，PCI 后移 1 字节。
            int offset = addressExtension.HasValue ? 1 : 0;
            var frame = new byte[8];
            if (addressExtension.HasValue)
                frame[0] = addressExtension.Value;
            frame[offset] = (byte)(((byte)IsoTpPciType.FlowControl << 4) | (byte)fs);
            frame[offset + 1] = blockSize;
            frame[offset + 2] = stMin;
            return (frame, false);
        }
    }
}
