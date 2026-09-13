namespace Allinone.Services.Uds.Common
{
    /// <summary>DTC 报告类型 (SID 0x19)</summary>
    public enum DtcReportType : byte
    {
        ReportNumberOfDtcByStatusMask = 0x01,
        ReportDtcByStatusMask = 0x02,
        ReportDtcSnapshotIdentification = 0x03,
        ReportDtcSnapshotRecordByDtcNumber = 0x04,
        ReportDtcExtendedDataRecordByDtcNumber = 0x06,
        ReportSupportedDtc = 0x0A
    }
}
