using System;
using Allinone.Models.Uds;

namespace Allinone.Services.Uds.Core
{
    /// <summary>
    /// 会话变更的"门内只记录、放门后发布"请求作用域收集器（P1-12 ①）。
    /// <para>
    /// 为什么不使用 <c>AsyncLocal</c> 执行流局部标记：<c>AsyncLocal</c> 的值随
    /// <see cref="System.Threading.ExecutionContext"/> 写时复制传播——派生执行流（<c>Task.Run</c>、
    /// 定时器回调、硬件回调）能读到父流写入的值，但其自身写入不回传父流。若用它承载
    /// "待发布快照"，执行门内派生流上的会话变更（如 S3 定时器回退）会写入派生流自己的槽，
    /// 而放门后的发布动作只读取请求流的槽 → 该次变更既不发布也不报错（事件静默丢失）；
    /// 反之若派生流启动晚于标记清空，则误判为"门外"而在持门期间立即发布。
    /// </para>
    /// <para>
    /// 本类型把"记录者"与"发布者"解耦到同一个请求作用域对象上：由持有执行门的请求创建，
    /// 发布方是 <see cref="Flush"/>，与"变更发生在哪条执行流上"彻底无关。
    /// </para>
    /// <para>
    /// 语义：同一请求内多次记录只保留<b>最后一次</b>快照（中间态无需通知，合并为最终状态）；
    /// <see cref="Flush"/> 先取走再发布，幂等且可重复调用；发布动作自身的异常由构造方注入的
    /// <c>publish</c> 委托负责隔离。线程安全：记录可能来自任意执行流，故用锁保护待发布槽；
    /// 发布在锁外执行，避免订阅者同步重入时形成嵌套锁。
    /// </para>
    /// </summary>
    public sealed class SessionChangeCollector
    {
        private readonly Action<UdsSessionInfo> _publish;
        private readonly object _sync = new();
        private UdsSessionInfo? _pending;

        /// <summary>
        /// 创建请求作用域的会话变更收集器。
        /// </summary>
        /// <param name="publish">发布动作（须自行隔离订阅者异常，不得向外抛出）</param>
        /// <exception cref="ArgumentNullException"><paramref name="publish"/> 为 null</exception>
        public SessionChangeCollector(Action<UdsSessionInfo> publish)
        {
            _publish = publish ?? throw new ArgumentNullException(nameof(publish));
        }

        /// <summary>
        /// 记录一次会话变更快照。合并语义：后到的快照覆盖先前的待发布值。
        /// </summary>
        /// <param name="snapshot">会话状态快照（不可变值，由状态机原子导出）</param>
        /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> 为 null</exception>
        public void Record(UdsSessionInfo snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            lock (_sync)
            {
                _pending = snapshot;
            }
        }

        /// <summary>
        /// 发布累积的会话变更。必须在执行权释放之后调用（订阅者不得在持门期间被调用）。
        /// 无待发布快照时不做任何事；快照在发布前即被取走，重复调用不会重复发布，
        /// 发布期间的新记录也不会被本次发布吞掉。
        /// </summary>
        public void Flush()
        {
            UdsSessionInfo? pending;
            lock (_sync)
            {
                pending = _pending;
                _pending = null;
            }

            if (pending != null)
            {
                _publish(pending);
            }
        }
    }
}