using System;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Allinone.Services.Uds;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// AppConfigUdsStandardServiceConfigProvider 单元测试。
    /// 覆盖：内嵌 JSON 资源解析（正常/非法条目跳过/空与缺失资源返回空集合/
    /// 读取/解析异常兜底/真实内嵌资源文件契约）、DisplayName 统一格式拼接、
    /// 缓存（重复调用不重复解析）。
    /// </summary>
    public class AppConfigUdsStandardServiceConfigProviderTests
    {
        /// <summary>构造含指定服务条目的 JSON（程序化注入，绕过内嵌资源读取）</summary>
        private static string JsonServices(params (string Sid, string DisplayName)[] services)
        {
            var sb = new StringBuilder();
            sb.Append("{\"Services\":[");
            for (var i = 0; i < services.Length; i++)
            {
                var (sid, displayName) = services[i];
                if (i > 0) sb.Append(',');
                sb.Append('{')
                    .Append($"\"Sid\":\"{sid}\"")
                    .Append($",\"DisplayName\":\"{displayName}\"")
                    .Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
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
        public void GetStandardServices_ValidJson_ReturnsServicesWithFormattedDisplayName()
        {
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => JsonServices(("0x10", "诊断会话控制"), ("0x27", "安全访问")));

            var services = provider.GetStandardServices();

            services.Should().HaveCount(2);
            services[0].Sid.Should().Be(0x10);
            services[0].DisplayName.Should().Be("0x10 - 诊断会话控制",
                "显示层统一格式由 Provider 拼接（JSON 存原始名）");
            services[1].Sid.Should().Be(0x27);
            services[1].DisplayName.Should().Be("0x27 - 安全访问");
        }

        [Fact]
        public void GetStandardServices_SidCaseInsensitive_ParsesUppercaseHex()
        {
            // 大小写容忍：0X 前缀与小写十六进制均可解析
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => JsonServices(("0X22", "按标识符读取")));

            var services = provider.GetStandardServices();

            services.Should().ContainSingle(s => s.Sid == 0x22);
        }

        [Fact]
        public void GetStandardServices_IllegalEntries_SkippedLegalKept()
        {
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => JsonServices(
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
        public void GetStandardServices_EmptyJson_ReturnsEmptyCollection()
        {
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => "{\"Services\":[]}");

            provider.GetStandardServices().Should().BeEmpty(
                "空资源返回空集合（真实加载，无硬编码兜底）");
        }

        [Fact]
        public void GetStandardServices_NullResource_ReturnsEmptyCollection()
        {
            // 内嵌资源缺失（EmbeddedResourceHelper.ReadResourceAsString 返回 null）
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => null);

            provider.GetStandardServices().Should().BeEmpty(
                "内嵌资源缺失返回空集合（真实加载，无硬编码兜底）");
        }

        [Fact]
        public void GetStandardServices_MalformedJson_ReturnsEmptyCollection()
        {
            // JSON 格式错误（JsonException）→ 兜底空集合
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => "不是合法JSON");

            provider.GetStandardServices().Should().BeEmpty(
                "内嵌资源 JSON 格式错误时兜底返回空集合，不向外抛异常");
        }

        [Fact]
        public void GetStandardServices_JsonLoadThrows_ReturnsEmptyCollection()
        {
            // 资源读取抛异常 → 兜底空集合
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => throw new InvalidOperationException("读取失败"));

            provider.GetStandardServices().Should().BeEmpty(
                "内嵌资源读取异常时兜底返回空集合，不向外抛异常");
        }

        [Fact]
        public void GetStandardServices_SecondCall_UsesCacheWithoutReloading()
        {
            var loadCount = 0;
            var provider = new AppConfigUdsStandardServiceConfigProvider(
                jsonLoader: () => { loadCount++; return JsonServices(("0x10", "诊断会话控制")); });

            var first = provider.GetStandardServices();
            var second = provider.GetStandardServices();

            loadCount.Should().Be(1, "重复调用走缓存，不重复解析 JSON");
            second.Should().BeSameAs(first, "缓存返回同一列表实例");
        }

        [Fact]
        public void GetStandardServices_DefaultLoader_ReadsEmbeddedResource()
        {
            // 生产代码路径验证：默认加载器读取 Allinone.dll 内嵌的
            // Files.Uds_BuiltinStandardServices.json（证明单文件发布后数据已随 exe 打包）。
            var provider = new AppConfigUdsStandardServiceConfigProvider();

            var services = provider.GetStandardServices();

            services.Should().NotBeEmpty("内嵌资源应随程序集发布，默认加载器必须能读到标准服务目录");
            services.Should().HaveCount(17, "内嵌资源内置 17 种标准诊断服务");
        }

        [Fact]
        public void GetStandardServices_RealEmbeddedResourceFile_ContainsSeventeenStandardServices()
        {
            // 端到端契约：源码树中的 Files/Uds_BuiltinStandardServices.json 必须能按
            // System.Text.Json 正确反序列化——防止字段名拼写错误导致运行时静默返回空集合
            var jsonPath = FindRepositoryFile("Allinone", "Files", "Uds_BuiltinStandardServices.json");
            var json = File.ReadAllText(jsonPath, Encoding.UTF8);

            var provider = new AppConfigUdsStandardServiceConfigProvider(jsonLoader: () => json);

            // 17 种标准服务全部可解析（顺序与历史 VM 硬编码一致——SelectedService 默认第一项 0x10）
            var services = provider.GetStandardServices();

            services.Should().HaveCount(17);
            services.Select(s => s.Sid).Should().Equal(
                0x10, 0x27, 0x22, 0x2E, 0x2F, 0x31, 0x11, 0x14, 0x19, 0x28, 0x85, 0x23,
                0x34, 0x35, 0x36, 0x37, 0x87);
            services.Should().OnlyContain(s => s.DisplayName.StartsWith($"0x{s.Sid:X2} - ", StringComparison.Ordinal),
                "全部 DisplayName 应为统一格式 \"0x{SID} - {原始名}\"");
        }
    }
}
