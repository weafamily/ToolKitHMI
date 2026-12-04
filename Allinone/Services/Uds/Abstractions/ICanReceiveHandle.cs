using System;
using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// 接收等待句柄 — 由 <see cref="ICanControllerAdapter.BeginReceive"/> 返回。
    ///
    /// 用途：把「注册等待者」与「起算响应超时」解耦，消除响应早到竞态——
    ///   BeginReceive 在请求上总线<b>之前</b>注册等待者（此时不起算超时），避免 ECU 的
    ///   亚毫秒级响应落在「帧已上总线 → 等待者入队」窗口内、被当作无等待者的帧丢弃；
    ///   <see cref="AsyncWait"/> 在发送<b>完成</b>后调用，此刻才起算响应超时，
    ///   使 ECU 仍获得完整的 timeoutMs（不被发送耗时 N_AsMs 吃掉）。
    ///
    /// 生命周期：句柄持有适配器队列中的等待者，必须释放。未调用 <see cref="AsyncWait"/>
    /// 即释放（如发送失败、请求取消）时，等待者被标记取消并由适配器后续清理移除，
    /// 不会残留吞掉后续响应帧。
    /// </summary>
    public interface ICanReceiveHandle : IDisposable
    {
        /// <summary>
        /// 等待响应帧 — 响应超时计时自本调用起算。
        /// 若等待者在注册后、本调用前已收到响应帧（ECU 早到），则立即返回该帧。
        /// </summary>
        /// <param name="timeoutMs">响应超时（毫秒）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>接收到的原始帧数据</returns>
        /// <exception cref="TimeoutException">超时未收到响应</exception>
        Task<byte[]> AsyncWait(int timeoutMs, CancellationToken ct = default);
    }
}