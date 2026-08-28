using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Interop;
using ToolKitHMI.Services.Can.Abstractions;

namespace ToolKitHMI.Services.Can.Hardware
{
    /// <summary>
    /// 基于 WPF <see cref="HwndSource"/> 的硬件设备热插拔监视器。
    /// 在窗口过程中拦截 WM_DEVICECHANGE 消息，设备到达/移除完成时触发 <see cref="DeviceChanged"/>。
    /// 挂接/解除为纯 UI 句柄操作，由 View 层在 SourceInitialized/Closed 调用（13.4 允许的纯 UI 行为）。
    /// </summary>
    public sealed class WpfDeviceChangeMonitor : IHardwareDeviceMonitor
    {
        /// <summary>Win32 消息：系统设备配置变更。</summary>
        private const int WM_DEVICECHANGE = 0x0219;

        /// <summary>
        /// wParam：设备节点树发生变化（系统级广播）。
        /// <b>所有顶层窗口默认都会收到此消息，无需 RegisterDeviceNotification</b>——
        /// USB-CAN 设备插入/拔出时设备树变化即触发。而 DBT_DEVICEARRIVAL/REMOVECOMPLETE
        /// 必须先注册设备接口通知才会收到，故热插拔监听以本消息为准。
        /// </summary>
        private const int DBT_DEVNODES_CHANGED = 0x0007;

        /// <summary>wParam：设备已插入并可用（仅注册设备通知后收到，作兜底）。</summary>
        private const int DBT_DEVICEARRIVAL = 0x8000;

        /// <summary>wParam：设备已移除完成（仅注册设备通知后收到，作兜底）。</summary>
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8000 | 0x0004;

        private HwndSource? _source;
        private HwndSourceHook? _hook;
        private int _attached;

        /// <inheritdoc />
        public event EventHandler? DeviceChanged;

        /// <inheritdoc />
        public void Attach(object handleSource)
        {
            // 幂等：仅首次挂接生效，避免重复挂接窗口过程
            if (Interlocked.Exchange(ref _attached, 1) != 0)
                return;

            if (handleSource is HwndSource source)
            {
                _source = source;
                _hook = WndProc;
                _source.AddHook(_hook);
            }
        }

        /// <inheritdoc />
        public void Detach()
        {
            if (Interlocked.Exchange(ref _attached, 0) == 0)
                return;

            if (_source != null && _hook != null)
            {
                _source.RemoveHook(_hook);
                _source = null;
                _hook = null;
            }
        }

        /// <summary>窗口过程：拦截 WM_DEVICECHANGE，仅在设备到达/移除完成时通知。</summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DEVICECHANGE)
            {
                var evt = wParam.ToInt32();
                // DBT_DEVNODES_CHANGED：系统广播，无需注册即可收到（主触发源）；
                // ARRIVAL/REMOVECOMPLETE：注册设备通知后才会收到（兜底）
                if (evt == DBT_DEVNODES_CHANGED ||
                    evt == DBT_DEVICEARRIVAL ||
                    evt == DBT_DEVICEREMOVECOMPLETE)
                {
                    try
                    {
                        DeviceChanged?.Invoke(this, EventArgs.Empty);
                    }
                    catch
                    {
                        // 观察者异常隔离（AGENTS.md 7.3）：单个订阅者异常不影响窗口过程
                    }
                }
            }
            return IntPtr.Zero;
        }
    }
}
