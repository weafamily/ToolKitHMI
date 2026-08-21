using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>状态条目：无条件输出 entry.StatusDisplay。</summary>
    internal sealed class StatusDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
            => new LogDetailItem { Label = "状态", Value = entry.StatusDisplay };
    }
}
