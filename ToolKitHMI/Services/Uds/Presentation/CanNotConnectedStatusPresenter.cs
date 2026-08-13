using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>CAN 适配器未连接状态。</summary>
    public sealed class CanNotConnectedStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.CanNotConnected;

        public string? BuildErrorMessage(UdsLogEntry entry) => "CAN 适配器未连接";
    }
}
