using System;
using System.Threading.Tasks;

namespace Allinone.Globals
{
    /// <summary>
    /// 异步命令守卫（H-2 修复）：承载"命令体异常绝不允许逃逸到 UI 线程"这一横切契约。
    /// <para>
    /// 背景：Prism <c>DelegateCommand</c> 只接受 <see cref="Action"/>，
    /// <c>async () =&gt; await ...</c> 实为 async void——命令体内任何未被自身 try-catch 覆盖的异常
    /// 都会直接抛到 UI 线程同步上下文（演进为全局异常处理器的崩溃/告警弹窗），
    /// AGENTS §14.3 要求"异步命令内部 try-catch 全覆盖，禁止异常逃逸到 UI 线程"。
    /// 本类型把该契约收敛到<b>唯一入口</b>：命令 lambda 只做一行转调，
    /// 新增命令不再取决于作者是否记得包 try-catch。
    /// </para>
    /// <para>
    /// 异常落点分类：
    /// <list type="bullet">
    /// <item><see cref="OperationCanceledException"/> → 交 <c>onCanceled</c>
    ///     （取消是用户/生命周期行为，不是故障）；</item>
    /// <item>其余异常 → 交 <c>onFailure</c> 兜底（记日志 / 提示），<b>不再向上传播</b>。</item>
    /// </list>
    /// 兜底处理器自身的异常同样被吞掉（日志兜底语境：故障源即兜底通道自身，AGENTS §5.2.1-4），
    /// 避免"兜底处理反而成为新的逃逸源"。
    /// </para>
    /// </summary>
    public static class AsyncCommandGuard
    {
        /// <summary>
        /// 执行命令体并兜底其异常。
        /// </summary>
        /// <param name="commandBody">命令体（异步方法组或异步 lambda）</param>
        /// <param name="onFailure">非取消异常的兜底处理（通常记日志 + 用户提示）</param>
        /// <param name="onCanceled">取消路径处理（可选；未提供时静默忽略）</param>
        /// <returns>命令体执行完成的异步任务；永不因异常而失败</returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="commandBody"/> 或 <paramref name="onFailure"/> 为 null
        /// </exception>
        public static async Task RunAsync(
            Func<Task> commandBody,
            Action<Exception> onFailure,
            Action<OperationCanceledException>? onCanceled = null)
        {
            if (commandBody == null)
                throw new ArgumentNullException(nameof(commandBody));
            if (onFailure == null)
                throw new ArgumentNullException(nameof(onFailure));

            try
            {
                await commandBody();
            }
            catch (OperationCanceledException ex)
            {
                if (onCanceled == null)
                    return;

                try { onCanceled(ex); }
                catch (Exception) { /* 兜底通道自身故障，无日志可写（§5.2.1-4） */ }
            }
            catch (Exception ex)
            {
                try { onFailure(ex); }
                catch (Exception) { /* 兜底通道自身故障，无日志可写（§5.2.1-4） */ }
            }
        }
    }
}