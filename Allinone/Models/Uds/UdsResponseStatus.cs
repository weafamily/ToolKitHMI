using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Allinone.Models.Uds
{
    /// <summary>
    /// UDS 诊断日志状态枚举
    /// 涵盖协议栈、传输层、UI 各层工况
    /// </summary>
    public enum UdsResponseStatus
    {
        /// <summary>正响应 (0x40|SID)</summary>
        Positive,
        /// <summary>负响应 (NRC)，具体码见 NrcCode 字段</summary>
        Negative,
        /// <summary>传输超时 (P2/P2* 超时)</summary>
        Timeout,
        /// <summary>响应校验错误，详情见 StatusDetail</summary>
        Validation,
        /// <summary>通用失败 (未知原因)</summary>
        Fail,
        /// <summary>协议栈错误 (内部异常)</summary>
        Error,
        /// <summary>UI 层捕获异常</summary>
        Exception,
        /// <summary>CAN 适配器未连接</summary>
        CanNotConnected,
        /// <summary>请求已发送，等待最终响应（含 NRC 0x78 等待窗口）——两阶段发布的第一阶段</summary>
        Pending
    }
}
