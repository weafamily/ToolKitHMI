using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// CAN 报文发送策略接口（策略模式）。
    /// 不同帧类型（标准 CAN / CAN FD）可实现不同的发送逻辑。
    /// </summary>
    public interface ITransmissionStrategy
    {
        /// <summary>策略名称（用于日志和调试）</summary>
        string StrategyName { get; }

        /// <summary>该策略是否支持 CAN FD 帧</summary>
        bool SupportsCanFd { get; }

        /// <summary>
        /// 执行报文发送。
        /// </summary>
        /// <param name="channel">通道编号</param>
        /// <param name="message">报文数据</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>发送结果</returns>
        Task<TransmitResult> TransmitAsync(int channel, CanMessage message, CancellationToken cancellationToken = default);

        /// <summary>执行报文发送（携带 ACK 等待等发送选项）。</summary>
        Task<TransmitResult> TransmitAsync(
            int channel, CanMessage message, CanSendOptions options,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 驱动层发送结果。
    /// <para>
    /// 阶段 1 起携带 <see cref="CanSendStatus"/> 与驱动原始错误码：
    /// 驱动知道失败原因（超时/仲裁丢失/未连接）时在边界处直接标注，
    /// 不再只返回一个无法归因的 false。
    /// </para>
    /// </summary>
    public readonly struct TransmitResult
    {
        public bool Success { get; }
        public string ErrorMessage { get; }

        /// <summary>发送结果分类；<see cref="Success"/> 为 true 时应为 <see cref="CanSendStatus.Ok"/>。</summary>
        public CanSendStatus Status { get; }

        /// <summary>驱动原始错误码（0 表示驱动未提供）。</summary>
        public int ErrorCode { get; }

        /// <summary>投递语义；失败时为 <see cref="CanTxDelivery.None"/>。</summary>
        public CanTxDelivery Delivery { get; }

        public TransmitResult(
            bool success,
            string errorMessage = "",
            CanSendStatus status = CanSendStatus.Ok,
            int errorCode = 0,
            CanTxDelivery delivery = CanTxDelivery.Queued)
        {
            Success = success;
            ErrorMessage = errorMessage ?? string.Empty;
            Status = status;
            ErrorCode = errorCode;
            Delivery = success ? delivery : CanTxDelivery.None;
        }

        public static TransmitResult Ok(CanTxDelivery delivery = CanTxDelivery.Queued)
            => new(true, "", CanSendStatus.Ok, 0, delivery);

        public static TransmitResult Fail(
            string error,
            CanSendStatus status = CanSendStatus.DriverError,
            int errorCode = 0)
            => new(false, error, status, errorCode);

        /// <summary>转换为 Manager/调用方使用的结果模型。</summary>
        public CanSendResult ToSendResult(long elapsedMicroseconds = 0) =>
            Success
                ? CanSendResult.Ok(elapsedMicroseconds, Delivery)
                : CanSendResult.Fail(
                    Status == CanSendStatus.Ok ? CanSendStatus.DriverError : Status,
                    ErrorMessage,
                    ErrorCode,
                    elapsedMicroseconds);
    }
}
