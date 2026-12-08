using System;
using System.Runtime.InteropServices;
using System.Threading;
using Allinone.Globals;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 系统电源监视器：监听挂起/恢复通知，并额外监听显示器开关状态。
    /// <para>
    /// 挂起/恢复使用 <c>PowerRegisterSuspendResumeNotification</c>；实测 Modern Standby
    /// （S0 低电量待机/连接待机）下该通知可能不触发，因此再注册
    /// <c>GUID_CONSOLE_DISPLAY_STATE</c> 作为待机前兆：显示器关闭时按挂起处理，
    /// 显示器开启时按恢复处理，保证待机前能主动断开失效的 CAN 连接。
    /// </para>
    /// <para>
    /// 回调可能在电源管理器线程触发；订阅者异常经 <see cref="SafeEventInvoker"/> 隔离，
    /// 不得影响系统电源状态迁移。
    /// </para>
    /// </summary>
    public sealed class SuspendResumePowerMonitor : ISystemPowerMonitor, IDisposable
    {
        private const uint DeviceNotifyCallback = 2;
        private const uint PbtApmSuspend = 0x0004;
        private const uint PbtApmResumeSuspend = 0x0007;
        private const uint PbtApmResumeAutomatic = 0x0012;
        private const uint PbtApmResumeCritical = 0x0006;
        private const uint PbtPowerSettingChange = 0x8017;
        private const int PowerBroadcastSettingDataOffset = 20;

        private static readonly Guid ConsoleDisplayStateGuid = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

        private readonly ILogService _log;
        private DeviceNotifyCallbackRoutine? _callback;
        private DeviceNotifySubscribeParameters _subscribeParameters;
        private IntPtr _registrationHandle = IntPtr.Zero;
        private IntPtr _displayRegistrationHandle = IntPtr.Zero;
        private int _started;
        private int _subscriberFailures;

        public SuspendResumePowerMonitor(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            Start();
        }

        /// <inheritdoc />
        public event EventHandler? Suspending;

        /// <inheritdoc />
        public event EventHandler? Resumed;

        private void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0)
                return;

            try
            {
                // 委托与参数结构必须由字段保活：电源管理器持有回调指针，GC 回收会导致原生回调崩溃。
                _callback = OnSuspendResume;
                _subscribeParameters = new DeviceNotifySubscribeParameters
                {
                    Callback = _callback,
                    Context = IntPtr.Zero
                };

                bool suspendOk = RegisterSuspendResumeNotification();
                bool displayOk = RegisterDisplayStateNotification();
                if (!suspendOk && !displayOk)
                {
                    Interlocked.Exchange(ref _started, 0);
                    _callback = null;
                    _subscribeParameters = default;
                    _log.Warn("[Power] 系统电源通知注册失败（挂起/恢复与显示器状态均不可用），待机自动断开降级");
                }
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                // 部分注册成功时也要回滚，避免 _started=0 后 Dispose 不再注销。
                UnregisterSuspendResumeNotification();
                UnregisterDisplayStateNotification();
                Interlocked.Exchange(ref _started, 0);
                _callback = null;
                _subscribeParameters = default;
                _log.Warn($"[Power] 系统电源通知注册异常，待机自动断开降级: {ex.Message}");
            }
        }

        private bool RegisterSuspendResumeNotification()
        {
            try
            {
                uint result = PowerRegisterSuspendResumeNotification(
                    DeviceNotifyCallback, ref _subscribeParameters, out _registrationHandle);
                if (result != 0)
                {
                    _registrationHandle = IntPtr.Zero;
                    _log.Warn($"[Power] 注册系统挂起/恢复通知失败 (code={result})");
                    return false;
                }

                _log.Info("[Power] 已注册系统挂起/恢复通知（PowerRegisterSuspendResumeNotification）");
                return true;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _registrationHandle = IntPtr.Zero;
                _log.Warn($"[Power] 注册系统挂起/恢复通知异常: {ex.Message}");
                return false;
            }
        }

        private bool RegisterDisplayStateNotification()
        {
            try
            {
                Guid settingGuid = ConsoleDisplayStateGuid;
                uint result = PowerSettingRegisterNotification(
                    ref settingGuid, DeviceNotifyCallback, ref _subscribeParameters, out _displayRegistrationHandle);
                if (result != 0)
                {
                    _displayRegistrationHandle = IntPtr.Zero;
                    _log.Warn($"[Power] 注册显示器状态通知失败 (code={result})");
                    return false;
                }

                _log.Info("[Power] 已注册显示器状态通知（GUID_CONSOLE_DISPLAY_STATE）");
                return true;
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _displayRegistrationHandle = IntPtr.Zero;
                _log.Warn($"[Power] 注册显示器状态通知异常: {ex.Message}");
                return false;
            }
        }

        private uint OnSuspendResume(IntPtr context, uint type, IntPtr setting)
        {
            try
            {
                if (type == PbtApmSuspend)
                {
                    _log.Info("[Power] 系统即将进入待机");
                    Raise(Suspending);
                }
                else if (type is PbtApmResumeSuspend or PbtApmResumeAutomatic or PbtApmResumeCritical)
                {
                    _log.Info("[Power] 系统已从待机恢复");
                    Raise(Resumed);
                }
                else if (type == PbtPowerSettingChange)
                {
                    OnPowerSettingChanged(setting);
                }
            }
            catch (Exception ex)
            {
                if (FatalExceptionClassifier.IsFatal(ex)) throw;
                _log.Warn($"[Power] 电源回调处理异常: {ex.Message}");
            }

            return 0; // ERROR_SUCCESS
        }

        private void OnPowerSettingChanged(IntPtr setting)
        {
            if (setting == IntPtr.Zero)
                return;

            PowerBroadcastSettingHeader header = Marshal.PtrToStructure<PowerBroadcastSettingHeader>(setting);
            if (header.PowerSetting != ConsoleDisplayStateGuid || header.DataLength < sizeof(int))
                return;

            int state = Marshal.ReadInt32(setting, PowerBroadcastSettingDataOffset);
            if (state == 0)
            {
                // Modern Standby 下挂起通知可能缺失，显示器关闭是可用的待机前兆。
                _log.Info("[Power] 显示器已关闭（按待机前兆处理）");
                Raise(Suspending);
            }
            else if (state == 1)
            {
                _log.Info("[Power] 显示器已开启");
                Raise(Resumed);
            }
        }

        private void Raise(EventHandler? handler)
        {
            SafeEventInvoker.Invoke(handler, this, EventArgs.Empty, ex =>
            {
                int failures = Interlocked.Increment(ref _subscriberFailures);
                if (failures == 1 || failures % 16 == 0)
                    _log.Warn($"[Power] 电源事件订阅者异常累计 {failures} 次: {ex.Message}");
            });
        }

        /// <summary>注销系统电源通知（幂等）。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _started, 0) == 0)
                return;

            UnregisterSuspendResumeNotification();
            UnregisterDisplayStateNotification();
            _callback = null;
            _subscribeParameters = default;
        }

        private void UnregisterSuspendResumeNotification()
        {
            if (_registrationHandle == IntPtr.Zero)
                return;

            try
            {
                uint result = PowerUnregisterSuspendResumeNotification(_registrationHandle);
                if (result != 0)
                    _log.Debug($"[Power] 注销系统挂起/恢复通知返回 code={result}");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log.Debug($"[Power] 注销系统挂起/恢复通知失败: {ex.Message}");
            }

            _registrationHandle = IntPtr.Zero;
        }

        private void UnregisterDisplayStateNotification()
        {
            if (_displayRegistrationHandle == IntPtr.Zero)
                return;

            try
            {
                uint result = PowerSettingUnregisterNotification(_displayRegistrationHandle);
                if (result != 0)
                    _log.Debug($"[Power] 注销显示器状态通知返回 code={result}");
            }
            catch (Exception ex) when (!FatalExceptionClassifier.IsFatal(ex))
            {
                _log.Debug($"[Power] 注销显示器状态通知失败: {ex.Message}");
            }

            _displayRegistrationHandle = IntPtr.Zero;
        }

        private delegate uint DeviceNotifyCallbackRoutine(IntPtr context, uint type, IntPtr setting);

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceNotifySubscribeParameters
        {
            public DeviceNotifyCallbackRoutine Callback;
            public IntPtr Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerBroadcastSettingHeader
        {
            public Guid PowerSetting;
            public uint DataLength;
        }

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerRegisterSuspendResumeNotification(
            uint flags,
            ref DeviceNotifySubscribeParameters recipient,
            out IntPtr registrationHandle);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registrationHandle);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerSettingRegisterNotification(
            ref Guid settingGuid,
            uint flags,
            ref DeviceNotifySubscribeParameters recipient,
            out IntPtr registrationHandle);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern uint PowerSettingUnregisterNotification(IntPtr registrationHandle);
    }
}
