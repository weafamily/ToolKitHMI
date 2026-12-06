using System.Collections.Generic;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// UDS 服务（SID）的展示描述登记表。
    /// 服务名（&lt; &gt; 内）保持英文通用名（如 Diagnostic Session Control），
    /// 子功能名（--&gt; 之后）复用诊断工具子功能下拉框的中文文案（如 扩展会话）。
    /// 诊断日志卡片标题行在时间后以 "&lt; 服务名 &gt;-->子功能名" 展示
    /// （如 "&lt; Diagnostic Session Control &gt;-->扩展会话"）。
    /// 未登记 SID 回退为十六进制编号。可按 SID（及子功能字节）定制扩展。
    /// </summary>
    public static class UdsServiceRegistry
    {
        public readonly record struct ServiceInfo(string Name, IReadOnlyDictionary<byte, string> SubFunctions);

        /// <summary>按 SID 查询服务展示信息；未登记返回 null（调用方回退为 "0x{SID}"）。</summary>
        public static ServiceInfo? Find(byte sid) =>
            Table.TryGetValue(sid, out var info) ? info : null;

        private static readonly Dictionary<byte, ServiceInfo> Table = new()
        {
            [0x10] = new("Diagnostic Session Control", new Dictionary<byte, string>
            {
                [0x01] = "默认会话",
                [0x02] = "编程会话",
                [0x03] = "扩展会话",
                [0x04] = "安全系统会话",
                [0x60] = "整车厂特定会话",
            }),
            [0x11] = new("ECU Reset", new Dictionary<byte, string>
            {
                // 与左侧下拉框 EcuResetType 的文案逐字一致，保证日志第二列与 Combobox 同步
                [0x01] = "硬复位",
                [0x02] = "开关键复位",
                [0x03] = "软复位",
            }),
            [0x14] = new("Clear Diagnostic Information", new Dictionary<byte, string>()),
            [0x19] = new("Read DTC Information", new Dictionary<byte, string>
            {
                // 与左侧下拉框 DtcReportTypeName 的文案逐字一致，保证日志第二列与 Combobox 同步
                [0x01] = "通过状态掩码报告DTC数量",
                [0x02] = "通过状态掩码报告DTC",
                [0x03] = "获取DTC快照标志",
                [0x04] = "通过DTC报告Snapshot记录",
                [0x06] = "通过DTC报告扩展数据记录",
                [0x0A] = "报告支持的DTC",
            }),
            [0x22] = new("Read Data By Identifier", new Dictionary<byte, string>()),
            [0x23] = new("Read Memory By Address", new Dictionary<byte, string>()),
            [0x27] = new("Security Access", new Dictionary<byte, string>()),
            [0x28] = new("Communication Control", new Dictionary<byte, string>()),
            [0x2E] = new("Write Data By Identifier", new Dictionary<byte, string>()),
            [0x2F] = new("Input Output Control By Identifier", new Dictionary<byte, string>
            {
                [0x03] = "短期调整",
            }),
            [0x31] = new("Routine Control", new Dictionary<byte, string>
            {
                [0x01] = "启动例程",
                [0x02] = "停止例程",
                [0x03] = "请求例程结果",
            }),
            [0x85] = new("Control DTC Setting", new Dictionary<byte, string>()),
            [0x34] = new("Request Download", new Dictionary<byte, string>()),
            [0x35] = new("Request Upload", new Dictionary<byte, string>()),
            [0x36] = new("Transfer Data", new Dictionary<byte, string>()),
            [0x37] = new("Request Transfer Exit", new Dictionary<byte, string>()),
            [0x87] = new("Link Control", new Dictionary<byte, string>
            {
                [0x01] = "固定参数验证模式切换",
                [0x02] = "特定参数验证模式切换",
                [0x03] = "切换模式",
            }),
        };
    }
}