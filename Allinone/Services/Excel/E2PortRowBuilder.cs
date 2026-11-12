using System.Text;
using Allinone.Services.Excel.Common;

namespace Allinone.Services.Excel
{
    /// <summary>
    /// E2 端口行构建器（实现 <see cref="IE2PortRowBuilder"/>）。
    /// </summary>
    public sealed class E2PortRowBuilder : IE2PortRowBuilder
    {
        public List<E2PortRow> BuildWithPreviousExport(
            IReadOnlyList<SignalRecord> records,
            IReadOnlyList<PreviousE2Row>? prevRows,
            Dictionary<string, RteStructInfo>? rteTypeDict,
            out int placeholderCount,
            out int newCount)
        {
            // 当前输入的配对组（按 records 出现顺序），并建立 WRITE_PORT -> group 索引
            var orderedCurrent = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Group: g, WritePort: g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty))
                .Where(x => !string.IsNullOrEmpty(x.WritePort))
                .ToList();

            var currentByWritePort = new Dictionary<string, IGrouping<string, SignalRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in orderedCurrent)
            {
                if (!currentByWritePort.ContainsKey(x.WritePort))
                    currentByWritePort[x.WritePort] = x.Group;
            }

            var rows = new List<E2PortRow>();
            var remaining = new HashSet<string>(currentByWritePort.Keys, StringComparer.OrdinalIgnoreCase);
            placeholderCount = 0;
            newCount = 0;

            if (prevRows != null && prevRows.Count > 0)
            {
                foreach (var prev in prevRows)
                {
                    if (string.IsNullOrEmpty(prev.SwcE2WritePort))
                        continue;

                    if (currentByWritePort.TryGetValue(prev.SwcE2WritePort, out var currentGroup))
                    {
                        // 已有组刷新：以最新输入为准，Rte_Type.h 未命中时才沿用上次导出的派生列
                        rows.Add(BuildRefreshedRow(currentGroup, rteTypeDict, prev));
                        remaining.Remove(prev.SwcE2WritePort);
                    }
                    else
                    {
                        rows.Add(BuildPlaceholderRow(prev, isPlaceholder: true));
                        placeholderCount++;
                    }
                }

                var newGroups = orderedCurrent
                    .Where(x => remaining.Contains(x.WritePort))
                    .OrderBy(x => x.Group.Key, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                newCount = newGroups.Count;
                foreach (var x in newGroups)
                    rows.Add(BuildE2PortRowFromGroup(x.Group, rteTypeDict));
            }
            else
            {
                foreach (var x in orderedCurrent)
                    rows.Add(BuildE2PortRowFromGroup(x.Group, rteTypeDict));
            }

            // 重新编号
            for (int i = 0; i < rows.Count; i++)
                rows[i].No = i + 1;

            return rows;
        }

        /// <summary>从当前输入的一个配对组构建 E2 端口行（数据来自最新输入）。</summary>
        internal static E2PortRow BuildE2PortRowFromGroup(
            IGrouping<string, SignalRecord> g,
            Dictionary<string, RteStructInfo>? rteTypeDict)
        {
            var outputs = g.Where(r => r.SignalType == SignalType.Output).ToList();
            var inputs = g.Where(r => r.SignalType == SignalType.Input).ToList();

            string writePort = outputs.FirstOrDefault()?.InterfaceName ?? string.Empty;
            string readPort = inputs.FirstOrDefault()?.InterfaceName ?? string.Empty;
            // 数据类型取"首个非空"：输出 ENUM/STRUCT 为空时回退到输入数据类型
            // （?? 只对 null 回退，而 DataType 的空值是 ""，故此处按非空白筛选）
            string dataType = FirstNonEmpty(
                outputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.DataType))?.DataType ?? string.Empty,
                inputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.DataType))?.DataType ?? string.Empty);
            string inputSpecial = inputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
            string outputSpecial = outputs.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.SpecialProcessing))?.SpecialProcessing ?? string.Empty;
            string remark = !string.IsNullOrEmpty(inputSpecial) ? inputSpecial : outputSpecial;

            string valueMember = string.Empty;
            string valueMemberDataType = string.Empty;
            string nvDataTypeClass = string.Empty;
            string nvDataPort = string.Empty;
            string initValue = string.Empty;
            string block = string.Empty;

            if (rteTypeDict != null
                && !string.IsNullOrWhiteSpace(dataType)
                && rteTypeDict.TryGetValue(dataType, out var structInfo)
                && structInfo.DataFields.Count > 0)
            {
                switch (structInfo.Category)
                {
                    case RteStructCategory.BaseType:
                        var field = structInfo.DataFields[0];
                        valueMember = field.Name;
                        valueMemberDataType = field.Type;
                        nvDataTypeClass = "BaseType";
                        nvDataPort = "None";
                        initValue = "0";
                        block = "Block1";
                        break;
                    case RteStructCategory.StructType:
                        // 单数据成员结构体（典型为数组成员，如 rt_Array_UInt8_10 MovHistSrcArray）：
                        // 成员名/类型仍按头文件填写，但 NVM 存储仍按整结构体处理（Block=None、NV_DATA_PORT=NV_SWC_*），
                        // 因为数组/结构体成员不能作为 NVM_Block1 的标量字段
                        var singleField = structInfo.DataFields.Count == 1 ? structInfo.DataFields[0] : null;
                        valueMember = singleField?.Name ?? "None";
                        valueMemberDataType = singleField?.Type ?? "None";
                        nvDataTypeClass = "StructType";
                        nvDataPort = $"NV_SWC_{g.Key}";
                        initValue = "0";
                        block = "None";
                        break;
                    default:
                        break;
                }
            }

            return new E2PortRow
            {
                SwcE2PortDataType = dataType,
                SwcE2ValueMember = valueMember,
                SwcE2ValueMemberDataType = valueMemberDataType,
                Block = block,
                NvDataTypeClass = nvDataTypeClass,
                SwcE2WritePort = writePort,
                SwcE2ReadPort = readPort,
                NvDataPort = nvDataPort,
                SwcE2InitValue = initValue,
                Remark = remark
            };
        }

        /// <summary>
        /// 已有组刷新：端口名、数据类型以最新输入为准，Remark 优先取最新输入；
        /// 数据类型未变化且 Rte_Type.h 未命中时，沿用上次导出的派生列与空 Remark；
        /// 数据类型已变化时不再沿用旧派生列（其 VALUE_MEMBER 对应旧类型）。
        /// </summary>
        internal static E2PortRow BuildRefreshedRow(
            IGrouping<string, SignalRecord> g,
            Dictionary<string, RteStructInfo>? rteTypeDict,
            PreviousE2Row prev)
        {
            var row = BuildE2PortRowFromGroup(g, rteTypeDict);
            row.IsPlaceholder = false;

            // 数据类型不一致时，上次导出的 VALUE_MEMBER 等列对应旧类型，不能再沿用
            bool typeChanged = !string.IsNullOrWhiteSpace(row.SwcE2PortDataType)
                && !string.Equals(row.SwcE2PortDataType, prev.SwcE2PortDataType, StringComparison.OrdinalIgnoreCase);

            if (!typeChanged)
            {
                row.SwcE2ValueMember = FirstNonEmpty(row.SwcE2ValueMember, prev.SwcE2ValueMember);
                row.SwcE2ValueMemberDataType = FirstNonEmpty(row.SwcE2ValueMemberDataType, prev.SwcE2ValueMemberDataType);
                row.Block = FirstNonEmpty(row.Block, prev.Block);
                row.NvDataTypeClass = FirstNonEmpty(row.NvDataTypeClass, prev.NvDataTypeClass);
                row.NvDataPort = FirstNonEmpty(row.NvDataPort, prev.NvDataPort);
                row.SwcE2InitValue = FirstNonEmpty(row.SwcE2InitValue, prev.SwcE2InitValue);
            }

            row.SwcE2PortDataType = FirstNonEmpty(row.SwcE2PortDataType, prev.SwcE2PortDataType);
            row.SwcE2WritePort = FirstNonEmpty(row.SwcE2WritePort, prev.SwcE2WritePort);
            row.SwcE2ReadPort = FirstNonEmpty(row.SwcE2ReadPort, prev.SwcE2ReadPort);
            row.Remark = FirstNonEmpty(row.Remark, prev.Remark);
            return row;
        }

        private static string FirstNonEmpty(string current, string fallback)
            => string.IsNullOrEmpty(current) ? fallback : current;

        /// <summary>从上次导出行构建保留行：原样保留全部字段数据。</summary>
        internal static E2PortRow BuildPlaceholderRow(PreviousE2Row prev, bool isPlaceholder)
        {
            return new E2PortRow
            {
                SwcE2PortDataType = prev.SwcE2PortDataType,
                SwcE2ValueMember = prev.SwcE2ValueMember,
                SwcE2ValueMemberDataType = prev.SwcE2ValueMemberDataType,
                Block = prev.Block,
                NvDataTypeClass = prev.NvDataTypeClass,
                SwcE2WritePort = prev.SwcE2WritePort,
                SwcE2ReadPort = prev.SwcE2ReadPort,
                NvDataPort = prev.NvDataPort,
                SwcE2InitValue = prev.SwcE2InitValue,
                Remark = prev.Remark,
                IsPlaceholder = isPlaceholder
            };
        }
    }
}
