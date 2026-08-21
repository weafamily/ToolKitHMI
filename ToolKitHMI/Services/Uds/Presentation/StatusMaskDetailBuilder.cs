using System.Collections.Generic;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Common;

namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>StatusMask 条目：0x19 非 0x0A 子功能请求时按状态掩码输出。</summary>
    internal sealed class StatusMaskDetailBuilder : IUdsLogDetailBuilder
    {
        public LogDetailItem? Build(UdsLogEntry entry)
        {
            var reqUds = UdsMessageFormatter.StripIsoTpPci(UdsMessageFormatter.HexDisplayToBytes(entry.RequestData));
            if (reqUds.Length < 3 || reqUds[0] != 0x19) return null;

            byte subFn = reqUds[1];
            if (subFn == 0x0A) return null;

            byte statusMask = reqUds[2];

            var maskDesc = new List<string>();
            if ((statusMask & 0x01) != 0) maskDesc.Add("Bit0: TestFailed(当前确认故障)");
            if ((statusMask & 0x02) != 0) maskDesc.Add("Bit1: TestFailedThisOperationCycle(本循环测试失败)");
            if ((statusMask & 0x04) != 0) maskDesc.Add("Bit2: PendingDTC(待定故障)");
            if ((statusMask & 0x08) != 0) maskDesc.Add("Bit3: ConfirmedDTC(已确认故障/历史故障)");
            if ((statusMask & 0x10) != 0) maskDesc.Add("Bit4: TestNotCompletedSinceLastClear(清除后未完成测试)");
            if ((statusMask & 0x20) != 0) maskDesc.Add("Bit5: TestFailedSinceLastClear(清除后测试失败)");
            if ((statusMask & 0x40) != 0) maskDesc.Add("Bit6: TestNotCompletedThisOperationCycle(本循环未完成测试)");
            if ((statusMask & 0x80) != 0) maskDesc.Add("Bit7: WarningIndicatorRequested(请求警告指示)");

            if (maskDesc.Count == 0)
                maskDesc.Add("无匹配状态统计所有DTC");

            return new LogDetailItem { Label = "StatusMask", Value = $"0x{statusMask:X2} ({string.Join(" | ", maskDesc)})" };
        }
    }
}
