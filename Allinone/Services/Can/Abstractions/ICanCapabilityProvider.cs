using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 驱动能力声明提供者（可选接口）。
    /// <para>
    /// 实现该接口的 <see cref="ICanService"/> 会被 Manager 与 UI 识别为"可查询能力"；
    /// 未实现时按 <see cref="CanCapabilities.None"/> 处理，不影响既有收发路径。
    /// 使用可选接口而非改造 <see cref="ICanService"/>，保证现有实现与测试替身无需改动。
    /// </para>
    /// </summary>
    public interface ICanCapabilityProvider
    {
        /// <summary>当前驱动适配层已实现的能力集合。</summary>
        CanCapabilities Capabilities { get; }
    }
}
