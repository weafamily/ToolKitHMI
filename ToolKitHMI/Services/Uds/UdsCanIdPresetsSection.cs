using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// app.config 自定义配置节 udsCanIdPresets：内置诊断 CanId 预设的宿主节。
    /// XML 声明与示例见 App.config（configSections 注册 + &lt;presets&gt;&lt;add .../&gt;&lt;/presets&gt;）；
    /// 读取入口：<see cref="AppConfigUdsCanIdConfigProvider"/>（经 ConfigurationManager.GetSection）。
    /// </summary>
    public class UdsCanIdPresetsSection : ConfigurationSection
    {
        private const string PresetsPropertyName = "presets";

        /// <summary>内置 CanId 预设集合（&lt;presets&gt; 子节，每组预设一个 &lt;add&gt; 元素）</summary>
        [ConfigurationProperty(PresetsPropertyName)]
        public UdsCanIdPresetElementCollection Presets
        {
            get
            {
                // 程序化构造 / XML 缺失 <presets> 子节时兜底创建空集合，保证 getter 永不返回 null
                var collection = (UdsCanIdPresetElementCollection?)this[PresetsPropertyName];
                if (collection == null)
                {
                    collection = new UdsCanIdPresetElementCollection();
                    this[PresetsPropertyName] = collection;
                }
                return collection;
            }
            set => this[PresetsPropertyName] = value;
        }
    }
}
