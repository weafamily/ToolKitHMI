using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 驱动层周期发送的任务标识。
    /// <para>
    /// 同一通道允许并存多条周期报文，因此不能用通道号作为唯一标识；
    /// 以“通道 + CAN ID + 帧格式”区分，重复启动同一标识即替换该条任务。
    /// </para>
    /// </summary>
    /// <param name="Channel">通道号（0 基）</param>
    /// <param name="Id">CAN ID（不含扩展标志位）</param>
    /// <param name="IsExtended">是否为 29 位扩展帧</param>
    /// <param name="IsCanFd">是否为 CAN FD 帧</param>
    public readonly record struct CyclicTxKey(int Channel, uint Id, bool IsExtended, bool IsCanFd)
    {
        /// <summary>从报文构造标识（通道取自报文自身）。</summary>
        public static CyclicTxKey From(CanMessage frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            return new CyclicTxKey(frame.Channel, frame.Id, frame.IsExtended, frame.IsCanFd);
        }

        public override string ToString()
            => $"CH{Channel} 0x{Id:X}{(IsExtended ? "x" : string.Empty)}{(IsCanFd ? " FD" : string.Empty)}";
    }
}
