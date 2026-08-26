using System;
using System.Collections.Generic;

namespace ToolKitHMI.Services.Uds.Core
{
    /// <summary>
    /// 传输层响应超时异常——携带传输尝试期间实测上/下总线的帧日志。
    /// 继承 <see cref="TimeoutException"/>：协议栈既有 catch(TimeoutException)
    /// 直接命中，无需改调用方；FrameLogs 供显示层以实测帧（含重发）为
    /// 单一来源渲染请求列，替代按编码规则合成的推测帧。
    /// </summary>
    public class UdsTransportTimeoutException : TimeoutException
    {
        /// <summary>超时期间实测上/下总线的帧日志（含全部重试的发送帧，可能为空集合）</summary>
        public IReadOnlyList<IsoTpFrameLog> FrameLogs { get; }

        public UdsTransportTimeoutException(string message,
            IReadOnlyList<IsoTpFrameLog>? frameLogs = null) : base(message)
        {
            FrameLogs = frameLogs ?? Array.Empty<IsoTpFrameLog>();
        }
    }
}
