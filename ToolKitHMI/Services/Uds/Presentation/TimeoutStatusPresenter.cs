using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>传输超时状态。</summary>
    public sealed class TimeoutStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Timeout;

        public string? BuildErrorMessage(UdsLogEntry entry) => "传输超时（P2/P2* 超时）";
    }
}
