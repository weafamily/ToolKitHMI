using System;
using System.Collections.Generic;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// TOSUN RX 存活看门狗（P1：回调静默失联检测）的纯逻辑回归。
    /// 不实例化原生驱动，通过显式 nowTick 驱动，保证在 CI 上稳定运行。
    /// </summary>
    public class RxLivenessWatchdogTests
    {
        [Fact]
        public void Disabled_DoesNotFire()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 0);
            var fired = new List<int>();

            watchdog.Enabled.Should().BeFalse();
            watchdog.Arm(0, 0);
            watchdog.Touch(0, 1);
            watchdog.Evaluate(1_000_000, fired.Add);

            fired.Should().BeEmpty();
        }

        [Fact]
        public void ArmedWithoutFirstFrame_DoesNotFireOnIdleBus()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(0, 1_000);
            watchdog.Evaluate(10_000, fired.Add);

            fired.Should().BeEmpty("未收到首帧前不判失联，避免空闲总线误报");
        }

        [Fact]
        public void AfterFirstFrame_FiresExactlyOnceBeyondTimeout()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(0, 0);
            watchdog.Touch(0, 10_000);
            watchdog.Evaluate(10_500, fired.Add); // 恰好等于超时，不判失联
            fired.Should().BeEmpty();

            watchdog.Evaluate(10_501, fired.Add);
            fired.Should().Equal(0);

            watchdog.Evaluate(20_000, fired.Add);
            fired.Should().Equal(0); // 同一超时事件只上报一次
        }

        [Fact]
        public void TouchWithinTimeout_ResetsDeadline()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(0, 0);
            watchdog.Touch(0, 1_000);
            watchdog.Evaluate(1_400, fired.Add);
            watchdog.Touch(0, 1_400);
            watchdog.Evaluate(1_800, fired.Add);
            fired.Should().BeEmpty();

            watchdog.Evaluate(1_901, fired.Add);
            fired.Should().Equal(0);
        }

        [Fact]
        public void Disarm_PreventsFault()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(0, 0);
            watchdog.Touch(0, 1_000);
            watchdog.Disarm(0);
            watchdog.Evaluate(1_000_000, fired.Add);

            fired.Should().BeEmpty();
        }

        [Fact]
        public void PerChannel_IsIndependent()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(1, 0);
            watchdog.Arm(2, 0);
            watchdog.Touch(1, 1_000);
            watchdog.Touch(2, 1_000);

            watchdog.Evaluate(1_500, fired.Add);
            fired.Should().BeEmpty();

            watchdog.Evaluate(1_501, fired.Add);
            fired.Should().BeEquivalentTo(new[] { 1, 2 });
        }

        [Fact]
        public void OutOfRangeChannel_IsIgnoredWithoutThrowing()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(9_999, 0);
            watchdog.Touch(9_999, 1);
            watchdog.Disarm(9_999);
            watchdog.Evaluate(1_000_000, fired.Add);

            fired.Should().BeEmpty();
        }

        /// <summary>
        /// 热插拔回插 / 重新 StartReceive 会再次 <see cref="RxLivenessWatchdog.Arm"/>；
        /// 超时上报并自动解除武装后，重新武装必须能再次检测下一段静默，
        /// 否则一次超时会永久关闭该通道的失联检测。
        /// </summary>
        [Fact]
        public void AfterTimeout_RearmOnReconnect_DetectsNextSilence()
        {
            var watchdog = new RxLivenessWatchdog(timeoutMs: 500);
            var fired = new List<int>();

            watchdog.Arm(0, 0);
            watchdog.Touch(0, 1_000);
            watchdog.Evaluate(1_501, fired.Add);
            fired.Should().Equal(0);

            watchdog.Arm(0, 2_000);
            watchdog.Touch(0, 2_100);
            watchdog.Evaluate(2_601, fired.Add);

            fired.Should().Equal(new[] { 0, 0 }, "重新武装后第二段静默必须再次上报");
        }
    }
}
