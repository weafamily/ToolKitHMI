using System.Collections.Generic;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// UDS 诊断内置寻址预设（内嵌 JSON 资源）提供者。
    /// 单一事实来源：既作寻址配置 ComboBox 的初始数据源，
    /// 也作外部 JSON 配置加载门禁的匹配基准。
    /// </summary>
    public interface IUdsCanIdConfigProvider
    {
        /// <summary>
        /// 获取内置诊断 CanId 预设列表。
        /// 读取内嵌资源 Files.Uds_BuiltinCanIdPresets.json；资源缺失/空/全部非法时返回
        /// <b>空集合</b>（真实加载，无硬编码兜底）：寻址下拉无可选项、
        /// 安全算法不联动、门禁拒绝外部配置加载。
        /// </summary>
        IReadOnlyList<CanIdSet> GetBuiltInPresets();

        /// <summary>
        /// 判断连接配置的诊断 CanId 三元组（请求/响应/功能）是否与任一内置预设匹配。
        /// 数值比较（容忍大小写/前导零差异）；任一 CanId 非法（无法解析）视为不匹配。
        /// </summary>
        /// <param name="connection">外部配置的连接节</param>
        /// <returns>三元组完整匹配任一预设返回 true；否则 false</returns>
        bool IsMatch(UdsConnectionConfig connection);
    }
}
