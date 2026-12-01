using System;

namespace Allinone.Globals
{
    /// <summary>
    /// 安全事件派发：逐个订阅者隔离异常。
    /// <para>
    /// 驱动接收线程 / 回调线程直接 <c>Event?.Invoke</c> 时，任一订阅者（通常是 UI 或脚本）
    /// 抛异常都会中断后续订阅者，并可能被驱动层计为接收失败（连续失败后整通道 Faulted）。
    /// 统一通过本方法派发：单个订阅者失败只记录、不扩散；致命异常（OOM/栈溢出等）仍然上抛。
    /// </para>
    /// </summary>
    public static class SafeEventInvoker
    {
        /// <summary>
        /// 依次调用所有订阅者，返回失败订阅者数量。
        /// </summary>
        /// <param name="handler">事件委托（可为 null）</param>
        /// <param name="sender">事件源</param>
        /// <param name="args">事件参数</param>
        /// <param name="onError">单个订阅者异常时的回调（用于计数/采样日志）</param>
        public static int Invoke<TArgs>(
            EventHandler<TArgs>? handler,
            object sender,
            TArgs args,
            Action<Exception>? onError = null)
        {
            if (handler == null)
                return 0;

            int failures = 0;
            foreach (Delegate callback in handler.GetInvocationList())
            {
                try
                {
                    ((EventHandler<TArgs>)callback)(sender, args);
                }
                catch (Exception ex)
                {
                    if (FatalExceptionClassifier.IsFatal(ex))
                        throw;

                    failures++;
                    try
                    {
                        onError?.Invoke(ex);
                    }
                    catch (Exception reportEx) when (!FatalExceptionClassifier.IsFatal(reportEx))
                    {
                        // 错误上报自身失败时也不能打断其余订阅者
                    }
                }
            }

            return failures;
        }
    }
}
