using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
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

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — SecurityAccess 支持的 NRC:
        /// 通用 NRC + 0x35 invalidKey (密钥不匹配)
        ///           + 0x36 exceededNumberOfAttempts (尝试次数超限,ECU 已锁定)
        ///           + 0x37 requiredTimeDelayNotExpired (需等待延时结束才能再次请求 Seed)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new(CommonNrcs) { 0x35, 0x36, 0x37 };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x35 => "提交的密钥与 ECU 计算结果不匹配 (invalidKey)",
            0x36 => "安全访问失败次数超限,ECU 已锁定 (exceededNumberOfAttempts)",
            0x37 => "需等待延时结束才能再次请求 Seed (requiredTimeDelayNotExpired)",
            _ => null
        };

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("安全访问需要指定安全等级子功能");

            byte subFunction = context.SubFunctionId.Value;
            if (!IsValidSecurityLevel(subFunction))
                throw new InvalidOperationException(
                    $"安全等级子功能 0x{subFunction:X2} 非法：请求种子须为 0x01-0x41/0x61-0x7E 的奇数，" +
                    "发送密钥须为对应奇数+1 的偶数");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(subFunction | 0x80)
                : subFunction;

            // SendKey 的 SubFunctionId 为偶数 (02/04/06)，RequestSeed 为奇数 (01/03/05)
            bool isSendKey = subFunction % 2 == 0;

            if (isSendKey)
            {
                // SendKey 模式必须附加 Key 数据，否则 ECU 将拒绝
                if (context.DataPayload == null || context.DataPayload.Length == 0)
                    throw new InvalidOperationException(
                        $"SendKey (SubFunction=0x{subFunction:X2}) 必须提供密钥数据");

                byte[] req = new byte[2 + context.DataPayload.Length];
                req[0] = SupportedSid;
                req[1] = subFn;
                Array.Copy(context.DataPayload, 0, req, 2, context.DataPayload.Length);
                return req;
            }

            // RequestSeed 模式：仅 SID + SubFunction
            return new byte[] { SupportedSid, subFn };
        }

        /// <summary>
        /// ISO 14229-1 §10.6.2 安全等级范围：
        /// requestSeed = 0x01-0x41 或 0x61-0x7E 的奇数；sendKey = 对应奇数+1 的偶数。
        /// 越界等级（如 0x00、0x43、0x7F）在客户端即拒绝，不产生发送。
        /// </summary>
        private static bool IsValidSecurityLevel(byte subFunction)
        {
            bool isRequestSeed = (subFunction & 0x01) == 0x01;
            return isRequestSeed
                ? (subFunction <= 0x41 && subFunction >= 0x01) || (subFunction >= 0x61 && subFunction <= 0x7D)
                : (subFunction <= 0x42 && subFunction >= 0x02) || (subFunction >= 0x62 && subFunction <= 0x7E);
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            // RequestSeed 响应: 67 [level] [seed...]
            // SendKey 响应: 67 [level]
            bool isRequestSeed = context.SubFunctionId.HasValue && context.SubFunctionId.Value % 2 == 1;

            if (isRequestSeed && data.Length > 2)
            {
                // 检查seed数据是否全为零（ECU已解锁时的情况）
                bool isAllZeroSeed = true;
                for (int i = 2; i < data.Length; i++)
                {
                    if (data[i] != 0x00)
                    {
                        isAllZeroSeed = false;
                        break;
                    }
                }

                if (isAllZeroSeed)
                {
                    // ECU已解锁，返回空seed
                    return UdsServiceResult.SuccessResult(SupportedSid,
                        "ECU已解锁，Seed为空",
                        HexDump(data));
                }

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
