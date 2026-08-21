using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// ASCII 条目：仅 0x22（ReadDataByIdentifier）正响应且剥离响应头后仍有净荷时输出 ASCII。
    /// 其它服务（如 0x2E/0x2F/0x31 等写入/控制类）不回显面向文本的数据，ASCII 视图无意义，不显示。
    /// </summary>
    internal sealed class AsciiDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
        {
            // 显示条件收紧（用户要求）：仅针对 0x22 服务
            var reqUds = UdsMessageFormatter.StripIsoTpPci(UdsMessageFormatter.HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length == 0 || reqUds[0] != 0x22)
                return null;

            var info = UdsResponsePayloadExtractor.Analyze(entry);
            if (!info.IsParseable || info.IsNegativeResponse || info.Payload.Length == 0)
                return null;

            return new LogDetailItem { Label = "ASCII", Value = UdsMessageFormatter.BytesToAscii(info.Payload) };
        }
    }
}
