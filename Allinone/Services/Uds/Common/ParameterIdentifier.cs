namespace Allinone.Services.Uds.Common
{
    /// <summary>
    /// 参数标识符（DID / RID）展示文案的唯一格式源。
    /// 左侧参数下拉框（<c>UdsDidDefinition.DisplayWithDid</c>）与诊断日志第二列共用本方法，
    /// 避免两处各自拼接格式导致文案漂移。
    /// </summary>
    public static class ParameterIdentifier
    {
        /// <summary>格式化标识符：有名称 → 「0x0202 - 名称」，无名称 → 「0x0202」。</summary>
        public static string Format(ushort identifier, string? name) =>
            string.IsNullOrEmpty(name) ? $"0x{identifier:X4}" : $"0x{identifier:X4} - {name}";
    }
}
