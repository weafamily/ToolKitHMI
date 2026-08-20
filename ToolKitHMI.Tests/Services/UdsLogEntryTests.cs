using System;
using System.ComponentModel;
using FluentAssertions;
using ToolKitHMI.Models.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsLogEntry 显示属性物化测试（组件 3）：
    /// CanIdDisplay 由 Direction 写入时预计算缓存，渲染期不再执行正则替换。
    /// </summary>
    public class UdsLogEntryTests
    {
        [Fact]
        public void Direction_WithDlcSuffix_CanIdDisplayStripsIt()
        {
            var entry = new UdsLogEntry { Direction = "0x7E8 (dlc=8)" };

            entry.CanIdDisplay.Should().Be("0x7E8 ");
        }

        [Fact]
        public void Direction_WithoutDlcSuffix_CanIdDisplayEqualsDirection()
        {
            var entry = new UdsLogEntry { Direction = ">>>" };

            entry.CanIdDisplay.Should().Be(">>>");
        }

        [Fact]
        public void Direction_Empty_CanIdDisplayEmpty()
        {
            var entry = new UdsLogEntry { Direction = string.Empty };

            entry.CanIdDisplay.Should().BeEmpty();
        }

        [Fact]
        public void DefaultInstance_CanIdDisplayEmpty_WithoutException()
        {
            var entry = new UdsLogEntry();

            entry.CanIdDisplay.Should().BeEmpty();
        }

        [Fact]
        public void DirectionChange_RaisesCanIdDisplayPropertyChanged()
        {
            var entry = new UdsLogEntry();
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.Direction = "0x7E8 (dlc=8)";

            raised.Should().Contain(nameof(UdsLogEntry.CanIdDisplay), "Direction 变更应通知 CanIdDisplay 刷新");
        }
    }
}
