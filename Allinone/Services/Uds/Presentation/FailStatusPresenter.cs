using Allinone.Models.Uds;

namespace Allinone.Services.Uds.Presentation
{
    /// <summary>通用失败状态。</summary>
    public sealed class FailStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Fail;

        public string? BuildErrorMessage(UdsLogEntry entry) => "通用失败（未知原因）";
    }
}
