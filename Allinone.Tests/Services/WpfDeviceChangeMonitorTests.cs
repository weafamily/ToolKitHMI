using System;
using System.Reflection;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// 设备热插拔监视器：订阅者异常隔离，不阻断窗口过程与其它订阅者。
    /// </summary>
    public class WpfDeviceChangeMonitorTests
    {
        [Fact]
        public void DeviceChanged_ThrowingSubscriber_DoesNotBlockOthers()
        {
            var monitor = new WpfDeviceChangeMonitor();
            bool secondCalled = false;

            monitor.DeviceChanged += (_, _) => throw new InvalidOperationException("ui subscriber boom");
            monitor.DeviceChanged += (_, _) => secondCalled = true;

            var wndProc = typeof(WpfDeviceChangeMonitor).GetMethod(
                "WndProc", BindingFlags.NonPublic | BindingFlags.Instance)!;
            object?[] args =
            {
                IntPtr.Zero,        // hwnd
                0x0219,             // WM_DEVICECHANGE
                new IntPtr(0x0007), // DBT_DEVNODES_CHANGED
                IntPtr.Zero,        // lParam
                false,              // ref handled
            };

            var act = () => wndProc.Invoke(monitor, args);

            act.Should().NotThrow();
            secondCalled.Should().BeTrue();
        }
    }
}
