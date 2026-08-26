using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// 内置诊断 CanId 预设集合（app.config udsCanIdPresets 配置节的 &lt;presets&gt; 子节）。
    /// XML 形态：<c>&lt;presets&gt;&lt;add name="..." requestCanId="..." responseCanId="..." functionCanId="..." /&gt;&lt;/presets&gt;</c>；
    /// 以 CanId 三元组组合为元素键，重复三元组在配置解析时抛出错误（由 Provider 兜底捕获回退默认）。
    /// </summary>
    [ConfigurationCollection(typeof(UdsCanIdPresetElement), AddItemName = "add")]
    public class UdsCanIdPresetElementCollection : ConfigurationElementCollection
    {
        /// <summary>新增预设元素（程序化构造/测试注入用）</summary>
        public void Add(UdsCanIdPresetElement element) => BaseAdd(element);

        /// <summary>按索引获取预设元素</summary>
        public UdsCanIdPresetElement this[int index] => (UdsCanIdPresetElement)BaseGet(index);

        /// <inheritdoc />
        protected override ConfigurationElement CreateNewElement() => new UdsCanIdPresetElement();

        /// <inheritdoc />
        protected override object GetElementKey(ConfigurationElement element) =>
            ((UdsCanIdPresetElement)element).ElementKey;
    }
}
