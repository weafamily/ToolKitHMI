using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Observer
{
    /// <summary>
    /// CAN 消息主题（观察者模式中的 Subject）。
    /// 线程安全，管理观察者注册/注销和批量通知。
    /// 内部使用 ConcurrentDictionary 保证原子性，无需额外锁。
    /// 修复 P2-1：_disposed 改为 int + Interlocked 模式，与 HardwareServiceBase 一致；
    /// Attach 在 Dispose 后调用抛出 ObjectDisposedException；
    /// Notify 方法在 Dispose 后仍允许（处理 in-flight 消息），但不再接受新观察者。
    /// 修复 P2-7（增强）：ILogService 改为构造函数注入（_log 字段可空，向后兼容测试场景）；
    /// Debug.WriteLine 改为 _log?.Error(ex, ...)，无日志服务时降级到 Debug 兜底，保证可观测性。
    /// </summary>
    public sealed class CanMessageSubject : IDisposable
    {
        private readonly ConcurrentDictionary<string, ICanMessageObserver> _observers = new();
        private readonly ILogService? _log; // P2-7 增强：DI 注入统一日志入口
        private int _disposed; // 0=未释放, 1=已释放（P2-1 修复：Interlocked 保证可见性）

        public int ObserverCount => _observers.Count;

        /// <summary>无参构造（向后兼容单测 / 老调用方，无日志能力，仅 Debug 兜底）</summary>
        public CanMessageSubject() : this(null) { }

        /// <summary>注入构造（生产环境使用）</summary>
        /// <param name="log">日志服务，可空；为 null 时降级到 Debug.WriteLine</param>
        public CanMessageSubject(ILogService? log)
        {
            _log = log;
        }

        /// <summary>注册观察者。同一 ObserverId 重复注册会覆盖旧实例。</summary>
        public void Attach(ICanMessageObserver observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            // P2-1 修复：Dispose 后禁止注册新观察者
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(CanMessageSubject));
            _observers[observer.ObserverId] = observer;
        }

        /// <summary>注销指定观察者。</summary>
        public void Detach(ICanMessageObserver observer)
        {
            if (observer == null) return;
            // P2-1：Dispose 后仍允许 Detach（清理操作）
            _observers.TryRemove(observer.ObserverId, out _);
        }

        /// <summary>根据 ObserverId 注销观察者。</summary>
        public void Detach(string observerId)
        {
            if (string.IsNullOrEmpty(observerId)) return;
            _observers.TryRemove(observerId, out _);
        }

        /// <summary>清空所有观察者。</summary>
        public void Clear()
        {
            _observers.Clear();
        }

        /// <summary>
        /// 向所有已注册的观察者通知报文接收事件。
        /// 修复 P0：原同步调用 observer.OnMessageReceived，
        /// 若观察者回调慢（UI 同步/慢存储）会阻塞调用方（Kvaser/Tosun 接收线程），导致报文丢失。
        /// 改用 ThreadPool.QueueUserWorkItem 异步调度，单个观察者慢不影响其他观察者、也不阻塞接收线程。
        /// 修复 P2-7：观察者异常通过 ILogService.Error(ex, ...) 记录，便于统一日志归集；
        /// _log 为 null 时降级到 Debug.WriteLine，保证可观测性兜底。
        /// </summary>
        public void NotifyMessageReceived(object sender, CanMessage message)
        {
            // P2-1：Dispose 后允许 Notify（in-flight 消息仍需投递），但 _observers 已被 Clear，快照为空
            var snapshot = _observers.Values.ToArray();
            if (snapshot.Length == 0) return;

            foreach (var observer in snapshot)
            {
                ThreadPool.QueueUserWorkItem(state =>
                {
                    var obs = (ICanMessageObserver)state!;
                    try { obs.OnMessageReceived(sender, message); }
                    catch (Exception ex)
                    {
                        // P2-7 增强：优先走 ILogService，无日志时 Debug 兜底
                        if (_log != null)
                            _log.Error(ex, $"Observer '{obs.ObserverId}' OnMessageReceived 异常");
                        else
                            Debug.WriteLine($"[CanMessageSubject] Observer '{obs.ObserverId}' OnMessageReceived 异常: {ex.GetType().Name}: {ex.Message}");
                    }
                }, observer);
            }
        }

        /// <summary>
        /// 向所有已注册的观察者通知通道状态变更。
        /// 同样异步调度到 ThreadPool，避免阻塞调用方。
        /// 修复 P2-7：观察者异常通过 ILogService.Error 记录。
        /// </summary>
        public void NotifyChannelStatus(object sender, ChannelStatusInfo status)
        {
            var snapshot = _observers.Values.ToArray();
            if (snapshot.Length == 0) return;

            foreach (var observer in snapshot)
            {
                ThreadPool.QueueUserWorkItem(state =>
                {
                    var obs = (ICanMessageObserver)state!;
                    try { obs.OnChannelStatusChanged(sender, status); }
                    catch (Exception ex)
                    {
                        if (_log != null)
                            _log.Error(ex, $"Observer '{obs.ObserverId}' OnChannelStatusChanged 异常");
                        else
                            Debug.WriteLine($"[CanMessageSubject] Observer '{obs.ObserverId}' OnChannelStatusChanged 异常: {ex.GetType().Name}: {ex.Message}");
                    }
                }, observer);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Clear();
        }
    }
}
