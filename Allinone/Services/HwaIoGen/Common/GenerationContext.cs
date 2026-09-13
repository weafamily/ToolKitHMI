using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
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

        /// <summary>
        /// CAN ID 配置（3 个基址 + 帧序号方向）。
        /// 调用方通过 <see cref="GetMonitorCanId"/> 读取；null 时回退到
        /// <see cref="CodeGenHelpers.GetMonitorCanId"/> 的硬编码默认（仅向后兼容）。
        /// </summary>
        public HwaCanIdConfig? CanIdConfig { get; init; }

        /// <summary>
        /// 按 Monitor 函数名 + 帧序号计算最终 CAN ID。
        /// 优先使用 <see cref="CanIdConfig"/>；缺失时回退硬编码默认。
        /// </summary>
        public int GetMonitorCanId(string funcName, int frameIndex)
        {
            if (CanIdConfig != null)
                return CanIdConfig.GetMonitorCanId(funcName, frameIndex);
            return CodeGenHelpers.GetMonitorCanId(funcName, frameIndex);
        }

        /// <summary>
        /// 按接收回调帧序号计算最终 CanRxPduId（恒递增）。
        /// 优先使用 <see cref="CanIdConfig"/>；缺失时回退硬编码默认 0x5F0。
        /// </summary>
        public int GetRxCalloutPduId(int frameIndex)
            => CanIdConfig?.GetRxCalloutPduId(frameIndex) ?? DefaultRxCalloutBaseId + frameIndex;

        /// <summary>CanIdConfig 缺失时接收回调的硬编码兜底基址（向后兼容）</summary>
        private const int DefaultRxCalloutBaseId = 0x5F0;
    }
}
