using System.Threading;
using System.Threading.Tasks;
using Allinone.Services.Can.Common;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 发送能力（接口隔离：批量发送、重试策略只依赖此接口）。
    /// </summary>
    public interface ICanTransmitChannel
    {
        /// <summary>发送一条 CAN 报文；成功返回 true。</summary>
        Task<bool> AsyncTransmit(CanMessage message, CancellationToken cancellationToken = default);

        /// <summary>发送一条 CAN 报文并返回带失败分类的详细结果。</summary>
        Task<TransmitResult> AsyncTransmitDetailed(
            CanMessage message, CancellationToken cancellationToken = default);

        /// <summary>
        /// 发送一条 CAN 报文并返回带失败分类与投递语义的详细结果。
        /// <paramref name="options"/> 可请求等待总线 ACK；默认选项保持“已入队”语义。
        /// </summary>
        Task<TransmitResult> AsyncTransmitDetailed(
            CanMessage message, CanSendOptions options, CancellationToken cancellationToken = default);
    }
}
