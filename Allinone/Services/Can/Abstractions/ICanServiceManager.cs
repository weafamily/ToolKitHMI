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
    /// CAN 服务管理器接口（门面模式）。
    /// 对外提供统一的 CAN 操作入口，隔离 ViewModel 与具体 Manager 实现的耦合。
    /// 支持单元测试 Mock。
    /// 修复 P1：原接口暴露 Observer.CanMessageSubject 导致抽象层反向依赖 Observer 实现层。
    /// 改用包装方法 AttachObserver/DetachObserver（已存在），移除 Subject 直接访问。
    /// <para>
    /// 生命周期：同时支持 <see cref="IDisposable"/> 与 <see cref="IAsyncDisposable"/>；
    /// 在 UI 线程关闭/切驱动时应优先使用 <see cref="IAsyncDisposable.DisposeAsync"/>，
    /// 避免同步等待发送循环/派发循环退出造成界面卡顿。
    /// </para>
    /// </summary>
    public interface ICanServiceManager : IDisposable, IAsyncDisposable, ICanCloseMonitor
    {
        /// <summary>当前硬件类型</summary>
        CanHardwareType CurrentHardwareType { get; }

        /// <summary>
        /// 当前驱动的能力声明。
        /// 由实现 <see cref="ICanCapabilityProvider"/> 的服务提供；
        /// 空对象或未实现该接口的驱动返回 <see cref="CanCapabilities.None"/>。
        /// </summary>
        CanCapabilities Capabilities { get; }

        /// <summary>
        /// 设置指定通道的接收过滤规则（阶段 4）。
        /// 空集合表示全部接收；多条规则为“或”关系。
        /// </summary>
        /// <returns>当前驱动支持接收过滤返回 true；不支持返回 false。</returns>
        bool SetReceiveFilters(int channel, IReadOnlyList<CanFilter> filters);

        /// <summary>读取指定通道当前生效的接收过滤规则；不支持时返回空集合。</summary>
        IReadOnlyList<CanFilter> GetReceiveFilters(int channel);

        /// <summary>
        /// 启动/替换驱动层周期发送（阶段 4）。同一通道只保留一个周期任务。
        /// </summary>
        /// <returns>当前驱动支持周期发送并成功启动返回 true。</returns>
        Task<bool> StartCyclicAsync(CanMessage frame, TimeSpan period);

        /// <summary>停止指定通道的驱动层周期发送。</summary>
        Task<bool> StopCyclicAsync(int channel);

        /// <summary>停止所有通道的驱动层周期发送。</summary>
        void StopAllCyclic();

        /// <summary>指定通道是否存在活动的驱动层周期任务。</summary>
        bool IsCyclicActive(int channel);

        /// <summary>
        /// 获取当前驱动通道的 CAN 控制器状态。
        /// 驱动未实现 <see cref="ICanDiagnostics"/> 或未声明 <see cref="CanCapabilities.BusState"/> 时返回
        /// <see cref="CanBusState.Unknown"/>。
        /// </summary>
        Task<CanBusState> GetBusStateAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取当前驱动通道的错误计数器快照。
        /// 驱动未实现 <see cref="ICanDiagnostics"/> 或未声明 <see cref="CanCapabilities.ErrorCounters"/> 时返回 <c>null</c>。
        /// </summary>
        Task<CanErrorCounters?> GetErrorCountersAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 指定通道当前是否可提供控制器状态。
        /// 驱动实现 <see cref="ICanChannelDiagnostics"/> 时按其精确结果；否则回退为 <c>true</c>，
        /// 由驱动级 <see cref="CanCapabilities.BusState"/> 能力位兜底。
        /// </summary>
        bool IsBusStateSupported(int channel);

        /// <summary>
        /// 指定通道当前是否可提供 TEC/REC 错误计数器。
        /// 驱动实现 <see cref="ICanChannelDiagnostics"/> 时按其精确结果；否则回退为 <c>true</c>。
        /// </summary>
        bool IsErrorCountersSupported(int channel);

        /// <summary>当前服务是否可用</summary>
        bool IsAvailable { get; }

        /// <summary>
        /// 发送队列当前积压数量（监控用）。
        /// 周期发送可据此在高频周期下跳过本拍，避免积压把 UDS 等实时请求挤出队列（队列满时淘汰最旧条目）。
        /// </summary>
        int PendingSendCount { get; }

        /// <summary>
        /// 获取 CAN 指标快照（P1-0）：驱动通道计数 + 发送队列 + 派发层。
        /// 纯内存读取，不触发原生调用，可在 UI 线程低频轮询。
        /// </summary>
        CanMetricsSnapshot GetMetricsSnapshot();

        /// <summary>
        /// 运行时切换 CAN 硬件类型。
        /// 会先断开旧服务的所有连接，再激活新服务。
        /// 修复 P1：内部使用 SemaphoreSlim 串行化，避免与 ConnectChannelAsync 之间的竞态。
        /// </summary>
        Task SwitchHardwareAsync(CanHardwareType newType, CancellationToken ct = default);

        /// <summary>连接指定通道并自动启动接收监听</summary>
        Task<bool> ConnectChannelAsync(CanChannelConfig config, CancellationToken ct = default);

        /// <summary>
        /// 连接指定通道（详细版），返回结构化结果包含错误信息和错误码。
        /// 推荐使用此方法替代 ConnectChannelAsync 以获取精确的失败原因。
        /// </summary>
        Task<CanOperationResult> ConnectChannelDetailedAsync(CanChannelConfig config, CancellationToken ct = default);

        /// <summary>等待当前关闭完成；取消只放弃等待。需要有界观察时使用 CloseChannelAsync。</summary>
        Task DisconnectChannelAsync(int channel, CancellationToken ct = default);

        /// <summary>
        /// 发送 CAN 报文（带队列缓冲和流控）。
        /// 高频调用时自动排队，避免硬件缓冲区溢出。
        /// 等待条目完成信号：true=硬件发送成功；false=入队被拒绝/条目被淘汰/硬件发送失败。
        /// 报文只属于入队时的连接。提交驱动前可取消；已提交后等待驱动结果，不承诺撤回。
        /// </summary>
        Task<bool> SendAsync(CanMessage message, CancellationToken ct = default);

        /// <summary>
        /// 发送 CAN 报文（可指定优先级与投递语义，P1-5）。
        /// <para>
        /// <see cref="CanSendOptions.Priority"/> 为 <see cref="CanSendPriority.High"/> 时进入独立保留通道：
        /// 不会被周期帧洪峰按 DropOldest 淘汰；保留通道满时返回 false（<see cref="CanSendStatus.QueueFull"/>，可重试），
        /// 不静默丢弃。默认 Normal 行为与 <see cref="SendAsync(CanMessage, CancellationToken)"/> 完全一致。
        /// </para>
        /// </summary>
        Task<bool> SendAsync(CanMessage message, CanSendOptions options, CancellationToken ct = default);

        /// <summary>
        /// 发送单帧并返回带失败分类的详细结果（阶段 1：结果模型）。
        /// <para>
        /// 与 <see cref="SendAsync"/> 共用同一条队列与流控路径；失败时通过
        /// <see cref="CanSendStatus"/> 区分入队拒绝、满队淘汰、驱动超时、未连接等原因，
        /// 供批量发送、重试策略与统计使用。取消/释放语义与 <see cref="SendAsync"/> 一致。
        /// </para>
        /// </summary>
        Task<CanSendResult> SendFrameAsync(CanMessage message, CancellationToken ct = default);

        /// <summary>
        /// 发送单帧并返回带失败分类与投递语义的详细结果（可指定优先级/是否等待总线 ACK）。
        /// <para>
        /// 与 <see cref="SendAsync"/> 共用同一条队列与流控路径。诊断请求可请求 ACK：
        /// 支持确认的驱动返回 <see cref="CanTxDelivery.BusAck"/>，不支持的驱动降级为
        /// <see cref="CanTxDelivery.Queued"/>，调用方据此区分“已上总线”与“仅入队”。
        /// </para>
        /// </summary>
        Task<CanSendResult> SendFrameAsync(
            CanMessage message, CanSendOptions options, CancellationToken ct = default);

        /// <summary>
        /// 从 TSCAN server 重新读取真实通道映射，覆盖 CanChannels。
        /// 仅 TOSUN 驱动下生效；其他驱动直接返回 false。
        /// 修复 P1：失败时通过此方法返回值通知 UI，CanChannels 保留过期数据的"静默失败"问题。
        /// </summary>
        CanMappingRefreshResult RefreshTosunMappings();

        /// <summary>检查当前驱动是否已加载通道映射（仅 TOSUN 驱动有效）。
        /// 用于连接前校验：若未加载映射，提示用户先刷新。</summary>
        /// <returns>true=已加载映射，false=未加载映射或非 TOSUN 驱动</returns>
        bool IsTosunMappingLoaded();

        /// <summary>
        /// 应用 TOSUN 映射查询设置（应用名 + 全量映射要求），并使已加载的映射缓存失效。
        /// 仅当前进程有效，不持久化；非 TOSUN 驱动或驱动未实现能力接口时返回失败。
        /// </summary>
        CanOperationResult ApplyTosunMappingSettings(string? appName, bool requireFullChannelMapping);

        /// <summary>
        /// 打开 TSMaster GUI 窗口（硬件配置 + 通道映射），并刷新通道映射。
        /// 仅 TOSUN 驱动下有效；其他驱动直接返回 false。
        /// </summary>
        /// <param name="ct">取消令牌</param>
        /// <returns>成功打开并刷新返回 true；非 TOSUN 硬件或失败返回 false</returns>
        Task<bool> OpenTosunGuiAsync(CancellationToken ct = default);

        /// <summary>获取当前服务支持的波特率列表</summary>
        IReadOnlyList<CanBaudrateInfo> GetBaudrates(bool isCanFd);

        /// <summary>枚举当前硬件驱动可用的通道信息</summary>
        IReadOnlyList<CanChannelInfo> GetAvailableChannels();

        /// <summary>
        /// 热插拔重扫描：强制当前硬件驱动重新初始化/重枚举设备通道。
        /// 用于设备热插拔（USB 插入/拔出）后刷新通道列表。驱动支持重扫描时
        /// （Kvaser 重初始化 CANlib、TOSUN 重读 server 映射）执行实时重枚举，
        /// 不支持时降级为普通枚举。<b>本方法保证不抛异常</b>，失败返回空列表。
        /// </summary>
        IReadOnlyList<CanChannelInfo> RefreshAvailableChannels();

        /// <summary>
        /// 处理 OS 层设备到达/移除事件，按物理在位精准裁剪通道（热插拔修复）。
        /// 当前驱动实现对应处理逻辑（如 TOSUN 按 USB 序列号/VID 剔除已拔出设备）时路由给它；
        /// 不支持的驱动降级为返回当前可用通道（不裁剪）。<b>本方法保证不抛异常</b>。
        /// </summary>
        /// <param name="e">设备变更事件（含 Kind / Vid / Serial）。</param>
        /// <returns>裁剪后的当前通道列表。</returns>
        IReadOnlyList<CanChannelInfo> ApplyPhysicalDeviceRemoval(DeviceChangeEventArgs e);

        /// <summary>
        /// 当前已连接的有效通道编号：恰好 1 个通道时返回该通道；0 个或多通道返回 -1。
        /// 多通道场景必须改用 <see cref="ConnectedChannels"/> 显式指定通道。
        /// </summary>
        int GetConnectedChannel();

        /// <summary>
        /// 获取当前 CAN 连接状态快照。
        /// 驱动未初始化（构造失败降级）/ 已释放 / 查询失败时返回安全默认值，
        /// <b>本方法保证永不抛异常</b>——内部降级状态由 Manager 封装，调用方无需了解实现细节。
        /// </summary>
        /// <returns>不可变的连接状态快照（含驱动类型、可用性、通道号、通道名）</returns>
        CanConnectionSnapshot GetConnectionSnapshot();

        /// <summary>
        /// 注册观察者到 Manager 层统一主题。
        /// 修复 P1：消费方通过此方法接入，不再直接访问 Subject。
        /// </summary>
        void AttachObserver(ICanMessageObserver observer);

        /// <summary>注销观察者</summary>
        void DetachObserver(ICanMessageObserver observer);

        /// <summary>
        /// 获取指定通道的 CAN 总线负载率。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>总线负载率（0.0 ~ 100.0），-1 表示不支持或无法获取</returns>
        Task<double> GetBusLoadAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道自本次连接起累计收到的总线错误帧数（硬件级错误事件计数，UI 提示用）。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>累计错误帧数；未连接 / 不支持返回 -1</returns>
        Task<long> GetErrorFrameCountAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取错误帧计数及其实际来源（官方统计 / 回调兜底 / 待建立 / 未知）。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>计数与来源；未连接 / 不支持时 Count 为 -1</returns>
        Task<CanErrorFrameCount> GetErrorFrameCountDetailAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取指定通道自本次连接起累计的本节点发送错误事件数（TXERR 上升沿等，单位为事件）。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>累计事件数；未连接 / 不支持返回 -1</returns>
        Task<long> GetLocalTxErrorCountAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>强制刷新通道诊断缓存（错误事件后立即取新快照；不支持时为空操作）。</summary>
        Task RefreshDiagnosticsAsync(int channel, CancellationToken cancellationToken = default);

        /// <summary>指定通道是否处于只听模式（未连接/普通模式返回 false）。</summary>
        bool IsListenOnly(int channel);

        /// <summary>结构化总线错误事件（阶段 4）：驱动丢弃错误帧时转发给上层。</summary>
        event EventHandler<CanBusError>? BusError;
    }
}
