using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// Monitor 函数帧序号 → CAN ID 的计算方式。
    /// </summary>
    public enum FrameIdOrder
    {
        /// <summary>帧 0 = 基址，帧 1 = 基址-1，帧 2 = 基址-2 ……（与当前默认逻辑一致）</summary>
        Decrement = 0,

        /// <summary>帧 0 = 基址，帧 1 = 基址+1，帧 2 = 基址+2 ……</summary>
        Increment = 1,
    }

    /// <summary>
    /// HWA IO 代码生成用 CAN ID 配置模型。
    /// 由 JSON（外部 Files/hwa_canid_config.json 或内嵌默认）或用户弹窗设置驱动，
    /// 最终注入 GenerationContext，在 IFunctionGenerator 内按规则计算每帧 CanId。
    /// </summary>
    /// <remarks>
    /// 不可变（init-only 属性），如需修改通过 With* 拷贝构造新实例，
    /// 避免生成过程中配置被意外突变。
    /// </remarks>
    public sealed class HwaCanIdConfig
    {
        /// <summary>合法 CanId 范围（经典 CAN 11-bit）</summary>
        public const int MinCanId = 0x000;
        public const int MaxCanId = 0x7FF;

        // 默认值常量，避免 Default 静态实例 ↔ 实例属性默认值之间的循环初始化依赖
        // （曾导致 HwaCanIdConfig.cctor 抛 NRE）
        private const int DefaultInputBaseId = 0x5FF;
        private const int DefaultOutputBaseId = 0x6FF;
        private const int DefaultAdcBaseId = 0x7FF;
        private const int DefaultRxCalloutBaseId = 0x5F0;
        private const FrameIdOrder DefaultFrameOrder = FrameIdOrder.Decrement;

        /// <summary>
        /// 硬编码默认值，作为"JSON 解析失败"的最后兜底。
        /// 默认值即当前 VIU 项目（0x5FF/0x6FF/0x7FF 递减 + 接收回调 0x5F0）。
        /// </summary>
        public static HwaCanIdConfig Default { get; } = new()
        {
            InputMonitorBaseId = DefaultInputBaseId,
            OutputMonitorBaseId = DefaultOutputBaseId,
            AdcMonitorBaseId = DefaultAdcBaseId,
            RxCalloutBaseId = DefaultRxCalloutBaseId,
            FrameOrder = DefaultFrameOrder,
        };

        /// <summary>InputMonitor 第一帧（帧 0）CAN ID 基址，默认 0x5FF</summary>
        public int InputMonitorBaseId { get; init; } = DefaultInputBaseId;

        /// <summary>OutputMonitor 第一帧（帧 0）CAN ID 基址，默认 0x6FF</summary>
        public int OutputMonitorBaseId { get; init; } = DefaultOutputBaseId;

        /// <summary>AdcMonitor 第一帧（帧 0）CAN ID 基址，默认 0x7FF</summary>
        public int AdcMonitorBaseId { get; init; } = DefaultAdcBaseId;

        /// <summary>
        /// HWA_IO_Test_Message_Received_Callout 接收回调第一帧（帧 0）CanRxPduId 基址，默认 0x5F0。
        /// 接收方向帧序号恒递增（协议语义），不受 <see cref="FrameOrder"/> 影响。
        /// </summary>
        public int RxCalloutBaseId { get; init; } = DefaultRxCalloutBaseId;

        /// <summary>帧序号 → CanId 计算方向</summary>
        public FrameIdOrder FrameOrder { get; init; } = DefaultFrameOrder;

        /// <summary>
        /// 按 Monitor 函数名 + 帧序号计算最终 CAN ID（考虑越界钳制）。
        /// 未知函数名回落到 InputMonitor 基址。
        /// </summary>
        public int GetMonitorCanId(string funcName, int frameIndex)
        {
            int baseId = funcName switch
            {
                nameof(InputMonitorBaseId) or "InputMonitor" => InputMonitorBaseId,
                "OutputMonitor" => OutputMonitorBaseId,
                "AdcMonitor" => AdcMonitorBaseId,
                _ => InputMonitorBaseId,
            };

            int result = FrameOrder == FrameIdOrder.Increment
                ? baseId + frameIndex
                : baseId - frameIndex;

            if (result < MinCanId) result = MinCanId;
            if (result > MaxCanId) result = MaxCanId;
            return result;
        }

        /// <summary>
        /// 按接收回调帧序号计算最终 CanRxPduId（恒递增 + 上界钳制 [0x000, 0x7FF]）。
        /// 接收方向帧序号语义与 Monitor 相反（命令按序递增），不使用 <see cref="FrameOrder"/>。
        /// </summary>
        public int GetRxCalloutPduId(int frameIndex)
        {
            int result = RxCalloutBaseId + frameIndex;
            if (result < MinCanId) result = MinCanId;
            if (result > MaxCanId) result = MaxCanId;
            return result;
        }

        /// <summary>接收回调函数名（预览行 key，与生成器 FunctionName 一致）</summary>
        public const string RxCalloutFuncName = "HWA_IO_Test_Message_Received_Callout";

        /// <summary>
        /// 校验 4 个基址是否都落在 [0x000, 0x7FF]。
        /// 返回 null 表示全部合法，否则返回包含字段名 + 当前值 + 合法范围的描述。
        /// </summary>
        public string? Validate()
        {
            static string? Check(string name, int value)
                => value < MinCanId || value > MaxCanId
                    ? $"{name} = 0x{value:X} 超出范围 [0x{MinCanId:X3}, 0x{MaxCanId:X3}]"
                    : null;

            var errors = new[]
            {
                Check(nameof(InputMonitorBaseId), InputMonitorBaseId),
                Check(nameof(OutputMonitorBaseId), OutputMonitorBaseId),
                Check(nameof(AdcMonitorBaseId), AdcMonitorBaseId),
                Check(nameof(RxCalloutBaseId), RxCalloutBaseId),
            }.Where(e => e != null).ToList();

            return errors.Count == 0 ? null : string.Join("; ", errors!);
        }
    }
}
