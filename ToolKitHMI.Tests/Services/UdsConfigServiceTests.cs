using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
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
    }
}
