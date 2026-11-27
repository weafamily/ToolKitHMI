using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Hardware
{
    /// <summary>
    /// 虚拟 CAN 总线会话枢纽（Phase 0 测试基建）。
    /// <para>
    /// 同一 <c>sessionId</c> 下的多个 <see cref="VirtualCanService"/> 视为挂在同一条虚拟总线上：
    /// 发送方的帧会投递给其它成员；发送方自身的 Tx 回显由 <see cref="VirtualCanService"/>
    /// 在发送成功后本地投递（与真实驱动的 TXACK 回显对应）。
    /// </para>
    /// <para>
    /// 线程安全：成员增删与静态会话表受 <c>s_hubGate</c> 保护；广播时先在实例锁内快照成员，
    /// 再在锁外逐个投递，避免在持锁状态下重入观察者回调造成死锁。
    /// 无成员时自动从会话表移除，避免测试/长进程内累积空枢纽。
    /// </para>
    /// </summary>
    internal sealed class VirtualCanBusHub
    {
        private static readonly object s_hubGate = new();
        private static readonly ConcurrentDictionary<string, VirtualCanBusHub> s_hubs =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly object _gate = new();
        private readonly List<VirtualCanService> _members = new();

        private VirtualCanBusHub(string sessionId)
        {
            SessionId = sessionId;
        }

        /// <summary>虚拟总线会话标识（同一标识的实例互通）。</summary>
        public string SessionId { get; }

        /// <summary>当前会话成员数（诊断/测试用）。</summary>
        public int MemberCount
        {
            get { lock (_gate) { return _members.Count; } }
        }

        /// <summary>加入会话（不存在则创建）。</summary>
        public static VirtualCanBusHub Join(string sessionId, VirtualCanService member)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("会话标识不能为空", nameof(sessionId));
            if (member == null) throw new ArgumentNullException(nameof(member));

            lock (s_hubGate)
            {
                var hub = s_hubs.GetOrAdd(sessionId, id => new VirtualCanBusHub(id));
                lock (hub._gate)
                {
                    if (!hub._members.Contains(member))
                        hub._members.Add(member);
                }
                return hub;
            }
        }

        /// <summary>离开会话；最后一个成员离开时移除会话枢纽。</summary>
        public void Leave(VirtualCanService member)
        {
            if (member == null) return;

            lock (s_hubGate)
            {
                lock (_gate)
                {
                    _members.Remove(member);
                    if (_members.Count == 0)
                        s_hubs.TryRemove(SessionId, out _);
                }
            }
        }

        /// <summary>
        /// 把发送方的帧投递给同会话的其它成员。
        /// 发送方自身不接收（真实硬件同样不把 TX 帧回灌到业务链路）。
        /// </summary>
        public void Broadcast(VirtualCanService sender, CanMessage message)
        {
            if (sender == null) throw new ArgumentNullException(nameof(sender));
            if (message == null) throw new ArgumentNullException(nameof(message));

            VirtualCanService[] targets;
            lock (_gate)
            {
                targets = _members.ToArray();
            }

            foreach (var target in targets)
            {
                if (ReferenceEquals(target, sender)) continue;
                try
                {
                    target.DeliverFromBus(message);
                }
                catch (Exception)
                {
                    // 单个成员投递失败不影响其它成员（与观察者异常隔离策略一致）；
                    // 成员内部已自行记录日志，此处不再重复上报。
                }
            }
        }
    }
}
