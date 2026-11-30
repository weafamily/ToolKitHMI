namespace Allinone.Services.Can.Abstractions;

/// <summary>关闭事务的当前阶段；只有 Closed 表示关闭已确认。</summary>
public enum CanCloseStage
{
    WaitingForGate, DrainingWrites, DisconnectingDriver, DrainingNativeCalls,
    WaitingForReceiveExit, ClosingHandle, Closed, Failed
}
