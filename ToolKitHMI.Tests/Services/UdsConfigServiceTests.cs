using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using ToolKitHMI.Services.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsConfigService 导出模板测试（P1-5）。
    /// 验证：导出内容是标准模板；导出为只读操作（不修改当前内存配置）；
    /// 目录不存在自动创建；失败路径返回 false。
    /// </summary>
    public class UdsConfigServiceTests : IDisposable
    {
        private readonly string _tempDir;

        public UdsConfigServiceTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "UdsConfigServiceTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        [Fact]
        public async Task ExportTemplateAsync_WritesTemplateContent()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));
            var target = Path.Combine(_tempDir, "template.json");

            var success = await service.ExportTemplateAsync(target);

            success.Should().BeTrue();
            File.Exists(target).Should().BeTrue();

            var json = await File.ReadAllTextAsync(target);
            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(json);
            exported.Should().NotBeNull();
            // 模板特征：默认 CAN ID + 默认算法
            exported!.Connection.RequestCanId.Should().Be("0x725");
            exported.Connection.ResponseCanId.Should().Be("0x7A5");
            exported.Connection.SecurityAlgorithm.Should().Be("B70KSVIU");
            exported.Services.Should().NotBeEmpty();
        }

        [Fact]
        public async Task ExportTemplateAsync_DoesNotModifyCurrentConfig()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));

            // 先加载一个"用户配置"（自定义 CAN ID）
            var userConfigPath = Path.Combine(_tempDir, "user.json");
            await File.WriteAllTextAsync(userConfigPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(userConfigPath)).Should().BeTrue();
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4");

            // 导出模板 → 内存配置必须保持不变（只读操作）
            var target = Path.Combine(_tempDir, "exported_template.json");
            (await service.ExportTemplateAsync(target)).Should().BeTrue();

            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "导出模板不得修改当前内存配置（已加载配置不被覆盖）");
            service.CurrentConfig.Connection.ResponseCanId.Should().Be("0x7EC");
        }

        [Fact]
        public async Task ExportTemplateAsync_CreatesMissingDirectory()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));
            var target = Path.Combine(_tempDir, "nested", "sub", "template.json");

            var success = await service.ExportTemplateAsync(target);

            success.Should().BeTrue();
            File.Exists(target).Should().BeTrue();
        }

        [Fact]
        public async Task ExportTemplateAsync_NullOrEmptyPath_ReturnsFalse()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));

            (await service.ExportTemplateAsync(null!)).Should().BeFalse();
            (await service.ExportTemplateAsync("")).Should().BeFalse();
            (await service.ExportTemplateAsync("   ")).Should().BeFalse();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-20：CurrentConfig 防御性拷贝（Singleton 可变引用风险）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task CurrentConfig_ExternalModification_DoesNotAffectInternalState()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));

            var userConfigPath = Path.Combine(_tempDir, "user.json");
            await File.WriteAllTextAsync(userConfigPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(userConfigPath)).Should().BeTrue();

            // 外部修改返回的拷贝（绕过加载流程的非法写入）
            service.CurrentConfig.Connection.RequestCanId = "0x999";
            service.CurrentConfig.Connection.SecurityAlgorithm = "HACKED";

            // 服务内部状态不受影响——再次读取仍为加载值
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "外部修改 CurrentConfig 拷贝不得影响服务内部状态（P1-20：防御性拷贝）");
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be("B70KSVDC");
        }

        [Fact]
        public void ParseDid_InvalidHex_ReturnsNull_WithoutThrowing()
        {
            // P1-20：限定 catch 后非法输入行为不变（null 不抛）
            var svc = new UdsServiceConfig { Did = "XYZ" };
            svc.ParseDid().Should().BeNull();

            var svc2 = new UdsServiceConfig { Did = "0x1G" }; // G 非十六进制
            svc2.ParseDid().Should().BeNull();
        }

        [Fact]
        public void ParseDataPayload_InvalidHexToken_ReturnsNull_WithoutThrowing()
        {
            var svc = new UdsServiceConfig { DataPayload = "AA ZZ BB" };
            svc.ParseDataPayload().Should().BeNull();

            var svc2 = new UdsServiceConfig { DataPayload = "FF 100" }; // 100 超 byte 范围
            svc2.ParseDataPayload().Should().BeNull();
        }

        // ═══════════════════════════════════════════════════════════
        //  加载门禁：外部配置诊断 CanId 必须匹配 app.config 内置预设
        // ═══════════════════════════════════════════════════════════

        /// <summary>构造门禁 provider Mock（IsMatch 固定返回指定值）</summary>
        private static Mock<IUdsCanIdConfigProvider> CreateProviderMock(bool isMatch)
        {
            var mock = new Mock<IUdsCanIdConfigProvider>();
            mock.Setup(p => p.IsMatch(It.IsAny<UdsConnectionConfig>())).Returns(isMatch);
            return mock;
        }

        [Fact]
        public async Task LoadConfigAsync_CanIdMatchesBuiltInPresets_LoadsConfig()
        {
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"),
                canIdConfigProvider: CreateProviderMock(isMatch: true).Object);

            var configPath = Path.Combine(_tempDir, "matched.json");
            await File.WriteAllTextAsync(configPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(configPath)).Should().BeTrue();
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "CanId 匹配内置预设的外部配置应正常加载");
        }

        [Fact]
        public async Task LoadConfigAsync_CanIdNotMatchBuiltInPresets_RejectsAndKeepsCurrentConfig()
        {
            // 门禁拒绝：CurrentConfig/ConfigFilePath 均保持不变（不加载外部配置数据）。
            // provider 决策可变：首次放行建立"当前配置"，随后拒绝验证门禁
            var allow = true;
            var providerMock = new Mock<IUdsCanIdConfigProvider>();
            providerMock.Setup(p => p.IsMatch(It.IsAny<UdsConnectionConfig>()))
                .Returns(() => allow);

            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"),
                canIdConfigProvider: providerMock.Object);

            var firstPath = Path.Combine(_tempDir, "current.json");
            await File.WriteAllTextAsync(firstPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(firstPath)).Should().BeTrue();

            allow = false;  // 门禁转为拒绝

            var rejectedPath = Path.Combine(_tempDir, "rejected.json");
            await File.WriteAllTextAsync(rejectedPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF","SecurityAlgorithm":"Avatr"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(rejectedPath)).Should().BeFalse(
                "诊断 CanId 与内置预设均不匹配的外部配置应被门禁拒绝");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "拒绝加载后 CurrentConfig 应保持原有配置");
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be("B70KSVDC",
                "拒绝加载后外部配置的数据（算法等）不得泄露到内存配置");
            service.ConfigFilePath.Should().Be(firstPath,
                "拒绝加载后 ConfigFilePath 不应更新为被拒文件");
        }

        [Fact]
        public async Task LoadConfigAsync_NullProvider_SkipsGateAndLoads()
        {
            // provider 未注入（null）：跳过门禁，任意 CanId 均可加载（兼容无预设场景）
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"));

            var configPath = Path.Combine(_tempDir, "any.json");
            await File.WriteAllTextAsync(configPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF","SecurityAlgorithm":"Avatr"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(configPath)).Should().BeTrue(
                "未注入 provider 时应跳过门禁直接加载");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x111");
        }

        [Fact]
        public async Task LoadConfigAsync_RejectedConfig_DoesNotFireConfigChanged()
        {
            // 门禁拒绝时不得触发 ConfigChanged 事件（加载未发生）
            var service = new UdsConfigService(Path.Combine(_tempDir, "dummy.json"),
                canIdConfigProvider: CreateProviderMock(isMatch: false).Object);

            var fired = 0;
            service.ConfigChanged += (_, _) => fired++;

            var configPath = Path.Combine(_tempDir, "rejected_event.json");
            await File.WriteAllTextAsync(configPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(configPath)).Should().BeFalse();
            fired.Should().Be(0, "拒绝加载不得触发 ConfigChanged 事件");
        }
    }
}
