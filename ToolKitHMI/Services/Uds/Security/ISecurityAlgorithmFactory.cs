using System.Collections.Generic;
using ToolKitHMI.Models.Uds;

namespace ToolKitHMI.Services.Uds.Security
{
    /// <summary>
    /// <b>工厂模式 (Factory Pattern)</b> — 安全算法工厂接口。
    ///
    /// 负责按 OEM 类型创建/获取对应的安全算法实例。
    /// </summary>
    public interface ISecurityAlgorithmFactory
    {
        /// <summary>按 OEM 类型获取算法实例</summary>
        ISecurityAlgorithm Create(OemType oem);

        /// <summary>按算法名称获取算法实例</summary>
        ISecurityAlgorithm Create(string name);

        /// <summary>获取所有已注册的算法</summary>
        IReadOnlyList<ISecurityAlgorithm> GetAll();
    }
}
