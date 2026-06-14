using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Models;

namespace ToolKitHMI.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 服务管理器接口（门面模式）。
    /// 对外提供统一的 CAN 操作入口，隔离 ViewModel 与具体 Manager 实现的耦合。
    /// 支持单元测试 Mock。
    /// </summary>
    public interface ICanServiceManager : IDisposable
    {
        /// <summary>当前硬件类型</summary>
        CanHardwareType CurrentHardwareType { get; }

        /// <summary>当前服务是否可用</summary>
        bool IsAvailable { get; }

        /// <summary>观察者主题，所有硬件实例的报文/状态变更均通过此主题分发</summary>
        Observer.CanMessageSubject MessageSubject { get; }

        /// <summary>
        /// 运行时切换 CAN 硬件类型。
        /// 会先断开旧服务的所有连接，再激活新服务。
        /// </summary>
        Task SwitchHardwareAsync(CanHardwareType newType, CancellationToken ct = default);

        /// <summary>连接指定通道并自动启动接收监听</summary>
        Task<bool> ConnectChannelAsync(CanChannelConfig config, CancellationToken ct = default);

        /// <summary>断开指定通道</summary>
        Task DisconnectChannelAsync(int channel, CancellationToken ct = default);

        /// <summary>
        /// 发送 CAN 报文（带队列缓冲和流控）。
        /// 高频调用时自动排队，避免硬件缓冲区溢出。
        /// </summary>
        Task<bool> SendAsync(CanMessage message, CancellationToken ct = default);

        /// <summary>获取当前服务支持的波特率列表</summary>
        IReadOnlyList<CanBaudrateInfo> GetBaudrates(bool isCanFd);

        /// <summary>枚举当前硬件驱动可用的通道信息</summary>
        IReadOnlyList<CanChannelInfo> GetAvailableChannels();

        /// <summary>获取当前已连接的有效通道编号</summary>
        int GetConnectedChannel();

        /// <summary>
        /// 注册观察者到 Manager 统一主题。
        /// 注意：观察者只注册到 Manager 层，避免双重通知。
        /// </summary>
        void AttachObserver(ICanMessageObserver observer);

        /// <summary>注销观察者</summary>
        void DetachObserver(ICanMessageObserver observer);
    }
}
