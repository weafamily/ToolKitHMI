using System.Text;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// E2 端口行构建器。
    /// <para>负责将解析出的信号记录（SignalRecord）与 Rte_Type.h 结构体定义（RteStructInfo）合并为
    /// 导出用的 <see cref="E2PortRow"/>，并支持与上次导出表（PreviousE2Row）合并产生占位行。</para>
    /// </summary>
    public interface IE2PortRowBuilder
    {
        /// <summary>
        /// 构建 E2 端口导出行列表：按上次导出表顺序合并当前组与占位组。
        /// </summary>
        /// <param name="records">当前输入表解析出的全部信号记录（已排序）。</param>
        /// <param name="prevRows">上次导出表的全行数据（按行序）；可为 null。</param>
        /// <param name="rteTypeDict">Rte_Type.h 解析出的结构体字典；可为 null。</param>
        /// <param name="placeholderCount">输出：占位行数。</param>
        /// <param name="newCount">输出：新增组数。</param>
        List<E2PortRow> BuildWithPreviousExport(
            IReadOnlyList<SignalRecord> records,
            IReadOnlyList<PreviousE2Row>? prevRows,
            Dictionary<string, RteStructInfo>? rteTypeDict,
            out int placeholderCount,
            out int newCount);
    }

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

                    if (currentByWritePort.ContainsKey(prev.SwcE2WritePort))
                    {
                        rows.Add(BuildPlaceholderRow(prev, isPlaceholder: false));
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
            string dataType = outputs.FirstOrDefault()?.DataType
                           ?? inputs.FirstOrDefault()?.DataType
                           ?? string.Empty;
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
                        valueMember = "None";
                        valueMemberDataType = "None";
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
