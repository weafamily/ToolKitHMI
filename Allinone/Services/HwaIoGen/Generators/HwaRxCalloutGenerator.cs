using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// HWA_IO_Test_Message_Received_Callout 函数生成器（CAN 接收回调）。
    /// 接收测试工具发送的输出控制命令，按 CanRxPduId 路由到 g_u8_hwa_test_msgN 对应数组。
    ///   - CAN   模式：每帧 8 字节，CanRxPduId 基址可配置（默认 0x5F0）恒递增
    ///   - CANFD 模式：每帧 64 字节，同上，带 CANIF_FD_FLAG
    /// </summary>
    public sealed class HwaRxCalloutGenerator : IFunctionGenerator
    {
        public string FunctionName => "HWA_IO_Test_Message_Received_Callout";

        public bool ShouldGenerate(GenerationContext ctx) =>
            ctx.AllMembers.Any(m => m.Category == MemberCategory.Output && m.IsSelected);

        public string Generate(GenerationContext ctx)
        {
            var members = ctx.AllMembers.Where(m => m.Category == MemberCategory.Output).ToList();

            // 计算 g_u8_hwa_test_msgN 实际占用字节数（与 GlobalDeclarationsGenerator 一致）
            var pwmMembers = members.Where(m => m.IsPwm).ToList();
            var nonPwmMembers = members.Where(m => !m.IsPwm).ToList();
            int totalBytes = pwmMembers.Count + (nonPwmMembers.Count + 7) / 8;
            if (totalBytes < 1) totalBytes = 1;

            int bytesPerFrame = ctx.Bus.BytesPerFrame;
            int frameCount = (totalBytes + bytesPerFrame - 1) / bytesPerFrame;
            if (frameCount < 1) frameCount = 1;

            var sb = new StringBuilder();
            sb.AppendLine("void HWA_IO_Test_Message_Received_Callout(Can_IdType CanRxPduId, Can_DataPtrType PduInfoPtr, UINT8 DataLength)");
            sb.AppendLine("{");
            sb.AppendLine("#ifdef IO_TEST");
            sb.AppendLine();

            for (int f = 0; f < frameCount; f++)
            {
                // 基址来自 GenerationContext.CanIdConfig（可配置，默认 0x5F0），帧序号恒递增
                int rxPduId = ctx.GetRxCalloutPduId(f);

                // 接收回调 PduId 表达式由总线策略决定（CANFD 需带 CANIF_FD_FLAG）
                string idExpr = ctx.Bus.RxPduIdExpr(rxPduId);
                sb.AppendLine($"    if((CanRxPduId == {idExpr}) && (DataLength == {bytesPerFrame}))//{ctx.Bus.TypeName}");
                sb.AppendLine("    {");
                // 多数组：每帧直接 memcpy 到对应 g_u8_hwa_test_msgN
                sb.AppendLine($"        memcpy(g_u8_hwa_test_msg{f}, PduInfoPtr, DataLength);");
                sb.AppendLine("    }");
                if (f < frameCount - 1) sb.AppendLine();
            }

            sb.AppendLine();
            sb.AppendLine("#endif");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
