using System;
using System.Collections.Generic;
using Allinone.Services.Uds.Abstractions;

namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>0x34 RequestDownload / 0x35 RequestUpload 的公共请求格式基类</b>
    ///
    /// ISO 14229-1:2020 请求参数：
    ///   dataFormatIdentifier(1) + addressAndLengthFormatIdentifier(1)
    ///   + memoryAddress(n) + memorySize(m)
    ///
    /// ALFID 位域：bit7-4 = memorySize 字节数，bit3-0 = memoryAddress 字节数。
    /// 正响应：SID|0x40 + lengthFormatIdentifier(1) + maxNumberOfBlockLength(k)。
    /// </summary>
    public abstract class UploadDownloadRequestHandlerBase : UdsServiceHandlerBase
    {
        /// <summary>服务动作名（用于成功/校验文案）</summary>
        protected abstract string ActionName { get; }

        /// <summary>
        /// 校验请求参数 — 参数必须是合法的 dataFormatIdentifier + ALFID + 地址 + 大小。
        /// </summary>
        public override string? ValidateRequest(UdsServiceContext context)
        {
            var payload = context.DataPayload;
            if (payload == null || payload.Length < 2)
                return $"{ServiceName} 需要 dataFormatIdentifier + addressAndLengthFormatIdentifier + 内存地址 + 内存大小";

            byte alfid = payload[1];
            int addressLength = alfid & 0x0F;
            int sizeLength = (alfid >> 4) & 0x0F;
            if (addressLength == 0)
                return $"{ServiceName} 的 ALFID=0x{alfid:X2} 非法：内存地址长度不能为 0";
            if (sizeLength == 0)
                return $"{ServiceName} 的 ALFID=0x{alfid:X2} 非法：内存大小长度不能为 0";
            if (addressLength > 8 || sizeLength > 8)
                return $"{ServiceName} 的 ALFID=0x{alfid:X2} 超出支持范围（地址/大小长度均须为 1~8 字节）";

            int expectedLength = 2 + addressLength + sizeLength;
            if (payload.Length != expectedLength)
                return $"{ServiceName} 参数长度不匹配：ALFID=0x{alfid:X2} 要求 {expectedLength} 字节" +
                       $"（1 字节 dataFormatIdentifier + 1 字节 ALFID + {addressLength} 字节地址 + {sizeLength} 字节大小），" +
                       $"实际 {payload.Length} 字节";

            return null;
        }

        /// <summary>构建请求：SID + 已校验的参数序列</summary>
        public override byte[] BuildRequest(UdsServiceContext context)
        {
            var validationError = ValidateRequest(context);
            if (validationError != null)
                throw new InvalidOperationException(validationError);

            byte[] payload = context.DataPayload!;
            var request = new byte[1 + payload.Length];
            request[0] = SupportedSid;
            Array.Copy(payload, 0, request, 1, payload.Length);
            return request;
        }

        /// <summary>
        /// 解析正响应：校验 LFI 位域与 maxNumberOfBlockLength。
        /// LFI bit7-4 = 块长度字节数（1~8），bit3-0 为保留位（必须为 0）。
        /// </summary>
        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            if (data.Length < 2)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = $"{ServiceName} 正响应缺少 lengthFormatIdentifier"
                };

            byte lfi = data[1];
            int lengthBytes = (lfi >> 4) & 0x0F;
            if (lengthBytes == 0 || lengthBytes > 8)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = $"{ServiceName} 正响应 LFI=0x{lfi:X2} 非法：块长度字节数须为 1~8"
                };

            if ((lfi & 0x0F) != 0)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = $"{ServiceName} 正响应 LFI=0x{lfi:X2} 的保留低半字节必须为 0"
                };

            if (data.Length != 2 + lengthBytes)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = $"{ServiceName} 正响应长度与 LFI 不一致：" +
                                      $"LFI=0x{lfi:X2} 要求共 {2 + lengthBytes} 字节，实际 {data.Length} 字节"
                };

            uint maxBlockLength = 0;
            for (int i = 0; i < lengthBytes; i++)
                maxBlockLength = (maxBlockLength << 8) | data[2 + i];

            if (maxBlockLength == 0)
                return new UdsServiceResult
                {
                    Success = false,
                    Sid = SupportedSid,
                    ResponseData = data,
                    ValidationError = $"{ServiceName} 正响应的 maxNumberOfBlockLength 不能为 0"
                };

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"{ActionName}已接受：最大块长度 {maxBlockLength} 字节（LFI=0x{lfi:X2}）", HexDump(data));
        }

        /// <summary>
        /// 本服务特有 NRC：0x70 uploadDownloadNotAccepted / 0x71 transferDataSuspended /
        /// 0x72 generalProgrammingFailure（ISO 14229-1:2020 Annex A.1）。
        /// </summary>
        protected override IReadOnlySet<byte> GetSupportedNrcs()
            => new HashSet<byte>(CommonNrcs) { 0x70, 0x71, 0x72 };
    }
}
