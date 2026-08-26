using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// 单组内置诊断 CanId 预设的配置元素（app.config udsCanIdPresets 配置节 &lt;presets&gt; 下的 &lt;add&gt; 项）。
    /// 属性：name（人工可读标注，可选，不参与匹配逻辑）、
    /// requestCanId/responseCanId/functionCanId（"0x" 前缀十六进制字符串，合法性由 Provider 校验）。
    /// </summary>
    public class UdsCanIdPresetElement : ConfigurationElement
    {
        private const string NameAttribute = "name";
        private const string RequestCanIdAttribute = "requestCanId";
        private const string ResponseCanIdAttribute = "responseCanId";
        private const string FunctionCanIdAttribute = "functionCanId";
        private const string EmbeddedConfigAttribute = "embeddedConfig";

        /// <summary>预设名称：约定为 OemType 枚举同名字符串（切换预设时单向联动安全算法）；
        /// 非 OemType 名字仅作人工标注（无联动）</summary>
        [ConfigurationProperty(NameAttribute, DefaultValue = "")]
        public string Name
        {
            get => (string)this[NameAttribute];
            set => this[NameAttribute] = value;
        }

        /// <summary>关联的嵌入式 JSON 配置资源名（csproj EmbeddedResource 的 LogicalName）：
        /// 启动时自动加载第一个含此属性的预设配置作为出厂默认；
        /// 切换预设时联动加载对应嵌入式配置；空表示无关联</summary>
        [ConfigurationProperty(EmbeddedConfigAttribute, DefaultValue = "")]
        public string EmbeddedConfig
        {
            get => (string)this[EmbeddedConfigAttribute];
            set => this[EmbeddedConfigAttribute] = value;
        }

        /// <summary>请求 CanId（Tester → ECU）</summary>
        [ConfigurationProperty(RequestCanIdAttribute, DefaultValue = "")]
        public string RequestCanId
        {
            get => (string)this[RequestCanIdAttribute];
            set => this[RequestCanIdAttribute] = value;
        }

        /// <summary>响应 CanId（ECU → Tester）</summary>
        [ConfigurationProperty(ResponseCanIdAttribute, DefaultValue = "")]
        public string ResponseCanId
        {
            get => (string)this[ResponseCanIdAttribute];
            set => this[ResponseCanIdAttribute] = value;
        }

        /// <summary>功能寻址 CanId</summary>
        [ConfigurationProperty(FunctionCanIdAttribute, DefaultValue = "")]
        public string FunctionCanId
        {
            get => (string)this[FunctionCanIdAttribute];
            set => this[FunctionCanIdAttribute] = value;
        }

        /// <summary>集合去重键：CanId 三元组组合（name 不参与，重复三元组视为重复配置）</summary>
        internal string ElementKey => $"{RequestCanId}|{ResponseCanId}|{FunctionCanId}";
    }
}
