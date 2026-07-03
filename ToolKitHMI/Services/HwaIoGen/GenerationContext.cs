using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// 代码生成上下文 — 携带生成 C 代码所需的全部数据。
    /// 每个 IFunctionGenerator 从中按需取用，不直接依赖 ViewModel 状态。
    /// </summary>
    public sealed class GenerationContext
    {
        /// <summary>全部枚举成员快照（含未勾选，保留位序）</summary>
        public IReadOnlyList<EnumMemberModel> AllMembers { get; init; } = new List<EnumMemberModel>();

        /// <summary>Output 成员名 → DoutConfigModel 快速索引</summary>
        public IReadOnlyDictionary<string, DoutConfigModel> DoutConfigByName { get; init; }
            = new Dictionary<string, DoutConfigModel>();

        /// <summary>总线策略实例（CAN / CANFD）</summary>
        public IBusStrategy Bus { get; init; } = new CanStrategy();
    }
}
