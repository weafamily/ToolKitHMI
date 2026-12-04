namespace Allinone.Services.Can.Abstractions;

/// <summary>驱动可选能力：报告实际关闭阶段，任务只在关闭确认或失败后结束。</summary>
public interface ICanCloseProgress
{
    /// <summary>不同通道可在同一驱动内独立关闭；未声明时保持全局互斥。</summary>
    bool SupportsIndependentChannelClose => false;

    /// <summary>执行真实断开；report 为非阻塞阶段通知。</summary>
    Task AsyncDisconnectWithProgress(int channel, Action<CanCloseStage> report, CancellationToken ct);
}
