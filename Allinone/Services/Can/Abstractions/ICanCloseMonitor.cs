namespace Allinone.Services.Can.Abstractions;

/// <summary>显式断开的提交和观察接口；等待预算耗尽只返回快照，不取消底层操作。</summary>
public interface ICanCloseMonitor
{
    /// <summary>发起或加入当前连接的断开。失败后再次调用可重试；取消令牌只取消本次等待。</summary>
    Task<CanCloseSnapshot> AsyncCloseChannel(int channel, TimeSpan wait, CancellationToken ct = default);

    /// <summary>查询当前驱动/通道最近一次关闭；不提交工作，不等待原生调用。</summary>
    CanCloseSnapshot? GetCloseStatus(int channel);
}
