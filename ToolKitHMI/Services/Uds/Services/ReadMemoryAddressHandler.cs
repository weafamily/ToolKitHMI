using System;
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

        public override byte[] BuildRequest(UdsServiceContext context)
        {
            if (context.DataIdentifier == null || context.DataIdentifier.Length == 0)
                throw new InvalidOperationException("读取内存需要指定地址");

            // 格式: 23 [地址长度+大小长度] [地址高...] [地址低] [大小]
            byte lenFormat = (byte)((context.DataIdentifier.Length - 1) << 4 | 0x04); // 4字节大小

            int reqLen = 2 + context.DataIdentifier.Length + 0; // 不含大小字段简化
            byte[] req = new byte[reqLen];
            req[0] = SupportedSid;
            req[1] = lenFormat;
            Array.Copy(context.DataIdentifier, 0, req, 2, context.DataIdentifier.Length);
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
