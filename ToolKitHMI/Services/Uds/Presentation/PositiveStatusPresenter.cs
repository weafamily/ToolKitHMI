using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>正响应状态：无错误信息。</summary>
    public sealed class PositiveStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Positive;

        public string? BuildErrorMessage(UdsLogEntry entry) => null;
    }
}
