using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>负响应状态：错误信息携带 NRC 码及中文描述。</summary>
    public sealed class NegativeStatusPresenter : IUdsErrorPresenter
    {
        public UdsResponseStatus Status => UdsResponseStatus.Negative;

        public string? BuildErrorMessage(UdsLogEntry entry)
        {
            if (!entry.NrcCode.HasValue)
                return "负响应（未返回 NRC 码）";

            byte nrc = entry.NrcCode.Value;
            return $"NRC=0x{nrc:X2}（{UdsResponse.GetNrcDescriptionStatic(nrc)}）";
        }
    }
}
