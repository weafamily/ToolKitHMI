using System.Collections.Generic;

namespace ToolKitHMI.Models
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

    /// <summary>
    /// CAN 帧元信息（解析中间格式）。
    /// </summary>
    public class ParsedFrameInfo
    {
        public int FrameIndex { get; set; }
        public int CanId { get; set; }           // 十进制（已剥离 CANIF_FD_FLAG）
        public string CanIdHex { get; set; } = string.Empty;
        public bool IsCanFd { get; set; }
        public int DataLength { get; set; }
        public string ArrayName { get; set; } = string.Empty;
    }

    /// <summary>
    /// 输出测试帧信息（含 TestFrameIndex）。
    /// </summary>
    public sealed class ParsedTestFrameInfo : ParsedFrameInfo
    {
        public int TestFrameIndex { get; set; }
    }

    /// <summary>
    /// 通用信号信息（输入/ADC 共用基类）。
    /// </summary>
    public class ParsedSignalInfo
    {
        public string EnumId { get; set; } = string.Empty;
        public int FrameIndex { get; set; }
        public int ByteIdx { get; set; }
        public int BitOffset { get; set; }
    }

    /// <summary>
    /// 输出信号信息（合并 Monitor 位置 + Test 位置）。
    /// </summary>
    public sealed class ParsedOutputSignal : ParsedSignalInfo
    {
        public bool IsPwm { get; set; }
        public int TestFrameIndex { get; set; }
        public int TestByteIdx { get; set; }       // PWM: 字节槽；DIG: 字节偏移
        public int TestBitOffset { get; set; }     // PWM 恒 0；DIG: 0~7
        public int MonitorByteIdx { get; set; }
        public int MonitorBitOffset { get; set; }
    }

    /// <summary>
    /// ADC 模拟量信号信息。
    /// </summary>
    public sealed class ParsedAdcSignal : ParsedSignalInfo
    {
        /// <summary>ADC 类型："MCU"（直连）或 "MUX"（多路复用）</summary>
        public string AdcType { get; set; } = string.Empty;
    }
}
