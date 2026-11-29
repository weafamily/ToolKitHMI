using System;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.J1939
{
    /// <summary>
    /// J1939 29 位标识符解析结果。
    /// <para>
    /// 位布局：优先级(28-26)、EDP(25)、DP(24)、PF(23-16)、PS(15-8)、SA(7-0)。
    /// PF &lt; 0xF0 时为 PDU1，PS 表示目标地址；PF ≥ 0xF0 时为 PDU2，PS 为组扩展（属于 PGN）。
    /// </para>
    /// </summary>
    public readonly record struct J1939Identifier(
        uint RawId,
        byte Priority,
        bool ExtendedDataPage,
        bool DataPage,
        byte PduFormat,
        byte PduSpecific,
        byte SourceAddress)
    {
        /// <summary>是否为广播（PDU2 或目标地址 0xFF）。</summary>
        public bool IsBroadcast => PduFormat >= 0xF0 || PduSpecific == 0xFF;

        /// <summary>目标地址；广播返回 0xFF。</summary>
        public byte DestinationAddress => IsBroadcast ? (byte)0xFF : PduSpecific;

        /// <summary>参数组编号（PDU1 不含目标地址，PDU2 含组扩展）。</summary>
        public uint Pgn
        {
            get
            {
                uint pgn = ((uint)(DataPage ? 1 : 0) << 16) | ((uint)PduFormat << 8);
                if (PduFormat >= 0xF0)
                    pgn |= PduSpecific;
                return pgn;
            }
        }

        /// <summary>是否为 TP.CM（连接管理，PGN 0xEC00）。</summary>
        public bool IsTransportProtocolConnectionManagement => PduFormat == 0xEC;

        /// <summary>是否为 TP.DT（数据传输，PGN 0xEB00）。</summary>
        public bool IsTransportProtocolData => PduFormat == 0xEB;

        /// <summary>显示文本，便于日志与 UI 诊断。</summary>
        public string GetDisplayText()
            => $"PGN 0x{Pgn:X4} SA 0x{SourceAddress:X2} DA 0x{DestinationAddress:X2}";

        /// <summary>
        /// 从报文解析 J1939 标识符；非 29 位扩展帧返回 false。
        /// </summary>
        public static bool TryParse(CanMessage message, out J1939Identifier identifier)
        {
            if (message != null && message.IsExtended && message.Id <= 0x1FFFFFFF)
            {
                identifier = FromId(message.Id);
                return true;
            }

            identifier = default;
            return false;
        }

        /// <summary>从 29 位 CAN ID 解析。</summary>
        public static J1939Identifier FromId(uint id)
        {
            if (id > 0x1FFFFFFF)
                throw new ArgumentOutOfRangeException(nameof(id), "J1939 标识符必须为 29 位");

            byte priority = (byte)((id >> 26) & 0x07);
            bool edp = ((id >> 25) & 0x01) != 0;
            bool dp = ((id >> 24) & 0x01) != 0;
            byte pf = (byte)((id >> 16) & 0xFF);
            byte ps = (byte)((id >> 8) & 0xFF);
            byte sa = (byte)(id & 0xFF);

            return new J1939Identifier(id, priority, edp, dp, pf, ps, sa);
        }
    }
}
