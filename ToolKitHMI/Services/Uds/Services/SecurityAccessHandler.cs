using System;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x27 — 安全访问 (SecurityAccess)</b>
    /// 
    /// 实现 Seed→Key 安全握手流程:
    ///   1. RequestSeed: 发送 0x27 01 → 接收 Seed
    ///   2. SendKey: 发送 0x27 02 [Key] → 验证通过/失败
    /// 
    /// 注意: 本 Handler 只负责单条请求/响应构建，完整的 Seed→Key 握手逻辑
    ///       由协议栈层协调调用（两次 ExecuteAsync）。
    /// </summary>
    public class SecurityAccessHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x27;
        public override string ServiceName => "安全访问 (0x27)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("安全访问需要指定安全等级子功能");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            // SendKey 模式下需要附加 Key 数据
            if (context.DataPayload != null && context.DataPayload.Length > 0)
            {
                // SendKey 的 SubFunctionId 为奇数 (01/03/05 RequestSeed, 02/04/06 SendKey)
                if (context.SubFunctionId.Value % 2 == 0)
                {
                    byte[] req = new byte[2 + context.DataPayload.Length];
                    req[0] = SupportedSid;
                    req[1] = subFn;
                    Array.Copy(context.DataPayload, 0, req, 2, context.DataPayload.Length);
                    return req;
                }
            }

            return new byte[] { SupportedSid, subFn };
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // RequestSeed 响应: 67 [level] [seed...]
            // SendKey 响应: 67 [level]
            bool isRequestSeed = context.SubFunctionId.HasValue && context.SubFunctionId.Value % 2 == 1;

            if (isRequestSeed && data.Length > 2)
            {
                string seedHex = BitConverter.ToString(data, 2, data.Length - 2).Replace("-", " ");
                return UdsServiceResult.SuccessResult(SupportedSid,
                    $"收到 Seed: {seedHex}",
                    HexDump(data));
            }

            return UdsServiceResult.SuccessResult(SupportedSid,
                "安全访问已解锁",
                HexDump(data));
        }
    }
}
