using System;
using System.Windows;
using System.Windows.Threading;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// UI 线程调度辅助类。
    /// 安全地将操作调度到 UI 线程，自动处理 Application.Current 为空、
    /// Dispatcher 已关闭、死锁风险等边缘情况。
    /// </summary>
    public static class UiDispatcher
    {
        /// <summary>
        /// 尝试将操作调度到 UI 线程异步执行。
        /// 安全地处理 Application.Current == null 或 Dispatcher 已关闭的情况。
        /// </summary>
        /// <param name="action">要执行的操作</param>
        /// <param name="priority">调度优先级</param>
        /// <returns>true 表示已成功调度，false 表示无法调度（应用已关闭）</returns>
        public static bool TryBeginInvoke(Action action, DispatcherPriority priority = DispatcherPriority.Background)
        {
            if (action == null) return false;

            var dispatcher = GetSafeDispatcher();
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return false;

            try
            {
                dispatcher.BeginInvoke(priority, action);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 安全地在 UI 线程上同步执行操作。
        /// 如果当前已在 UI 线程，则直接执行；否则使用 Invoke 调度。
        /// 自动处理 Application.Current == null 或 Dispatcher 已关闭的情况。
        /// 注意：不建议在可能持有锁的情况下调用，以防死锁。
        /// </summary>
        /// <param name="action">要执行的操作</param>
        /// <param name="priority">调度优先级</param>
        /// <returns>true 表示操作已执行，false 表示无法执行</returns>
        public static bool TryInvoke(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
        {
            if (action == null) return false;

            var dispatcher = GetSafeDispatcher();
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return false;

            try
            {
                if (dispatcher.CheckAccess())
                {
                    action();
                }
                else
                {
                    dispatcher.Invoke(action, priority);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 安全地获取当前应用的 Dispatcher。
        /// 返回 null 表示应用已关闭或无法获取 Dispatcher。
        /// </summary>
        public static Dispatcher? GetSafeDispatcher()
        {
            try
            {
                return Application.Current?.Dispatcher;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 判断当前是否在 UI 线程上执行。
        /// </summary>
        public static bool CheckAccess()
        {
            var disp = GetSafeDispatcher();
            return disp == null || disp.CheckAccess();
        }
    }
}
