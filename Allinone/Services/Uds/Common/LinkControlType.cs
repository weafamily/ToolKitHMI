namespace Allinone.Services.Uds.Common
{
    /// <summary>链路控制类型 (SID 0x87 LinkControl)</summary>
    public enum LinkControlType : byte
    {
        /// <summary>使用固定参数验证模式切换</summary>
        VerifyModeTransitionWithFixedParameter = 0x01,

        /// <summary>使用特定参数验证模式切换</summary>
        VerifyModeTransitionWithSpecificParameter = 0x02,

        /// <summary>切换模式</summary>
        TransitionMode = 0x03
    }
}
