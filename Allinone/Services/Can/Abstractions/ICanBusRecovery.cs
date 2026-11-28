using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Can.Abstractions
{
    /// <summary>
    /// 驱动支持 BusOff 原地重启时的能力接口（P2-2）。
    /// <para>
    /// 实现方只需下发控制器重启命令（如 Kvaser 的 canBusOn）；不实现或返回 false 时，
    /// Manager 回退为“断开 + 按原配置重连”。该接口不改变连接状态模型，仅作为恢复动作入口。
    /// </para>
    /// </summary>
    public interface ICanBusRecovery
    {
        /// <summary>
        /// 尝试从 BusOff 状态原地重启控制器。
        /// </summary>
        /// <returns>驱动已接受重启命令返回 true；通道未连接/不支持/调用失败返回 false。</returns>
        Task<bool> TryRestartBusAsync(int channel, CancellationToken ct = default);
    }
}
