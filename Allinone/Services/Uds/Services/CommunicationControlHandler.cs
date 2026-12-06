using System;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x28 — 通讯控制 (CommunicationControl)</b>
    /// </summary>
    public class CommunicationControlHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x28;
        public override string ServiceName => "通讯控制 (0x28)";

        /// <summary>
        /// ISO 14229-1:2020 — 0x28 请求必须包含 controlType 与 communicationType。
        /// 缺少 communicationType 时不得默认为 0x01（EnableRxAndDisableTx，禁发）。
        /// controlType 0x04/0x05 为增强寻址，额外携带 2 字节子网标识。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            if (!context.SubFunctionId.HasValue)
                return "0x28 通讯控制必须指定控制类型（子功能 0x00-0x05）";

            byte controlType = (byte)(context.SubFunctionId.Value & 0x7F);
            if (controlType > 0x05)
                return $"0x28 控制类型 0x{controlType:X2} 无效（有效值 0x00-0x05）";

            int payloadLength = context.DataPayload?.Length ?? 0;
            bool enhancedAddressing = controlType >= 0x04;
            int expectedPayloadLength = enhancedAddressing ? 3 : 1;
            if (payloadLength != expectedPayloadLength)
            {
                return enhancedAddressing
                    ? "0x28 子功能 0x04/0x05（增强寻址）必须提供 3 字节负载：" +
                      "communicationType + 2 字节子网标识"
                    : "0x28 通讯控制必须提供且仅提供 1 字节 communicationType" +
                      "（bit0 应用报文 / bit1 网络管理报文，bit4-7 子网号）；" +
                      "已拒绝发送，避免默认禁用 ECU 发送";
            }

            byte communicationType = context.DataPayload![0];
            // ISO 14229-1：communicationType 为位域 — bit0 应用报文、bit1 网络管理报文、
            // bit2-3 为 ISO/SAE 保留位（必须为 0）、bit4-7 为子网号。
            if ((communicationType & 0x0C) != 0)
                return $"0x28 communicationType 0x{communicationType:X2} 的保留位 bit2-3 必须为 0";

            // 0x00 表示 bit0/bit1 均未置位，即没有选择任何要控制的报文类别；
            // 直接发送会被合规 ECU 以 NRC 0x31 拒绝，非标准实现可能产生危险语义。
            if ((communicationType & 0x03) == 0)
                return "0x28 communicationType 0x00 未选择任何报文类型" +
                       "（bit0 应用报文 / bit1 网络管理报文至少置一位）";

            return null;
        }

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte subFn = context.SuppressPositiveResponse
                ? (byte)(context.SubFunctionId!.Value | 0x80)
                : context.SubFunctionId!.Value;

            var request = new System.Collections.Generic.List<byte>
            {
                SupportedSid,
                subFn
            };
            // 已由 ValidateRequest 保证为 1 字节（0x00-0x03）或 3 字节（0x04/0x05 增强寻址）
            request.AddRange(context.DataPayload!);

            return request.ToArray();
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string ctrlType = data.Length > 1 ? data[1] switch
            {
                0x00 => "启用收发",
                0x01 => "禁发启收",
                0x02 => "禁收启发",
                0x03 => "禁用收发",
                0x04 => "增强寻址：禁发启收",
                0x05 => "增强寻址：启用收发",
                _ => $"0x{data[1]:X2}"
            } : "Unknown";

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"通讯控制: {ctrlType}", HexDump(data));
        }
    }
}
