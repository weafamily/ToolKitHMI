namespace Allinone.Services.Uds.Services
{
    /// <summary>
    /// <b>策略: SID 0x35 — 请求上传 (RequestUpload)</b>
    ///
    /// 用于从 ECU 声明待读取内存的地址与长度，正响应返回允许的最大块长度。
    /// 请求/响应格式见 <see cref="UploadDownloadRequestHandlerBase"/>。
    /// </summary>
    public class RequestUploadHandler : UploadDownloadRequestHandlerBase
    {
        public override byte SupportedSid => 0x35;
        public override string ServiceName => "请求上传 (0x35)";

        protected override string ActionName => "请求上传";
    }
}
