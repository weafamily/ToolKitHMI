using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Observer
{
    /// <summary>
    /// CAN 消息主题（观察者模式中的 Subject）。
    /// 线程安全，管理观察者注册/注销和批量通知。
    /// 内部使用 ConcurrentDictionary 保证原子性，无需额外锁。
    /// </summary>
    public sealed class CanMessageSubject : IDisposable
    {
        private readonly ConcurrentDictionary<string, ICanMessageObserver> _observers = new();
        private bool _disposed;

        public int ObserverCount => _observers.Count;

        /// <summary>注册观察者。同一 ObserverId 重复注册会覆盖旧实例。</summary>
        public void Attach(ICanMessageObserver observer)
        {
            if (observer == null) throw new ArgumentNullException(nameof(observer));
            _observers[observer.ObserverId] = observer;
        }

        /// <summary>注销指定观察者。</summary>
        public void Detach(ICanMessageObserver observer)
        {
            if (observer == null) return;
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

        /// <summary>向所有已注册的观察者通知报文接收事件。</summary>
        public void NotifyMessageReceived(object sender, CanMessage message)
        {
            var snapshot = _observers.Values.ToArray();

            foreach (var observer in snapshot)
            {
                try { observer.OnMessageReceived(sender, message); }
                catch
                {
                    // 单个观察者异常不影响其他观察者
                }
            }
        }

        /// <summary>向所有已注册的观察者通知通道状态变更。</summary>
        public void NotifyChannelStatus(object sender, ChannelStatusInfo status)
        {
            var snapshot = _observers.Values.ToArray();

            foreach (var observer in snapshot)
            {
                try { observer.OnChannelStatusChanged(sender, status); }
                catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
        }
    }
}
