using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>响应校验失败状态：错误信息取 StatusDetail。</summary>
    public sealed class ValidationStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Validation;

        public string? BuildErrorMessage(UdsLogEntry entry)
            => string.IsNullOrEmpty(entry.StatusDetail) ? "响应校验失败" : entry.StatusDetail;
    }
}
