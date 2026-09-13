using System.Collections.Generic;

namespace Allinone.Models.Hwa
{
    /// <summary>
    /// IoSourceParser 解析中间结果（纯 POCO，不序列化为 JSON）。
    /// 承载从 hwa_Io_test.c 解析出的 4 类信号汇总，供 ViewModel 显示统计 + 生成 JSON。
    /// </summary>
    public sealed class ParsedIoResult
    {
        /// <summary>输入信号监控帧（InputMonitor 函数）</summary>
        public List<ParsedFrameInfo> InputFrames { get; } = new();

        /// <summary>输入信号列表</summary>
        public List<ParsedSignalInfo> InputSignals { get; } = new();

        /// <summary>输出信号监控帧（OutputMonitor 函数，上报 ECU 输出状态）</summary>
        public List<ParsedFrameInfo> OutputMonitorFrames { get; } = new();

        /// <summary>输出测试帧（HWA_vTestOutput 函数，下发控制）</summary>
        public List<ParsedTestFrameInfo> OutputTestFrames { get; } = new();

        /// <summary>输出信号列表（合并 Monitor + Test 位置）</summary>
        public List<ParsedOutputSignal> OutputSignals { get; } = new();

        /// <summary>ADC 模拟量监控帧（AdcMonitor 函数）</summary>
        public List<ParsedFrameInfo> AdcFrames { get; } = new();

        /// <summary>ADC 信号列表</summary>
        public List<ParsedAdcSignal> AdcSignals { get; } = new();

        /// <summary>解析过程中的告警信息</summary>
        public List<string> Warnings { get; } = new();
    }
}
