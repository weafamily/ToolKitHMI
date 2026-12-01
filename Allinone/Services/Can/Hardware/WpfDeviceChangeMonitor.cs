using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Interop;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Logging;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 基于 WPF <see cref="HwndSource"/> 的硬件设备热插拔监视器。
    /// 在窗口过程中拦截 WM_DEVICECHANGE 消息：
    /// <list type="bullet">
    ///   <item>DBT_DEVNODES_CHANGED：系统广播，无需注册即可收到（兜底触发，不携带具体设备）。</item>
    ///   <item>DBT_DEVICEARRIVAL / DBT_DEVICEREMOVECOMPLETE：注册设备接口通知后收到，
    ///         携带被变更 USB 设备的实例路径（含 VID/PID/序列号），可据此精准识别"哪个设备被拔出"。</item>
    /// </list>
    /// 挂接/解除为纯 UI 句柄操作，由 View 层在 SourceInitialized/Closed 调用（13.4 允许的纯 UI 行为）。
    /// </summary>
    public sealed class WpfDeviceChangeMonitor : IHardwareDeviceMonitor
    {
        /// <summary>Win32 消息：系统设备配置变更。</summary>
        private const int WM_DEVICECHANGE = 0x0219;

        /// <summary>wParam：设备节点树发生变化（系统级广播，主兜底触发源）。</summary>
        private const int DBT_DEVNODES_CHANGED = 0x0007;

        /// <summary>wParam：设备已插入并可用。</summary>
        private const int DBT_DEVICEARRIVAL = 0x8000;

        /// <summary>wParam：设备已移除完成。</summary>
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8000 | 0x0004;

        /// <summary>DEV_BROADCAST_HDR/DEV_BROADCAST_DEVICEINTERFACE 的 dbch_devicetype：设备接口类。</summary>
        private const int DBT_DEVTYP_DEVICEINTERFACE = 0x0005;

        /// <summary>GUID_DEVINTERFACE_USB_DEVICE，用于注册 USB 设备接口通知。</summary>
        private static readonly Guid UsbDeviceInterfaceGuid = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

        private HwndSource? _source;
        private HwndSourceHook? _hook;
        private IntPtr _notifyHandle = IntPtr.Zero;
        private int _attached;

        /// <inheritdoc />
        public event EventHandler<DeviceChangeEventArgs>? DeviceChanged;

        /// <inheritdoc />
        public void Attach(object handleSource)
        {
            // 幂等：仅首次挂接生效，避免重复挂接窗口过程 / 重复注册通知
            if (Interlocked.Exchange(ref _attached, 1) != 0)
                return;

            if (handleSource is not HwndSource source)
                return;

            _source = source;
            _hook = WndProc;
            _source.AddHook(_hook);

            // 注册 USB 设备接口通知，使 DBT_DEVICEARRIVAL/REMOVECOMPLETE 携带具体设备路径
            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = UsbDeviceInterfaceGuid
            };
            IntPtr pFilter = IntPtr.Zero;
            try
            {
                pFilter = Marshal.AllocHGlobal(filter.dbcc_size);
                Marshal.StructureToPtr(filter, pFilter, false);
                _notifyHandle = RegisterDeviceNotification(_source.Handle, pFilter, 0);
            }
            catch (Exception ex)
            {
                // 注册失败不阻断监控：致命异常仍向上传播（AGENTS §5.2），其余记日志并把句柄降级为无效
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                LogService.DefaultInstance?.Warn($"[DeviceMonitor] 注册设备通知失败，本次监控降级为无热插拔感知: {ex.Message}");
                _notifyHandle = IntPtr.Zero;
            }
            finally
            {
                if (pFilter != IntPtr.Zero)
                    Marshal.FreeHGlobal(pFilter);
            }
        }

        /// <inheritdoc />
        public void Detach()
        {
            if (Interlocked.Exchange(ref _attached, 0) == 0)
                return;

            if (_notifyHandle != IntPtr.Zero)
            {
                try { UnregisterDeviceNotification(_notifyHandle); }
                catch (Exception ex)
                {
                    // 解注册失败不阻断 Detach：致命异常仍向上传播（AGENTS §5.2），其余记日志（§5.2.1-1 释放路径）
                    if (FatalExceptionClassifier.IsFatal(ex)) throw;
                    LogService.DefaultInstance?.Debug($"[DeviceMonitor] 注销设备通知失败: {ex.Message}");
                }
                _notifyHandle = IntPtr.Zero;
            }

            if (_source != null && _hook != null)
            {
                _source.RemoveHook(_hook);
                _source = null;
                _hook = null;
            }
        }

        /// <summary>窗口过程：拦截 WM_DEVICECHANGE，按变更类别抛出带设备标识的事件。</summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DEVICECHANGE)
            {
                var evt = wParam.ToInt32();
                try
                {
                    if (evt == DBT_DEVNODES_CHANGED)
                    {
                        // 系统级设备树变化（兜底）：不携带具体设备，按通用重扫描处理
                        RaiseDeviceChanged(new DeviceChangeEventArgs(DeviceChangeKind.TreeChanged, null, null, null, null));
                    }
                    else if ((evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE) && lParam != IntPtr.Zero)
                    {
                        var hdr = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
                        if (hdr.dbch_devicetype == DBT_DEVTYP_DEVICEINTERFACE)
                        {
                            var di = Marshal.PtrToStructure<DEV_BROADCAST_DEVICEINTERFACE>(lParam);
                            ParseDevicePath(di.dbcc_name, out var vid, out var pid, out var serial);
                            var kind = evt == DBT_DEVICEARRIVAL ? DeviceChangeKind.Arrival : DeviceChangeKind.Removal;
                            RaiseDeviceChanged(new DeviceChangeEventArgs(kind, di.dbcc_name, vid, pid, serial));
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 解析/封送异常不得影响窗口过程
                    LogService.DefaultInstance?.Debug($"[DeviceMonitor] 设备变更消息处理失败: {ex.Message}");
                }
            }

            return IntPtr.Zero;
        }

        private int _deviceChangedSubscriberFailures;

        /// <summary>发布设备变更事件；逐订阅者隔离，单个订阅者异常不阻断其它订阅者。</summary>
        private void RaiseDeviceChanged(DeviceChangeEventArgs args)
        {
            SafeEventInvoker.Invoke(DeviceChanged, this, args, ex =>
            {
                int count = Interlocked.Increment(ref _deviceChangedSubscriberFailures);
                if (count == 1 || count % 256 == 0)
                    LogService.DefaultInstance?.Debug(
                        $"[DeviceMonitor] 设备变更订阅者异常累计 {count} 次: {ex.Message}");
            });
        }

        /// <summary>
        /// 从 USB 设备接口路径解析 VID/PID/序列号。
        /// 路径形如 <c>\\?\USB#VID_1D50&amp;PID_60C0#&lt;serial&gt;#{guid}</c>，
        /// 序列号为第二个 '#' 与末尾 '#{guid}' 之间的实例 ID 段。
        /// </summary>
        private static void ParseDevicePath(string? path, out string? vid, out string? pid, out string? serial)
        {
            vid = null;
            pid = null;
            serial = null;
            if (string.IsNullOrEmpty(path))
                return;

            var vidMatch = Regex.Match(path, @"VID_([0-9A-Fa-f]{4})");
            if (vidMatch.Success)
                vid = vidMatch.Groups[1].Value.ToUpperInvariant();
            var pidMatch = Regex.Match(path, @"PID_([0-9A-Fa-f]{4})");
            if (pidMatch.Success)
                pid = pidMatch.Groups[1].Value.ToUpperInvariant();

            int idx1 = path.IndexOf('#');
            if (idx1 < 0)
                return;
            int idx2 = path.IndexOf('#', idx1 + 1);
            if (idx2 < 0)
                return;
            int idxLast = path.LastIndexOf('#');
            if (idxLast > idx2)
            {
                string s = path.Substring(idx2 + 1, idxLast - idx2 - 1).Trim();
                if (s.Length > 0 && s.IndexOf('{') < 0)
                    serial = s;
            }
        }

        #region Win32 P/Invoke（仅本监视器可见，封装在文件内）

        [StructLayout(LayoutKind.Sequential)]
        private struct DEV_BROADCAST_HDR
        {
            public int dbch_size;
            public int dbch_devicetype;
            public int dbch_reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string dbcc_name;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr notificationFilter, int flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);

        #endregion
    }
}
