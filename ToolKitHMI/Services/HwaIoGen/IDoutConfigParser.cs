using System.Collections.Generic;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// DOUT 配置解析器接口 — 从 .c 源文件中解析 c_s_DOUT_CONFIG 数组，
    /// 返回 DoutConfigModel 列表供 ViewModel 建立 PWM 分组索引。
    /// 支持两种格式：
    ///   1. 硬编码格式：c_s_DOUT_CONFIG[...] = { {MEMBER, TYPE, ...}, ... };
    ///   2. OUTPUTS_TABLE 宏格式：c_s_DOUT_CONFIG[...] = { OUTPUTS_TABLE };
    ///      需传入关联的 .h 文件内容以解析 OUTPUTS_DEFINE(...) 调用。
    /// </summary>
    public interface IDoutConfigParser
    {
        /// <summary>
        /// 解析 .c 文件中的 c_s_DOUT_CONFIG 数组，返回 DOUT_CONFIG_STRUCT 完整字段映射列表。
        /// 数组条目格式：{outputIndex, outputType, grpName, portName, pinIndex, activeLevel}
        /// 同时支持 OUTPUTS_TABLE 宏格式，需提供关联的 .h 文件内容以解析 OUTPUTS_DEFINE(...) 调用。
        /// </summary>
        /// <param name="source">.c 文件源码</param>
        /// <param name="headerSources">关联的 .h 文件内容集合，用于解析 OUTPUTS_TABLE 宏</param>
        List<DoutConfigModel> Parse(string source, IReadOnlyList<string>? headerSources = null);
    }
}
