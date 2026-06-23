using System;
using System.Threading;
using System.Threading.Tasks;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>模板方法模式 (Template Method Pattern)</b> — UDS 服务处理器基类。
    /// 
    /// 定义 UDS 服务处理的通用算法骨架:
    ///   1. <see cref="BuildRequest"/>   — 构建请求（子类实现）
    ///   2. <see cref="ParseResponse"/>  — 解析响应（子类实现）
    /// 
    /// 每个具体 SID 处理器只需重写 <see cref="BuildRequest"/> 和 <see cref="ParseResponse"/>，
    /// 通用逻辑（SID 校验、正/负响应分发）由基类统一处理。
    /// 
    /// 继承关系:
    ///   UdsServiceHandlerBase (模板方法骨架)
    ///     ├── SessionControlHandler       (SID 0x10)
    ///     ├── EcuResetHandler             (SID 0x11)
    ///     ├── ReadDataByIdentifierHandler (SID 0x22)
    ///     ├── SecurityAccessHandler       (SID 0x27)
    ///     ├── WriteDataByIdentifierHandler(SID 0x2E)
    ///     ├── ...
    ///     └── ReadMemoryAddressHandler    (SID 0x23)
    /// </summary>
    public abstract class UdsServiceHandlerBase : IUdsServiceHandler
    {
        public abstract byte SupportedSid { get; }
        public abstract string ServiceName { get; }

        /// <summary>构建请求 — 由子类实现具体组包逻辑</summary>
        public abstract byte[] BuildRequest(UdsServiceContext context);

        /// <summary>解析正响应 — 由子类实现拆包逻辑</summary>
        protected abstract UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context);

        /// <summary>
        /// 解析响应 — 模板方法入口。
        /// 自动判断正响应（SID | 0x40）和负响应（0x7F），分发到子类处理。
        /// </summary>
        public UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context)
        {
            if (response == null || response.Length == 0)
                return UdsServiceResult.CreateValidationError("收到空响应", SupportedSid);

            // 负响应判断
            if (response[0] == 0x7F && response.Length >= 3 && response[1] == SupportedSid)
            {
                byte nrc = response[2];
                return UdsServiceResult.NrcError(SupportedSid, nrc);
            }

            // 正响应判断
            byte expectedPositiveSid = (byte)(SupportedSid | 0x40);
            if (response[0] == expectedPositiveSid)
                return ParsePositiveResponse(response, context);

            return UdsServiceResult.CreateValidationError(
                $"响应 SID 不匹配: 期望 0x{expectedPositiveSid:X2}，实际 0x{response[0]:X2}", SupportedSid);
        }

        /// <summary>
        /// 辅助方法: 将正响应 DATA 部分转为十六进制字符串（去除首字节 SID|0x40）
        /// </summary>
        protected static string HexDump(byte[] data, int offset = 1)
        {
            if (data == null || data.Length <= offset) return string.Empty;
            return BitConverter.ToString(data, offset, data.Length - offset).Replace("-", " ");
        }
    }
}
