using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using Allinone.Models;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 通道生命周期与身份（接口隔离：只关心"打开/关闭/当前通道"）。
    /// </summary>
    public interface ICanChannelLifecycle
    {
        /// <summary>硬件类型标识。</summary>
        CanHardwareType HardwareType { get; }

        /// <summary>当前服务是否已释放。</summary>
        bool IsDisposed { get; }

        /// <summary>
        /// 是否为空对象（Null Object 降级实现）。
        /// <para>
        /// 刻意命名为 <c>IsNullObject</c> 而非 <c>IsAvailable</c>：
        /// 新接口的 bool 成员在测试替身（Loose Mock）中默认是 <c>false</c>，
        /// 该命名保证"默认值 = 正常服务"，不会让既有测试被误判为不可用。
        /// </para>
        /// </summary>
        bool IsNullObject { get; }

        /// <summary>
        /// 连接指定 CAN 通道。
        /// </summary>
        /// <returns>连接成功返回 true；通道已被占用或不可用返回 false。</returns>
        Task<bool> ConnectAsync(CanChannelConfig config, CancellationToken cancellationToken = default);

        /// <summary>断开指定 CAN 通道。</summary>
        Task DisconnectAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 检查当前已连接的有效通道编号：恰好 1 个通道时返回该通道；0 个或多通道返回 -1。
        /// 多通道场景必须使用 <see cref="GetConnectedChannels"/> 显式指定通道。
        /// </summary>
        int GetConnectedChannel();

        /// <summary>所有仍需关闭的通道快照（含断开未确认的通道）。</summary>
        IReadOnlyList<int> GetConnectedChannels();

        /// <summary>
        /// 指定通道是否处于只听模式（ListenOnly）。
        /// 未连接或普通模式返回 false；用于 UDS 等主动发送方做入口拦截。
        /// </summary>
        bool IsListenOnly(int channel);
    }
}
