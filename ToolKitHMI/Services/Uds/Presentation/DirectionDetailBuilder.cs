using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>方向条目：无条件输出 entry.Direction。</summary>
    internal sealed class DirectionDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
            => new LogDetailItem { Label = "方向", Value = entry.Direction };
    }
}
