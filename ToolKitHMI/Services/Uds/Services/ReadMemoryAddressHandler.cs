using System;
using System.Collections.Generic;
using ToolKitHMI.Services.Uds.Interfaces;

namespace ToolKitHMI.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x23 — 按地址读取内存 (ReadMemoryByAddress)</b>
    /// </summary>
    public class ReadMemoryAddressHandler : UdsServiceHandlerBase
    {
        public override byte SupportedSid => 0x23;
        public override string ServiceName => "按地址读取内存 (0x23)";

        /// <summary>
        /// ISO 14229-1:2020 Annex A.1 — ReadMemoryByAddress 支持的 NRC:
        /// 通用 NRC 中去除 0x12/0x7E (本服务无子功能)
        /// + 0x34 invalidMemoryAccessAddress (地址越界/不可读)
        /// </summary>
        private static readonly HashSet<byte> s_nrcs = new()
        {
            0x10, 0x11, 0x13, 0x22, 0x31, 0x33, 0x34, 0x78, 0x7E, 0x7F
        };

        protected override IReadOnlySet<byte> GetSupportedNrcs() => s_nrcs;

        protected override string? GetServiceSpecificNrcDescription(byte nrc) => nrc switch
        {
            0x34 => "请求的内存地址无效或越界 (invalidMemoryAccessAddress)",
            _ => null
        };

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            // DataIdentifier = MemoryAddress, DataPayload = MemorySize
            var address = context.DataIdentifier;
            var size = context.DataPayload;

            if (address == null || address.Length == 0)
                throw new InvalidOperationException("读取内存需要指定地址 (MemoryAddress)");
            if (size == null || size.Length == 0)
                throw new InvalidOperationException("读取内存需要指定大小 (MemorySize)");
            if (address.Length > 0x0F || size.Length > 0x0F)
                throw new InvalidOperationException("地址/大小字节数不能超过 15");

            // ALFID: 高半字节 = MemorySize 字节数, 低半字节 = MemoryAddress 字节数
            byte alfid = (byte)((size.Length << 4) | address.Length);

            // 请求格式: 23 [ALFID] [MemoryAddress...] [MemorySize...]
            byte[] req = new byte[2 + address.Length + size.Length];
            req[0] = SupportedSid;
            req[1] = alfid;
            Array.Copy(address, 0, req, 2, address.Length);
            Array.Copy(size, 0, req, 2 + address.Length, size.Length);
            return req;
        }

        protected override UdsServiceResult ParsePositiveResponse(byte[] data, UdsServiceContext context)
        {
            string addrHex = context.DataIdentifier != null
                ? BitConverter.ToString(context.DataIdentifier).Replace("-", "")
                : "??";

            return UdsServiceResult.SuccessResult(SupportedSid,
                $"内存 0x{addrHex} 读取成功: {HexDump(data)}",
                HexDump(data));
        }
    }
}
