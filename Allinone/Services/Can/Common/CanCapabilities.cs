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

        /// <summary>驱动层周期发送（含硬件周期发送能力）</summary>
        PeriodicTx = 1 << 11,

        /// <summary>只听模式（Listen Only，不向总线发送 ACK）</summary>
        ListenOnly = 1 << 12,

        /// <summary>发送回显（TXACK / TX echo）</summary>
        TxEcho = 1 << 13,

        /// <summary>可配置位时序（采样点 / TSEG / SJW；CAN FD 含 TDC 建模）</summary>
        ConfigurableBitTiming = 1 << 14,
    }
}
