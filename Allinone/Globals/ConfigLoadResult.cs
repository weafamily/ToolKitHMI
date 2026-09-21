namespace Allinone.Globals
{
    /// <summary>
    /// <see cref="IJsonConfigLoader.LoadAsync{T}"/> 的返回结果。
    /// 携带生效配置、实际来源与诊断信息，供调用方按自身日志符号分级记录。
    /// </summary>
    /// <typeparam name="T">配置模型类型（引用类型）</typeparam>
    public sealed class ConfigLoadResult<T>
        where T : class
    {
        /// <summary>是否成功加载（true 时 <see cref="Value"/> 必非 null）</summary>
        public bool Success { get; init; }

        /// <summary>反序列化后的配置对象（失败时为 null）</summary>
        public T? Value { get; init; }

        /// <summary>
        /// 实际生效来源的人类可读描述：外部文件为绝对路径，内嵌资源为「内嵌资源 Files.xxx.json」。
        /// 加载失败时为空字符串。
        /// </summary>
        public string SourceDisplay { get; init; } = string.Empty;

        /// <summary>
        /// 非 UTF-8 编码告警（检出 U+FFFD 替换字符时给出）。
        /// 命中的配置文件中文将显示为乱码，但不阻断加载；null 表示编码正常。
        /// </summary>
        public string? EncodingWarning { get; init; }

        /// <summary>
        /// 软失败提示（外部覆盖文件被拒绝并回退内嵌资源的具体原因）；null 表示无回退。
        /// </summary>
        public string? Warning { get; init; }

        /// <summary>硬失败原因（两种来源均不可用时的汇总说明）；成功时为 null。</summary>
        public string? Error { get; init; }
    }
}