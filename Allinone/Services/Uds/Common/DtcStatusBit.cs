using System;

namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 0x19 ReadDTCInformation 请求状态掩码的位定义（ISO 14229-1 Annex D DTCStatusMask）。
    /// 仅 0x01/0x02 等 ByStatusMask 子功能在请求中携带该 1 字节掩码。
    /// </summary>
    [Flags]
    public enum DtcStatusBit : byte
    {
        None = 0x00,
        TestFailed = 0x01,
        TestFailedThisOperationCycle = 0x02,
        PendingDtc = 0x04,
        ConfirmedDtc = 0x08,
        TestNotCompletedSinceLastClear = 0x10,
        TestFailedSinceLastClear = 0x20,
        TestNotCompletedThisOperationCycle = 0x40,
        WarningIndicatorRequested = 0x80,
    }
}
