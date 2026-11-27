namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 驱动错误域。用于区分不同厂商原始错误码的语义，避免跨域误解释。
    /// </summary>
    public enum CanErrorDomain
    {
        /// <summary>未知域（仅按异常类型兜底）。</summary>
        Unknown = 0,

        /// <summary>Manager / 硬件基类自身产生的错误（未连接、参数非法等）。</summary>
        Manager,

        /// <summary>Kvaser CANlib 原始错误码。</summary>
        Kvaser,

        /// <summary>TSMaster 原始返回码。</summary>
        Tosun,
    }
}
