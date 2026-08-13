using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>协议栈错误状态：错误信息取 StatusDetail。</summary>
    public sealed class ErrorStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Error;

        public string? BuildErrorMessage(UdsLogEntry entry)
            => string.IsNullOrEmpty(entry.StatusDetail) ? "协议栈内部错误" : entry.StatusDetail;
    }
}
