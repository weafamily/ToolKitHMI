using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.J1939
{
    /// <summary>
    /// 为普通（非 TP.CM/TP.DT）J1939 单帧报文生成 PGN 标注文本。
    /// <para>
    /// 标注形如 <c>J1939 PGN=0xFEF1 SA=0x00 DA=0xFF</c>，用于在报文表格的信号列
    /// 直接展示参数组编号与源/目标地址；传输协议帧由多帧重组功能单独处理，不在此标注。
    /// </para>
    /// </summary>
    public static class J1939FrameAnnotator
    {
        /// <summary>
        /// 生成标注；非 J1939 帧或 TP.CM/TP.DT 返回 null。
        /// </summary>
        public static string? BuildAnnotation(CanMessage message)
        {
            if (!J1939Identifier.TryParse(message, out J1939Identifier identifier))
                return null;

            if (identifier.IsTransportProtocolConnectionManagement || identifier.IsTransportProtocolData)
                return null;

            return $"J1939 PGN=0x{identifier.Pgn:X4} SA=0x{identifier.SourceAddress:X2} DA=0x{identifier.DestinationAddress:X2}";
        }

        /// <summary>
        /// 把标注合并到已有 DBC 解码文本后；无标注时原样返回（null 归一为空串）。
        /// </summary>
        public static string AppendAnnotation(string? decodedSignals, CanMessage message)
        {
            string? annotation = BuildAnnotation(message);
            if (annotation == null)
                return decodedSignals ?? string.Empty;

            return string.IsNullOrEmpty(decodedSignals)
                ? annotation
                : $"{decodedSignals} | {annotation}";
        }
    }
}
