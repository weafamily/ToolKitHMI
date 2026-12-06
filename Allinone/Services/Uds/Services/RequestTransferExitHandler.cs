using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x37 — 请求传输退出 (RequestTransferExit)</b>
    ///
    /// 请求：transferRequestParameterRecord(0~n，可选)。
    /// 正响应：SID|0x40 + transferResponseParameterRecord(0~n，可选)。
    /// 本服务没有子功能，也没有固定回显参数。
    /// </summary>
    public class RequestTransferExitHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x37;
        public override string ServiceName => "请求传输退出 (0x37)";

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            byte[] payload = context.DataPayload ?? Array.Empty<byte>();
            var request = new byte[1 + payload.Length];
            request[0] = SupportedSid;
            Array.Copy(payload, 0, request, 1, payload.Length);
            return request;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            int recordLength = data.Length - 1;
            return UdsServiceResult.SuccessResult(SupportedSid,
                recordLength > 0
                    ? $"请求传输退出已接受（响应参数 {recordLength} 字节）"
                    : "请求传输退出已接受",
                HexDump(data));
        }

        /// <summary>
        /// 本服务特有 NRC：0x24 requestSequenceError / 0x31 requestOutOfRange /
        /// 0x71 transferDataSuspended / 0x72 generalProgrammingFailure /
        /// 0x73 wrongBlockSequenceCounter。
        /// </summary>
        protected override IReadOnlySet<byte> GetSupportedNrcs()
            => new HashSet<byte>(CommonNrcs) { 0x24, 0x31, 0x71, 0x72, 0x73 };
    }
}
