using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// 单个 UDS 标准诊断服务的配置元素（app.config udsStandardServices 配置节
    /// &lt;services&gt; 下的 &lt;add&gt; 项）。
    /// 属性：sid（"0x" 前缀十六进制字节）、displayName（人工可读名称，不含 SID 前缀；
    /// 显示层统一格式 "0x{SID} - {displayName}" 由 Provider 拼接）。
    /// </summary>
    public class UdsStandardServiceElement : ConfigurationElement
    {
        private const string SidAttribute = "sid";
        private const string DisplayNameAttribute = "displayName";

        /// <summary>服务标识符 SID（"0x" 前缀十六进制，≤ 0xFF，合法性由 Provider 校验）</summary>
        [ConfigurationProperty(SidAttribute, DefaultValue = "")]
        public string Sid
        {
            get => (string)this[SidAttribute];
            set => this[SidAttribute] = value;
        }

        /// <summary>服务显示名称（不含 SID 前缀的原始名，如 "诊断会话控制"）</summary>
        [ConfigurationProperty(DisplayNameAttribute, DefaultValue = "")]
        public string DisplayName
        {
            get => (string)this[DisplayNameAttribute];
            set => this[DisplayNameAttribute] = value;
        }

        /// <summary>集合去重键：SID 字符串原值（重复 SID 视为重复配置）</summary>
        internal string ElementKey => Sid;
    }
}
