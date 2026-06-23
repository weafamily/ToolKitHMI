namespace ToolKitHMI.Services.Uds
{
    /// <summary>诊断会话类型 (SID 0x10)</summary>
    public enum SessionType : byte
    {
        Default = 0x01,
        Programming = 0x02,
        Extended = 0x03
    }

    /// <summary>ECU 复位类型 (SID 0x11)</summary>
    public enum EcuResetType : byte
    {
        HardReset = 0x01,
        KeyOffOnReset = 0x02,
        SoftReset = 0x03
    }

    /// <summary>安全访问等级 (SID 0x27)</summary>
    public enum SecurityAccessLevelType : byte
    {
        RequestSeedLevel1 = 0x01,
        SendKeyLevel1 = 0x02,
        RequestSeedLevel3 = 0x03,
        SendKeyLevel3 = 0x04,
        RequestSeedLevel5 = 0x05,
        SendKeyLevel5 = 0x06
    }

    /// <summary>DTC 报告类型 (SID 0x19)</summary>
    public enum DtcReportType : byte
    {
        ReportNumberOfDtcByStatusMask = 0x01,
        ReportDtcByStatusMask = 0x02,
        ReportDtcSnapshotIdentification = 0x03,
        ReportDtcSnapshotRecordByDtcNumber = 0x04,
        ReportDtcExtendedDataRecord = 0x06,
        ReportSupportedDtc = 0x0A
    }

    /// <summary>DTC 组清除类型 (SID 0x14)</summary>
    public enum DtcGroupClearType : uint
    {
        AllDTCs = 0xFFFFFF
    }

    /// <summary>路试控制类型 (SID 0x31)</summary>
    public enum RoutineControlType : byte
    {
        StartRoutine = 0x01,
        StopRoutine = 0x02,
        RequestRoutineResults = 0x03
    }

    /// <summary>通讯控制类型 (SID 0x28)</summary>
    public enum CommunicationControlType : byte
    {
        EnableRxAndTx = 0x00,
        EnableRxAndDisableTx = 0x01,
        DisableRxAndEnableTx = 0x02,
        DisableRxAndTx = 0x03
    }

    /// <summary>通讯类型 (SID 0x28)</summary>
    public enum CommunicationType : byte
    {
        NormalAndNetwork = 0x01
    }

    /// <summary>TesterPresent 类型 (SID 0x3E)</summary>
    public enum TesterPresentType : byte
    {
        ZeroSubFunction = 0x00
    }

    /// <summary>输入输出控制类型 (SID 0x2F)</summary>
    public enum InputOutputControlType : byte
    {
        ReturnControlToEcu = 0x00,
        ResetToDefault = 0x01,
        FreezeCurrentState = 0x02,
        ShortTermAdjustment = 0x03
    }

    /// <summary>DTC 控制类型 (SID 0x85)</summary>
    public enum DtcControlType : byte
    {
        EnableDtcSetting = 0x01,
        DisableDtcSetting = 0x02
    }

    /// <summary>内存地址长度对齐 (SID 0x23)</summary>
    public enum MemoryAddressLengthAlignType
    {
        FourByteAddressLengthAlignment
    }

    /// <summary>内存大小长度对齐 (SID 0x23)</summary>
    public enum MemorySizeLengthAlignType
    {
        FourByteSizeLengthAlignment
    }

    /// <summary>OEM 类型</summary>
    public enum OemType
    {
        Avatr,
        Supplier,
        General
    }

    /// <summary>参数类型</summary>
    public enum UdsParameterType
    {
        DataIdentifier,
        DataRecord,
        ControlStateRecord,
        RoutineOptionRecord
    }
}
