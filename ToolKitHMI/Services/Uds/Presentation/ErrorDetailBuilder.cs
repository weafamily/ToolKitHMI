using System;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>错误条目：仅当错误文案非空时输出。</summary>
    internal sealed class ErrorDetailBuilder : IUdsLogDetailBuilder
    {
        private readonly UdsErrorPresenterRegistry _registry;

        public ErrorDetailBuilder(UdsErrorPresenterRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        public LogDetailItem? Build(UdsLogEntry entry)
        {
            var message = _registry.BuildErrorMessage(entry);
            return string.IsNullOrEmpty(message)
                ? null
                : new LogDetailItem { Label = "错误", Value = message };
        }
    }
}
