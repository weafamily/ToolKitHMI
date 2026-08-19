using System.Collections.Generic;
using System.Linq;
using ToolKitHMI.Services.Excel.Common;

namespace ToolKitHMI.Services.Excel
{
    /// <summary>
    /// 信号记录排序器实现（接口见 <see cref="IE2SignalSorter"/>）。
    /// </summary>
    public sealed class E2SignalSorter : IE2SignalSorter
    {
        public List<SignalRecord> Reorder(List<SignalRecord> records, List<string>? prevWritePorts)
        {
            var matchedGroups = records
                .Where(r => r.IsPaired)
                .GroupBy(r => r.GroupName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var cfgRecords = records.Where(r => !r.IsPaired).ToList();

            IEnumerable<IGrouping<string, SignalRecord>> orderedGroups;
            if (prevWritePorts != null && prevWritePorts.Count > 0)
            {
                // P2-7：预构建 O(1) 索引——原 FindIndex（O(n)）在 Select 内逐组调用 → 整体 O(n×m)；
                // 索引化后 O(n+m)。OrdinalIgnoreCase 与 FindIndex 比较语义一致。
                var prevIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < prevWritePorts.Count; i++)
                {
                    if (!prevIndex.ContainsKey(prevWritePorts[i]))
                        prevIndex[prevWritePorts[i]] = i;
                }

                orderedGroups = matchedGroups
                    .Select(g => new
                    {
                        Group = g,
                        WritePort = g.FirstOrDefault(r => r.SignalType == SignalType.Output)?.InterfaceName ?? string.Empty
                    })
                    .Select(x => new
                    {
                        x.Group,
                        x.WritePort,
                        PrevIdx = prevIndex.TryGetValue(x.WritePort, out var idx) ? idx : -1
                    })
                    .OrderBy(x => x.PrevIdx == -1 ? 1 : 0)
                    .ThenBy(x => x.PrevIdx == -1 ? int.MaxValue : x.PrevIdx)
                    .ThenBy(x => x.Group.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(x => x.Group);
            }
            else
            {
                orderedGroups = matchedGroups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
            }

            var result = new List<SignalRecord>(records.Count);
            foreach (var g in orderedGroups)
            {
                foreach (var r in g.OrderBy(r => r.SignalType))
                    result.Add(r);
            }
            result.AddRange(cfgRecords);
            return result;
        }
    }
}
