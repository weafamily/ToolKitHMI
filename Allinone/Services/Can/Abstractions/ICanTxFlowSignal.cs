namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 发送让路信号（可选能力）。
    /// <para>
    /// 由 <c>CanServiceManager</c> 在“高优先级发送（手动/诊断报文）”入队时推送排队+在途数量，
    /// 驱动层周期发送任务在计数大于 0 时跳过当拍，避免周期帧与诊断请求争抢总线。
    /// 计数归零（发送完成/淘汰/取消）后周期任务按原周期恢复，跳过的一拍不补发。
    /// </para>
    /// </summary>
    public interface ICanTxFlowSignal
    {
        /// <summary>
        /// 设置高优先级发送的排队+在途数量。0 表示无高优先级流量，周期任务可正常发送。
        /// 实现必须线程安全并容忍任意调用顺序（可能在已断开/已释放后调用）。
        /// </summary>
        void SetHighPriorityPendingCount(int count);
    }
}
