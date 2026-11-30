namespace Allinone.Services.Can.Abstractions;

/// <summary>驱动可选能力：报告实际关闭阶段，任务只在关闭确认或失败后结束。</summary>
public interface ICanCloseProgress
{
    /// <summary>执行真实断开；report 为非阻塞阶段通知。</summary>
    Task DisconnectWithProgressAsync(int channel, Action<CanCloseStage> report, CancellationToken ct);
}
