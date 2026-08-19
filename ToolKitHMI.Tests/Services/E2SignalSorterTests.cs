using System.Collections.Generic;
using FluentAssertions;
using ToolKitHMI.Services.Excel;
using ToolKitHMI.Services.Excel.Common;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// E2SignalSorter 排序测试（P2-7 优化回归）。
    /// 验证：按上次导出 WRITE_PORT 顺序重排（O(1) 索引化后语义不变）；
    /// 新增组追加末尾；只读配置信号统一在最后。
    /// </summary>
    public class E2SignalSorterTests
    {
        private static SignalRecord Paired(string group, string writePort) => new()
        {
            IsPaired = true,
            GroupName = group,
            InterfaceName = writePort, // 排序键：Output 成员的 InterfaceName 即 WRITE_PORT
            SignalType = SignalType.Output,
            Category = SignalCategory.CddE2
        };

        private static SignalRecord Cfg(string name) => new()
        {
            IsPaired = false,
            InterfaceName = name,
            Category = SignalCategory.CddE2
        };

        [Fact]
        public void Reorder_FollowsPreviousWritePortOrder()
        {
            var sorter = new E2SignalSorter();
            var records = new List<SignalRecord>
            {
                Paired("GRP_C", "WRITE_C"),
                Paired("GRP_A", "WRITE_A"),
                Paired("GRP_B", "WRITE_B")
            };
            var prevPorts = new List<string> { "WRITE_B", "WRITE_A" }; // C 不在上次导出 → 追加末尾

            var result = sorter.Reorder(records, prevPorts);

            result[0].GroupName.Should().Be("GRP_B");
            result[1].GroupName.Should().Be("GRP_A");
            result[2].GroupName.Should().Be("GRP_C");
        }

        [Fact]
        public void Reorder_NewGroupsAppendedAfterExisting_AlphabeticalAmongThemselves()
        {
            var sorter = new E2SignalSorter();
            var records = new List<SignalRecord>
            {
                Paired("GRP_X", "WRITE_X"),   // 新增（不在 prev）
                Paired("GRP_A", "WRITE_A"),
                Paired("GRP_Z", "WRITE_Z"),   // 新增（不在 prev）
                Paired("GRP_B", "WRITE_B")
            };
            var prevPorts = new List<string> { "WRITE_B", "WRITE_A" };

            var result = sorter.Reorder(records, prevPorts);

            result[0].GroupName.Should().Be("GRP_B");
            result[1].GroupName.Should().Be("GRP_A");
            // 新增组按字母序追加：X 在 Z 前
            result[2].GroupName.Should().Be("GRP_X");
            result[3].GroupName.Should().Be("GRP_Z");
        }

        [Fact]
        public void Reorder_ConfigRecordsAlwaysAtEnd()
        {
            var sorter = new E2SignalSorter();
            var records = new List<SignalRecord>
            {
                Paired("GRP_A", "WRITE_A"),
                Cfg("CFG_1"),
                Cfg("CFG_2")
            };
            var prevPorts = new List<string> { "WRITE_A" };

            var result = sorter.Reorder(records, prevPorts);

            result[0].GroupName.Should().Be("GRP_A");
            result[1].InterfaceName.Should().Be("CFG_1");
            result[2].InterfaceName.Should().Be("CFG_2");
        }

        [Fact]
        public void Reorder_NullPrevPorts_AlphabeticalOrder()
        {
            var sorter = new E2SignalSorter();
            var records = new List<SignalRecord>
            {
                Paired("GRP_C", "WRITE_C"),
                Paired("GRP_A", "WRITE_A")
            };

            var result = sorter.Reorder(records, null);

            result[0].GroupName.Should().Be("GRP_A");
            result[1].GroupName.Should().Be("GRP_C");
        }
    }
}
