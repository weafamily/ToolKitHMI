using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Abstractions;
using Xunit;
using Allinone.Services.Uds.Common;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// UdsConfigService 导出配置测试（P1-5 扩展：导出源随寻址预设）。
    /// 验证：预设嵌入式配置资源可用时导出该出厂配置（LastModified 刷新为导出时刻）；
    /// 资源缺失/为空/非法 JSON/读取异常时回退标准模板（不含 Services 段——服务目录
    /// 固定来自内嵌资源）；导出为只读操作（不修改当前内存配置）；目录不存在自动创建；
    /// 路径非法返回 false。
    /// </summary>
    [Collection(DtcDescriptionCatalogCollection.Name)]
    public class UdsConfigServiceTests : IDisposable
    {
        /// <summary>模拟的预设嵌入式配置内容（CanId 与标准模板不同，便于断言导出源）</summary>
        private const string PresetConfigJson = """
            {"Version":"1.0","LastModified":"2020-01-01 00:00:00","Description":"Uds preset",
             "Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},
             "CmdPresets":["$Cmd:1003"]}
            """;

        private const string PresetResourceName = "Files.Uds_Config_Test_Preset.json";

        /// <summary>构造注入指定资源读取结果的配置服务（未登记资源名返回 null）</summary>
        private static UdsConfigService CreateService(params (string Name, string? Json)[] resources) =>
            new(log: null, canIdConfigProvider: null, embeddedResourceReader: name =>
                Array.Find(resources, r => r.Name == name).Json);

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
        public async Task ExportConfigAsync_NullPresetResource_WritesTemplateContent_WithoutServicesSection()
        {
            var service = new UdsConfigService();
            var target = Path.Combine(_tempDir, "template.json");

            var success = await service.ExportConfigAsync(null, target);

            success.Should().BeTrue();
            File.Exists(target).Should().BeTrue();

            var json = await File.ReadAllTextAsync(target);
            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(json);
            exported.Should().NotBeNull();
            // 模板特征：默认 CAN ID + 默认算法
            exported!.Connection.RequestCanId.Should().Be("0x725");
            exported.Connection.ResponseCanId.Should().Be("0x7A5");
            exported.Connection.SecurityAlgorithm.Should().Be("B70KSVIU");
            // 模板不包含服务目录段——目录固定来自内嵌资源（单一数据源），
            // 避免误导用户以为改 JSON 能改服务列表
            json.Should().NotContain("\"Services\"",
                "模板不得包含 Services 段（服务目录仅由内嵌资源 udsStandardServices 承载）");
        }

        // ═══════════════════════════════════════════════════════════
        //  导出源随寻址预设：预设配置可用时导出出厂配置，否则回退标准模板
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task ExportConfigAsync_PresetResourceAvailable_ExportsPresetContent()
        {
            var service = CreateService((PresetResourceName, PresetConfigJson));
            var target = Path.Combine(_tempDir, "preset.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            exported.Connection.RequestCanId.Should().Be("0x7E4", "预设配置可用时必须导出该出厂配置而非标准模板");
            exported.Connection.ResponseCanId.Should().Be("0x7EC");
            exported.Connection.SecurityAlgorithm.Should().Be("B70KSVDC");
            exported.CmdPresets.Should().Equal("$Cmd:1003");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetContent_RefreshesLastModifiedToExportTime()
        {
            var service = CreateService((PresetResourceName, PresetConfigJson));
            var target = Path.Combine(_tempDir, "preset_time.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            var exportedTime = DateTime.ParseExact(exported.LastModified, "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture);
            (DateTime.Now - exportedTime).TotalSeconds.Should().BeInRange(-5, 5,
                "预设配置内的 LastModified 是出厂打包时间，导出时必须刷新为导出时刻");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetContent_DoesNotModifyCurrentConfig()
        {
            var service = CreateService((PresetResourceName, PresetConfigJson));

            // 先加载一份"用户配置"（自定义 CAN ID）
            var userConfigPath = Path.Combine(_tempDir, "user_for_preset.json");
            await File.WriteAllTextAsync(userConfigPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x18DA10F1","ResponseCanId":"0x18DAF110","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVIU"},"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(userConfigPath)).Should().BeTrue();

            var target = Path.Combine(_tempDir, "preset_export.json");
            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x18DA10F1",
                "导出预设配置不得修改当前内存配置（已加载配置不被覆盖）");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetResourceMissing_FallsBackToTemplate()
        {
            var service = CreateService((PresetResourceName, null));
            var target = Path.Combine(_tempDir, "fallback.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            exported.Connection.RequestCanId.Should().Be("0x725", "资源缺失时必须回退标准模板");
            exported.Description.Should().Be("UDS 诊断服务默认配置");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetResourceBlank_FallsBackToTemplate()
        {
            var service = CreateService((PresetResourceName, "   "));
            var target = Path.Combine(_tempDir, "fallback_blank.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            exported.Connection.RequestCanId.Should().Be("0x725", "资源内容为空时必须回退标准模板");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetResourceInvalidJson_FallsBackToTemplate()
        {
            var service = CreateService((PresetResourceName, "{not-valid-json"));
            var target = Path.Combine(_tempDir, "fallback_invalid.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            exported.Connection.RequestCanId.Should().Be("0x725", "预设资源 JSON 非法时必须回退标准模板");
        }

        [Fact]
        public async Task ExportConfigAsync_PresetReaderThrows_FallsBackToTemplate()
        {
            // 资源读取通道自身故障（异常）→ 不得外抛，回退标准模板并返回成功
            var service = new UdsConfigService(log: null, canIdConfigProvider: null,
                embeddedResourceReader: _ => throw new IOException("模拟资源读取故障"));
            var target = Path.Combine(_tempDir, "fallback_throw.json");

            (await service.ExportConfigAsync(PresetResourceName, target)).Should().BeTrue();

            var exported = JsonSerializer.Deserialize<UdsServiceRootConfig>(await File.ReadAllTextAsync(target))!;
            exported.Connection.RequestCanId.Should().Be("0x725", "资源读取异常时必须回退标准模板");
        }

        [Fact]
        public async Task IsPresetConfigAvailable_ResourceAvailable_ReturnsTrue()
        {
            var service = CreateService((PresetResourceName, PresetConfigJson));

            service.IsPresetConfigAvailable(PresetResourceName).Should().BeTrue();
        }

        [Fact]
        public void IsPresetConfigAvailable_ResourceMissing_OrBlankName_OrInvalidJson_ReturnsFalse()
        {
            var service = CreateService((PresetResourceName, PresetConfigJson));

            service.IsPresetConfigAvailable(null).Should().BeFalse();
            service.IsPresetConfigAvailable("").Should().BeFalse();
            service.IsPresetConfigAvailable("   ").Should().BeFalse();
            service.IsPresetConfigAvailable("Files.Uds_Config_Not_Registered.json").Should().BeFalse();
            CreateService((PresetResourceName, "{not-valid-json"))
                .IsPresetConfigAvailable(PresetResourceName).Should().BeFalse("非法 JSON 视为资源不可用");
        }

        [Fact]
        public async Task LoadConfigAsync_LegacyJsonWithServicesSection_StillLoads()
        {
            // 向后兼容：旧版配置文件含 Services 段——服务目录已删除该字段，
            // System.Text.Json 默认忽略未知属性，旧文件仍可正常加载（不报错不生效）
            var service = new UdsConfigService();
            var legacyPath = Path.Combine(_tempDir, "legacy.json");
            await File.WriteAllTextAsync(legacyPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x725","ResponseCanId":"0x7A5","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVIU"},"Services":[{"Sid":"0x10","DisplayName":"诊断会话控制"}],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(legacyPath)).Should().BeTrue(
                "旧 JSON 含已删除的 Services 段（未知属性）应被忽略并正常加载");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x725");
        }

        [Fact]
        public async Task ExportConfigAsync_DoesNotModifyCurrentConfig()
        {
            var service = new UdsConfigService();

            // 先加载一个"用户配置"（自定义 CAN ID）
            var userConfigPath = Path.Combine(_tempDir, "user.json");
            await File.WriteAllTextAsync(userConfigPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(userConfigPath)).Should().BeTrue();
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4");

            // 导出模板 → 内存配置必须保持不变（只读操作）
            var target = Path.Combine(_tempDir, "exported_template.json");
            (await service.ExportConfigAsync(null, target)).Should().BeTrue();

            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "导出模板不得修改当前内存配置（已加载配置不被覆盖）");
            service.CurrentConfig.Connection.ResponseCanId.Should().Be("0x7EC");
        }

        [Fact]
        public async Task ExportConfigAsync_CreatesMissingDirectory()
        {
            var service = new UdsConfigService();
            var target = Path.Combine(_tempDir, "nested", "sub", "template.json");

            var success = await service.ExportConfigAsync(null, target);

            success.Should().BeTrue();
            File.Exists(target).Should().BeTrue();
        }

        [Fact]
        public async Task ExportConfigAsync_NullOrEmptyPath_ReturnsFalse()
        {
            var service = new UdsConfigService();

            (await service.ExportConfigAsync(null, null!)).Should().BeFalse();
            (await service.ExportConfigAsync(null, "")).Should().BeFalse();
            (await service.ExportConfigAsync(null, "   ")).Should().BeFalse();
        }

        // ═══════════════════════════════════════════════════════════
        //  P1-20：CurrentConfig 防御性拷贝（Singleton 可变引用风险）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public async Task CurrentConfig_ExternalModification_DoesNotAffectInternalState()
        {
            var service = new UdsConfigService();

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
            var service = new UdsConfigService(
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
            // 门禁拒绝：CurrentConfig 保持不变（不加载外部配置数据）。
            // provider 决策可变：首次放行建立"当前配置"，随后拒绝验证门禁
            var allow = true;
            var providerMock = new Mock<IUdsCanIdConfigProvider>();
            providerMock.Setup(p => p.IsMatch(It.IsAny<UdsConnectionConfig>()))
                .Returns(() => allow);

            var service = new UdsConfigService(
                canIdConfigProvider: providerMock.Object);

            var firstPath = Path.Combine(_tempDir, "current.json");
            await File.WriteAllTextAsync(firstPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");
            (await service.LoadConfigAsync(firstPath)).Should().BeTrue();

            allow = false;  // 门禁转为拒绝

            var rejectedPath = Path.Combine(_tempDir, "rejected.json");
            await File.WriteAllTextAsync(rejectedPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF","SecurityAlgorithm":"AVATR"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(rejectedPath)).Should().BeFalse(
                "诊断 CanId 与内置预设均不匹配的外部配置应被门禁拒绝");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "拒绝加载后 CurrentConfig 应保持原有配置");
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be("B70KSVDC",
                "拒绝加载后外部配置的数据（算法等）不得泄露到内存配置");
        }

        [Fact]
        public async Task LoadConfigAsync_NullProvider_SkipsGateAndLoads()
        {
            // provider 未注入（null）：跳过门禁，任意 CanId 均可加载（兼容无预设场景）
            var service = new UdsConfigService();

            var configPath = Path.Combine(_tempDir, "any.json");
            await File.WriteAllTextAsync(configPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF","SecurityAlgorithm":"AVATR"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(configPath)).Should().BeTrue(
                "未注入 provider 时应跳过门禁直接加载");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x111");
        }

        [Fact]
        public async Task LoadConfigAsync_RejectedConfig_DoesNotFireConfigChanged()
        {
            // 门禁拒绝时不得触发 ConfigChanged 事件（加载未发生）
            var service = new UdsConfigService(
                canIdConfigProvider: CreateProviderMock(isMatch: false).Object);

            var fired = 0;
            service.ConfigChanged += (_, _) => fired++;

            var configPath = Path.Combine(_tempDir, "rejected_event.json");
            await File.WriteAllTextAsync(configPath,
                """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""");

            (await service.LoadConfigAsync(configPath)).Should().BeFalse();
            fired.Should().Be(0, "拒绝加载不得触发 ConfigChanged 事件");
        }

        // ═══════════════════════════════════════════════════════════
        //  嵌入式配置加载（app.config embeddedConfig 关联的出厂默认）
        // ═══════════════════════════════════════════════════════════

        /// <summary>构造注入内存资源字典的配置服务（模拟嵌入式资源读取）</summary>
        private static UdsConfigService CreateServiceWithResources(
            Dictionary<string, string> resources,
            IUdsCanIdConfigProvider? provider = null) =>
            new(canIdConfigProvider: provider,
                embeddedResourceReader: name => resources.TryGetValue(name, out var json) ? json : null);

        [Fact]
        public async Task LoadEmbeddedConfigAsync_ValidResource_LoadsConfig()
        {
            var service = CreateServiceWithResources(
                new Dictionary<string, string>
                {
                    ["Files.Test.json"] =
                        """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}"""
                },
                CreateProviderMock(isMatch: true).Object);

            (await service.LoadEmbeddedConfigAsync("Files.Test.json")).Should().BeTrue();
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "嵌入式配置应加载到内存配置");
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be("B70KSVDC");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_MissingOrEmptyResource_ReturnsFalseKeepsConfig()
        {
            var service = CreateServiceWithResources(
                new Dictionary<string, string>());

            (await service.LoadEmbeddedConfigAsync("Files.Missing.json")).Should().BeFalse(
                "资源不存在应返回 false");
            (await service.LoadEmbeddedConfigAsync("")).Should().BeFalse(
                "空资源名应返回 false");
            (await service.LoadEmbeddedConfigAsync("   ")).Should().BeFalse(
                "空白资源名应返回 false");
            service.CurrentConfig.Connection.RequestCanId.Should().NotBeNull(
                "失败加载后内存配置保持原值");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_InvalidJson_ReturnsFalse()
        {
            var service = CreateServiceWithResources(
                new Dictionary<string, string> { ["Files.Bad.json"] = "not a json {{{" });

            (await service.LoadEmbeddedConfigAsync("Files.Bad.json")).Should().BeFalse(
                "非法 JSON 应返回 false（异常内部消化，不上抛）");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_CanIdNotMatchPresets_RejectsAndFiresNoEvent()
        {
            var service = CreateServiceWithResources(
                new Dictionary<string, string>
                {
                    ["Files.Gate.json"] =
                        """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}"""
                },
                CreateProviderMock(isMatch: false).Object);

            var fired = 0;
            service.ConfigChanged += (_, _) => fired++;

            (await service.LoadEmbeddedConfigAsync("Files.Gate.json")).Should().BeFalse(
                "嵌入式配置 CanId 与预设不匹配时同样被门禁拒绝");
            fired.Should().Be(0, "拒绝加载不得触发 ConfigChanged");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_GateRejectedAfterSuccessfulLoad_CurrentConfigKeepsFirst()
        {
            // 门禁拒绝的状态零污染：先成功加载配置 A，再被门禁拒绝配置 B →
            // 内存配置保持 A（门禁在 _config 赋值之前拦截，拒绝路径不污染内部状态）
            var match = true;
            var providerMock = new Mock<IUdsCanIdConfigProvider>();
            providerMock.Setup(p => p.IsMatch(It.IsAny<UdsConnectionConfig>()))
                .Returns(() => match);

            var service = CreateServiceWithResources(
                new Dictionary<string, string>
                {
                    ["Files.Good.json"] =
                        """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF","SecurityAlgorithm":"B70KSVDC"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""",
                    ["Files.Bad.json"] =
                        """{"Version":"1.0","Connection":{"RequestCanId":"0x111","ResponseCanId":"0x222","FunctionCanId":"0x7DF"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}"""
                },
                providerMock.Object);

            (await service.LoadEmbeddedConfigAsync("Files.Good.json")).Should().BeTrue(
                "门禁放行时第一个配置应加载成功");
            match = false;  // 门禁翻转：后续配置 CanId 与预设均不匹配

            (await service.LoadEmbeddedConfigAsync("Files.Bad.json")).Should().BeFalse(
                "门禁拒绝的嵌入式配置应加载失败");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "拒绝后内存配置保持上一个成功加载的值（状态零污染）");
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be("B70KSVDC");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_ExplicitNullConnection_FillsDefaultsAndLoads()
        {
            // JSON 显式 "Connection":null → ApplyLoadedConfig null 防御填充默认连接
            //（防 NullReferenceException，门禁按填充后的默认 CanId 判定）
            var service = CreateServiceWithResources(
                new Dictionary<string, string>
                {
                    ["Files.NullConn.json"] =
                        """{"Version":"1.0","Connection":null,"Services":null,"ParameterPreset":null,"CmdPresets":null}"""
                },
                CreateProviderMock(isMatch: true).Object);

            (await service.LoadEmbeddedConfigAsync("Files.NullConn.json")).Should().BeTrue(
                "显式 null 字段经防御填充后应正常应用（不抛 NRE）");
            service.CurrentConfig.Connection.Should().NotBeNull("null Connection 应被填充默认实例");
            service.CurrentConfig.Connection.RequestCanId.Should().Be("0x7E4",
                "填充的默认实例应携带 UdsConnectionConfig 默认 CanId");
            service.CurrentConfig.CmdPresets.Should().NotBeNull("null CmdPresets 应被填充空集合");
        }

        [Fact]
        public async Task LoadEmbeddedConfigAsync_BomPrefixedJson_ParsesSuccessfully()
        {
            // Files/*.json 由 Visual Studio 保存，可能带 UTF-8 BOM；
            // StreamReader(UTF8) 剥离 BOM 后应正常解析
            var bomJson = "\uFEFF" +
                """{"Version":"1.0","Connection":{"RequestCanId":"0x7E4","ResponseCanId":"0x7EC","FunctionCanId":"0x7DF"},"Services":[],"ParameterPreset":null,"CmdPresets":[]}""";
            var service = CreateServiceWithResources(
                new Dictionary<string, string> { ["Files.Bom.json"] = bomJson },
                CreateProviderMock(isMatch: true).Object);

            (await service.LoadEmbeddedConfigAsync("Files.Bom.json")).Should().BeTrue(
                "带 BOM 前缀的嵌入式 JSON 应可正常解析");
        }

        // ═══════════════════════════════════════════════════════════
        //  真实嵌入资源契约：csproj 嵌入的出厂配置必须存在且与预设 CanId 一致
        // ═══════════════════════════════════════════════════════════

        [Theory]
        [InlineData("Files.Uds_Config_B70KS_VIU.json", "0x725", "0x7A5", "0x7DF", "B70KSVIU")]
        [InlineData("Files.Uds_Config_B70KS_VDC.json", "0x7E4", "0x7EC", "0x7DF", "B70KSVDC")]
        public async Task EmbeddedFactoryConfigs_ExistAndMatchPresetCanIds(
            string resourceName, string tx, string rx, string fn, string algorithm)
        {
            // 契约：app.config 兜底默认/配置节引用的嵌入式出厂配置必须真实嵌入主程序集，
            // 且 CanId 三元组 + 算法与预设一致——防止 JSON 与预设漂移导致门禁拒绝启动默认
            var readerInvoked = false;
            var service = new UdsConfigService(
                canIdConfigProvider: CreateProviderMock(isMatch: true).Object,
                embeddedResourceReader: _ =>
                {
                    readerInvoked = true;
                    return EmbeddedResourceHelperRead(resourceName);
                });

            (await service.LoadEmbeddedConfigAsync(resourceName)).Should().BeTrue(
                $"{resourceName} 必须已嵌入主程序集（csproj EmbeddedResource 登记）");
            readerInvoked.Should().BeTrue();

            service.CurrentConfig.Connection.RequestCanId.Should().Be(tx);
            service.CurrentConfig.Connection.ResponseCanId.Should().Be(rx);
            service.CurrentConfig.Connection.FunctionCanId.Should().Be(fn);
            service.CurrentConfig.Connection.SecurityAlgorithm.Should().Be(algorithm,
                "出厂配置算法应与预设 name 一致（单向联动的数据一致性）");
        }

        /// <summary>经 EmbeddedResourceHelper 读取主程序集（Allinone.dll）的真实嵌入资源</summary>
        private static string? EmbeddedResourceHelperRead(string resourceName)
        {
            var assembly = typeof(UdsConfigService).Assembly;
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
                return null;
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
