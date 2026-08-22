using System;
using System.Reflection;

namespace ToolKitHMI.Globals
{
    /// <summary>
    /// 致命异常分级器（AGENTS 5.2/5.3）：Service/ViewModel 层 <c>catch (Exception)</c> 处
    /// 必须调用本工具分级——致命异常（OOM/SEH/StackOverflow 等）重新抛出让进程崩溃，
    /// 普通异常转换为结果对象或状态提示。
    /// <para>
    /// 逻辑自 App.xaml.cs 私有方法提取（P0 修复：原实现仅全局异常处理器可用，
    /// ViewModel/Service 层无法复用同一分级标准，导致致命异常在各层被吞没）。
    /// </para>
    /// </summary>
    public static class FatalExceptionClassifier
    {
        /// <summary>
        /// 判断是否为致命异常 —— 这类异常不应被吞掉，应让进程崩溃，
        /// 避免应用进入不一致状态继续运行，造成数据损坏。
        /// <para>
        /// 递归展开 AggregateException / TypeInitializationException / TargetInvocationException
        /// 至最内层真实异常后再判断，避免"包装内的致命异常被误判为非致命"导致反复弹窗死循环。
        /// </para>
        /// </summary>
        /// <param name="ex">待判定的异常（null 视为非致命）</param>
        /// <returns>true = 致命异常（调用方必须重新抛出）</returns>
        public static bool IsFatal(Exception? ex)
        {
            if (ex == null) return false;
            ex = UnwrapToInnerMost(ex);

            // 展开后仍为 TypeInitializationException（无内部异常可展的纯包装）→ 判为致命：
            // 类型初始化失败意味着应用状态不可信，继续运行只会反复失败（弹窗死循环）
            if (ex is TypeInitializationException)
                return true;

            return ex is StackOverflowException          // 栈溢出，状态不可恢复
                || ex is OutOfMemoryException             // 内存耗尽，无法继续
                || ex is System.Runtime.InteropServices.SEHException  // 本机代码严重错误
                || ex is ThreadAbortException            // 线程被强制终止
                || ex is AccessViolationException;       // 内存访问违规
        }

        /// <summary>
        /// 递归展开包装型异常（AggregateException / TypeInitializationException / TargetInvocationException）
        /// 至最内层真实异常。
        /// 设计要点：
        /// 1. 用 while 迭代而非递归——解包逻辑自身不能冒栈溢出风险；
        /// 2. 终止条件：无内部异常可展（返回 null）或引用相同（ReferenceEquals 防异常图成环死循环）；
        /// 3. 空 AggregateException（InnerExceptions 为空）原样返回，由调用方按非致命处理。
        /// </summary>
        private static Exception UnwrapToInnerMost(Exception ex)
        {
            while (true)
            {
                Exception? inner = ex switch
                {
                    AggregateException ae when ae.InnerExceptions.Count > 0 => ae.InnerExceptions[0],
                    TypeInitializationException tie when tie.InnerException != null => tie.InnerException,
                    TargetInvocationException tie when tie.InnerException != null => tie.InnerException,
                    _ => null
                };

                if (inner == null || ReferenceEquals(inner, ex))
                    return ex;
                ex = inner;
            }
        }
    }
}
