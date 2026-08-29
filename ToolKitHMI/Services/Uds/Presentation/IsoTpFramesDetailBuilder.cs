using System.Text;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// ISO-TP Frames 条目：FrameLogs 非空时逐帧输出，单行格式
    /// <c>0x{CanId} [{Kind}] [{DLC 字节数, 两位十六进制}] {hex 字节流}</c>。
    ///
    /// 2026-08-26 统一数据来源：直接显示 RawData 实际字节（状态机记录的总线原始帧），
    /// 不截断尾部填充、不补合成填充（原 0xAA/0xCC 合成会覆盖 ECU 真实填充字节）——
    /// 与诊断日志请求/响应列（UdsMessageFormatter.BuildFrameStreamHex）、DLC 实测同源，
    /// 保证"列显示 = 详情面板 = 实际总线字节"一致。
    ///
    /// DLC 取 <see cref="IsoTpFrameLog.RawData"/> 实际字节数（经典 CAN 与字节数一致；
    /// CAN FD 此处显示字节数而非 CAN DLC 码，与 hex 行长度一一对应，便于核对字节）。
    /// </summary>
    internal sealed class IsoTpFramesDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
        {
            if (entry.FrameLogs == null || entry.FrameLogs.Count == 0)
                return null;

            var frameLogsSb = new StringBuilder();
            bool first = true;
            foreach (var frameLog in entry.FrameLogs)
            {
                if (!first)
                {
                    frameLogsSb.AppendLine();
                }
                first = false;

                var dataSb = new StringBuilder();
                byte[] raw = frameLog.RawData ?? System.Array.Empty<byte>();
                for (int i = 0; i < raw.Length; i++)
                {
                    if (i > 0)
                        dataSb.Append(' ');
                    dataSb.Append(raw[i].ToString("X2"));
                }

                frameLogsSb.Append($"0x{frameLog.CanId:X} [{frameLog.KindDisplay}] [{raw.Length:X2}] {dataSb}");
            }

            return new LogDetailItem { Label = "ISO-TP Frames", Value = frameLogsSb.ToString() };
        }
    }
}
