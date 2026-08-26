using System;
using System.Configuration;
using System.IO;
using System.Linq;
using FluentAssertions;
using ToolKitHMI.Services.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// AppConfigUdsStandardServiceConfigProvider 单元测试。
    /// 覆盖：udsStandardServices 配置节解析（正常/非法条目跳过/空节与缺失节返回空集合/
    /// 读取异常兜底/真实 App.config 反序列化契约）、DisplayName 统一格式拼接、
    /// 缓存（重复调用不重复解析）。
    /// </summary>
    public class AppConfigUdsStandardServiceConfigProviderTests
    {
        /// <summary>构造含指定服务条目的配置节（程序化注入，绕过 app.config 读取）</summary>
        private static UdsStandardServicesSection Section(
            params (string Sid, string DisplayName)[] services)
        {
            var section = new UdsStandardServicesSection();
            foreach (var (sid, displayName) in services)
            {
                section.Services.Add(new UdsStandardServiceElement
                {
                    Sid = sid,
                    DisplayName = displayName
                });
            }
            return section;
        }

        /// <summary>定位仓库文件（从测试输出目录向上逐级查找）</summary>
        private static string FindRepositoryFile(params string[] relativeSegments)
        {
            var relativePath = Path.Combine(relativeSegments);
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent!)
            {
                var candidate = Path.Combine(dir.FullName, relativePath);
                if (File.Exists(candidate))
                    return candidate;
            }
            throw new InvalidOperationException(
                $"未能在 {AppContext.BaseDirectory} 上级目录中定位 {relativePath}（应在仓库根目录下运行测试）");
        }

        [Fact]
        public void GetStandardServices_ValidSection_ReturnsServicesWithFormattedDisplayName()
        {
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => Section(("0x10", "诊断会话控制"), ("0x27", "安全访问")));

            var services = provider.GetStandardServices();

            services.Should().HaveCount(2);
            services[0].Sid.Should().Be(0x10);
            services[0].DisplayName.Should().Be("0x10 - 诊断会话控制",
                "显示层统一格式由 Provider 拼接（app.config 存原始名）");
            services[1].Sid.Should().Be(0x27);
            services[1].DisplayName.Should().Be("0x27 - 安全访问");
        }

        [Fact]
        public void GetStandardServices_SidCaseInsensitive_ParsesUppercaseHex()
        {
            // 大小写容忍：0X 前缀与小写十六进制均可解析
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => Section(("0X22", "按标识符读取")));

            var services = provider.GetStandardServices();

            services.Should().ContainSingle(s => s.Sid == 0x22);
        }

        [Fact]
        public void GetStandardServices_IllegalEntries_SkippedLegalKept()
        {
            // 注：SID 重复会在集合 Add 时抛 ConfigurationErrorsException（由 LoadSection
            // 兜底捕获返回空集合），因此本用例不构造重复 SID——重复场景由真实配置契约测试覆盖
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => Section(
                    ("0x10", "诊断会话控制"),
                    ("", "缺 SID"),                    // sid 为空
                    ("0x123", "超字节范围"),            // > 0xFF
                    ("725", "无 0x 前缀"),              // 缺前缀
                    ("0x2E", ""),                       // displayName 为空
                    ("0x2F", "   "),                    // displayName 纯空白
                    ("0x22", "按标识符读取")));

            var services = provider.GetStandardServices();

            services.Should().HaveCount(2, "非法条目跳过（含 displayName 空/纯空白），合法条目保留");
            services.Select(s => s.Sid).Should().Equal(0x10, 0x22);
        }

        [Fact]
        public void GetStandardServices_EmptySection_ReturnsEmptyCollection()
        {
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => new UdsStandardServicesSection());

            provider.GetStandardServices().Should().BeEmpty(
                "空配置节返回空集合（真实加载，无硬编码兜底）");
        }

        [Fact]
        public void GetStandardServices_NullSection_ReturnsEmptyCollection()
        {
            // 配置节缺失（ConfigurationManager.GetSection 返回 null）
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => null);

            provider.GetStandardServices().Should().BeEmpty(
                "配置节缺失返回空集合（真实加载，无硬编码兜底）");
        }

        [Fact]
        public void GetStandardServices_SectionLoadThrows_ReturnsEmptyCollection()
        {
            // 配置文件格式错误（ConfigurationErrorsException）→ 兜底空集合
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => throw new ConfigurationErrorsException("格式错误"));

            provider.GetStandardServices().Should().BeEmpty(
                "配置文件格式错误时兜底返回空集合，不向外抛异常");
        }

        [Fact]
        public void GetStandardServices_SecondCall_UsesCacheWithoutReloadingSection()
        {
            var loadCount = 0;
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                sectionLoader: () => { loadCount++; return Section(("0x10", "诊断会话控制")); });

            var first = provider.GetStandardServices();
            var second = provider.GetStandardServices();

            loadCount.Should().Be(1, "重复调用走缓存，不重复解析配置节");
            second.Should().BeSameAs(first, "缓存返回同一列表实例");
        }

        [Fact]
        public void GetStandardServices_RealAppConfigFile_ContainsTwelveStandardServices()
        {
            // 端到端契约：App.config 源文件中的 udsStandardServices 节必须能按
            // UdsStandardServicesSection 声明的 XML 结构（configSections 注册 + <services><add>）
            // 正确反序列化——防止节名/属性名拼写错误导致运行时静默返回空集合
            var appConfigPath = FindRepositoryFile("ToolKitHMI", "App.config");

            var map = new ExeConfigurationFileMap { ExeConfigFilename = appConfigPath };
            var config = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
            var section = config.GetSection(AppConfigUdsStandardServiceConfigProvider.SectionName)
                as UdsStandardServicesSection;
            section.Should().NotBeNull(
                "App.config 声明的配置节应能反序列化为 UdsStandardServicesSection（检查节名与类型声明）");

            var provider = new AppConfigUdsStandardServiceConfigProvider(sectionLoader: () => section);

            // 12 种标准服务全部可解析（顺序与历史 VM 硬编码一致——SelectedService 默认第一项 0x10）
            var services = provider.GetStandardServices();

            services.Should().HaveCount(12);
            services.Select(s => s.Sid).Should().Equal(
                0x10, 0x27, 0x22, 0x2E, 0x2F, 0x31, 0x11, 0x14, 0x19, 0x28, 0x85, 0x23);
            services.Should().OnlyContain(s => s.DisplayName.StartsWith($"0x{s.Sid:X2} - ", StringComparison.Ordinal),
                "全部 DisplayName 应为统一格式 \"0x{SID} - {原始名}\"");
        }
    }
}
