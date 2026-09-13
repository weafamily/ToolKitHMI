namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// UDS 响应抽象基类。
    /// 解析底层 CAN 响应数据，提取正/负响应信息。
    /// </summary>
    public abstract class UdsResponse
    {
        public byte ServiceId { get; }
        public byte[] RawData { get; }
        public bool IsPositive => RawData.Length > 0 && RawData[0] == ServiceId + 0x40;
        public bool IsNegative => RawData.Length > 0 && RawData[0] == 0x7F;
        public byte? Nrc => IsNegative && RawData.Length >= 3 ? RawData[2] : null;

        protected UdsResponse(byte serviceId, byte[] rawData)
        {
            ServiceId = serviceId;
            RawData = rawData;
        }

        public virtual string GetNrcDescription(byte nrc) => nrc switch
        {
            0x10 => "一般拒绝",
            0x11 => "服务不支持",
            0x12 => "子功能不支持",
            0x13 => "消息长度错误或格式无效",
            0x14 => "响应过长 (responseTooLong)",
            0x21 => "繁忙,请重试 (busyRepeatRequest)",
            0x22 => "条件不满足",
            0x24 => "请求顺序错误",
            0x31 => "请求超出范围",
            0x33 => "安全访问被拒",
            0x35 => "密钥无效 (invalidKey)",
            0x36 => "尝试次数超限 (exceededNumberOfAttempts)",
            0x37 => "延时未结束 (requiredTimeDelayNotExpired)",
            0x70 => "上传/下载未接受 (uploadDownloadNotAccepted)",
            0x71 => "传输被挂起 (transferSuspended)",
            0x72 => "通用编程失败 (generalProgrammingFailure)",
            0x73 => "块序号错误 (wrongBlockSequenceCounter)",
            0x78 => "响应待定 (requestCorrectlyReceivedResponsePending)",
            0x7E => "当前会话下子功能不支持",
            0x7F => "当前会话下服务不支持",
            0x4A => "请求的 DID 过多 (tooManyDidsRequested)",
            _ => $"未知错误 0x{nrc:X2}"
        };

        /// <summary>提取有效负载数据（正响应时除去 SID+0x40 前缀）</summary>
        public byte[] GetPayload()
        {
            if (!IsPositive || RawData.Length <= 1)
                return System.Array.Empty<byte>();
            var payload = new byte[RawData.Length - 1];
            System.Array.Copy(RawData, 1, payload, 0, payload.Length);
            return payload;
        }

        /// <summary>静态 NRC 描述（供外部无实例时调用）</summary>
        public static string GetNrcDescriptionStatic(byte nrc) => nrc switch
        {
            0x10 => "一般拒绝",
            0x11 => "服务不支持",
            0x12 => "子功能不支持",
            0x13 => "消息长度错误或格式无效",
            0x14 => "响应过长 (responseTooLong)",
            0x21 => "繁忙,请重试 (busyRepeatRequest)",
            0x22 => "条件不满足",
            0x24 => "请求顺序错误",
            0x31 => "请求超出范围",
            0x33 => "安全访问被拒",
            0x35 => "密钥无效 (invalidKey)",
            0x36 => "尝试次数超限 (exceededNumberOfAttempts)",
            0x37 => "延时未结束 (requiredTimeDelayNotExpired)",
            0x70 => "上传/下载未接受 (uploadDownloadNotAccepted)",
            0x71 => "传输被挂起 (transferSuspended)",
            0x72 => "通用编程失败 (generalProgrammingFailure)",
            0x73 => "块序号错误 (wrongBlockSequenceCounter)",
            0x78 => "响应待定 (requestCorrectlyReceivedResponsePending)",
            0x7E => "当前会话下子功能不支持",
            0x7F => "当前会话下服务不支持",
            0x4A => "请求的 DID 过多 (tooManyDidsRequested)",
            _ => $"未知错误 0x{nrc:X2}"
        };
    }
}
