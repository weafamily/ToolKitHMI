using System.Collections.Generic;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// UDS 标准诊断服务目录（内嵌 JSON 资源）提供者。
    /// 单一事实来源：诊断服务 ComboBox（ServiceDescriptors）的唯一数据源；
    /// JSON 配置文件不参与设置标准服务目录（其 Services 段仅用于恢复 UI 状态）。
    /// </summary>
    public interface IUdsStandardServiceConfigProvider
    {
        /// <summary>
        /// 获取标准诊断服务目录（按内嵌资源声明顺序）。
        /// 读取内嵌资源 Files.Uds_BuiltinStandardServices.json；资源缺失/空/全部非法时返回
        /// <b>空集合</b>（真实加载，无硬编码兜底）：服务下拉无可选项、
        /// SelectedService 保持 null（发送命令 CanExecute 已有 null 防护）——
        /// 运维需修正嵌入资源后重新发布恢复。
        /// </summary>
        IReadOnlyList<UdsServiceDescriptor> GetStandardServices();
    }
}
