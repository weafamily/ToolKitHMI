using System.Collections.Generic;
using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    public sealed class HwaTestOutputGenerator : IFunctionGenerator
    {
        public string FunctionName => "HWA_vTestOutput";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => m.Category == MemberCategory.Output && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            var members = ctx.AllMembers.Where(m => m.Category == MemberCategory.Output).ToList();
            var doutConfigByName = ctx.DoutConfigByName;
            int bytesPerFrame = ctx.Bus.BytesPerFrame;

            string Msg(int byteIdx)
            {
                int frame = byteIdx / bytesPerFrame;
                int localByte = byteIdx % bytesPerFrame;
                return $"g_u8_hwa_test_msg{frame}[{localByte}]";
            }

            var sb = new StringBuilder();
            sb.AppendLine("void HWA_vTestOutput(void)");
            sb.AppendLine("{");

            var pwmGrpMembers = new Dictionary<string, List<EnumMemberModel>>();
            foreach (var m in members)
            {
                if (doutConfigByName.TryGetValue(m.MemberName, out var cfg) && cfg.IsPwmGroup)
                {
                    if (!pwmGrpMembers.ContainsKey(cfg.GrpName))
                        pwmGrpMembers[cfg.GrpName] = new List<EnumMemberModel>();
                    pwmGrpMembers[cfg.GrpName].Add(m);
                }
            }

            var hBridgeGroups = new List<(string grpName, List<EnumMemberModel> dirMembers)>();
            foreach (var (grpName, membersList) in pwmGrpMembers)
            {
                var sorted = membersList.OrderBy(m => m.GlobalIndex).ToList();
                for (int i = 0; i < sorted.Count; i += 2)
                {
                    if (i + 1 < sorted.Count)
                        hBridgeGroups.Add((grpName, new List<EnumMemberModel> { sorted[i], sorted[i + 1] }));
                }
            }

            hBridgeGroups.Sort((a, b) => a.dirMembers[0].GlobalIndex.CompareTo(b.dirMembers[0].GlobalIndex));

            var hBridgeMembers = new HashSet<EnumMemberModel>(hBridgeGroups.SelectMany(g => g.dirMembers));
            var generatedGroups = new HashSet<int>();

            var allMembersOrdered = members.OrderBy(m => m.GlobalIndex).ToList();

            bool firstSection = true;
            int currentByteIdx = 0;
            int currentBitIdx = 0;

            foreach (var m in allMembersOrdered)
            {
                if (hBridgeMembers.Contains(m))
                {
                    var groupIdx = hBridgeGroups.FindIndex(g => g.dirMembers.Contains(m));
                    if (groupIdx >= 0 && !generatedGroups.Contains(groupIdx))
                    {
                        generatedGroups.Add(groupIdx);
                        var (grpName, dirMembers) = hBridgeGroups[groupIdx];

                        if (!firstSection) sb.AppendLine();
                        firstSection = false;

                        sb.AppendLine("    /* PWM H-bridge group */");

                        if (currentBitIdx > 6)
                        {
                            currentByteIdx++;
                            currentBitIdx = 0;
                        }

                        int bit0Byte = currentByteIdx;
                        int bit0Bit = currentBitIdx;
                        int bit0Mask = 1 << bit0Bit;

                        int bit1Byte = currentByteIdx;
                        int bit1Bit = currentBitIdx + 1;
                        int bit1Mask = 1 << bit1Bit;

                        sb.AppendLine($"    if(({Msg(bit0Byte)}&0x{bit0Mask:X02})>>{bit0Bit})");
                        sb.AppendLine("    {");
                        for (int di = 0; di < dirMembers.Count; di++)
                        {
                            var d = dirMembers[di];
                            string level = di == 0 ? "TLE9210X_LOW" : "TLE9210X_HIGH";
                            string line = $"        HWA_SetOutput({d.MemberName}, {level});";
                            sb.AppendLine(d.IsSelected ? line : "//" + line);
                        }
                        sb.AppendLine("    }");

                        sb.AppendLine($"    else if(({Msg(bit1Byte)}&0x{bit1Mask:X02})>>{bit1Bit})");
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

                        currentBitIdx += 2;
                        if (currentBitIdx >= 8)
                        {
                            currentByteIdx++;
                            currentBitIdx = 0;
                        }
                    }
                }
                else if (m.IsPwm)
                {
                    if (!firstSection) sb.AppendLine();
                    firstSection = false;

                    sb.AppendLine("    /* PWM channel output */");
                    
                    if (currentBitIdx > 0)
                    {
                        currentByteIdx++;
                        currentBitIdx = 0;
                    }

                    string line = $"    HWA_SetOutput({m.MemberName}, {Msg(currentByteIdx)});";
                    sb.AppendLine(m.IsSelected ? line : "//" + line);

                    currentByteIdx++;
                    currentBitIdx = 0;
                }
                else
                {
                    if (!firstSection) sb.AppendLine();
                    firstSection = false;

                    sb.AppendLine("    /* Digital output (bit-packed) */");
                    int mask = 1 << currentBitIdx;
                    string line = $"    HWA_SetOutput({m.MemberName}, ({Msg(currentByteIdx)}&0x{mask:X02})>>{currentBitIdx});";
                    sb.AppendLine(m.IsSelected ? line : "//" + line);

                    currentBitIdx++;
                    if (currentBitIdx >= 8)
                    {
                        currentByteIdx++;
                        currentBitIdx = 0;
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
