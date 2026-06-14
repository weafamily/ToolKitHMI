using System;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 消息观察者接口（观察者模式）。
    /// 实现此接口并注册到 ICanService，即可接收报文及通道状态变更通知。
    /// </summary>
    public interface ICanMessageObserver
    {
        /// <summary>观察者标识（用于跟踪/调试）</summary>
        string ObserverId { get; }

        /// <summary>接收到 CAN 报文时回调。</summary>
        void OnMessageReceived(object sender, CanMessage message);

        /// <summary>通道连接状态发生变化时回调。</summary>
        void OnChannelStatusChanged(object sender, ChannelStatusInfo status);
    }
}
