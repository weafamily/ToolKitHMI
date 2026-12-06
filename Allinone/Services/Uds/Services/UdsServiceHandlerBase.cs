using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Allinone.Models.Uds;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Common;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>模板方法模式 (Template Method Pattern)</b> — UDS 服务处理器基类。
    ///
    /// 定义 UDS 服务处理的通用算法骨架:
    ///   1. <see cref="BuildRequest"/>   — 构建请求（子类实现）
    ///   2. <see cref="ParseResponse"/>  — 解析响应（模板方法,自动分发正/负响应）
    ///   3. <see cref="BuildNrcResult"/> — 构建否定响应结果（子类可覆写以添加服务特有 NRC）
    ///
    /// 每个具体 SID 处理器只需重写 <see cref="BuildRequest"/> 和 <see cref="ParsePositiveResponse"/>,
    /// 并按需覆写 <see cref="GetSupportedNrcs"/> 与 <see cref="GetServiceSpecificNrcDescription"/>
    /// 以声明 ISO 14229-1:2020 Annex A.1 中定义的服务特有 NRC。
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
        /// <summary>
        /// 通用 NRC 集合 — ISO 14229-1:2020 中几乎所有服务都支持的 NRC。
        /// 子类通过 <see cref="GetSupportedNrcs"/> 覆写时,可基于此集合追加服务特有 NRC。
        /// </summary>
        /// <remarks>
        /// 包含以下 NRC:
        /// 0x10 generalReject / 0x11 serviceNotSupported / 0x12 subFunctionNotSupported
        /// 0x13 incorrectMessageLengthOrInvalidFormat / 0x22 conditionsNotCorrect
        /// 0x24 requestSequenceError / 0x31 requestOutOfRange / 0x33 securityAccessDenied
        /// 0x78 requestCorrectlyReceivedResponsePending
        /// 0x7E subFunctionNotSupportedInActiveSession / 0x7F serviceNotSupportedInActiveSession
        /// </remarks>
        protected static readonly HashSet<byte> CommonNrcs = new()
        {
            0x10, 0x11, 0x12, 0x13, 0x22, 0x24, 0x31, 0x33, 0x78, 0x7E, 0x7F
        };

        public abstract byte SupportedSid { get; }
        public abstract string ServiceName { get; }

        /// <summary>
        /// 校验请求参数 — 默认为通过，子类按 ISO 14229-1 服务请求格式覆写。
        /// 返回 null 表示通过；返回非空文案表示拒绝发送。
        /// </summary>
        public virtual string? ValidateRequest(UdsServiceContext context) => null;

        /// <summary>构建请求 — 由子类实现具体组包逻辑</summary>
        public abstract byte[] BuildRequest(UdsServiceContext context);

        /// <summary>解析正响应 — 由子类实现拆包逻辑</summary>
        protected abstract UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context);

        /// <summary>
        /// 返回本服务支持的 NRC 集合（ISO 14229-1:2020 Annex A.1 定义）。
        /// 默认返回 <see cref="CommonNrcs"/>,子类可重写以追加服务特有 NRC。
        ///
        /// 用途:
        ///   1. NRC 合规性校验 — ECU 返回的 NRC 不在集合内时,标记 <see cref="UdsServiceResult.IsNrcNonCompliant"/>
        ///   2. 测试用例断言 — 验证服务返回的 NRC 是否符合 ISO 标准
        /// </summary>
        protected virtual IReadOnlySet<byte> GetSupportedNrcs() => CommonNrcs;

        /// <summary>
        /// 返回本服务对 NRC 的特定语义描述。
        /// 返回 null 表示使用 <see cref="UdsResponse.GetNrcDescriptionStatic"/> 的通用描述。
        ///
        /// 用途: 同一 NRC 在不同 SID 上下文下语义可能不同,例如:
        ///   - 0x34 在 0x23 (ReadMemoryByAddress) 下表示"内存地址无效"
        ///   - 0x34 在 0x31 (RoutineControl) 下表示"例程访问的内存越界"
        /// </summary>
        protected virtual string? GetServiceSpecificNrcDescription(byte nrc) => null;

        /// <summary>
        /// 正响应中 SID 之后必须存在的回显字节数（DID / 子功能 / 块序号等）。
        /// 默认按 ISO 14229-1 各服务定义从 <see cref="UdsMessageFormatter.GetResponseEchoLength"/> 取值；
        /// 回显来源不同于常规子功能的服务（如 0x36 的块序号）可覆写。
        /// </summary>
        protected virtual int GetPositiveResponseEchoLength(UdsServiceContext context)
            => UdsMessageFormatter.GetResponseEchoLength(SupportedSid);

        /// <summary>
        /// 期望的回显字节值。返回 null 表示上下文不足以推导期望值（仅校验长度，不做值比对）。
        /// 默认按 ISO 14229-1 的服务定义映射：
        ///   0x22/0x2E → DID；0x2F → DID + controlType；0x31 → 子功能 + RID；
        ///   其余含子功能的服务 → 子功能。
        /// </summary>
        protected virtual byte[]? GetExpectedPositiveEcho(UdsServiceContext context)
        {
            int echoLength = GetPositiveResponseEchoLength(context);
            if (echoLength == 0)
                return Array.Empty<byte>();

            switch (SupportedSid)
            {
                case 0x22:
                case 0x2E:
                    return context.DataIdentifier is { Length: 2 } did ? did : null;
                case 0x2F:
                    return context.DataIdentifier is { Length: 2 } did2F && context.SubFunctionId.HasValue
                        ? new[] { did2F[0], did2F[1], context.SubFunctionId.Value }
                        : null;
                case 0x31:
                    return context.DataIdentifier is { Length: 2 } rid && context.SubFunctionId.HasValue
                        ? new[] { context.SubFunctionId.Value, rid[0], rid[1] }
                        : null;
                default:
                    return context.SubFunctionId.HasValue
                        ? new[] { context.SubFunctionId.Value }
                        : null;
            }
        }

        /// <summary>
        /// 校验正响应的最小长度与回显一致性。
        /// 返回 null 表示通过；非空结果表示响应不符合 ISO 14229-1 的服务正响应格式。
        /// </summary>
        private UdsServiceResult? ValidatePositiveResponse(byte[] response, UdsServiceContext context)
        {
            int echoLength = GetPositiveResponseEchoLength(context);
            int minimumLength = 1 + echoLength;
            if (response.Length < minimumLength)
            {
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = response,
                    ValidationError = $"{ServiceName} 正响应长度不足：至少需要 {minimumLength} 字节" +
                                      $"（SID + {echoLength} 字节回显），实际 {response.Length} 字节"
                };
            }

            if (echoLength == 0)
                return null;

            byte[]? expected = GetExpectedPositiveEcho(context);
            if (expected == null || expected.Length != echoLength)
                return null;

            for (int i = 0; i < echoLength; i++)
            {
                if (response[1 + i] == expected[i])
                    continue;

                string expectedHex = BitConverter.ToString(expected).Replace("-", " ");
                string actualHex = BitConverter.ToString(response, 1, echoLength).Replace("-", " ");
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = response,
                    ValidationError = $"{ServiceName} 正响应回显不一致：期望 {expectedHex}，实际 {actualHex}"
                };
            }

            return null;
        }

        /// <summary>
        /// 解析响应 — 模板方法入口。
        /// 自动判断正响应（SID | 0x40）和负响应（0x7F），分发到子类处理。
        /// 正响应先经 <see cref="ValidatePositiveResponse"/> 校验长度与回显，
        /// 负响应分支调用 <see cref="BuildNrcResult"/> 模板方法,子类可覆写以定制。
        /// </summary>
        public UdsServiceResult ParseResponse(byte[] response, UdsServiceContext context)
        {
            if (response == null || response.Length == 0)
                return UdsServiceResult.CreateValidationError("收到空响应", SupportedSid);

            // 负响应判断
            if (response[0] == 0x7F && response.Length >= 3 && response[1] == SupportedSid)
            {
                byte nrc = response[2];
                return BuildNrcResult(nrc, response);
            }

            // 正响应判断
            byte expectedPositiveSid = (byte)(SupportedSid | 0x40);
            if (response[0] == expectedPositiveSid)
            {
                var echoError = ValidatePositiveResponse(response, context);
                return echoError ?? ParsePositiveResponse(response, context);
            }

            return UdsServiceResult.CreateValidationError(
                $"响应 SID 不匹配: 期望 0x{expectedPositiveSid:X2}，实际 0x{response[0]:X2}", SupportedSid);
        }

        /// <summary>
        /// 构建 NRC 错误结果 — 模板方法。
        /// 默认实现:
        ///   1. 调用 <see cref="GetServiceSpecificNrcDescription"/> 获取服务特有描述,失败则回退到通用描述
        ///   2. 调用 <see cref="GetSupportedNrcs"/> 进行 NRC 合规性校验
        ///   3. 填充 <see cref="UdsServiceResult.Message"/>,便于 UI 层直接显示
        ///   4. 通过 <see cref="UdsServiceResult.IsResponsePending"/> 自动识别 0x78 (响应待定)
        ///
        /// 子类可覆写以实现更复杂逻辑（如根据 NRC 触发额外事件）,但应保持向后兼容。
        /// </summary>
        /// <param name="nrc">NRC 字节（response[2]）</param>
        /// <param name="response">完整响应字节数组（含 0x7F + SID + NRC + 可选扩展字节）</param>
        protected virtual UdsServiceResult BuildNrcResult(byte nrc, byte[] response)
        {
            string description = GetServiceSpecificNrcDescription(nrc)
                                 ?? UdsResponse.GetNrcDescriptionStatic(nrc);
            bool compliant = GetSupportedNrcs().Contains(nrc);

            string message = compliant
                ? $"{ServiceName} 否定响应: NRC 0x{nrc:X2} ({description})"
                : $"{ServiceName} 否定响应: NRC 0x{nrc:X2} ({description}) ⚠未在 ISO 14229-1:2020 Annex A.1 为本服务定义的范围内";

            return new UdsServiceResult
            {
                Success = false,
                Sid = SupportedSid,
                NrcCode = nrc,
                ResponseData = response,
                Message = message,
                IsNrcNonCompliant = !compliant
            };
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
