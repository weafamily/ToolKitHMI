using System.Linq;
using System.Text;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// AdcMonitor 函数生成器。
    /// AN_MCU_ENUM 成员每成员 1 字节槽，AN_MUX_ENUM 成员每成员 8 通道槽。
    /// 按总线帧长（CAN=8 / CANFD=64）分帧，每帧独立数组 + CAN 发送块。
    /// MCU 段在前，MUX 段在后；帧末不足 slot 用 0x00 填充。
    /// </summary>
    public sealed class AdcMonitorGenerator : IFunctionGenerator
    {
        public string FunctionName => "AdcMonitor";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => (m.Category == MemberCategory.AdcMcu || m.Category == MemberCategory.AdcMux) && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            var mcuMembers = ctx.AllMembers.Where(m => m.Category == MemberCategory.AdcMcu).ToList();
            var muxMembers = ctx.AllMembers.Where(m => m.Category == MemberCategory.AdcMux).ToList();

            // 1. 构建槽位列表：每槽 = (代码表达式, 是否勾选)
            //    MCU 成员 → 1 槽；MUX 成员 → 8 槽（MUX_CH0..MUX_CH7）
            var slots = new System.Collections.Generic.List<(string expr, bool selected)>();
            foreach (var m in mcuMembers.OrderBy(m => m.GlobalIndex))
                slots.Add(($"HWA_GetAnalogMcuData({m.MemberName})", m.IsSelected));

            string[] muxChannels = { "MUX_CH0","MUX_CH1","MUX_CH2","MUX_CH3","MUX_CH4","MUX_CH5","MUX_CH6","MUX_CH7" };
            foreach (var m in muxMembers.OrderBy(m => m.GlobalIndex))
                foreach (var ch in muxChannels)
                    slots.Add(($"HWA_GetAnalogMuxData({m.MemberName},{ch})", m.IsSelected));

            int totalSlots = slots.Count;
            int slotsPerFrame = ctx.Bus.BytesPerFrame;

            var sb = new StringBuilder();
            sb.AppendLine("void AdcMonitor(void)");
            sb.AppendLine("{");

            int frameCount = (totalSlots + slotsPerFrame - 1) / slotsPerFrame;
            if (frameCount == 0) frameCount = 1;

            // 声明所有数组
            for (int f = 0; f < frameCount; f++)
                sb.AppendLine($"    UINT8 s_au8_AdcData{CodeGenHelpers.AdcFrameSuffix(f)}[{slotsPerFrame}]={{0}};");
            sb.AppendLine();

            // memset 清零局部数组
            for (int f = 0; f < frameCount; f++)
            {
                string arrName = $"s_au8_AdcData{CodeGenHelpers.AdcFrameSuffix(f)}";
                sb.AppendLine($"    (void) memset({arrName}, 0x00, sizeof({arrName}));");
            }
            sb.AppendLine();

            sb.AppendLine("    Can_PduType s_pduInfo;    ");
            sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

            // 逐帧生成：含数组赋值 + CAN 发送块
            for (int f = 0; f < frameCount; f++)
            {
                string arrName = $"s_au8_AdcData{CodeGenHelpers.AdcFrameSuffix(f)}";
                int frameStart = f * slotsPerFrame;

                sb.AppendLine();
                for (int s = 0; s < slotsPerFrame; s++)
                {
                    int idx = frameStart + s;
                    if (idx < totalSlots)
                    {
                        var (expr, sel) = slots[idx];
                        string line = $"    {arrName}[{s}] = {expr};";
                        sb.AppendLine(sel ? line : "//" + line);
                    }
                    else
                    {
                        // 帧末不足 slot 用 0x00 填充
                        sb.AppendLine($"    {arrName}[{s}] = 0x00;");
                    }
                }

                sb.AppendLine();
                sb.AppendLine($"    s_pduInfo.sdu = {arrName};");
                sb.AppendLine($"    s_pduInfo.length = sizeof({arrName});");
                sb.AppendLine($"    s_pduInfo.id = 0x{ctx.GetMonitorCanId("AdcMonitor", f):X3}{ctx.Bus.CanIdFlagSuffix};");
                sb.AppendLine();
                sb.AppendLine("    HWATESTMSG_TRANSMIT_FN(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
            }

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
