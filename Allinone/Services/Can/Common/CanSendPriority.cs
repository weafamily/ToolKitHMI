namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 发送优先级（P1-5）。
    /// <para>
    /// High：手动发送、诊断/UDS 等关键帧；进入独立保留通道，不会被周期帧淘汰。<br/>
    /// Normal：普通一次性发送，进入主通道。<br/>
    /// Low：周期/后台流量，进入主通道，允许在满队列时被淘汰。
    /// </para>
    /// </summary>
    public enum CanSendPriority
    {
        Low = 0,
        Normal = 1,
        High = 2,
    }
}
