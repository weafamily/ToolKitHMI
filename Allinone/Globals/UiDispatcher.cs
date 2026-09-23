using System;
using System.Windows;
using System.Windows.Threading;
using Allinone.Services.Logging;

namespace Allinone.Globals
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
            catch (InvalidOperationException ex)
            {
                // Dispatcher 进入关闭流程或已被释放（ObjectDisposedException 派生自本类型）：
                // 排队被拒绝属正常收尾，视为无法调度（AGENTS §5.2.1-1）
                LogDispatchFailure(nameof(TryBeginInvoke), ex);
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
        /// <returns>true 表示操作已执行，false 表示无法执行（应用已关闭）</returns>
        /// <remarks>
        /// 已在 UI 线程时直接执行 <paramref name="action"/>，其自身异常原样向上传播、不被吞没（AGENTS §5.2）。
        /// 跨线程调度时若 Dispatcher 在调度过程中关闭，则返回 false。
        /// </remarks>
        public static bool TryInvoke(Action action, DispatcherPriority priority = DispatcherPriority.Normal)
        {
            if (action == null) return false;

            var dispatcher = GetSafeDispatcher();
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return false;

            if (dispatcher.CheckAccess())
            {
                action();
                return true;
            }

            try
            {
                dispatcher.Invoke(action, priority);
                return true;
            }
            catch (InvalidOperationException ex)
            {
                // Dispatcher 进入关闭流程或已被释放（ObjectDisposedException 派生自本类型）：
                // 排队被拒绝属正常收尾，视为无法执行（AGENTS §5.2.1-1）
                LogDispatchFailure(nameof(TryInvoke), ex);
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
            catch (InvalidOperationException ex)
            {
                // 关闭流程中访问 Application/Dispatcher，或 Dispatcher 已被释放
                // （ObjectDisposedException 派生自本类型）：无可用 Dispatcher（AGENTS §5.2.1-1）
                LogDispatchFailure(nameof(GetSafeDispatcher), ex);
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

        /// <summary>
        /// 记录调度失败原因（Debug 级）：应用关闭窗口期的调度失败属正常收尾，
        /// 但保留痕迹便于诊断"操作未执行"类问题。
        /// </summary>
        /// <param name="caller">调用方方法名</param>
        /// <param name="ex">捕获到的异常</param>
        private static void LogDispatchFailure(string caller, Exception ex)
        {
            // 规则 6.4：本类为无 DI 构造通道的基础设施类，经 LogService.DefaultInstance 静态兜底统一走 ILogService
            try
            {
                LogService.DefaultInstance?.Debug($"[UiDispatcher] {caller} 调度失败（应用/Dispatcher 已关闭）: {ex.Message}");
            }
            catch (Exception)
            {
                // 日志兜底语境：故障源即日志通道自身，无日志可写（AGENTS §5.2.1-4）
            }
        }
    }
}
