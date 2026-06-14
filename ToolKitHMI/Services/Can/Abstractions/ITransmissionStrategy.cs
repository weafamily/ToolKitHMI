using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Services.Can.Common;

namespace ToolKitHMI.Services.Can.Abstractions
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

        /// <summary>
        /// 验证当前配置能否支持该策略。
        /// </summary>
        bool ValidateConfig(CanChannelConfig config);
    }

    /// <summary>发送结果</summary>
    public readonly struct TransmitResult
    {
        public bool Success { get; }
        public string ErrorMessage { get; }

        public TransmitResult(bool success, string errorMessage = "")
        {
            Success = success;
            ErrorMessage = errorMessage ?? string.Empty;
        }

        public static TransmitResult Ok() => new(true);
        public static TransmitResult Fail(string error) => new(false, error);
    }
}
