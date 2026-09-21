using System;
using System.Threading;

namespace Allinone.Globals
{
    /// <summary>
    /// 页面级请求取消作用域（H-3 修复）：封装"可取消的在途请求令牌 + 页面生命周期作废"的并发不变量，
    /// 取代 ViewModel 直接持有的可空 <see cref="CancellationTokenSource"/> 字段。
    /// <para>
    /// 解决的问题：销毁时把 CTS 字段置 null 的做法，会让令牌取值抛
    /// <see cref="NullReferenceException"/>——取消点常写作 <c>Token.ThrowIfCancellationRequested()</c>，
    /// 在真正判断取消之前就先解引用字段，于是"用户主动退出/导航"被上层 catch 成
    /// "命令执行异常"并写入一条误导性的错误日志。本类型保证：
    /// <list type="bullet">
    /// <item><b>作废后令牌依然可读</b>：返回<b>已取消</b>的令牌（语义为"该作用域内一切请求均已取消"），
    ///     调用方无需判空、取消点写法无需改造；</item>
    /// <item><b>生命周期语义单一</b>：<see cref="Reset"/>（页面常驻：导航离开 / CAN 断开后仍需可用令牌）
    ///     与 <see cref="Dispose"/>（页面销毁：永久作废）各司其职；</item>
    /// <item><b>幂等</b>：重复调用安全；作废后再 <see cref="Reset"/> 不复活
    ///     （不新建无人释放的 CTS，AGENTS §4.1）。</item>
    /// </list>
    /// 状态读写由单一锁保护；临界区内仅做引用交换，不 await、不调用外部方法（AGENTS §3.2）。
    /// </para>
    /// </summary>
    public sealed class PageRequestScope : IDisposable
    {
        /// <summary>已作废作用域对外返回的令牌：恒为已取消状态。</summary>
        private static readonly CancellationToken CanceledToken = new(canceled: true);

        /// <summary>
        /// 状态与令牌的单一保护锁：<see cref="Token"/> 读取可能来自后台续体，
        /// <see cref="Reset"/> / <see cref="Dispose"/> 来自 UI 线程；临界区内仅交换引用，无 await。
        /// </summary>
        private readonly object _sync = new();

        /// <summary>当前令牌源；null 表示作用域已作废（<see cref="Dispose"/> 之后）。</summary>
        private CancellationTokenSource? _cts = new();

        /// <summary>
        /// 页面级请求取消令牌。作用域已作废时返回<b>已取消</b>的令牌
        /// （而非抛异常，也非"永不取消"的默认令牌），因此取消点无需判空。
        /// </summary>
        public CancellationToken Token
        {
            get
            {
                lock (_sync)
                {
                    return _cts?.Token ?? CanceledToken;
                }
            }
        }

        /// <summary>
        /// 取消在途请求并重建令牌（导航离开 / CAN 断开时调用）。
        /// 与 <see cref="Dispose"/> 的区别：页面常驻（KeepAlive=true），下次进入仍需可用令牌。
        /// 作用域已作废时为无操作。
        /// </summary>
        public void Reset()
        {
            CancellationTokenSource? previous;
            lock (_sync)
            {
                if (_cts == null)
                    return;

                previous = _cts;
                _cts = new CancellationTokenSource();
            }

            // 锁外取消：Cancel 会同步执行已注册回调（外部代码），持锁调用违反 AGENTS §3.2
            CancelAndDispose(previous);
        }

        /// <summary>
        /// 取消在途请求并<b>永久作废</b>作用域（页面销毁时调用）。幂等。
        /// 作废后 <see cref="Token"/> 恒为已取消令牌。
        /// </summary>
        public void Dispose()
        {
            CancellationTokenSource? previous;
            lock (_sync)
            {
                previous = _cts;
                _cts = null;
            }

            CancelAndDispose(previous);
        }

        /// <summary>
        /// 取消并释放令牌源。释放竞态下容忍"已被并发释放"与"回调集合异常"
        /// （AGENTS §5.2.1-1 释放路径 / §5.2.1-2 CTS 触发点）。
        /// </summary>
        private static void CancelAndDispose(CancellationTokenSource? cts)
        {
            if (cts == null)
                return;

            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* CTS 已被并发释放（§5.2.1-2） */ }
            catch (AggregateException) { /* 已注册回调抛出的异常由回调方自身观察（§5.2.1-1） */ }

            try { cts.Dispose(); }
            catch (ObjectDisposedException) { /* CTS 已被并发释放（§5.2.1-1） */ }
        }
    }
}