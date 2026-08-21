namespace ToolKitHMI.Services.Can.Common
{
    /// <summary>
    /// TOSUN 设备子类型，对应 TSMaster API 中的 TLIB_TS_Device_Sub_Type。
    /// ⚠️ 数值必须与 Interop.TSMasterAPI.dll 的 TLIB_TS_Device_Sub_Type 完全一致，
    ///    否则 tsapp_set_mapping_verbose 会返回 code=81 "Invalid application channel mapping"。
    /// 默认使用 TC1013，实际使用时根据设备型号传入对应值。
    /// </summary>
    public enum TosunDeviceSubType
    {
        TS_UNKNOWN_DEVICE = 0,
        TSCAN_PRO         = 1,
        TSCAN_Lite1       = 2,
        TC1001            = 3,
        TL1001            = 4,
        TC1011            = 5,
        TM5011            = 6,
        TC1002            = 7,
        TC1014            = 8,
        TSCANFD2517       = 9,
        TC1026            = 10,
        TC1016            = 11,
        TC1012            = 12,
        TC1013            = 13,
        TLog1002          = 14,
        TC1034            = 15,
        TC1018            = 16,
        GW2116            = 17,
        TC2115            = 18,
        MP1013            = 19,
        TC1113            = 20,
        TC1114            = 21,
        TP1013            = 22,
        TC1017            = 23,
    }
}
