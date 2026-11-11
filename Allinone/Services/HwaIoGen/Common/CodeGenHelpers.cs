using System.Collections.Generic;
using System.Linq;
using System.Text;
using Allinone.Models;
using Allinone.Models.Hwa;

namespace Allinone.Services.HwaIoGen
{
    /// <summary>
    /// 代码生成共享静态工具方法 — 供各 IFunctionGenerator 实现和 ViewModel 预览共用。
    /// </summary>
    public static class CodeGenHelpers
    {
        /// <summary>
        /// Monitor 函数 → CAN ID 基址映射（不可变，防止外部修改）。
        /// InputMonitor=0x5FF，OutputMonitor=0x6FF，AdcMonitor=0x7FF。
        /// </summary>
        private static readonly IReadOnlyDictionary<string, int> s_canIdMap = new Dictionary<string, int>
        {
            { "InputMonitor", 0x5FF },
            { "OutputMonitor", 0x6FF },
            { "AdcMonitor", 0x7FF },
        };

        /// <summary>
        /// 根据函数名和帧序号计算 CAN ID（递减规则）。
        /// 帧 0 使用基址，后续帧逐帧递减：base, base-1, base-2, ...
        /// P2-9：下溢防护——帧号超过基址时钳制到 0（CAN ID 0 合法；
        /// 负值经 :X3 格式化会生成非法 C 代码）
        /// </summary>
        public static int GetMonitorCanId(string funcName, int frameIndex)
        {
            int baseId = s_canIdMap.TryGetValue(funcName, out var id) ? id : 0x5FF;
            int result = baseId - frameIndex;
            return result < 0 ? 0 : result;
        }

        /// <summary>
        /// AdcMonitor 帧序号 → 数组后缀：0-9 用数字字符，10-35 用 A-Z 字母。
        /// 与 Hwa_Io_Gen.c 中 s_au8_AdcData0..9, A..N 命名一致。
        /// 超过 36 帧时回退为数字后缀，避免生成非法 C 标识符字符。
        /// </summary>
        public static string AdcFrameSuffix(int frame)
        {
            if (frame < 10) return frame.ToString();
            if (frame < 36) return ((char)('A' + frame - 10)).ToString();
            return frame.ToString();
        }

        /// <summary>
        /// 构建 getter 表达式。
        /// normalized=false：getter(MemberName)；
        /// normalized=true（Output 已知 outputType 类型）：((getter(MemberName)&gt;0)?1:0)。
        /// </summary>
        public static string GetGetterExpr(string memberName, string getter, bool normalized)
            => normalized ? $"(({getter}({memberName})>0)?1:0)" : $"{getter}({memberName})";

        /// <summary>
        /// 构建 H 桥成员的 getter 表达式：<c>(状态&gt;0 &amp;&amp; 状态!=TLE9210X_HIGHZ)?1:0</c>。
        /// 状态取值 TLE9210X_LOW(0) / HIGH(1) / CTRLZ(3) / HIGHZ(255)：LOW=0、HIGHZ=255 → 0，
        /// HIGH=1 与 CTRLZ=3 → 1（生成代码只下发 LOW/HIGH/HIGHZ，CTRLZ 不会出现）。
        /// 不能只用 <c>&gt;0</c>——HIGHZ(255) 会被误判为有输出。
        /// </summary>
        public static string GetHBridgeGetterExpr(string memberName, string getter)
            => $"(({getter}({memberName})>0 && ({getter}({memberName})!=TLE9210X_HIGHZ))?1:0)";

        /// <summary>
        /// 按成员属性构建 getter 表达式：H 桥成员 → &gt;0 且非 HIGHZ 记为 1；其余按 outputType 归一化。
        /// </summary>
        public static string GetGetterExpr(EnumMemberModel member, string getter)
            => member.IsHBridgeMember
                ? GetHBridgeGetterExpr(member.MemberName, getter)
                : GetGetterExpr(member.MemberName, getter, ShouldNormalizeGetter(member));

        /// <summary>
        /// 成员 → 是否使用归一化 getter 形态。
        /// 依据 DOUT 配置的 outputType 归类（<see cref="OutputTypeClassifier"/>）；
        /// Input 成员 OutputTypeKind 恒为 Unknown 且 IsPwm=false，故恒为 false（保持裸调用）。
        /// </summary>
        public static bool ShouldNormalizeGetter(EnumMemberModel member)
            => OutputTypeClassifier.UsesNormalizedGetter(member.OutputTypeKind, member.IsPwm);

        /// <summary>
        /// 生成单个位打包成员行（带 &lt;&lt; 对齐）。
        /// 格式：    s_au8_inputData0[byteIdx] |=  HWA_GetInput(MEMBER)          &lt;&lt; bitIdx;
        /// alignWidth 为 getter 表达式部分的目标宽度，用 PadRight 填充使同字节块内 &lt;&lt; 对齐。
        /// normalized=true 时生成三元格式 ((HWA_GetOutputStatus(MEMBER)&gt;0)?1:0)。
        /// </summary>
        public static string BuildBitPackLine(string memberName, int byteIdx, int bitIdx,
            string dataArray, string getter, int alignWidth, bool normalized = false)
        {
            string getterExpr = GetGetterExpr(memberName, getter, normalized);
            string padded = getterExpr.PadRight(alignWidth);
            return $"    {dataArray}[{byteIdx}] |=  {padded} << {bitIdx};";
        }

        /// <summary>
        /// 按成员生成位打包行（H 桥成员 &gt;0 且非 HIGHZ 记为 1，其余按 outputType 归一化）。
        /// </summary>
        public static string BuildBitPackLine(EnumMemberModel member, int byteIdx, int bitIdx,
            string dataArray, string getter, int alignWidth)
        {
            string padded = GetGetterExpr(member, getter).PadRight(alignWidth);
            return $"    {dataArray}[{byteIdx}] |=  {padded} << {bitIdx};";
        }

        /// <summary>
        /// 按字节块逐位输出位打包行（带 &lt;&lt; 对齐），未勾选成员以注释保留位序。
        /// arrayIdxOffset=该数组在全帧中的起始字节偏移，bytesPerArray=该数组容量，
        /// arrayNameOverride=显式数组名（为 null 时用 {arrayBase}0）。
        /// </summary>
        public static void AppendBitPackBytes(StringBuilder sb, List<EnumMemberModel> members,
            string arrayBase, string getter, int arrayIdxOffset, int bytesPerArray,
            string? arrayNameOverride = null)
        {
            string dataArray = arrayNameOverride ?? $"{arrayBase}0";

            int minByte = members.Count > 0 ? members.Min(m => m.GlobalIndex) / 8 : arrayIdxOffset;
            int maxByte = members.Count > 0 ? members.Max(m => m.GlobalIndex) / 8 : arrayIdxOffset;

            for (int absByte = minByte; absByte <= maxByte; absByte++)
            {
                int localByte = absByte - arrayIdxOffset;
                if (localByte < 0 || localByte >= bytesPerArray) continue;

                sb.AppendLine();
                sb.AppendLine($"    //Byte {absByte}");
                var byteMembers = members
                    .Where(m => m.GlobalIndex / 8 == absByte)
                    .OrderBy(m => m.GlobalIndex)
                    .ToList();

                int alignWidth = byteMembers.Count > 0
                    ? byteMembers.Max(m => GetGetterExpr(m, getter).Length)
                    : 0;

                foreach (var m in byteMembers)
                {
                    int bitIdx = m.GlobalIndex % 8;
                    string line = BuildBitPackLine(m, localByte, bitIdx, dataArray, getter, alignWidth);
                    sb.AppendLine(m.IsSelected ? line : "//" + line);
                }
            }
        }
    }
}
