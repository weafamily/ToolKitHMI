using System;
using System.ComponentModel;
using FluentAssertions;
using Allinone.Models.Uds;
using Xunit;

namespace Allinone.Tests.Services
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

        /// <summary>
        /// 状态列文本陈旧回归：两阶段日志合并（UdsToolViewModel.CompletePendingEntry）按
        /// "先 Status、后 IsPositive" 赋值——Status 变更触发的首次重算时 IsPositive 仍为 false
        /// （算出 "Negative"），故 IsPositive 变更必须再次通知 StatusDisplay，否则肯定响应
        /// 会永久显示为 "Negative"（仅配色触发器跟随 IsPositive 变绿，文字不刷新）。
        /// </summary>
        [Fact]
        public void StatusPositive_ThenIsPositive_RaisesStatusDisplay_ShowsPositive()
        {
            var entry = new UdsLogEntry { Status = UdsResponseStatus.Pending };
            var raised = new System.Collections.Generic.List<string?>();
            entry.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            entry.Status = UdsResponseStatus.Positive;   // 首次重算时 IsPositive 仍为 false → "Negative"
            entry.IsPositive = true;                     // 须再次通知 StatusDisplay

            raised.Should().Contain(nameof(UdsLogEntry.StatusDisplay), "IsPositive 变更应通知 StatusDisplay 重算");
            entry.StatusDisplay.Should().Be("Positive");
        }
    }
}
