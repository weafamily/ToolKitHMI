using System.Collections.Generic;
using System.Linq;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 破坏性 UDS 操作的确认信息（纯数据，不依赖 UI），供确认网关展示。
    /// </summary>
    public sealed class UdsDestructiveActionInfo
    {
        /// <summary>服务 SID</summary>
        public byte Sid { get; init; }

        /// <summary>服务名称（含 SID，用于确认窗口标题/正文）</summary>
        public string ServiceName { get; init; } = string.Empty;

        /// <summary>风险说明（面向用户的可读文案）</summary>
        public string Warning { get; init; } = string.Empty;

        /// <summary>请求字节预览（十六进制，空格分隔）</summary>
        public string RequestPreview { get; init; } = string.Empty;

        /// <summary>是否为不可恢复操作（用于强化提示样式）</summary>
        public bool IsIrreversible { get; init; }
    }

    /// <summary>
    /// 破坏性 UDS 服务策略 — 统一定义需要二次确认的 SID 与风险文案。
    /// 与 ISO 14229-1 的服务语义无关，属于本项目的安全执行策略。
    /// </summary>
    public static class UdsDestructiveActionPolicy
    {
        /// <summary>
        /// 判断服务是否需要用户二次确认。
        /// 覆盖项目规则列出的破坏性服务：0x11 / 0x14 / 0x28 / 0x2E / 0x31 / 0x85，
        /// 以及内存传输相关服务 0x34 / 0x35 / 0x36 / 0x37 / 0x87。
        /// </summary>
        public static bool RequiresConfirmation(byte sid)
            => sid is 0x11 or 0x14 or 0x28 or 0x2E or 0x31 or 0x85
                or 0x34 or 0x35 or 0x36 or 0x37 or 0x87;

        /// <summary>
        /// 构建破坏性操作的确认信息。
        /// </summary>
        /// <param name="sid">服务 SID</param>
        /// <param name="subFunction">子功能（可为 null）</param>
        /// <param name="identifier">DID / 例程标识符（可为 null）</param>
        /// <param name="payload">数据负载（可为 null）</param>
        /// <param name="batchItemCount">批量执行的请求条数（可选，仅用于提示）</param>
        public static UdsDestructiveActionInfo Describe(
            byte sid,
            byte? subFunction,
            byte[]? identifier,
            byte[]? payload,
            int? batchItemCount = null)
        {
            string serviceName = sid switch
            {
                0x11 => "ECU 复位 (0x11)",
                0x14 => "清除诊断信息 (0x14)",
                0x28 => "通讯控制 (0x28)",
                0x2E => "按标识符写入数据 (0x2E)",
                0x31 => "例程控制 (0x31)",
                0x85 => "DTC 设置控制 (0x85)",
                0x34 => "请求下载 (0x34)",
                0x35 => "请求上传 (0x35)",
                0x36 => "数据传输 (0x36)",
                0x37 => "请求传输退出 (0x37)",
                0x87 => "链路控制 (0x87)",
                _ => $"UDS 服务 (0x{sid:X2})"
            };

            bool clearAllDtc = sid == 0x14
                               && payload is { Length: 3 }
                               && payload.All(b => b == 0xFF);

            bool disableCommunication = sid == 0x28
                                        && payload is { Length: >= 1 }
                                        && payload[0] != 0x00;

            string warning = sid switch
            {
                0x11 => "ECU 将执行复位，通信会短暂中断；复位类型由子功能决定。",
                0x14 => clearAllDtc
                    ? "将清除所有 DTC（0xFFFFFF），该操作不可恢复。"
                    : "将清除指定 DTC 组的故障信息，清除后不可恢复。",
                0x28 => disableCommunication
                    ? "将禁用 ECU 的部分通信能力，相关报文可能停止收发。"
                    : "将改变 ECU 的通信控制状态。",
                0x2E => "将向 ECU 写入数据，可能改变配置或标定；部分 DID 写入后不可恢复。",
                0x31 => "例程可能执行擦除、编程、自检等不可逆动作，请确认例程 ID 与控制类型。",
                0x85 => "将启用或禁用 DTC 记录，可能影响后续故障追踪。",
                0x34 => "将声明向 ECU 写入内存的目标地址与长度（通常用于刷写），写入后可能不可恢复。",
                0x35 => "将声明从 ECU 读取内存的目标地址与长度。",
                0x36 => "将向 ECU 写入一块传输数据（或读取上传数据），写入后可能不可恢复。",
                0x37 => "将结束本次内存传输会话。",
                0x87 => "将请求 ECU 切换链路模式，通信可能短暂中断。",
                _ => "该服务可能改变 ECU 状态。"
            };

            if (batchItemCount is > 1)
                warning += $" 本次批量将执行 {batchItemCount} 条请求。";

            return new UdsDestructiveActionInfo
            {
                Sid = sid,
                ServiceName = serviceName,
                Warning = warning,
                RequestPreview = BuildRequestPreview(sid, subFunction, identifier, payload),
                IsIrreversible = sid is 0x14 or 0x2E or 0x34
            };
        }

        private static string BuildRequestPreview(
            byte sid,
            byte? subFunction,
            byte[]? identifier,
            byte[]? payload)
        {
            var bytes = new List<byte> { sid };
            if (subFunction.HasValue) bytes.Add(subFunction.Value);
            if (identifier != null) bytes.AddRange(identifier);
            if (payload != null) bytes.AddRange(payload);

            return string.Join(" ", bytes.Select(b => b.ToString("X2")));
        }
    }
}
