using System.Threading;
using System.Threading.Tasks;

namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// <b>适配器模式 (Adapter Pattern)</b> — CAN 控制器适配接口。
    /// 
    /// 将项目现有的 <c>ICanService</c> / <c>CanServiceManager</c> 接口适配为
    /// UDS 协议栈内部期望的标准 CAN 通信接口。
    /// 
    /// 设计动机:
    ///   1. 解耦协议栈与具体 CAN 驱动实现
    ///   2. 支持不同 CAN 接口实现的透明替换
    ///   3. 便于单元测试（可 mock 此接口进行协议栈独立测试）
    /// </summary>
    public interface ICanControllerAdapter
    {
        /// <summary>适配器是否已打开</summary>
        bool IsOpen { get; }

        /// <summary>打开发送/接收通道</summary>
        /// <param name="channelIndex">CAN 通道索引</param>
        /// <param name="txId">发送 CAN ID</param>
        /// <param name="rxId">接收 CAN ID</param>
        /// <param name="useCanFd">是否使用 CAN FD 帧发送（BRS 启用时数据段用高速率）</param>
        /// <param name="bitRateSwitch">CAN FD BRS 位</param>
        void Open(int channelIndex, uint txId, uint rxId, bool useCanFd = false, bool bitRateSwitch = false);

        /// <summary>关闭通道</summary>
        void Close();

        /// <summary>异步发送一个 CAN 帧</summary>
        /// <param name="canId">CAN ID</param>
        /// <param name="data">帧数据（经典 CAN 最多 8 字节，CAN FD 最多 64 字节）</param>
        /// <param name="isExtended">是否扩展帧（29-bit CAN ID）</param>
        /// <param name="isCanFd">是否使用 CAN FD 帧发送（按帧覆盖 Open 时的全局设置）</param>
        /// <param name="bitRateSwitch">CAN FD 比特率切换标志（BRS），仅在 isCanFd=true 时有效</param>
        /// <param name="ct">取消令牌</param>
        Task AsyncSend(uint canId, byte[] data, bool isExtended, bool isCanFd = false, bool bitRateSwitch = false, CancellationToken ct = default);

        /// <summary>异步等待接收一个 CAN 帧（等价于 BeginReceive + AsyncWait）</summary>
        /// <param name="canId">期望的 CAN ID</param>
        /// <param name="timeoutMs">超时时间（毫秒）</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>接收到的 8 字节数据</returns>
        Task<byte[]> AsyncReceive(uint canId, int timeoutMs, CancellationToken ct = default);

        /// <summary>
        /// 注册接收等待者（<b>不</b>启动超时计时），供发送请求前调用。
        ///
        /// 修复响应早到竞态：若在帧上总线之后才注册等待者，ECU 的亚毫秒级响应会落在
        /// 「发送完成 → 等待者入队」窗口内，被当作无等待者的帧丢弃，导致必然超时并重发。
        /// 调用方应在发送前 <c>BeginReceive</c>、发送完成后对句柄 <c>AsyncWait(timeoutMs)</c>，
        /// 从而使注册严格早于发送、而超时仍自发送完成后起算。
        /// </summary>
        /// <param name="canId">期望的 CAN ID</param>
        /// <param name="ct">取消令牌</param>
        /// <returns>接收等待句柄；未消费即需释放，避免等待者残留</returns>
        ICanReceiveHandle BeginReceive(uint canId, CancellationToken ct = default);

        /// <summary>获取当前发送 ID</summary>
        uint TxId { get; }

        /// <summary>获取当前接收 ID</summary>
        uint RxId { get; }

        /// <summary>清空指定 CAN ID 的帧缓存（发送新请求前调用，防止旧帧被新请求消费）</summary>
        void ClearFrameBuffer(uint canId);

        /// <summary>
        /// 清理指定 CAN ID 的待接收队列中已超时/取消的接收器。
        /// 超时后的 PendingReceiver 会残留在队列中，仅靠报文到达时被动清理；
        /// 连续超时场景下会持续积累并干扰后续请求的接收，故在每次发送前主动清理。
        /// </summary>
        void ClearPendingReceivers(uint canId);

        /// <summary>
        /// CAN 通道错误/断开事件，通知上层协议栈触发错误处理。
        /// kind 标注错误类别：通道生命周期事件（断开/BUS-OFF） vs 诊断执行相关错误（发送失败），
        /// 供上层决定呈现路由（诊断日志 DataGrid 只收录诊断执行相关错误）。
        /// </summary>
        event Action<string, Exception?, UdsErrorKind>? ErrorOccurred;
    }
}
