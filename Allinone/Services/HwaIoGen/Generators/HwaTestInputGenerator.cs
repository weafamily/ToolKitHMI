using System;
using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA_vTestInput 函数生成器（测试端输入打包，XOR 位打包格式）。
    /// 与 InputMonitor 布局一致，但使用 XOR（^=）而非 OR，数组名为 s_au8_inputData，
    /// 打包完成后通过 for 循环拷贝到全局数组 g_u8_intputDataN。
    /// 兼容 CAN（每 8 字节一数组）和 CANFD（每 64 字节一数组）。
    /// </summary>
    public sealed class HwaTestInputGenerator : IFunctionGenerator
    {
        public string FunctionName => "HWA_vTestInput";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => m.Category == MemberCategory.Input && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            const string arrayBase = "s_au8_inputData";
            const string getter = "HWA_GetInput";

            var members = ctx.AllMembers.Where(m => m.Category == MemberCategory.Input).ToList();

            int totalBytes = members.Count > 0 ? (members.Max(m => m.GlobalIndex) / 8 + 1) : 1;
            int bytesPerArray = ctx.Bus.BytesPerFrame;
            int arrayCount = (totalBytes + bytesPerArray - 1) / bytesPerArray;
            if (arrayCount < 1) arrayCount = 1;

            var sb = new StringBuilder();
            sb.AppendLine("void HWA_vTestInput(void)");
            sb.AppendLine("{");

            // 声明局部数组（={0} 编译期全零初始化）
            for (int i = 0; i < arrayCount; i++)
                sb.AppendLine($"    UINT8 {arrayBase}{i}[{bytesPerArray}]={{0}};");
            sb.AppendLine("    UINT8 i = 0;");
            sb.AppendLine();

            // memset 清零局部数组（冗余保护）
            for (int i = 0; i < arrayCount; i++)
                sb.AppendLine($"    (void) memset(s_au8_inputData{i}, 0x00, sizeof(s_au8_inputData{i}));");
            sb.AppendLine();

            // 逐数组生成 XOR 位打包
            for (int arrIdx = 0; arrIdx < arrayCount; arrIdx++)
            {
                string dataArr = $"{arrayBase}{arrIdx}";
                int arrStartByte = arrIdx * bytesPerArray;
                int arrEndByte = Math.Min(arrStartByte + bytesPerArray, totalBytes);

                var arrMembers = members
                    .Where(m => m.GlobalIndex / 8 >= arrStartByte && m.GlobalIndex / 8 < arrEndByte)
                    .OrderBy(m => m.GlobalIndex)
                    .ToList();

                int minByte = arrMembers.Count > 0 ? arrMembers.Min(m => m.GlobalIndex) / 8 : arrStartByte;
                int maxByte = arrMembers.Count > 0 ? arrMembers.Max(m => m.GlobalIndex) / 8 : arrStartByte;

                for (int absByte = minByte; absByte <= maxByte; absByte++)
                {
                    int localByte = absByte - arrStartByte;
                    if (localByte < 0 || localByte >= bytesPerArray) continue;

                    var byteMembers = arrMembers
                        .Where(m => m.GlobalIndex / 8 == absByte)
                        .OrderBy(m => m.GlobalIndex)
                        .ToList();

                    int alignWidth = byteMembers.Count > 0
                        ? byteMembers.Max(m => $"{getter}({m.MemberName})".Length)
                        : 0;

                    sb.AppendLine();
                    sb.AppendLine($"    // Byte {absByte}");
                    foreach (var m in byteMembers)
                    {
                        int bitIdx = m.GlobalIndex % 8;
                        string expr = $"{getter}({m.MemberName})".PadRight(alignWidth);
                        string line = $"    {dataArr}[{localByte}] ^=  {expr} << {bitIdx};";
                        sb.AppendLine(m.IsSelected ? line : "//" + line);
                    }
                }
            }

            // 拷贝到全局输入数组（拷贝格式由 IBusStrategy 决定）
            sb.AppendLine();
            ctx.Bus.AppendCopyToGlobalArrays(sb, "g_u8_intputData", arrayBase, arrayCount);

            sb.AppendLine();
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
