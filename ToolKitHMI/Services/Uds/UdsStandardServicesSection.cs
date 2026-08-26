using System.Configuration;

namespace ToolKitHMI.Services.Uds
{
    /// <summary>
    /// app.config 自定义配置节 udsStandardServices：UDS 标准诊断服务目录的宿主节。
    /// XML 声明与示例见 App.config（configSections 注册 + &lt;services&gt;&lt;add .../&gt;&lt;/services&gt;）；
    /// 读取入口：<see cref="AppConfigUdsStandardServiceConfigProvider"/>（经 ConfigurationManager.GetSection）。
    /// </summary>
    public class UdsStandardServicesSection : ConfigurationSection
    {
        private const string ServicesPropertyName = "services";

        /// <summary>标准服务集合（&lt;services&gt; 子节，每种服务一个 &lt;add&gt; 元素）</summary>
        [ConfigurationProperty(ServicesPropertyName)]
        public UdsStandardServiceElementCollection Services
        {
            get
            {
                // 程序化构造 / XML 缺失 <services> 子节时兜底创建空集合，保证 getter 永不返回 null
                var collection = (UdsStandardServiceElementCollection?)this[ServicesPropertyName];
                if (collection == null)
                {
                    collection = new UdsStandardServiceElementCollection();
                    this[ServicesPropertyName] = collection;
                }
                return collection;
            }
            set => this[ServicesPropertyName] = value;
        }
    }
}
