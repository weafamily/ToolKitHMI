using Allinone.Models.Uds;

namespace Allinone.Services.Uds.Presentation
{
    /// <summary>
    /// UDS 日志状态错误信息呈现策略。
    /// 每个 <see cref="UdsResponseStatus"/> 对应一个实现，负责生成错误文案（写入日志行 StatusDetail）。
    /// </summary>
    public interface IUdsErrorPresenter
    {
        /// <summary>该策略负责的状态</summary>
        UdsResponseStatus Status { get; }

        /// <summary>生成错误信息；正响应返回 null 表示不显示错误行。</summary>
        string? BuildErrorMessage(UdsLogEntry entry);
    }
}
