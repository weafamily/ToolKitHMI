using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 接收过滤模式（阶段 4：独立接收过滤）。
    /// <para>
    /// 只作用于接收方向，与发送侧的 <c>SendIsExtended</c> 无关；
    /// 扩展帧判定一律使用帧自身的 <see cref="CanMessage.IsExtended"/>。
    /// </para>
    /// </summary>
    public enum CanFilterMode
    {
        /// <summary>全部接收（默认值，等价于不过滤）。</summary>
        All = 0,

        /// <summary>仅标准帧（11 位 ID）。</summary>
        Standard = 1,

        /// <summary>仅扩展帧（29 位 ID）。</summary>
        Extended = 2,

        /// <summary>按 ID + 掩码匹配，可限定标准/扩展/不限。</summary>
        IdMask = 3,

        /// <summary>按闭区间 [Id, IdTo] 匹配，可限定标准/扩展/不限。</summary>
        Range = 4,
    }

    /// <summary>
    /// 单条接收过滤规则（不可变值对象）。
    /// <para>
    /// 多条规则之间是“或”关系：任一规则匹配即接收；规则列表为空表示全部接收。
    /// 当前为软件过滤（驱动层统一实现），硬件过滤映射后续按驱动能力逐步开放。
    /// </para>
    /// </summary>
    public readonly record struct CanFilter
    {
        /// <summary>过滤模式。</summary>
        public CanFilterMode Mode { get; }

        /// <summary>目标 ID（仅 <see cref="CanFilterMode.IdMask"/> 有效）。</summary>
        public uint Id { get; }

        /// <summary>ID 掩码（仅 <see cref="CanFilterMode.IdMask"/> 有效）。</summary>
        public uint Mask { get; }

        /// <summary>范围终点（闭区间，仅 <see cref="CanFilterMode.Range"/> 有效；起点复用 <see cref="Id"/>）。</summary>
        public uint IdTo { get; }

        /// <summary>
        /// 是否限定帧类型：true=仅扩展帧，false=仅标准帧，null=不限
        /// （<see cref="CanFilterMode.IdMask"/> 与 <see cref="CanFilterMode.Range"/> 有效）。
        /// </summary>
        public bool? IsExtended { get; }

        private CanFilter(CanFilterMode mode, uint id, uint mask, bool? isExtended, uint idTo = 0)
        {
            Mode = mode;
            Id = id;
            Mask = mask;
            IsExtended = isExtended;
            IdTo = idTo;
        }

        /// <summary>接收全部帧。</summary>
        public static CanFilter All() => new(CanFilterMode.All, 0, 0, null);

        /// <summary>仅接收标准帧。</summary>
        public static CanFilter Standard() => new(CanFilterMode.Standard, 0, 0, false);

        /// <summary>仅接收扩展帧。</summary>
        public static CanFilter Extended() => new(CanFilterMode.Extended, 0, 0, true);

        /// <summary>
        /// 按 ID + 掩码过滤。
        /// </summary>
        /// <param name="id">目标 ID</param>
        /// <param name="mask">ID 掩码；0 表示匹配全部 ID</param>
        /// <param name="isExtended">true=仅扩展帧，false=仅标准帧，null=不限</param>
        public static CanFilter IdMask(uint id, uint mask, bool? isExtended = null)
        {
            if (id > 0x1FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(id), "CAN ID 超出 29 位范围");
            if (mask > 0x1FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(mask), "CAN 掩码超出 29 位范围");
            if (isExtended == false && id > 0x7FF)
                throw new ArgumentException("标准帧 ID 不得超过 0x7FF", nameof(id));

            return new CanFilter(CanFilterMode.IdMask, id, mask, isExtended);
        }

        /// <summary>
        /// 按闭区间 [<paramref name="from"/>, <paramref name="to"/>] 过滤。
        /// </summary>
        /// <param name="from">范围起点（含）</param>
        /// <param name="to">范围终点（含）</param>
        /// <param name="isExtended">true=仅扩展帧，false=仅标准帧，null=不限</param>
        public static CanFilter Range(uint from, uint to, bool? isExtended = null)
        {
            if (from > 0x1FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(from), "CAN ID 超出 29 位范围");
            if (to > 0x1FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(to), "CAN ID 超出 29 位范围");
            if (from > to)
                throw new ArgumentException("范围起点不得大于终点", nameof(from));
            if (isExtended == false && to > 0x7FF)
                throw new ArgumentException("标准帧 ID 不得超过 0x7FF", nameof(to));

            return new CanFilter(CanFilterMode.Range, from, 0, isExtended, to);
        }

        /// <summary>判断一条接收帧是否匹配本规则。</summary>
        public bool Matches(CanMessage message)
        {
            if (message == null) return false;

            return Mode switch
            {
                CanFilterMode.All => true,
                CanFilterMode.Standard => !message.IsExtended,
                CanFilterMode.Extended => message.IsExtended,
                CanFilterMode.IdMask =>
                    (IsExtended == null || message.IsExtended == IsExtended.Value) &&
                    ((message.Id & Mask) == (Id & Mask)),
                CanFilterMode.Range =>
                    (IsExtended == null || message.IsExtended == IsExtended.Value) &&
                    message.Id >= Id && message.Id <= IdTo,
                _ => true,
            };
        }

        public override string ToString() => Mode switch
        {
            CanFilterMode.All => "All",
            CanFilterMode.Standard => "Standard",
            CanFilterMode.Extended => "Extended",
            CanFilterMode.IdMask =>
                $"IdMask(0x{Id:X}, mask=0x{Mask:X}" +
                (IsExtended == null ? "" : $", {(IsExtended.Value ? "ext" : "std")}") + ")",
            CanFilterMode.Range =>
                $"Range(0x{Id:X}..0x{IdTo:X}" +
                (IsExtended == null ? "" : $", {(IsExtended.Value ? "ext" : "std")}") + ")",
            _ => Mode.ToString(),
        };
    }
}
