namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// ISO-TP PCI (Protocol Control Information) 类型。
    /// 定义 ISO 15765-2 中四种帧类型的标识。
    /// </summary>
    public enum IsoTpPciType : byte
    {
        /// <summary>单帧 (SF)：高 4 位 = 0x0</summary>
        SingleFrame = 0x0,

        /// <summary>首帧 (FF)：高 4 位 = 0x1</summary>
        FirstFrame = 0x1,

        /// <summary>连续帧 (CF)：高 4 位 = 0x2</summary>
        ConsecutiveFrame = 0x2,

        /// <summary>流控帧 (FC)：高 4 位 = 0x3</summary>
        FlowControl = 0x3
    }
}
