using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models;
using Allinone.Services.Can.Common;
using Allinone.Models.Can;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 空 CAN 服务（Null Object 模式）。
    /// <para>
    /// 驱动未初始化（构造失败/加载失败）时，Manager 以本实例替代 null 引用：
    /// - 查询类操作返回安全默认值（-1 / 空集合 / 空列表 / -1.0）——调用方零判空；
    /// - 连接/发送类操作返回失败（false）或空操作；
    /// - <see cref="IsDisposed"/> 返回 false——"未初始化" ≠ "已释放"。
    /// </para>
    /// 阶段 2：从 Hardware 命名空间移入 Abstractions，Manager 不再反向依赖具体硬件目录，
    /// 可用 <see cref="IsNullObject"/> 统一识别，不再散落 ReferenceEquals 判断。
    /// </summary>
    internal sealed class NullCanService : ICanService, ICanCapabilityProvider
    {
        /// <summary>共享空对象实例（无状态，线程安全）。</summary>
        public static readonly NullCanService Instance = new();

        private NullCanService() { }

        /// <summary>空对象不声明任何能力（能力模型：未初始化 = 全部不支持）。</summary>
        public CanCapabilities Capabilities => CanCapabilities.None;

        /// <summary>无状态空对象，无需释放（幂等空实现）。</summary>
        public void Dispose() { }

        /// <summary>未初始化状态下硬件类型无意义，返回默认 KVASER（仅作展示占位）。</summary>
        public CanHardwareType HardwareType => CanHardwareType.KVASER;

        /// <summary>未初始化 ≠ 已释放。</summary>
        public bool IsDisposed => false;

        /// <summary>空对象标记：Manager 据此走降级分支。</summary>
        public bool IsNullObject => true;

        /// <summary>空对象无指标。</summary>
        public CanMetricsSnapshot GetMetricsSnapshot() => CanMetricsSnapshot.Empty;

        /// <summary>连接失败（驱动未初始化）。</summary>
        public Task<bool> AsyncConnect(CanChannelConfig config, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        /// <summary>断开为空操作。</summary>
        public Task AsyncDisconnect(int channel, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        /// <summary>发送失败（驱动未初始化）。</summary>
        public Task<bool> AsyncTransmit(CanMessage message, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        /// <summary>发送失败（驱动未初始化），分类为 NotSupported。</summary>
        public Task<TransmitResult> AsyncTransmitDetailed(
            CanMessage message, CancellationToken cancellationToken = default)
            => AsyncTransmitDetailed(message, CanSendOptions.Default, cancellationToken);

        /// <summary>发送失败（驱动未初始化），分类为 NotSupported。</summary>
        public Task<TransmitResult> AsyncTransmitDetailed(
            CanMessage message, CanSendOptions options, CancellationToken cancellationToken = default)
            => Task.FromResult(TransmitResult.Fail(
                "CAN 服务不可用（驱动未加载）", CanSendStatus.NotSupported));

        /// <summary>启动接收为空操作。</summary>
        public Task AsyncStartReceive(int channel, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        /// <summary>停止接收为空操作。</summary>
        public Task AsyncStopReceive(int channel, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        /// <summary>观察者注册为空操作（无消息可分发）。</summary>
        public void AttachObserver(ICanMessageObserver observer) { }

        /// <summary>观察者注销为空操作。</summary>
        public void DetachObserver(ICanMessageObserver observer) { }

        /// <summary>无已连接通道。</summary>
        public int GetConnectedChannel() => -1;

        /// <inheritdoc />
        public IReadOnlyList<int> GetConnectedChannels() => Array.Empty<int>();

        public bool IsListenOnly(int channel) => false;

        /// <summary>无可用通道。</summary>
        public IReadOnlyList<CanChannelInfo> GetAvailableChannels() => Array.Empty<CanChannelInfo>();

        /// <summary>无可用波特率。</summary>
        public IReadOnlyList<CanBaudrateInfo> GetBaudrateInfos(bool isCanFd) => Array.Empty<CanBaudrateInfo>();

        /// <summary>总线负载不可用。</summary>
        public Task<double> AsyncGetBusLoad(int channel, CancellationToken cancellationToken = default)
            => Task.FromResult(-1.0);

        /// <summary>错误帧计数不可用。</summary>
        public Task<long> AsyncGetErrorFrameCount(int channel, CancellationToken cancellationToken = default)
            => Task.FromResult(-1L);

        /// <summary>错误帧计数及来源均不可用。</summary>
        public Task<CanErrorFrameCount> AsyncGetErrorFrameCountDetail(
            int channel,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

        /// <summary>本节点发送错误事件计数不可用。</summary>
        public Task<long> AsyncGetLocalTxErrorCount(int channel, CancellationToken cancellationToken = default)
            => Task.FromResult(-1L);

        /// <summary>诊断刷新为空操作。</summary>
        public Task AsyncRefreshDiagnostics(int channel, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        /// <summary>控制器状态不可用。</summary>
        public Task<CanBusState> AsyncGetBusState(int channel, CancellationToken cancellationToken = default)
            => Task.FromResult(CanBusState.Unknown);

        /// <summary>错误计数器不可用。</summary>
        public Task<CanErrorCounters?> AsyncGetErrorCounters(int channel, CancellationToken cancellationToken = default)
            => Task.FromResult<CanErrorCounters?>(null);
    }
}
