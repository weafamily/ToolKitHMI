namespace ToolKitHMI.Services.Uds.Presentation
{
    /// <summary>
    /// 响应净荷分析结果：供 Payload/ASCII 策略共用的中间表示。
    /// </summary>
    internal sealed record UdsResponsePayloadInfo(bool IsParseable, bool IsNegativeResponse, byte[] Payload, int Length);
}
