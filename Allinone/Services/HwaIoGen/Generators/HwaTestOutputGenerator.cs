using System.Collections.Generic;
using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// <c>HWA_vTestOutput</c> 函数生成器。
    /// 布局（成员形态、字节/位偏移、H 桥分组）全部来自 <see cref="OutputLayoutPlanner"/> 单点规划结果，
    /// 本生成器只负责按形态渲染代码文本，不再自行推进光标或用 <c>IsPwm</c> 启发式重推布局。
    /// </summary>
    public sealed class HwaTestOutputGenerator : IFunctionGenerator
    {
        public string FunctionName => "HWA_vTestOutput";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => m.Category == MemberCategory.Output && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            var members = ctx.AllMembers.Where(m => m.Category == MemberCategory.Output).ToList();
            int bytesPerFrame = ctx.Bus.BytesPerFrame;

            var plan = OutputLayoutPlanner.Plan(members, ctx.DoutConfigByName, bytesPerFrame);

            var memberByName = new Dictionary<string, EnumMemberModel>();
            foreach (var m in members)
                memberByName[m.MemberName] = m;

            string Msg(int byteIdx)
            {
                int frame = byteIdx / bytesPerFrame;
                int localByte = byteIdx % bytesPerFrame;
                return $"g_u8_hwa_test_msg{frame}[{localByte}]";
            }

            var sb = new StringBuilder();
            sb.AppendLine("void HWA_vTestOutput(void)");
            sb.AppendLine("{");

            bool firstSection = true;
            var generatedGroups = new HashSet<int>();

            foreach (var entry in plan.Entries)
            {
                bool isSelected = memberByName[entry.MemberName].IsSelected;

                switch (entry.Form)
                {
                    case OutputLayoutForm.HBridge:
                        // 组位置由组首成员一次性渲染，后续成员跳过
                        if (!generatedGroups.Add(entry.GroupIndex)) continue;

                        var group = plan.HBridgeGroups[entry.GroupIndex];
                        var dirMembers = group.MemberNames
                            .Select(name => memberByName[name])
                            .ToList();

                        if (!firstSection) sb.AppendLine();
                        firstSection = false;

                        sb.AppendLine("    /* PWM H-bridge group */");

                        int bit0Mask = 1 << group.BitIdx;
                        int bit1Bit = group.BitIdx + 1;
                        int bit1Mask = 1 << bit1Bit;

                        sb.AppendLine($"    if(({Msg(group.ByteIdx)}&0x{bit0Mask:X02})>>{group.BitIdx})");
                        sb.AppendLine("    {");
                        for (int di = 0; di < dirMembers.Count; di++)
                        {
                            var d = dirMembers[di];
                            string level = di == 0 ? "TLE9210X_LOW" : "TLE9210X_HIGH";
                            string line = $"        HWA_SetOutput({d.MemberName}, {level});";
                            sb.AppendLine(d.IsSelected ? line : "//" + line);
                        }
                        sb.AppendLine("    }");

                        sb.AppendLine($"    else if(({Msg(group.ByteIdx)}&0x{bit1Mask:X02})>>{bit1Bit})");
                        sb.AppendLine("    {");
                        for (int di = dirMembers.Count - 1; di >= 0; di--)
                        {
                            var d = dirMembers[di];
                            string level = di == 0 ? "TLE9210X_HIGH" : "TLE9210X_LOW";
                            string line = $"        HWA_SetOutput({d.MemberName}, {level});";
                            sb.AppendLine(d.IsSelected ? line : "//" + line);
                        }
                        sb.AppendLine("    }");

                        sb.AppendLine("    else");
                        sb.AppendLine("    {");
                        foreach (var d in dirMembers)
                        {
                            string line = $"        HWA_SetOutput({d.MemberName}, TLE9210X_HIGHZ);";
                            sb.AppendLine(d.IsSelected ? line : "//" + line);
                        }
                        sb.AppendLine("    }");
                        break;

                    case OutputLayoutForm.PwmChannel:
                        if (!firstSection) sb.AppendLine();
                        firstSection = false;

                        sb.AppendLine("    /* PWM channel output */");

                        string pwmLine = $"    HWA_SetOutput({entry.MemberName}, {Msg(entry.ByteIdx)});";
                        sb.AppendLine(isSelected ? pwmLine : "//" + pwmLine);
                        break;

                    default:
                        if (!firstSection) sb.AppendLine();
                        firstSection = false;

                        sb.AppendLine("    /* Digital output (bit-packed) */");
                        int mask = 1 << entry.BitIdx;
                        string digitalLine =
                            $"    HWA_SetOutput({entry.MemberName}, ({Msg(entry.ByteIdx)}&0x{mask:X02})>>{entry.BitIdx});";
                        sb.AppendLine(isSelected ? digitalLine : "//" + digitalLine);
                        break;
                }
            }

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}