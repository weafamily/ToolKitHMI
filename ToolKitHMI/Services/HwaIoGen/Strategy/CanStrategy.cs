using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ToolKitHMI.Services.HwaIoGen
{
    /// <summary>
    /// CAN 总线策略 — 每帧 8 字节，无 CANIF_FD_FLAG，拷贝循环合并所有数组。
    /// </summary>
    public sealed class CanStrategy : IBusStrategy
    {
        public int BytesPerFrame => 8;
        public string CanIdFlagSuffix => "";
        public string TypeName => "CAN";
        public string FrameLengthLabel => "CAN 8B";

        public string RxPduIdExpr(int id) => $"0x{id:X3}";

        public void AppendCopyToGlobalArrays(StringBuilder sb, string globalPrefix, string localPrefix, int arrayCount)
        {
            // CAN 模式：所有数组共用一个 for 循环（每迭代复制全部数组的一字节）
            sb.AppendLine($"    for(i = 0; i < {BytesPerFrame}; i++)");
            sb.AppendLine("    {");
            for (int arrIdx = 0; arrIdx < arrayCount; arrIdx++)
                sb.AppendLine($"        {globalPrefix}{arrIdx}[i] = {localPrefix}{arrIdx}[i];");
            sb.AppendLine("    }");
        }
    }
}
