using System;
using System.IO;
using FluentAssertions;
using ToolKitHMI.Services.Uds;
using Xunit;

namespace ToolKitHMI.Tests.Services
{
    /// <summary>
    /// UdsConfigService null 字段防御测试。
    /// 验证 JSON 中显式 null 字段不会导致 NullReferenceException。
    /// </summary>
    public class UdsConfigServiceNullFieldTests : IDisposable
    {
        private readonly string _tempDir;

        public UdsConfigServiceNullFieldTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "UdsConfigTest_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }

        private string WriteJson(string fileName, string json)
        {
            var path = Path.Combine(_tempDir, fileName);
            File.WriteAllText(path, json, System.Text.Encoding.UTF8);
            return path;
        }

        [Fact]
        public async Task LoadConfig_ConnectionNull_ShouldNotCrash()
        {
            // Arrange — JSON 中 Connection 显式为 null
            var json = """
            {
              "Connection": null,
              "Services": [
                { "Sid": "0x10", "DisplayName": "诊断会话控制" }
              ],
              "ParameterPreset": {},
              "Version": "1.0",
              "LastModified": "2026-08-06",
              "Description": "测试 Connection 为 null"
            }
            """;
            var filePath = WriteJson("ConnectionNull.json", json);
            var svc = new UdsConfigService(filePath);

            // Act
            var result = await svc.LoadConfigAsync(filePath);

            // Assert — LoadConfig 成功，Connection 被 ??= 修复为非 null
            result.Should().BeTrue();
            svc.CurrentConfig.Connection.Should().NotBeNull();
            svc.CurrentConfig.Connection.RequestCanId.Should().NotBeNull();
        }

        [Fact]
        public async Task LoadConfig_AllFieldsNull_ShouldNotCrash()
        {
            // Arrange — Connection/Services/ParameterPreset 全为 null
            var json = """
            {
              "Connection": null,
              "Services": null,
              "ParameterPreset": null,
              "Version": "1.0",
              "LastModified": "2026-08-06",
              "Description": "测试三字段全 null"
            }
            """;
            var filePath = WriteJson("AllNull.json", json);
            var svc = new UdsConfigService(filePath);

            // Act
            var result = await svc.LoadConfigAsync(filePath);

            // Assert — 所有 null 字段被修复为默认实例
            result.Should().BeTrue();
            svc.CurrentConfig.Connection.Should().NotBeNull();
            svc.CurrentConfig.Services.Should().NotBeNull();
            svc.CurrentConfig.Services.Should().BeEmpty();
            svc.CurrentConfig.ParameterPreset.Should().NotBeNull();
        }

        [Fact]
        public async Task LoadConfig_AllFieldsNull_GetPresetsForService_ShouldNotCrash()
        {
            // Arrange — ParameterPreset 为 null，验证 GetPresetsForService 的 null 守卫
            var json = """
            {
              "Connection": null,
              "Services": null,
              "ParameterPreset": null,
              "Version": "1.0"
            }
            """;
            var filePath = WriteJson("PresetNull.json", json);
            var svc = new UdsConfigService(filePath);
            await svc.LoadConfigAsync(filePath);

            // Act — 调用 GetPresetsForService，不应抛 NullReferenceException
            // 注意：LoadConfig 后 ParameterPreset 已被 ??= 修复，此处验证修复后的正常行为
            var presets = svc.GetPresetsForService(0x22);

            // Assert — 回退到模板默认值（0x22 有 1 个默认 DID 预设）
            presets.Should().NotBeNull();
            presets.Should().NotBeEmpty();
        }

        [Fact]
        public async Task LoadConfig_MalformedJson_ShouldReturnFalse()
        {
            // Arrange — JSON 语法错误
            var json = "{ this is not valid json }";
            var filePath = WriteJson("Malformed.json", json);
            var svc = new UdsConfigService(filePath);

            // Act
            var result = await svc.LoadConfigAsync(filePath);

            // Assert — 返回 false，不崩溃
            result.Should().BeFalse();
        }
    }
}
