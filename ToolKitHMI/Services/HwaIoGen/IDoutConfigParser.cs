using System.Collections.Generic;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// DOUT 配置解析器接口 — 从 .c 源文件中解析 c_s_DOUT_CONFIG 数组，
    /// 返回 DoutConfigModel 列表供 ViewModel 建立 PWM 分组索引。
    /// </summary>
    public interface IDoutConfigParser
    {
        /// <summary>
        /// 解析 .c 文件中 c_s_DOUT_CONFIG 数组，返回 DOUT_CONFIG_STRUCT 完整字段映射列表。
        /// 数组条目格式：{outputIndex, outputType, grpName, portName, pinIndex, activeLevel}
        /// </summary>
        List<DoutConfigModel> Parse(string source);
    }
}
