using System;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 通信核心服务接口（组合接口）。
    /// <para>
    /// 阶段 2 起按职责拆分为多个窄接口，本接口只做组合，供 Manager/工厂等
    /// 需要完整能力的调用方使用；批量发送、WPF-free 类库等应依赖窄接口
    /// （如 <see cref="ICanTransmitChannel"/>、<see cref="ICanDiagnostics"/>）。
    /// </para>
    /// <para>
    /// 注意：此处不重复声明成员，避免与父接口产生显式实现歧义。
    /// </para>
    /// </summary>
    public interface ICanService :
        ICanChannelLifecycle,
        ICanTransmitChannel,
        ICanReceiveChannel,
        ICanDeviceCatalog,
        ICanDiagnostics,
        ICanCapabilityProvider,
        ICanMetricsProvider,
        IDisposable
    {
    }
}
