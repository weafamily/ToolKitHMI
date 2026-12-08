using System;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 系统电源状态监视器：监听 Windows 待机/恢复事件，供 CAN 页面在待机前后收敛连接状态。
    /// <para>
    /// Modern Standby 下系统挂起通知可能缺失，实现还会监听显示器开关状态：
    /// 显示器关闭按 <see cref="Suspending"/> 处理，显示器开启按 <see cref="Resumed"/> 处理。
    /// </para>
    /// <para>
    /// 实现可能在专用后台线程触发事件；订阅者需自行切换线程并隔离异常。
    /// 待机与恢复均可能多次触发，订阅方应保证处理幂等。
    /// </para>
    /// </summary>
    public interface ISystemPowerMonitor
    {
        /// <summary>系统即将进入待机（睡眠/连接待机）。</summary>
        event EventHandler? Suspending;

        /// <summary>系统已从待机恢复。</summary>
        event EventHandler? Resumed;
    }
}
