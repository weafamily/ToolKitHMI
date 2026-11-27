using System.ComponentModel;

namespace Allinone.Services.Can.Common
{
    /// <summary>
    /// 标识符位宽：11 位标准帧 / 29 位扩展帧。
    /// 与 <see cref="CanFrameFormat"/>（CAN / CANFD 协议格式）是两个独立维度。
    /// </summary>
    public enum CanIdFormat
    {
        /// <summary>11 位标准标识符</summary>
        [Description("STD")]
        Standard,

        /// <summary>29 位扩展标识符</summary>
        [Description("EXT")]
        Extended,
    }
}
