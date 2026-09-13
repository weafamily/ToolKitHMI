using System.Collections.Generic;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// DOUT 配置解析器接口 — 解析 c_s_DOUT_CONFIG 数组，
    /// 返回 DoutConfigModel 列表供代码生成建立 PWM 分组索引。
    /// 支持两种格式：
    ///   1. 硬编码格式：c_s_DOUT_CONFIG[...] = { {MEMBER, TYPE, ...}, ... };
    ///   2. OUTPUTS_TABLE 宏格式：c_s_DOUT_CONFIG[...] = { OUTPUTS_TABLE };
    ///      需传入关联的 .h 文件内容以解析 OUTPUTS_DEFINE(...) 调用。
    /// </summary>
    public interface IDoutConfigParser
    {
        /// <summary>
        /// 从 .c 源码解析硬编码格式的 c_s_DOUT_CONFIG 数组。
        /// 条目格式：{outputIndex, outputType, grpName, portName, pinIndex, activeLevel}
        /// </summary>
        /// <param name="cSource">.c 文件源码</param>
        /// <returns>解析结果列表（无匹配时返回空列表，不返回 null）</returns>
        List<DoutConfigModel> ParseFromCSource(string cSource);

        /// <summary>
        /// 从 .h 文件内容解析 OUTPUTS_DEFINE(...) 宏调用格式的 DOUT 配置。
        /// 对应 .c 文件中 c_s_DOUT_CONFIG[...] = { OUTPUTS_TABLE }; 的宏展开形式。
        /// </summary>
        /// <param name="headerSources">关联的 .h 文件内容集合</param>
        /// <returns>解析结果列表（无匹配时返回空列表，不返回 null）</returns>
        List<DoutConfigModel> ParseFromHeaders(IReadOnlyList<string> headerSources);
    }
}
