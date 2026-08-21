using System.Text;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>ISO-TP Frames 条目：FrameLogs 非空时逐帧输出。</summary>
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

                var rawData = frameLog.RawData;
                int actualLen = UdsMessageFormatter.CalculateIsoTpFrameEffectiveLength(frameLog.Kind, rawData);

                var dataSb = new StringBuilder();
                for (int i = 0; i < actualLen; i++)
                {
                    if (i > 0)
                        dataSb.Append(' ');
                    dataSb.Append($"{rawData[i]:X2}");
                }

                int remaining = actualLen % 8;
                if (remaining > 0)
                {
                    byte padByte = frameLog.Direction == IsoTpFrameDirection.Send ? (byte)0xAA : (byte)0xCC;
                    for (int i = 0; i < 8 - remaining; i++)
                    {
                        dataSb.Append($" {padByte:X2}");
                    }
                }
                frameLogsSb.Append($"0x{frameLog.CanId:X} [{frameLog.KindDisplay}] {dataSb}");
            }

            return new LogDetailItem { Label = "ISO-TP Frames", Value = frameLogsSb.ToString() };
        }
    }
}
