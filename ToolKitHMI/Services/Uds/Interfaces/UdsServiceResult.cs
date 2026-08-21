using System;
using System.Collections.Generic;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Common;
using ToolKitHMI.Services.Uds.Core;

namespace ToolKitHMI.Services.Uds.Interfaces
{
    /// <summary>UDS 服务执行结果</summary>
    public class UdsServiceResult
    {
        public bool Success { get; init; }
        public byte[] RequestData { get; set; } = Array.Empty<byte>();
        public byte[] ResponseData { get; set; } = Array.Empty<byte>();
        public byte Sid { get; init; }
        public byte? NrcCode { get; set; }
        public string? Message { get; init; }
        public string? ValidationError { get; init; }
        public string? TransportError { get; init; }
        public long ElapsedMs { get; set; }
        public IReadOnlyList<IsoTpFrameLog> FrameLogs { get; set; } = Array.Empty<IsoTpFrameLog>();

        public bool IsSuccess => Success;
        public string NrcDescription => NrcCode.HasValue
            ? UdsResponse.GetNrcDescriptionStatic(NrcCode.Value) : string.Empty;
        public string ErrorMessage => ValidationError ?? TransportError ?? NrcDescription;

        /// <summary>
        /// 是否为 NRC 0x78 (requestCorrectlyReceivedResponsePending)。
        /// ISO 14229-1 要求测试仪在 P2* 时间内继续等待,不应触发超时。
        /// 协议栈层据此判断是否需要重置 P2* 定时器。
        /// </summary>
        public bool IsResponsePending => NrcCode.HasValue && NrcCode.Value == 0x78;

        /// <summary>
        /// 该 NRC 是否未在 ISO 14229-1:2020 Annex A.1 为本服务定义的范围内。
        /// 由 UdsServiceHandlerBase.BuildNrcResult 设置, true 表示 ECU 返回了非预期的 NRC。
        /// </summary>
        public bool IsNrcNonCompliant { get; init; }

        public static UdsServiceResult SuccessResult(byte sid, string message, string dataHex)
        {
            var result = new UdsServiceResult { Success = true, Sid = sid, Message = message };
            if (!string.IsNullOrEmpty(dataHex))
            {
                // P1-24：复用 UdsMessageFormatter.HexDisplayToBytes（防御性解析）——
                // 原 byte.Parse 遇非法十六进制片段抛 FormatException（潜伏崩溃点）；
                // 现统一契约：全合法 → 字节数组；含非法片段/空 → 空数组，绝不抛异常。
                // 连字符分隔符（BitConverter 风格）先归一化为空格。
                result.ResponseData = UdsMessageFormatter.HexDisplayToBytes(dataHex.Replace('-', ' '));
            }
            return result;
        }

        public static UdsServiceResult NrcError(byte sid, byte nrc)
            => new() { Success = false, Sid = sid, NrcCode = nrc };

        public static UdsServiceResult CreateValidationError(string error, byte sid = 0)
            => new() { Success = false, ValidationError = error, Sid = sid };

        public UdsLogEntry ToLogEntry(string serviceName)
        {
            var dataHex = BitConverter.ToString(RequestData).Replace("-", " ");
            var respHex = ResponseData.Length > 0
                ? BitConverter.ToString(ResponseData).Replace("-", " ") : string.Empty;

            return new UdsLogEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                Direction = ">>>",
                Service = serviceName,
                RequestData = dataHex,
                ResponseData = respHex,
                ResponsePayload = respHex,
                Status = Success ? UdsResponseStatus.Positive
                        : NrcCode.HasValue ? UdsResponseStatus.Negative
                        : UdsResponseStatus.Fail,
                NrcCode = NrcCode,
                IsPositive = Success,
                FrameLogs = FrameLogs
            };
        }
    }
}
