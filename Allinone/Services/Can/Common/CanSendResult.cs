using System;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 单帧发送结果分类（阶段 1：结果模型）。
    /// <para>
    /// 用于替代"只返回 bool"的隐式语义：调用方（批量发送、重试策略、统计、UI 提示）
    /// 可据此判断失败原因，决定是否重试以及如何归因。
    /// </para>
    /// </summary>
    public enum CanSendStatus
    {
        /// <summary>发送被驱动接受/成功；是否得到总线 ACK 由 <see cref="Delivery"/> 表示。</summary>
        Ok = 0,

        /// <summary>通道未连接或服务不可用。</summary>
        NotConnected,

        /// <summary>当前驱动未实现该发送能力（如空对象后端）。</summary>
        NotSupported,

        /// <summary>发送队列已关闭（Manager 已释放）。</summary>
        QueueClosed,

        /// <summary>发送队列已满，本条被拒绝（RejectNew 策略或写入失败）。</summary>
        QueueFull,

        /// <summary>发送队列已满，本条在排队期间被淘汰（DropOldest 策略）。</summary>
        QueueEvicted,

        /// <summary>驱动发送超时（canERR_TIMEOUT 等）。</summary>
        Timeout,

        /// <summary>仲裁丢失（总线竞争失败）。</summary>
        ArbitrationLost,

        /// <summary>控制器处于总线关闭状态，无法发送。</summary>
        BusOff,

        /// <summary>帧参数非法（长度/格式/远程帧不受支持等）。</summary>
        InvalidFrame,

        /// <summary>操作被取消。</summary>
        Canceled,

        /// <summary>驱动返回其它错误。</summary>
        DriverError,
    }

    /// <summary>
    /// 单帧发送结果（阶段 1：结果模型）。
    /// <para>
    /// 只读值类型：携带失败分类、驱动原始错误码、耗时与诊断文本。
    /// <see cref="CanSendStatus.Ok"/> 表示驱动已接受；是否确认总线 ACK 见 <see cref="Delivery"/>。
    /// 其它状态均表示本帧未被驱动接受。
    /// </para>
    /// </summary>
    public readonly record struct CanSendResult(
        CanSendStatus Status,
        int ErrorCode = 0,
        long ElapsedMicroseconds = 0,
        string? Detail = null)
    {
        /// <summary>
        /// 导致失败的原异常（仅异常路径设置）。
        /// <para>
        /// 保留它是为了兼容旧 <c>SendAsync</c> 契约："硬件发送异常向上传播"。
        /// 新接口 <c>SendFrameAsync</c> 消费分类结果，不直接抛出。
        /// </para>
        /// </summary>
        public Exception? Exception { get; init; }

        /// <summary>
        /// 投递语义：成功时为 <see cref="CanTxDelivery.Queued"/> 或 <see cref="CanTxDelivery.BusAck"/>，
        /// 失败时为 <see cref="CanTxDelivery.None"/>。
        /// </summary>
        public CanTxDelivery Delivery { get; init; }

        /// <summary>是否发送成功。</summary>
        public bool IsSuccess => Status == CanSendStatus.Ok;

        /// <summary>是否已得到总线 ACK（仅当驱动支持并请求了 ACK 等待）。</summary>
        public bool IsAcknowledged => IsSuccess && Delivery == CanTxDelivery.BusAck;

        /// <summary>
        /// 是否值得重试（阶段 3 的 TxRetryPolicy 使用）：
        /// 超时、仲裁丢失、排队被淘汰属于瞬时失败；未连接/参数非法/取消不重试。
        /// </summary>
        public bool IsRetryable => Status switch
        {
            CanSendStatus.Timeout => true,
            CanSendStatus.ArbitrationLost => true,
            CanSendStatus.QueueEvicted => true,
            CanSendStatus.QueueFull => true,
            _ => false,
        };

        /// <summary>构造成功结果。</summary>
        public static CanSendResult Ok(
            long elapsedMicroseconds = 0, CanTxDelivery delivery = CanTxDelivery.Queued) =>
            new(CanSendStatus.Ok, 0, elapsedMicroseconds) { Delivery = delivery };

        /// <summary>构造失败结果。</summary>
        public static CanSendResult Fail(
            CanSendStatus status,
            string? detail = null,
            int errorCode = 0,
            long elapsedMicroseconds = 0,
            Exception? exception = null)
        {
            if (status == CanSendStatus.Ok)
                throw new ArgumentException("失败结果的状态不能为 Ok", nameof(status));

            return new CanSendResult(status, errorCode, elapsedMicroseconds, detail)
            {
                Exception = exception,
                Delivery = CanTxDelivery.None,
            };
        }

        public override string ToString() =>
            Detail == null
                ? $"{Status}(code={ErrorCode}, {ElapsedMicroseconds}us)"
                : $"{Status}(code={ErrorCode}, {ElapsedMicroseconds}us): {Detail}";
    }
}
