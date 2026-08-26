using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// UDS 标准诊断服务集合（app.config udsStandardServices 配置节的 &lt;services&gt; 子节）。
    /// XML 形态：<c>&lt;services&gt;&lt;add sid="0x10" displayName="诊断会话控制" /&gt;&lt;/services&gt;</c>；
    /// 以 SID 为元素键，重复 SID 在配置解析时抛出错误（由 Provider 兜底捕获返回空集合）。
    /// </summary>
    [ConfigurationCollection(typeof(UdsStandardServiceElement), AddItemName = "add")]
    public class UdsStandardServiceElementCollection : ConfigurationElementCollection
    {
        /// <summary>新增服务元素（程序化构造/测试注入用）</summary>
        public void Add(UdsStandardServiceElement element) => BaseAdd(element);

        /// <summary>按索引获取服务元素</summary>
        public UdsStandardServiceElement this[int index] => (UdsStandardServiceElement)BaseGet(index);

        /// <inheritdoc />
        protected override ConfigurationElement CreateNewElement() => new UdsStandardServiceElement();

        /// <inheritdoc />
        protected override object GetElementKey(ConfigurationElement element) =>
            ((UdsStandardServiceElement)element).ElementKey;
    }
}
