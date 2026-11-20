namespace Allinone.Services.Uds.Abstractions
{
    /// <summary>
    /// 协议栈错误类别——由错误源（适配器/协议栈）在产生处标注，
    /// 沿 ErrorOccurred → StackError 链路传递，供呈现层（VM）决定路由：
    /// 诊断日志 DataGrid 仅收录诊断执行相关错误，总线生命周期事件仅记文件日志。
    /// </summary>
    public enum UdsErrorKind
    {
        /// <summary>
        /// 通道生命周期事件（断开/BUS-OFF 故障）——总线层状态变化，
        /// 非诊断执行结果，不写入诊断日志 DataGrid（避免正常断开流程被误报为错误行）。
        /// </summary>
        ChannelError,

        /// <summary>
        /// 诊断执行相关错误（服务执行异常/协议栈打开失败等），
        /// 保持既有呈现行为：文件日志 + 诊断日志 DataGrid。
        /// 例外：适配器上报的传输层发送失败不发布 StackError（仅文件日志）——
        /// 由发起方（ExecuteAsync 的 DiagnosticEvent）产出唯一诊断行，
        /// TesterPresent 心跳则只留文件日志（见 UdsProtocolStack 适配器错误回调）。
        /// </summary>
        DiagnosticError
    }
}
