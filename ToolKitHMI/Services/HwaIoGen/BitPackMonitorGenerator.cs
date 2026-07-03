using System;
using System.Linq;
using System.Text;
using ToolKitHMI.Globals;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// InputMonitor / OutputMonitor 函数生成器（位打包格式）。
    /// 成员按 GlobalIndex 连续打包进 UINT8 数组（CAN=[8] / CANFD=[64]），
    /// 多帧时按帧长切分为多数组，每帧独立 CAN 发送块。
    /// byteIdx = GlobalIndex / 8，bitIdx = GlobalIndex % 8。
    /// </summary>
    public sealed class BitPackMonitorGenerator : IFunctionGenerator
    {
        private readonly MemberCategory _category;

        /// <param name="category">MemberCategory.Input 或 MemberCategory.Output</param>
        public BitPackMonitorGenerator(MemberCategory category)
        {
            _category = category;
        }

        public string FunctionName => _category == MemberCategory.Input ? "InputMonitor" : "OutputMonitor";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => m.Category == _category && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            bool isInput = _category == MemberCategory.Input;
            string funcName = FunctionName;
            string arrayBase = isInput ? "s_au8_inputData" : "s_au8_outputData";
            string getter = isInput ? "HWA_GetInput" : "HWA_GetOutputStatus";
            int canIdBase = CodeGenHelpers.CanIdMap[funcName];
            int bytesPerFrame = ctx.Bus.BytesPerFrame;

            var members = ctx.AllMembers.Where(m => m.Category == _category).ToList();

            var sb = new StringBuilder();
            sb.AppendLine($"void {funcName}(void)");
            sb.AppendLine("{");

            // 计算实际使用的字节数（最后一个成员所在字节 +1，至少 1）
            int totalBytes = members.Count > 0 ? (members.Max(m => m.GlobalIndex) / 8 + 1) : 1;
            int frameCount = (totalBytes + bytesPerFrame - 1) / bytesPerFrame;
            if (frameCount < 1) frameCount = 1;

            // 声明所有数组
            for (int f = 0; f < frameCount; f++)
                sb.AppendLine($"    UINT8 {arrayBase}{f}[{bytesPerFrame}]={{0}};");
            sb.AppendLine();

            // memset 清零局部数组（运行时双保险）
            for (int f = 0; f < frameCount; f++)
                sb.AppendLine($"    (void) memset({arrayBase}{f}, 0x00, sizeof({arrayBase}{f}));");
            sb.AppendLine();

            sb.AppendLine("    Can_PduType s_pduInfo;    ");
            sb.AppendLine("    s_pduInfo.swPduHandle = 0;");

            // 每帧生成位打包 + 独立 CAN 发送块
            for (int f = 0; f < frameCount; f++)
            {
                string dataArray = $"{arrayBase}{f}";
                int frameStartByte = f * bytesPerFrame;
                int frameEndByte = Math.Min(frameStartByte + bytesPerFrame, totalBytes);

                var frameMembers = members
                    .Where(m => m.GlobalIndex / 8 >= frameStartByte && m.GlobalIndex / 8 < frameEndByte)
                    .OrderBy(m => m.GlobalIndex)
                    .ToList();

                sb.AppendLine();
                sb.AppendLine($"    //Frame {f}");
                CodeGenHelpers.AppendBitPackBytes(sb, frameMembers, arrayBase, getter,
                    arrayIdxOffset: frameStartByte, bytesPerArray: bytesPerFrame, arrayNameOverride: dataArray);

                sb.AppendLine();
                sb.AppendLine($"    s_pduInfo.sdu = {dataArray};");
                // sizeof 作用于局部数组名（非指针），返回完整数组字节数
                sb.AppendLine($"    s_pduInfo.length = sizeof({dataArray});");
                sb.AppendLine($"    s_pduInfo.id = 0x{canIdBase - f:X3}{ctx.Bus.CanIdFlagSuffix};");
                sb.AppendLine();
                sb.AppendLine("    HWATESTMSG_TRANSMIT_FN(s_pduInfo.id, s_pduInfo.sdu, s_pduInfo.length);");
                sb.AppendLine("    ");
            }

            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
