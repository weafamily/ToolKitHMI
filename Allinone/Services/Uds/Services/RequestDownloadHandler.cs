namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x34 — 请求下载 (RequestDownload)</b>
    ///
    /// 用于向 ECU 声明待写入内存的地址与长度，正响应返回允许的最大块长度。
    /// 请求/响应格式见 <see cref="UploadDownloadRequestHandlerBase"/>。
    /// </summary>
    public class RequestDownloadHandler : UploadDownloadRequestHandlerBase
    {
        public override byte SupportedSid => 0x34;
        public override string ServiceName => "请求下载 (0x34)";

        protected override string ActionName => "请求下载";
    }
}
