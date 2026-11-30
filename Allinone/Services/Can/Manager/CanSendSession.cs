using Allinone.Globals;
using Allinone.Services.Can.Abstractions;

namespace Allinone.Services.Can.Manager
{
    /// <summary>一次通道连接的发送目标与在途租约；同号重连不复用实例。</summary>
    internal sealed record CanSendSession(ICanService Service)
    {
        internal NativeCallGuard Writes { get; } = new();
    }
}
