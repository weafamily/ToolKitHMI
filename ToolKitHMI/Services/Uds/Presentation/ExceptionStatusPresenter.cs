using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>UI 层异常状态：错误信息取 StatusDetail。</summary>
    public sealed class ExceptionStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Exception;

        public string? BuildErrorMessage(UdsLogEntry entry)
            => string.IsNullOrEmpty(entry.StatusDetail) ? "UI 层执行异常" : entry.StatusDetail;
    }
}
