using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// 全局缓冲声明生成器 — 在生成代码顶部输出 g_u8_intputDataN / g_u8_hwa_test_msgN 声明。
    /// 按 CAN/CANFD 帧长（8/64）自动计算数组数量与每个数组的大小：
    /// Input 按 GlobalIndex 位打包占用估算；Output 由 <see cref="OutputLayoutPlanner"/> 单点规划取真实占用字节数。
    /// </summary>
    public sealed class GlobalDeclarationsGenerator : IFunctionGenerator
    {
        public string FunctionName => "GlobalDeclarations";

        public bool ShouldGenerate(GenerationContext ctx) => true;

        public string Generate(GenerationContext ctx)
        {
            int bytesPerFrame = ctx.Bus.BytesPerFrame;

            // Input 缓冲：按 GlobalIndex 位打包后实际占用字节数
            var inputMembers = ctx.AllMembers.Where(m => m.Category == MemberCategory.Input).ToList();
            int inputTotalBytes = inputMembers.Count > 0
                ? (inputMembers.Max(m => m.GlobalIndex) / 8 + 1) : 0;
            int inputArrayCount = inputTotalBytes > 0
                ? (inputTotalBytes + bytesPerFrame - 1) / bytesPerFrame : 1;

            // Output 缓冲：布局与 HWA_vTestOutput 生成器同源（OutputLayoutPlanner 单点规划），
            // 取真实占用字节数——含 PWM 通道字节强对齐丢弃的半字节，避免交错场景欠分配数组
            var outputMembers = ctx.AllMembers.Where(m => m.Category == MemberCategory.Output).ToList();
            var outputLayout = OutputLayoutPlanner.Plan(outputMembers, ctx.DoutConfigByName, bytesPerFrame);
            int outputArrayCount = outputLayout.FrameCount;

            var sb = new StringBuilder();
            sb.AppendLine("// === Global buffers (auto-generated, sized by CAN/CANFD frame length) ===");
            sb.AppendLine($"// Frame length: {ctx.Bus.FrameLengthLabel}");

            for (int i = 0; i < inputArrayCount; i++)
                sb.AppendLine($"UINT8 g_u8_intputData{i}[{bytesPerFrame}] = {{0}};");

            for (int i = 0; i < outputArrayCount; i++)
                sb.AppendLine($"UINT8 g_u8_hwa_test_msg{i}[{bytesPerFrame}] = {{0}};");

            sb.AppendLine();
            return sb.ToString();
        }
    }
}
