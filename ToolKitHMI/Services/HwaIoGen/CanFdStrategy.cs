using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// CANFD 总线策略 — 每帧 64 字节，CANIF_FD_FLAG 标志，拷贝循环每数组独立。
    /// </summary>
    public sealed class CanFdStrategy : IBusStrategy
    {
        public int BytesPerFrame => 64;
        public string CanIdFlagSuffix => " | CANIF_FD_FLAG";
        public string TypeName => "CANFD";
        public string FrameLengthLabel => "CANFD 64B";

        public string RxPduIdExpr(int id) => $"(0x{id:X3} | CANIF_FD_FLAG)";

        public void AppendCopyToGlobalArrays(StringBuilder sb, string globalPrefix, string localPrefix, int arrayCount)
        {
            // CANFD 模式：每个数组独立的 for 循环
            for (int arrIdx = 0; arrIdx < arrayCount; arrIdx++)
            {
                sb.AppendLine($"    for(i = 0; i < {BytesPerFrame}; i++)");
                sb.AppendLine("    {");
                sb.AppendLine($"        {globalPrefix}{arrIdx}[i] = {localPrefix}{arrIdx}[i];");
                sb.AppendLine("    }");
                if (arrIdx < arrayCount - 1) sb.AppendLine();
            }
        }
    }
}
