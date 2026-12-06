namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// ISO 15765-2 寻址模式。
    /// <para>
    /// 本工具仅实现收发两侧对称的两种模式：普通寻址与扩展寻址。
    /// 普通固定寻址（29 位 CAN ID + N_TA）与混合寻址（29 位 CAN ID + N_AE + N_TA）
    /// 依赖 OEM 特定的 CAN ID 布局，未纳入本配置。
    /// </para>
    /// </summary>
    public enum UdsAddressingMode
    {
        /// <summary>普通寻址：CAN ID 直接标识连接，帧内无地址扩展字节。</summary>
        Normal = 0,

        /// <summary>
        /// 扩展寻址：每个 CAN 帧的首字节为地址扩展 N_TA（0x00-0xFF），
        /// SF/FF/CF/FC 的有效净荷相应减少 1 字节。
        /// </summary>
        Extended = 1,
    }
}
