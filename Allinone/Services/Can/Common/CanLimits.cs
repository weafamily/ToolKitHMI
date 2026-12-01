namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 驱动层统一上限常量。
    /// <para>
    /// 驱动侧（Kvaser MaxChannelCount / TOSUN MaxAppChannels）与虚拟驱动均为 64，
    /// 模型层必须与之一致，否则 32 号及以上的逻辑通道无法建模、收发或回放。
    /// </para>
    /// </summary>
    public static class CanLimits
    {
        /// <summary>逻辑通道总数上限（通道号 0 基）。</summary>
        public const int MaxChannelCount = 64;

        /// <summary>最大通道号（0 基，= MaxChannelCount - 1）。</summary>
        public const int MaxChannelNumber = MaxChannelCount - 1;
    }
}
