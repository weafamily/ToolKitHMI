using System;
using System.Collections.Generic;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x31 — 路试控制 (RoutineControl)</b>
    /// </summary>
    public class RoutineControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x31;
        public override string ServiceName => "路试控制 (0x31)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — RoutineControl 支持的 NRC:
        /// 通用 NRC + 例程可能涉及安全/内存/传输,故覆盖最广:
        ///   0x34 invalidMemoryAccessAddress (例程访问的内存越界)
        ///   0x35 invalidKey (例程需要的安全密钥无效)
        ///   0x36 exceededNumberOfAttempts (例程安全尝试次数超限)
        ///   0x37 requiredTimeDelayNotExpired (例程延时未结束)
        ///   0x71 transferSuspended (例程执行被挂起)
        ///   0x72 generalProgrammingFailure (例程 Flash 编程失败)
        ///   0x73 wrongBlockSequenceCounter (例程数据块序号错误)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new(CommonNrcs)
        {
            0x34, 0x35, 0x36, 0x37, 0x71, 0x72, 0x73
        };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x34 => "例程访问的内存地址无效或越界 (invalidMemoryAccessAddress)",
            0x35 => "例程需要的安全密钥无效 (invalidKey)",
            0x36 => "例程安全尝试次数超限 (exceededNumberOfAttempts)",
            0x37 => "需等待延时结束才能再次执行例程 (requiredTimeDelayNotExpired)",
            0x71 => "例程执行被挂起 (transferSuspended)",
            0x72 => "例程 Flash 编程失败 (generalProgrammingFailure)",
            0x73 => "例程数据块序号错误 (wrongBlockSequenceCounter)",
            _ => null
        };

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                throw new InvalidOperationException("路试控制需要指定控制类型");
            if (context.DataIdentifier == null || context.DataIdentifier.Length < 2)
                throw new InvalidOperationException("路试控制需要指定例程标识符");

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId.Value | 0x80)
                : context.SubFunctionId.Value;

            int len = 2 + context.DataIdentifier.Length + (context.DataPayload?.Length ?? 0);
            byte[] req = new byte[len];
            req[0] = SupportedSid;
            req[1] = subFn;
            Array.Copy(context.DataIdentifier, 0, req, 2, context.DataIdentifier.Length);
            if (context.DataPayload != null)
                Array.Copy(context.DataPayload, 0, req, 2 + context.DataIdentifier.Length, context.DataPayload.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string routineId = context.DataIdentifier != null
                ? BitConverter.ToString(context.DataIdentifier).Replace("-", "")
                : "??";
            return UdsServiceResult.SuccessResult(SupportedSid,
                $"例程 0x{routineId} 执行成功", HexDump(data));
        }
    }
}
