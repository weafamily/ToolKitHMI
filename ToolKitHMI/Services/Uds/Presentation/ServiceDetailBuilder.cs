using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>服务条目：无条件输出 entry.Service。</summary>
    internal sealed class ServiceDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
            => new LogDetailItem { Label = "服务", Value = entry.Service };
    }
}
