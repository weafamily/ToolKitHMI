using System;
using System.Configuration;
using System.IO;
using FluentAssertions;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// AppConfigUdsCanIdConfigProvider 单元测试。
    /// 覆盖：udsCanIdPresets 配置节解析（正常/非法条目跳过/空节与缺失节兜底/读取异常兜底/
    /// 真实 App.config 反序列化契约）、IsMatch 三元组数值匹配
    /// （大小写/前导零容忍、部分匹配拒绝、非法 CanId 拒绝）。
    /// </summary>
    public class AppConfigUdsCanIdConfigProviderTests
    {
        private static UdsConnectionConfig Connection(string tx, string rx, string fn) =>
            new() { RequestCanId = tx, ResponseCanId = rx, FunctionCanId = fn };

        /// <summary>构造含指定预设的配置节（程序化注入，绕过 app.config 读取）</summary>
        private static UdsCanIdPresetsSection Section(
            params (string Name, string Tx, string Rx, string Fn, string EmbeddedConfig)[] presets)
        {
            var section = new UdsCanIdPresetsSection();
            foreach (var (name, tx, rx, fn, embeddedConfig) in presets)
            {
                section.Presets.Add(new UdsCanIdPresetElement
                {
                    Name = name,
                    EmbeddedConfig = embeddedConfig,
                    RequestCanId = tx,
                    ResponseCanId = rx,
                    FunctionCanId = fn
                });
            }
            return section;
        }

        /// <summary>默认双预设 Provider（B70KSVIU 725/7A5/7DF + B70KSVDC 7E4/7EC/7DF，与 App.config 内置一致）</summary>
        private static AppConfigUdsCanIdConfigProvider DefaultProvider() =>
            new(sectionLoader: () => Section(
                ("B70KSVIU", "0x725", "0x7A5", "0x7DF", "Files.Uds_Config_B70KS_VIU.json"),
                ("B70KSVDC", "0x7E4", "0x7EC", "0x7DF", "Files.Uds_Config_B70KS_VDC.json")));

        #region GetBuiltInPresets 解析

        [Fact]
        public void GetBuiltInPresets_ValidSection_ParsesAllPresets()
        {
            var provider = DefaultProvider();

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2);
            presets[0].Name.Should().Be("B70KSVIU", "name 应原样携带（驱动安全算法单向联动）");
            presets[0].EmbeddedConfigResource.Should().Be("Files.Uds_Config_B70KS_VIU.json",
                "embeddedConfig 应原样携带（驱动嵌入式配置联动加载）");
            presets[0].RequestCanId.Should().Be("0x725");
            presets[0].ResponseCanId.Should().Be("0x7A5");
            presets[0].FunctionCanId.Should().Be("0x7DF");
            presets[1].Name.Should().Be("B70KSVDC");
            presets[1].EmbeddedConfigResource.Should().Be("Files.Uds_Config_B70KS_VDC.json");
            presets[1].RequestCanId.Should().Be("0x7E4");
            presets[1].ResponseCanId.Should().Be("0x7EC");
            presets[1].FunctionCanId.Should().Be("0x7DF");
        }

        [Fact]
        public void GetBuiltInPresets_MissingSection_ReturnsFallbackDefaults()
        {
            // app.config 无 udsCanIdPresets 节（如部署遗漏 .dll.config）：
            // 兜底默认与历史硬编码一致（B70KSVIU 725/7A5/7DF + B70KSVDC 7E4/7EC/7DF）
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => null);

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2);
            presets[0].Name.Should().Be("B70KSVIU", "兜底预设同样携带 OemType 同名（保证联动可用）");
            presets[0].EmbeddedConfigResource.Should().Be("Files.Uds_Config_B70KS_VIU.json",
                "兜底预设同样携带嵌入式配置关联（无 app.config 部署时出厂默认仍可用）");
            presets[0].RequestCanId.Should().Be("0x725");
            presets[0].ResponseCanId.Should().Be("0x7A5");
            presets[0].FunctionCanId.Should().Be("0x7DF");
            presets[1].Name.Should().Be("B70KSVDC");
            presets[1].EmbeddedConfigResource.Should().Be("Files.Uds_Config_B70KS_VDC.json");
            presets[1].RequestCanId.Should().Be("0x7E4");
            presets[1].ResponseCanId.Should().Be("0x7EC");
            presets[1].FunctionCanId.Should().Be("0x7DF");
        }

        [Fact]
        public void GetBuiltInPresets_EmptySection_ReturnsFallbackDefaults()
        {
            // 节存在但 <presets> 为空：视为无可用预设，回退兜底默认
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => Section());

            provider.GetBuiltInPresets().Should().HaveCount(2, "空配置节应回退兜底默认");
        }

        [Fact]
        public void GetBuiltInPresets_SectionLoadFailure_ReturnsFallbackDefaults()
        {
            // 配置文件格式错误（手工编辑损坏）：GetSection 抛 ConfigurationErrorsException，
            // Provider 捕获后兜底，应用不得因配置损坏启动失败
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () =>
                throw new ConfigurationErrorsException("模拟配置文件格式错误"));

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2, "配置节读取异常应回退兜底默认");
            presets[0].RequestCanId.Should().Be("0x725");
        }

        [Fact]
        public void GetBuiltInPresets_MalformedEntries_SkippedValidKept()
        {
            // 非法条目（属性缺失/超 29 位上限/非 0x 前缀）跳过，合法条目保留
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => Section(
                ("P1", "0x725", "0x7A5", "", ""),
                ("P2", "0x20000000", "0x456", "0x789", ""),
                ("B70KSVDC", "0x7E4", "0x7EC", "0x7DF", "Files.Uds_Config_B70KS_VDC.json"),
                ("P4", "ZZ", "0x1", "0x2", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().ContainSingle(p =>
                p.RequestCanId == "0x7E4" && p.ResponseCanId == "0x7EC" && p.FunctionCanId == "0x7DF",
                "仅第三组三元组完整且合法，其余条目应被跳过");
        }

        [Fact]
        public void GetBuiltInPresets_AllEntriesMalformed_ReturnsFallbackDefaults()
        {
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => Section(
                ("P1", "a", "b", "c", ""), ("P2", "1", "2", "3", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2, "全部非法时应回退兜底默认");
            presets[0].RequestCanId.Should().Be("0x725");
        }

        [Fact]
        public void GetBuiltInPresets_TrimsWhitespaceAroundAttributeValues()
        {
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => Section(
                (" B70KSVIU ", " 0x725 ", " 0x7A5 ", " 0x7DF ", " Files.Uds_Config_B70KS_VIU.json "),
                ("B70KSVDC", "0x7E4", "0x7EC", "0x7DF", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2, "属性值周围空白应被容忍");
            presets[0].Name.Should().Be("B70KSVIU", "name 周围空白应被裁剪");
            presets[0].RequestCanId.Should().Be("0x725");
        }

        [Fact]
        public void GetBuiltInPresets_SingleValidEntry_KeptWithoutFallback()
        {
            // 仅一组自定义预设：正常使用该预设（组数不限于 2）
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => Section(
                ("Avatr", "0x733", "0x77A", "0x7DF", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().ContainSingle();
            presets[0].RequestCanId.Should().Be("0x733");
        }

        [Fact]
        public void GetBuiltInPresets_RealAppConfigFile_AllEntriesParsedValid()
        {
            // 端到端契约：App.config 源文件中的 udsCanIdPresets 节必须能按
            // UdsCanIdPresetsSection 声明的 XML 结构（configSections 注册 + <presets><add>）
            // 正确反序列化——防止节名/属性名拼写错误导致运行时静默回退兜底默认
            var appConfigPath = FindRepositoryFile("ToolKitHMI", "App.config");

            var map = new ExeConfigurationFileMap { ExeConfigFilename = appConfigPath };
            var config = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None);
            var section = config.GetSection(AppConfigUdsCanIdConfigProvider.SectionName) as UdsCanIdPresetsSection;
            section.Should().NotBeNull(
                "App.config 声明的配置节应能反序列化为 UdsCanIdPresetsSection（检查节名与类型声明）");

            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => section);

            var presets = provider.GetBuiltInPresets();

            presets.Should().NotBeEmpty("App.config 至少内置一组预设");
            presets.Count.Should().Be(section!.Presets.Count,
                "App.config 内置预设应全部合法（无条目被跳过，未触发兜底默认）");
            for (var i = 0; i < presets.Count; i++)
            {
                var element = section.Presets[i];
                presets[i].Name.Should().Be(element.Name.Trim(),
                    $"第 {i} 组预设的 name 应原样保留");
                presets[i].RequestCanId.Should().Be(element.RequestCanId.Trim(),
                    $"第 {i} 组预设的 requestCanId 应原样保留");
                presets[i].ResponseCanId.Should().Be(element.ResponseCanId.Trim(),
                    $"第 {i} 组预设的 responseCanId 应原样保留");
                presets[i].FunctionCanId.Should().Be(element.FunctionCanId.Trim(),
                    $"第 {i} 组预设的 functionCanId 应原样保留");
                presets[i].EmbeddedConfigResource.Should().Be(element.EmbeddedConfig?.Trim() ?? string.Empty,
                    $"第 {i} 组预设的 embeddedConfig 应原样保留");
                presets[i].LinkedOemType.Should().NotBeNull(
                    $"第 {i} 组预设的 name='{element.Name}' 必须是 OemType 同名字符串，否则安全算法联动静默失效");
            }

            // 出厂默认可用性契约：至少一组预设关联嵌入式配置（否则启动默认加载静默失效）
            presets.Should().Contain(p => !string.IsNullOrEmpty(p.EmbeddedConfigResource),
                "App.config 至少一组预设必须声明 embeddedConfig，否则无出厂默认配置可加载");
        }

        [Fact]
        public void GetBuiltInPresets_NoProcessConfigSection_FallsBackToDefaults()
        {
            // 生产代码路径验证：不经 sectionLoader 注入，直接走
            // ConfigurationManager.GetSection。测试宿主（testhost）的入口程序集
            // 不是 ToolKitHMI.Tests，宿主进程无匹配 .dll.config → GetSection
            // 返回 null → 验证「配置文件缺失/无配置节」时的兜底默认分支
            // （生产中对应单文件部署遗漏 .dll.config 的场景）。
            // 配置节存在且可解析的场景由 RealAppConfigFile 契约测试覆盖；
            // 生产 exe 的 EntryAssembly 与 ToolKitHMI.dll.config 同名同目录，机制可靠。
            var provider = new AppConfigUdsCanIdConfigProvider();

            var presets = provider.GetBuiltInPresets();

            presets.Should().HaveCount(2, "宿主无配置节时应回退兜底默认");
            presets[0].RequestCanId.Should().Be("0x725");
            presets[0].ResponseCanId.Should().Be("0x7A5");
            presets[0].FunctionCanId.Should().Be("0x7DF");
            presets[1].RequestCanId.Should().Be("0x7E4");
            presets[1].ResponseCanId.Should().Be("0x7EC");
            presets[1].FunctionCanId.Should().Be("0x7DF");
        }

        #endregion

        #region IsMatch 三元组匹配

        [Fact]
        public void IsMatch_ExactTripleMatch_ReturnsTrue()
        {
            var provider = DefaultProvider();

            provider.IsMatch(Connection("0x725", "0x7A5", "0x7DF")).Should().BeTrue();
            provider.IsMatch(Connection("0x7E4", "0x7EC", "0x7DF")).Should().BeTrue();
        }

        [Fact]
        public void IsMatch_CaseAndLeadingZeroTolerant_ReturnsTrue()
        {
            // 数值比较：0X 前缀大写、前导零均视为同一 CanId
            var provider = DefaultProvider();

            provider.IsMatch(Connection("0X7E4", "0x07EC", "0x7DF")).Should().BeTrue(
                "大小写与前导零差异应按数值比较视为匹配");
        }

        [Fact]
        public void IsMatch_PartialTripleMix_ReturnsFalse()
        {
            // 跨预设混搭（TX 来自预设1、RX 来自预设2）不视为匹配
            var provider = DefaultProvider();

            provider.IsMatch(Connection("0x725", "0x7EC", "0x7DF")).Should().BeFalse(
                "三元组必须完整匹配同一预设，混搭应拒绝");
        }

        [Fact]
        public void IsMatch_UnknownCanIds_ReturnsFalse()
        {
            var provider = DefaultProvider();

            provider.IsMatch(Connection("0x111", "0x222", "0x7DF")).Should().BeFalse(
                "未知 CanId 组合应拒绝（外部配置加载门禁场景）");
        }

        [Fact]
        public void IsMatch_InvalidCanIdValues_ReturnsFalse()
        {
            var provider = DefaultProvider();

            provider.IsMatch(Connection("xyz", "0x7EC", "0x7DF")).Should().BeFalse("非 0x 前缀应视为非法");
            provider.IsMatch(Connection("0x0", "0x7EC", "0x7DF")).Should().BeFalse("0x0 应视为非法");
            provider.IsMatch(Connection("0x20000000", "0x7EC", "0x7DF")).Should().BeFalse("超 29 位上限应视为非法");
            provider.IsMatch(Connection("", "0x7EC", "0x7DF")).Should().BeFalse("空串应视为非法");
        }

        [Fact]
        public void IsMatch_NullConnection_ReturnsFalse()
        {
            var provider = DefaultProvider();

            provider.IsMatch(null!).Should().BeFalse();
        }

        [Fact]
        public void IsMatch_FallbackPresets_StillMatchDefaults()
        {
            // app.config 缺失（兜底默认）场景下，默认 CanId 组合仍可匹配——
            // 保证无 app.config 部署中默认配置文件可正常加载
            var provider = new AppConfigUdsCanIdConfigProvider(sectionLoader: () => null);

            provider.IsMatch(Connection("0x7E4", "0x7EC", "0x7DF")).Should().BeTrue();
            provider.IsMatch(Connection("0x725", "0x7A5", "0x7DF")).Should().BeTrue();
        }

        #endregion

        /// <summary>从测试程序集目录向上查找仓库内相对路径文件（定位源码树中的 App.config）</summary>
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
    }
}
