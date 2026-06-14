using System;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Observer
{
    /// <summary>
    /// 方便 ViewModel 快速创建匿名观察者的扩展方法。
    /// </summary>
    public static class ObserverExtensions
    {
        /// <summary>
        /// 创建一个匿名观察者，仅关注 OnMessageReceived 回调。
        /// </summary>
        public static ICanMessageObserver CreateMessageObserver(
            string id,
            Action<object, CanMessage> onMessageReceived,
            Action<object, ChannelStatusInfo>? onChannelStatus = null)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (onMessageReceived == null) throw new ArgumentNullException(nameof(onMessageReceived));

            return new AnonymousObserver(id, onMessageReceived, onChannelStatus);
        }

        private sealed class AnonymousObserver : ICanMessageObserver
        {
            public string ObserverId { get; }
            private readonly Action<object, CanMessage> _onMessage;
            private readonly Action<object, ChannelStatusInfo>? _onStatus;

            public AnonymousObserver(string id, Action<object, CanMessage> onMessage,
                Action<object, ChannelStatusInfo>? onStatus)
            {
                ObserverId = id;
                _onMessage = onMessage;
                _onStatus = onStatus;
            }

            public void OnMessageReceived(object sender, CanMessage message) =>
                _onMessage(sender, message);

            public void OnChannelStatusChanged(object sender, ChannelStatusInfo status) =>
                _onStatus?.Invoke(sender, status);
        }
    }
}
