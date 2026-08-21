using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// UDS 日志详情条目构建策略：封装「条件判断 + 内容生成」。
    /// 每个实现负责一种详情条目，不满足条件时返回 null，由组合器跳过。
    /// </summary>
    public interface IUdsLogDetailBuilder
    {
        /// <summary>构建详情条目；不满足条件时返回 null。</summary>
        LogDetailItem? Build(UdsLogEntry entry);
    }
}
