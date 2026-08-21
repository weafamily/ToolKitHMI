using System.Text;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>Payload 条目：净荷可解析时输出长度行，并在十六进制非空时追加。</summary>
    internal sealed class PayloadDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
        {
            var info = UdsResponsePayloadExtractor.Analyze(entry);
            if (!info.IsParseable) return null;

            var payloadValue = new StringBuilder();
            if (info.Length >= 0)
            {
                payloadValue.Append($"Length:{info.Length} Byte");
                payloadValue.AppendLine();
            }

            string hex = UdsMessageFormatter.BytesToHex(info.Payload);
            if (!string.IsNullOrEmpty(hex))
            {
                payloadValue.Append(hex);
            }

            return new LogDetailItem { Label = "Payload", Value = payloadValue.ToString() };
        }
    }
}
