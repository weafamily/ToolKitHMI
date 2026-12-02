using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// CAN 驱动层能力位。
    /// <para>
    /// 用于在连接前声明"当前驱动适配层已经实现哪些能力"，替代
    /// <c>GetBusLoadAsync</c> / <c>GetErrorFrameCountAsync</c> 返回 <c>-1</c> 的隐式约定，
    /// 让 UI 可以在不改动硬件的前提下决定控件是否可用。
    /// </para>
    /// <para>
    /// 约定：<b>只声明本层已实现的能力</b>。硬件支持但适配层尚未开放的功能（如接收过滤、
    /// 监听模式、错误计数器）不得置位，待对应功能落地时再打开，避免 UI 出现不可用的开关。
    /// </para>
    /// </summary>
    [Flags]
    public enum CanCapabilities
    {
        /// <summary>未声明任何能力（空对象或未知驱动）。</summary>
        None = 0,

        /// <summary>经典 CAN（经典帧格式）</summary>
        ClassicCan = 1 << 0,

        /// <summary>CAN FD 帧格式</summary>
        CanFd = 1 << 1,

        /// <summary>CAN FD 比特率切换（BRS）</summary>
        BitRateSwitch = 1 << 2,

        /// <summary>29 位扩展标识符</summary>
        ExtendedId = 1 << 3,

        /// <summary>远程帧（RTR）收发</summary>
        RemoteFrame = 1 << 4,

        /// <summary>硬件掩码过滤器</summary>
        MaskFilter = 1 << 5,

        /// <summary>硬件范围过滤器</summary>
        RangeFilter = 1 << 6,

        /// <summary>总线负载率查询</summary>
        BusUsage = 1 << 7,

        /// <summary>累计错误帧计数查询</summary>
        ErrorFrameCount = 1 << 8,

        /// <summary>错误计数器（TEC/REC）查询</summary>
        ErrorCounters = 1 << 9,

        /// <summary>总线状态（Active/Warning/Passive/BusOff）查询</summary>
        BusState = 1 << 10,

        /// <summary>
        /// 驱动层软件周期发送（服务层 <c>ICyclicTx</c> + 软件调度器）。
        /// <para>
        /// 仅表示"驱动适配层实现了周期发送入口"，节拍由软件调度器（1ms 定时器 + 线程池）
        /// 驱动，受系统负载与 GC 影响，低于 10ms 无法保证硬节拍。
        /// </para>
        /// <para>硬件/固件周期发送请声明 <see cref="HardwarePeriodicTx"/>，两者互不替代。</para>
        /// </summary>
        PeriodicTx = 1 << 11,

        /// <summary>只听模式（Listen Only，不向总线发送 ACK）</summary>
        ListenOnly = 1 << 12,

        /// <summary>发送回显（TXACK / TX echo）</summary>
        TxEcho = 1 << 13,

        /// <summary>可配置位时序（采样点 / TSEG / SJW；CAN FD 含 TDC 建模）</summary>
        ConfigurableBitTiming = 1 << 14,

        /// <summary>
        /// 硬件/固件周期发送（周期任务下沉到控制器，节拍不受主机软件调度影响）。
        /// <para>
        /// 与 <see cref="PeriodicTx"/> 语义不同：<see cref="PeriodicTx"/> 是驱动层软件调度，
        /// 本能力位表示周期帧由硬件按位定时精度发送（通常可稳定支持 1ms 及以下周期）。
        /// 声明后调用方应优先使用硬件周期通道，软件调度仅作降级。
        /// </para>
        /// <para>当前所有适配层均未实现，禁止提前声明（见能力契约测试）。</para>
        /// </summary>
        HardwarePeriodicTx = 1 << 15,
    }
}
