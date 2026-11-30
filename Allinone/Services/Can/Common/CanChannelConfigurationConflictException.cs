namespace Allinone.Services.Can.Common
{
    /// <summary>通道仍按原配置运行，未执行调用方要求的重配置。</summary>
    internal sealed class CanChannelConfigurationConflictException(int channel)
        : CanServiceException($"通道 {channel} 已按其他配置打开，请先断开再重新配置",
            domain: CanErrorDomain.Manager);
}
