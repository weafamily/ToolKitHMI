namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// 单个 Output 成员在 <c>HWA_vTestOutput</c> 消息缓冲中的布局结果。
    /// 只描述「位置」，不含是否勾选——未勾选成员同样占位，仅生成行加 <c>//</c> 前缀。
    /// </summary>
    public sealed class OutputLayoutEntry
    {
        /// <summary>枚举成员名（C 标识符）</summary>
        public string MemberName { get; init; } = string.Empty;

        /// <summary>该成员在 Output 类别内的全局索引（决定遍历顺序）</summary>
        public int GlobalIndex { get; init; }

        /// <summary>布局形态</summary>
        public OutputLayoutForm Form { get; init; }

        /// <summary>绝对字节序号（跨帧自 0 起，除以帧长得帧号、取余得帧内偏移）</summary>
        public int ByteIdx { get; init; }

        /// <summary>字节内位偏移；<see cref="OutputLayoutForm.PwmChannel"/> 恒为 0</summary>
        public int BitIdx { get; init; }

        /// <summary>所属 H 桥组在 <see cref="OutputLayout.HBridgeGroups"/> 中的下标；非 H 桥为 -1</summary>
        public int GroupIndex { get; init; } = -1;
    }
}