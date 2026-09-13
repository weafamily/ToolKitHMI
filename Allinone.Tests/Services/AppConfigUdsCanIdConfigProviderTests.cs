using System;
using System.IO;
using System.Text;
using FluentAssertions;
using Allinone.Models.Uds;
using Allinone.Services.Uds;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// AppConfigUdsCanIdConfigProvider 单元测试。
    /// 覆盖：内嵌 JSON 资源解析（正常/非法条目跳过/空与缺失资源返回空集合/
    /// 读取/解析异常返回空集合/真实内嵌资源文件契约）、IsMatch 三元组数值匹配
    /// （大小写/前导零容忍、部分匹配拒绝、非法 CanId 拒绝、空预设拒绝）。
    /// </summary>
    public class AppConfigUdsCanIdConfigProviderTests
    {
        private static UdsConnectionConfig Connection(string tx, string rx, string fn) =>
            new() { RequestCanId = tx, ResponseCanId = rx, FunctionCanId = fn };

        /// <summary>构造含指定预设的 JSON（程序化注入，绕过内嵌资源读取）</summary>
        private static string JsonPresets(
            params (string Name, string Tx, string Rx, string Fn, string EmbeddedConfig)[] presets)
        {
            var sb = new StringBuilder();
            sb.Append("{\"Presets\":[");
            for (var i = 0; i < presets.Length; i++)
            {
                var (name, tx, rx, fn, ec) = presets[i];
                if (i > 0) sb.Append(',');
                sb.Append('{')
                    .Append($"\"Name\":\"{name}\"")
                    .Append($",\"RequestCanId\":\"{tx}\"")
                    .Append($",\"ResponseCanId\":\"{rx}\"")
                    .Append($",\"FunctionCanId\":\"{fn}\"")
                    .Append($",\"EmbeddedConfig\":\"{ec}\"")
                    .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        /// <summary>默认双预设 Provider（B70KSVIU 725/7A5/7DF + B70KSVDC 7E4/7EC/7DF，与内嵌资源一致）</summary>
        private static AppConfigUdsCanIdConfigProvider DefaultProvider() =>
            new(jsonLoader: () => JsonPresets(
                ("B70KSVIU", "0x725", "0x7A5", "0x7DF", "Files.Uds_Config_B70KS_VIU.json"),
                ("B70KSVDC", "0x7E4", "0x7EC", "0x7DF", "Files.Uds_Config_B70KS_VDC.json")));

        #region GetBuiltInPresets 解析

        [Fact]
        public void GetBuiltInPresets_ValidJson_ParsesAllPresets()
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
        public void GetBuiltInPresets_MissingResource_ReturnsEmpty()
        {
            // 内嵌资源缺失（如嵌入流程遗漏）：
            // 真实加载无硬编码兜底——返回空集合（寻址下拉无可选项/算法不联动/门禁拒绝）
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => null);

            var presets = provider.GetBuiltInPresets();

            presets.Should().BeEmpty("内嵌资源缺失应返回空集合（不回落硬编码默认预设）");
        }

        [Fact]
        public void GetBuiltInPresets_EmptyJson_ReturnsEmpty()
        {
            // JSON 存在但 Presets 为空：视为无可用预设，返回空集合
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => "{\"Presets\":[]}");

            provider.GetBuiltInPresets().Should().BeEmpty("空资源应返回空集合（不回落硬编码默认预设）");
        }

        [Fact]
        public void GetBuiltInPresets_JsonLoadFailure_ReturnsEmpty()
        {
            // 资源读取抛异常（如流损坏）：Provider 捕获后返回空集合
            // （应用不得因资源损坏启动失败，但也不虚构默认预设）
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () =>
                throw new InvalidOperationException("模拟内嵌资源读取失败"));

            var presets = provider.GetBuiltInPresets();

            presets.Should().BeEmpty("内嵌资源读取异常应返回空集合（不回落硬编码默认预设）");
        }

        [Fact]
        public void GetBuiltInPresets_MalformedJson_ReturnsEmpty()
        {
            // JSON 格式错误：解析抛 JsonException，Provider 捕获后返回空集合
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => "{不是合法JSON");

            provider.GetBuiltInPresets().Should().BeEmpty("内嵌资源 JSON 格式错误应返回空集合");
        }

        [Fact]
        public void GetBuiltInPresets_MalformedEntries_SkippedValidKept()
        {
            // 非法条目（属性缺失/超 29 位上限/非 0x 前缀）跳过，合法条目保留
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => JsonPresets(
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
        public void GetBuiltInPresets_AllEntriesMalformed_ReturnsEmpty()
        {
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => JsonPresets(
                ("P1", "a", "b", "c", ""), ("P2", "1", "2", "3", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().BeEmpty("全部条目非法时应返回空集合（不回落硬编码默认预设）");
        }

        [Fact]
        public void GetBuiltInPresets_TrimsWhitespaceAroundValues()
        {
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => JsonPresets(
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
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => JsonPresets(
                ("AVATR", "0x733", "0x77A", "0x7DF", "")));

            var presets = provider.GetBuiltInPresets();

            presets.Should().ContainSingle();
            presets[0].RequestCanId.Should().Be("0x733");
        }

        [Fact]
        public void GetBuiltInPresets_DefaultLoader_ReadsEmbeddedResource()
        {
            // 生产代码路径验证：不经 jsonLoader 注入，直接走
            // EmbeddedResourceHelper.ReadResourceAsString 读取 Allinone.dll 内嵌的
            // Files.Uds_BuiltinCanIdPresets.json（证明单文件发布后数据已随 exe 打包，
            // 不再依赖发布目录下的 Allinone.dll.config）。
            var provider = new AppConfigUdsCanIdConfigProvider();

            var presets = provider.GetBuiltInPresets();

            presets.Should().NotBeEmpty("内嵌资源应随程序集发布，默认加载器必须能读到内置预设");
            presets.Count.Should().Be(2, "内嵌资源内置 B70KSVIU / B70KSVDC 两组预设");
        }

        [Fact]
        public void GetBuiltInPresets_RealEmbeddedResourceFile_AllEntriesParsedValid()
        {
            // 端到端契约：源码树中的 Files/Uds_BuiltinCanIdPresets.json 必须能被
            // System.Text.Json 正确反序列化——防止字段名拼写错误导致运行时静默返回空集合
            var jsonPath = FindRepositoryFile("Allinone", "Files", "Uds_BuiltinCanIdPresets.json");
            var json = File.ReadAllText(jsonPath, Encoding.UTF8);

            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => json);

            var presets = provider.GetBuiltInPresets();

            presets.Should().NotBeEmpty("内嵌资源至少内置一组预设");
            presets.Should().HaveCount(2, "内嵌资源内置预设应全部合法（无条目被跳过）");
            presets.Should().OnlyContain(p => p.LinkedOemType != null,
                "预设 name 必须是 OemType 同名字符串，否则安全算法联动静默失效");
            presets.Should().Contain(p => !string.IsNullOrEmpty(p.EmbeddedConfigResource),
                "至少一组预设必须声明 EmbeddedConfig，否则无出厂默认配置可加载");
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
        public void IsMatch_EmptyPresets_ReturnsFalse()
        {
            // 内嵌资源未配置预设（空集合）场景：无内置基准可匹配 → 门禁拒绝一切
            // 外部配置加载（运维需修正嵌入资源后重新发布恢复）
            var provider = new AppConfigUdsCanIdConfigProvider(jsonLoader: () => null);

            provider.IsMatch(Connection("0x7E4", "0x7EC", "0x7DF")).Should().BeFalse(
                "无内置预设时任何 CanId 组合都不应匹配（门禁拒绝外部配置加载）");
            provider.IsMatch(Connection("0x725", "0x7A5", "0x7DF")).Should().BeFalse();
        }

        #endregion

        /// <summary>从测试程序集目录向上查找仓库内相对路径文件（定位源码树中的资源）</summary>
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
