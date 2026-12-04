using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 接收能力（接口隔离：监听启停与观察者注册）。
    /// </summary>
    public interface ICanReceiveChannel
    {
        /// <summary>启动指定通道的报文接收监听。</summary>
        Task AsyncStartReceive(int channel, CancellationToken cancellationToken = default);

        /// <summary>停止指定通道的报文接收监听。</summary>
        Task AsyncStopReceive(int channel, CancellationToken cancellationToken = default);

        /// <summary>注册消息观察者。</summary>
        void AttachObserver(ICanMessageObserver observer);

        /// <summary>注销消息观察者。</summary>
        void DetachObserver(ICanMessageObserver observer);
    }
}
