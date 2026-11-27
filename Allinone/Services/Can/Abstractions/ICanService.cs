using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;
using Allinone.Models;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 通信核心服务接口。
    /// 定义通道连接管理、报文收发、设备信息查询等操作。
    /// 所有异步方法均支持 CancellationToken。
    /// </summary>
    public interface ICanService : IDisposable
    {
        /// <summary>硬件类型标识</summary>
        CanHardwareType HardwareType { get; }

        /// <summary>当前服务是否已释放</summary>
        bool IsDisposed { get; }

        /// <summary>
        /// 连接指定 CAN 通道。
        /// </summary>
        /// <param name="config">通道配置参数</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>连接成功返回 true；通道已被占用或不可用返回 false</returns>
        /// <exception cref="ObjectDisposedException">服务已释放</exception>
        /// <exception cref="ArgumentNullException">config 为 null</exception>
        /// <exception cref="CanServiceException">底层驱动出错</exception>
        Task<bool> ConnectAsync(CanChannelConfig config, CancellationToken cancellationToken = default);

        /// <summary>
        /// 断开指定 CAN 通道。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <exception cref="ObjectDisposedException">服务已释放</exception>
        /// <exception cref="CanServiceException">底层驱动出错</exception>
        Task DisconnectAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 发送一条 CAN 报文。
        /// </summary>
        /// <param name="message">报文内容</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>发送成功返回 true</returns>
        /// <exception cref="ObjectDisposedException">服务已释放</exception>
        /// <exception cref="ArgumentNullException">message 为 null</exception>
        /// <exception cref="CanServiceException">驱动错误、通道未连接、仲裁丢失等</exception>
        Task<bool> TransmitAsync(CanMessage message, CancellationToken cancellationToken = default);

        /// <summary>
        /// 发送一条 CAN 报文并返回带失败分类的详细结果（阶段 1：结果模型）。
        /// <para>
        /// 与 <see cref="TransmitAsync"/> 的区别仅在于失败可归因：
        /// 驱动在边界处把超时、仲裁丢失、未连接等映射为 <see cref="CanSendStatus"/>，
        /// 供批量发送、重试策略与统计使用。默认实现由硬件基类复用同一发送路径。
        /// </para>
        /// </summary>
        /// <param name="message">报文内容</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>详细发送结果</returns>
        Task<TransmitResult> TransmitDetailedAsync(CanMessage message, CancellationToken cancellationToken = default);

        /// <summary>
        /// 启动指定通道的报文接收监听。
        /// 监听启动后通过 ICanMessageObserver 接收消息通知。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <exception cref="ObjectDisposedException">服务已释放</exception>
        /// <exception cref="CanServiceException">启动失败</exception>
        Task StartReceiveAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止指定通道的报文接收监听。
        /// </summary>
        Task StopReceiveAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 注册消息观察者。
        /// </summary>
        void AttachObserver(ICanMessageObserver observer);

        /// <summary>
        /// 注销消息观察者。
        /// </summary>
        void DetachObserver(ICanMessageObserver observer);

        /// <summary>检查当前已连接的有效通道编号；无连接返回 -1。</summary>
        int GetConnectedChannel();

        /// <summary>枚举当前计算机上该硬件驱动可用的 CAN 通道信息列表。</summary>
        IReadOnlyList<CanChannelInfo> GetAvailableChannels();

        /// <summary>获取当前服务支持的可用波特率列表。</summary>
        IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd);

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>总线负载率（0.0 ~ 100.0），-1 表示不支持或无法获取</returns>
        Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数（ACK 错误 / 位填充 / CRC 等
        /// 错误事件，控制器/驱动硬件级检测）。仅供 UI 提示。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>累计错误帧数；未连接 / 不支持返回 -1</returns>
        Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default);
    }
}
