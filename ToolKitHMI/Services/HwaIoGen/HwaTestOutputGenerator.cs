using System.Collections.Generic;
using System.Linq;
using System.Text;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// HWA_vTestOutput 函数生成器（测试端输出解包，从 g_u8_hwa_test_msg 设置输出）。
    /// PWM 成员：每成员占 1 字节（HWA_SetOutput 直接赋值）。
    /// 非 PWM 成员：按 GlobalIndex 位打包（8 个成员共享 1 字节），排在 PWM 段之后。
    /// PWM H-bridge 分组：if/else if/else 分支（TLE9210X_HIGH/LOW/HIGHZ）。
    /// 兼容 CAN/CANFD：g_u8_hwa_test_msg 按帧长分多数组，由 Msg() 助手翻译 byteIdx。
    /// </summary>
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

            // 把"原始字节索引 byteIdx"翻译为多数组访问表达式 g_u8_hwa_test_msg{frame}[{localByte}]
            string Msg(int byteIdx)
            {
                int frame = byteIdx / bytesPerFrame;
                int localByte = byteIdx % bytesPerFrame;
                return $"g_u8_hwa_test_msg{frame}[{localByte}]";
            }

            var sb = new StringBuilder();
            sb.AppendLine("void HWA_vTestOutput(void)");
            sb.AppendLine("{");

            // 按 IsPwm 分为两组（各自保留 GlobalIndex 顺序）
            var pwmMembers = members.Where(m => m.IsPwm).OrderBy(m => m.GlobalIndex).ToList();
            var nonPwmMembers = members.Where(m => !m.IsPwm).OrderBy(m => m.GlobalIndex).ToList();
            int totalPwmCount = pwmMembers.Count;

            // ── 构建 PWM H-bridge 分组 ──
            //    PWM 成员 → grpName 包含 "PWM" → 同 grpName 的非 PWM 成员（≥2 个为方向引脚对）
            var pwmGroups = new List<(EnumMemberModel pwm, List<EnumMemberModel> dirMembers, string grpName)>();
            foreach (var pwm in pwmMembers)
            {
                if (doutConfigByName.TryGetValue(pwm.MemberName, out var cfg) && cfg.IsPwmGroup)
                {
                    var dirMembers = nonPwmMembers
                        .Where(m => doutConfigByName.TryGetValue(m.MemberName, out var mg) && mg.GrpName == cfg.GrpName)
                        .OrderBy(m => m.GlobalIndex)
                        .ToList();
                    if (dirMembers.Count >= 2)
                        pwmGroups.Add((pwm, dirMembers, cfg.GrpName));
                }
            }

            var groupedNonPwmSet = new HashSet<EnumMemberModel>(pwmGroups.SelectMany(g => g.dirMembers));
            var groupedPwmSet = new HashSet<EnumMemberModel>(pwmGroups.Select(g => g.pwm));

            // ── 1. PWM H-bridge 分组：if / else if / else 分支格式 ──
            if (pwmGroups.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("    /* PWM H-bridge groups — direction-controlled via if/else branches */");
                foreach (var (pwm, dirMembers, grpName) in pwmGroups)
                {
                    int firstDirPos = nonPwmMembers.IndexOf(dirMembers[0]);
                    int ctrlByteIdx = totalPwmCount + firstDirPos / 8;
                    int startBit = firstDirPos % 8;
                    int pwmMsgIdx = pwmMembers.IndexOf(pwm);

                    for (int di = 0; di < dirMembers.Count; di++)
                    {
                        int bitShift = startBit + di;
                        int bitMask = 1 << bitShift;
                        string prefix = di == 0 ? "    if" : "    else if";

                        sb.AppendLine($"{prefix}(({Msg(ctrlByteIdx)}&0x{bitMask:X02})>>{bitShift})");
                        sb.AppendLine("    {");

                        string pwmLine = $"        HWA_SetOutput({pwm.MemberName}, {Msg(pwmMsgIdx)});";
                        sb.AppendLine(pwm.IsSelected ? pwmLine : "//" + pwmLine);

                        for (int dj = 0; dj < dirMembers.Count; dj++)
                        {
                            var d = dirMembers[dj];
                            string level = dj == di ? "TLE9210X_LOW" : "TLE9210X_HIGH";
                            string line = $"        HWA_SetOutput({d.MemberName}, {level});";
                            sb.AppendLine(d.IsSelected ? line : "//" + line);
                        }

                        sb.AppendLine("    }");
                    }

                    // else → 全部 HIGHZ（高阻 / 关断）
                    sb.AppendLine("    else");
                    sb.AppendLine("    {");
                    foreach (var d in dirMembers)
                    {
                        string line = $"        HWA_SetOutput({d.MemberName}, TLE9210X_HIGHZ);";
                        sb.AppendLine(d.IsSelected ? line : "//" + line);
                    }
                    sb.AppendLine("    }");
                    sb.AppendLine();
                }
            }

            // ── 2. 剩余 PWM 成员：每通道 1 字节（扁平格式） ──
            var remainingPwm = pwmMembers.Where(m => !groupedPwmSet.Contains(m)).ToList();
            if (remainingPwm.Any())
            {
                sb.AppendLine();
                sb.AppendLine("    /* PWM outputs — one byte per channel */");
                foreach (var m in remainingPwm)
                {
                    int idx = pwmMembers.IndexOf(m);
                    string line = $"    HWA_SetOutput({m.MemberName}, {Msg(idx)});";
                    sb.AppendLine(m.IsSelected ? line : "//" + line);
                }
            }

            // ── 3. 剩余非 PWM 成员：8 通道/字节位打包（扁平格式） ──
            var remainingNonPwmItems = nonPwmMembers
                .Select((m, pos) => new
                {
                    Member = m,
                    Pos = pos,
                    ByteIdx = totalPwmCount + pos / 8,
                    BitIdx = pos % 8
                })
                .Where(x => !groupedNonPwmSet.Contains(x.Member))
                .ToList();

            if (remainingNonPwmItems.Any())
            {
                sb.AppendLine();
                sb.AppendLine("    /* Digital outputs — 8 channels per byte (bit-packed) */");

                var byByte = remainingNonPwmItems
                    .GroupBy(x => x.ByteIdx)
                    .OrderBy(g => g.Key);

                foreach (var byteGroup in byByte)
                {
                    int msgIdx = byteGroup.Key;
                    sb.AppendLine();
                    foreach (var item in byteGroup)
                    {
                        int mask = 1 << item.BitIdx;
                        string line =
                            $"    HWA_SetOutput({item.Member.MemberName}, ({Msg(item.ByteIdx)}&0x{mask:X02})>>{item.BitIdx});";
                        sb.AppendLine(item.Member.IsSelected ? line : "//" + line);
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
