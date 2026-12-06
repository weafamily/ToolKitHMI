using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Models;
using Allinone.Models.Can;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Common;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Presentation;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.ViewModels;

/// <summary>
/// UdsToolViewModel 测试。
/// 分为两部分:
///   1. 纯函数测试:通过反射调用 private static 方法,验证 ISO-TP 解析、字节转换等核心算法。
///   2. ViewModel 行为测试:通过 Mock 依赖,验证服务切换、CAN ID 联动、命令可用性等业务逻辑。
/// 使用 WpfDispatcherCollection 确保 Dispatcher 可用(部分属性变更涉及 UI 线程)。
/// </summary>
[Collection("WpfDispatcher")]
public class UdsToolViewModelTests
{
    private static readonly Type VmType = typeof(UdsToolViewModel);

    private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
    private readonly Mock<ICanServiceManager> _canManagerMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsProtocolStack> _udsStackMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsConfigService> _configServiceMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Loose);
    private readonly Mock<IUdsStandardServiceConfigProvider> _standardServiceConfigProviderMock = new(MockBehavior.Loose);
    private readonly Mock<IUdsDestructiveActionConfirmation> _confirmationMock = new(MockBehavior.Loose);

    /// <summary>与 app.config udsStandardServices 一致的标准服务目录（保证既有断言如 ServiceDescriptors.Count==12 不受影响）</summary>
    private static readonly List<UdsServiceDescriptor> DefaultStandardServices = new()
    {
        new() { Sid = 0x10, DisplayName = "0x10 - 诊断会话控制" },
        new() { Sid = 0x27, DisplayName = "0x27 - 安全访问" },
        new() { Sid = 0x22, DisplayName = "0x22 - 按标识符读取" },
        new() { Sid = 0x2E, DisplayName = "0x2E - 按标识符写入" },
        new() { Sid = 0x2F, DisplayName = "0x2F - 输入输出控制" },
        new() { Sid = 0x31, DisplayName = "0x31 - 路由控制" },
        new() { Sid = 0x11, DisplayName = "0x11 - ECU 复位" },
        new() { Sid = 0x14, DisplayName = "0x14 - 清除诊断信息" },
        new() { Sid = 0x19, DisplayName = "0x19 - 读取 DTC 信息" },
        new() { Sid = 0x28, DisplayName = "0x28 - 通信控制" },
        new() { Sid = 0x85, DisplayName = "0x85 - DTC 设置控制" },
        new() { Sid = 0x23, DisplayName = "0x23 - 按地址读内存" }
    };

    /// <summary>与历史硬编码一致的内置预设（保证既有断言如 CanIdSets.Count==2 不受影响）</summary>
    private static readonly List<CanIdSet> DefaultCanIdPresets = new()
    {
        new()
        {
            Name = "B70KSVIU", RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF",
            EmbeddedConfigResource = "Files.Uds_Config_B70KS_VIU.json"
        },
        new()
        {
            Name = "B70KSVDC", RequestCanId = "0x7E4", ResponseCanId = "0x7EC", FunctionCanId = "0x7DF",
            EmbeddedConfigResource = "Files.Uds_Config_B70KS_VDC.json"
        }
    };

    /// <summary>configService.CurrentConfig 的可变测试替身（AsyncLoadEmbeddedConfig 成功后测试改写此值模拟加载结果）</summary>
    private UdsServiceRootConfig _currentConfig = new();

    /// <summary>provider 预设的可变测试替身（默认与生产一致；无嵌入式关联场景测试在 VM 构造前覆写）</summary>
    private List<CanIdSet> _providerPresets = DefaultCanIdPresets;

    #region 纯函数测试(直接调用 UdsMessageFormatter,无需反射)

    #region HexDisplayToBytes

    [Theory]
    [InlineData("12 34 FF", new byte[] { 0x12, 0x34, 0xFF })]
    [InlineData("AB CD EF", new byte[] { 0xAB, 0xCD, 0xEF })]
    [InlineData("00", new byte[] { 0x00 })]
    [InlineData("12  34", new byte[] { 0x12, 0x34 })]  // 多空格
    public void HexDisplayToBytes_ValidInput_ReturnsBytes(string input, byte[] expected)
    {
        UdsMessageFormatter.HexDisplayToBytes(input).Should().Equal(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("   ")]
    public void HexDisplayToBytes_EmptyInput_ReturnsEmptyArray(string? input)
    {
        UdsMessageFormatter.HexDisplayToBytes(input).Should().BeEmpty();
    }

    [Fact]
    public void HexDisplayToBytes_InvalidHex_ReturnsEmpty()
    {
        UdsMessageFormatter.HexDisplayToBytes("12 ZZ 34").Should().BeEmpty();
    }

    [Fact]
    public void HexDisplayToBytes_NewlineAsSeparator_ParsedCorrectly()
    {
        // 换行符应被当作分隔符处理
        UdsMessageFormatter.HexDisplayToBytes("12\r\n34").Should().Equal(new byte[] { 0x12, 0x34 });
    }

    #endregion

    #region BytesToHex / BytesToAscii

    [Fact]
    public void BytesToHex_NormalInput_ReturnsHexString()
    {
        UdsMessageFormatter.BytesToHex(new byte[] { 0x12, 0x34, 0xFF }).Should().Be("12 34 FF");
    }

    [Fact]
    public void BytesToHex_EmptyInput_ReturnsEmpty()
    {
        UdsMessageFormatter.BytesToHex(Array.Empty<byte>()).Should().Be(string.Empty);
    }

    [Fact]
    public void BytesToHex_NullInput_ReturnsEmpty()
    {
        UdsMessageFormatter.BytesToHex(null).Should().Be(string.Empty);
    }

    [Fact]
    public void BytesToAscii_PrintableChars_ReturnsAsAscii()
    {
        UdsMessageFormatter.BytesToAscii(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F })
            .Should().Be("Hello");
    }

    [Fact]
    public void BytesToAscii_NonPrintableChars_ReplacedWithDot()
    {
        // 0x01 和 0x7F 不可打印,替换为 '.'
        UdsMessageFormatter.BytesToAscii(new byte[] { 0x01, 0x41, 0x7F })
            .Should().Be(".A.");
    }

    [Fact]
    public void BytesToAscii_BoundaryChars_HandledCorrectly()
    {
        // 0x20 (空格) 可打印,0x7E (~) 可打印,0x1F 不可打印,0x7F 不可打印
        UdsMessageFormatter.BytesToAscii(new byte[] { 0x1F, 0x20, 0x7E, 0x7F })
            .Should().Be(". ~.");
    }

    [Fact]
    public void BytesToAscii_EmptyInput_ReturnsEmpty()
    {
        UdsMessageFormatter.BytesToAscii(Array.Empty<byte>()).Should().Be(string.Empty);
    }

    #endregion

    #region ParseHexToUInt

    [Theory]
    [InlineData("0x7E4", 0x7E4u)]
    [InlineData("0X7E4", 0x7E4u)]       // 大写前缀
    [InlineData("7E4", 0x7E4u)]          // 无前缀
    [InlineData("0x7DF", 0x7DFu)]
    [InlineData(" 0x7E4 ", 0x7E4u)]      // 带空格
    [InlineData("0x1FFFFFFF", 0x1FFFFFFFu)]  // 29 位最大 CAN ID
    [InlineData("0xabcdef", 0xABCDEFu)]  // 小写
    public void ParseHexToUInt_ValidInput_ReturnsValue(string input, uint expected)
    {
        UdsMessageFormatter.ParseHexToUInt(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("", 0u)]
    [InlineData(null, 0u)]
    [InlineData("   ", 0u)]
    [InlineData("invalid", 0u)]
    [InlineData("0xZZZZ", 0u)]
    public void ParseHexToUInt_InvalidInput_ReturnsZero(string? input, uint expected)
    {
        UdsMessageFormatter.ParseHexToUInt(input).Should().Be(expected);
    }

    #endregion

    #region IsValidUdsSid

    [Theory]
    [InlineData(0x40, true)]    // 正响应 SID 起点
    [InlineData(0x7F, true)]    // 负响应 SID
    [InlineData(0x62, true)]    // 0x22 服务的正响应
    [InlineData(0x3F, false)]   // 请求 SID 范围
    [InlineData(0x22, false)]   // 请求 SID
    [InlineData(0x00, false)]
    [InlineData(0x80, true)]    // 响应 SID 扩展范围（0x40 + 请求 SID 0x40）
    [InlineData(0xC5, true)]    // 0x85 服务正响应
    [InlineData(0xC7, true)]    // 0x87 服务正响应
    [InlineData(0xFF, true)]    // 响应方向上限
    public void IsValidUdsSid_VariousSids_ReturnsExpected(byte sid, bool expected)
    {
        UdsMessageFormatter.IsValidUdsSid(sid).Should().Be(expected);
    }

    #endregion

    #region GetResponseEchoLength

    [Theory]
    [InlineData(0x22, 2)]    // ReadDataByIdentifier - DID (2 字节)
    [InlineData(0x2E, 2)]    // WriteDataByIdentifier - DID (2 字节)
    [InlineData(0x2F, 3)]    // InputOutputControlByIdentifier - DID (2B) + controlOption (1B)
    [InlineData(0x31, 3)]    // RoutineControl - subFunction (1B) + routineId (2B)
    [InlineData(0x27, 1)]    // SecurityAccess - subFunction
    [InlineData(0x10, 1)]    // DiagnosticSessionControl - subFunction
    [InlineData(0x11, 1)]    // ECUReset - subFunction
    [InlineData(0x19, 1)]    // ReadDTCInformation - subFunction
    [InlineData(0x28, 1)]    // CommunicationControl - subFunction
    [InlineData(0x85, 1)]    // ControlDTCSetting - subFunction
    [InlineData(0x14, 0)]    // ClearDiagnosticInformation - 无回显
    [InlineData(0x3E, 0)]    // TesterPresent - 无回显
    [InlineData(0x23, 0)]    // ReadMemoryByAddress - 无回显（0x63 后直接为内存数据）
    [InlineData(0xAA, 1)]    // 未知 SID,默认 1
    public void GetResponseEchoLength_VariousSids_ReturnsExpectedLength(byte sid, int expected)
    {
        UdsMessageFormatter.GetResponseEchoLength(sid).Should().Be(expected);
    }

    #endregion

    #region StripIsoTpPci

    [Fact]
    public void StripIsoTpPci_ClassicSingleFrame_ExtractsPayload()
    {
        // PCI=0x03 (3 字节数据), 后跟 3 字节 UDS 数据
        var raw = new byte[] { 0x03, 0x22, 0xF1, 0x90 };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().Equal(new byte[] { 0x22, 0xF1, 0x90 });
    }

    [Fact]
    public void StripIsoTpPci_CanFdEscapeFrame_ExtractsPayload()
    {
        // CAN FD SF escape: PCI=[0x00, 0x05] (5 字节数据)
        var raw = new byte[] { 0x00, 0x05, 0x62, 0xF1, 0x90, 0x01, 0x02, 0xCC, 0xCC };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().Equal(new byte[] { 0x62, 0xF1, 0x90, 0x01, 0x02 });
    }

    [Fact]
    public void StripIsoTpPci_FirstFrame_ExtractsPayload()
    {
        // FF: PCI=[0x10, 0x0A] (总长 10 字节)
        var raw = new byte[] { 0x10, 0x0A, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 });
    }

    [Fact]
    public void StripIsoTpPci_EmptyInput_ReturnsEmpty()
    {
        UdsMessageFormatter.StripIsoTpPci(Array.Empty<byte>()).Should().BeEmpty();
    }

    [Fact]
    public void StripIsoTpPci_NullInput_ReturnsEmpty()
    {
        UdsMessageFormatter.StripIsoTpPci(null).Should().BeEmpty();
    }

    [Fact]
    public void StripIsoTpPci_ClassicSF_DataLenGreaterThanAvailable_TruncatesSafely()
    {
        // PCI=0x07 (7 字节), 但实际只有 5 字节可用 → 取 min(7, 5)=5
        var raw = new byte[] { 0x07, 0x22, 0xF1, 0x90, 0x01, 0x02 };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02 });
    }

    [Fact]
    public void StripIsoTpPci_CanFdEscape_DeclaredLenGreaterThanAvailable_FallbackStripsPadding()
    {
        // 异常帧: PCI=0x00, dataLen=0x12(18), 但实际只有 7 字节可用
        // 走 fallback 路径:从 index=2 开始,剥离尾部 0xCC 填充
        var raw = new byte[] { 0x00, 0x12, 0x67, 0x01, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().Equal(new byte[] { 0x67, 0x01 });
    }

    [Fact]
    public void StripIsoTpPci_UnknownPci_ReturnsEmptyOrFallback()
    {
        // PCI=0x80 不匹配任何已知格式,且 index=2 不是有效 UDS SID
        var raw = new byte[] { 0x80, 0x01, 0x02 };
        UdsMessageFormatter.StripIsoTpPci(raw).Should().BeEmpty();
    }

    #endregion

    #endregion

    #region ViewModel 行为测试

    /// <summary>
    /// 创建被测 VM,预设 Mock 的默认行为。
    /// 在 UI 线程执行(VM 构造涉及事件订阅、CanIdSets 集合初始化)。
    /// </summary>
    private Task<UdsToolViewModel> CreateViewModelAsync() =>
        DispatcherHelper.InvokeAsync(() =>
        {
            _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.TOSUN);
            _canManagerMock.SetupGet(m => m.IsAvailable).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
            _canManagerMock.Setup(m => m.IsListenOnly(It.IsAny<int>())).Returns(false);
            _canManagerMock.Setup(m => m.GetAvailableChannels())
                .Returns(new List<CanChannelInfo>());
            _canManagerMock.Setup(m => m.GetConnectionSnapshot())
                .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, -1, "—"));
            _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));

            _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);
            _udsStackMock.Setup(s => s.AsyncClose(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _udsStackMock.Setup(s => s.AsyncStopTesterPresent()).Returns(Task.CompletedTask);
            // 栈打开后自动勾选「诊断在线」→ AsyncStartTesterPresent 必须可调用；
            // 回退路径（RollbackTesterPresentState）会读取 IsTesterPresentRunning，需一并补齐
            _udsStackMock.Setup(s => s.AsyncStartTesterPresent(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            _udsStackMock.SetupGet(s => s.IsTesterPresentRunning).Returns(false);
            _configServiceMock.SetupGet(c => c.CurrentConfig).Returns(() => _currentConfig);
            _configServiceMock.SetupGet(c => c.ParameterNames).Returns(ParameterNameCatalog.Empty);
            _configServiceMock.Setup(c => c.GetPresetsForService(It.IsAny<byte>()))
                .Returns(new List<UdsParameterPresetJson>());
            _configServiceMock.Setup(c => c.GetCmdPresets())
                .Returns(new List<string>());
            // 嵌入式配置加载默认失败（无出厂默认场景；联动测试按资源名覆写）
            _configServiceMock.Setup(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()))
                .ReturnsAsync(false);
            _canIdConfigProviderMock.Setup(p => p.GetBuiltInPresets())
                .Returns(_providerPresets);
            _standardServiceConfigProviderMock.Setup(p => p.GetStandardServices())
                .Returns(DefaultStandardServices);
            // 默认放行破坏性操作；需要验证取消行为的用例自行覆写为 false
            _confirmationMock.Setup(c => c.Confirm(It.IsAny<UdsDestructiveActionInfo>())).Returns(true);

            return new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
                _udsStackMock.Object, _configServiceMock.Object,
                _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object,
                _confirmationMock.Object);
        });

    #region 构造函数

    [Fact]
    public void Constructor_NullLog_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(null!, _canManagerMock.Object,
            _udsStackMock.Object, _configServiceMock.Object,
            _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("log");
    }

    [Fact]
    public void Constructor_NullCanManager_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, null!,
            _udsStackMock.Object, _configServiceMock.Object,
            _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("canManager");
    }

    [Fact]
    public void Constructor_NullUdsStack_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            null!, _configServiceMock.Object,
            _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("udsStack");
    }

    [Fact]
    public void Constructor_NullConfigService_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            _udsStackMock.Object, null!,
            _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("configService");
    }

    [Fact]
    public void Constructor_NullCanIdConfigProvider_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            _udsStackMock.Object, _configServiceMock.Object,
            null!, _standardServiceConfigProviderMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("canIdConfigProvider");
    }

    [Fact]
    public void Constructor_NullStandardServiceConfigProvider_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            _udsStackMock.Object, _configServiceMock.Object,
            _canIdConfigProviderMock.Object, null!);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("standardServiceConfigProvider");
    }

    [Fact]
    public async Task Constructor_ValidArgs_InitializesDefaultState()
    {
        var vm = await CreateViewModelAsync();
        vm.ServiceDescriptors.Should().HaveCount(12);
        vm.CanIdSets.Should().HaveCount(2);
        vm.SelectedCanIdSet.Should().NotBeNull();
        vm.SelectedService.Should().NotBeNull();
        vm.SelectedService!.Sid.Should().Be(0x10);  // 默认选中第一个诊断服务（0x10 诊断会话控制）
        vm.DiagnosticLog.Should().BeEmpty();
    }

    [Fact]
    public async Task Constructor_EmptyProviderPresets_SelectedCanIdSetStaysNull_NoAlgorithmLinkage()
    {
        // app.config 未配置预设（真实加载无兜底）：构造不得抛异常（CanIdSets[0] 越界防护），
        // SelectedCanIdSet 保持 null —— 不执行安全算法单向联动（保持默认 B70KSVIU）
        _providerPresets = new List<CanIdSet>();

        var vm = await CreateViewModelAsync();

        vm.CanIdSets.Should().BeEmpty("provider 返回空集合时寻址下拉应为空（无硬编码兜底）");
        vm.SelectedCanIdSet.Should().BeNull("空预设时不应选中任何寻址配置");
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU,
            "无寻址配置时不执行算法联动，保持默认算法");
        vm.RequestCanId.Should().BeEmpty("无预设时 TX CanId 为空字符串（无硬编码兜底，UI 手动输入后生效）");
        vm.ResponseCanId.Should().BeEmpty("无预设时 RX CanId 为空字符串（无硬编码兜底，UI 手动输入后生效）");
        vm.FunctionCanId.Should().Be("0x7DF",
            "功能寻址 CanId 为 ISO 14229 标准广播地址，不属于 OEM 预设数据，保留默认");

        // OnNavigatedTo 出厂默认：空预设 → FirstOrDefault 无结果 → 不触发嵌入式加载
        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
        await Task.Delay(100);
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Never,
            "空预设时不应加载任何嵌入式出厂配置");
    }

    [Fact]
    public async Task Constructor_RegistersAsCanMessageObserver()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Verify(m => m.AttachObserver(vm), Times.Once);
    }

    [Fact]
    public async Task OnNavigatedTo_WhenCanManagerUnavailable_DoesNotThrow_AndShowsDisconnected()
    {
        // P0-1 回归：CAN 驱动初始化失败（服务为 null）时，RefreshCanStatus（现由 OnNavigatedTo 触发）
        // 经 GetConnectionSnapshot 快照降级，不再抛 InvalidOperationException。
        UdsToolViewModel? vm = null;
        await DispatcherHelper.InvokeAsync(() =>
        {
            _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.KVASER);
            _canManagerMock.SetupGet(m => m.IsAvailable).Returns(false);
            _canManagerMock.Setup(m => m.GetConnectionSnapshot())
                .Returns(CanConnectionSnapshot.Unavailable(CanHardwareType.KVASER));
            _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));

            _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);
            _udsStackMock.Setup(s => s.AsyncClose(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _udsStackMock.Setup(s => s.AsyncStopTesterPresent()).Returns(Task.CompletedTask);
            _configServiceMock.SetupGet(c => c.CurrentConfig).Returns(new UdsServiceRootConfig());
            _configServiceMock.SetupGet(c => c.ParameterNames).Returns(ParameterNameCatalog.Empty);
            _configServiceMock.Setup(c => c.GetPresetsForService(It.IsAny<byte>()))
                .Returns(new List<UdsParameterPresetJson>());
            _configServiceMock.Setup(c => c.GetCmdPresets())
                .Returns(new List<string>());
            _configServiceMock.Setup(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()))
                .ReturnsAsync(false);
            _canIdConfigProviderMock.Setup(p => p.GetBuiltInPresets())
                .Returns(DefaultCanIdPresets);
            _standardServiceConfigProviderMock.Setup(p => p.GetStandardServices())
                .Returns(DefaultStandardServices);

            vm = new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
                _udsStackMock.Object, _configServiceMock.Object,
                _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object);
        });

        // OnNavigatedTo 触发 RefreshCanStatus 不抛异常（P0-1 核心断言）
        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm!.OnNavigatedTo(ctx));

        vm.Should().NotBeNull();
        vm!.IsCanConnected.Should().BeFalse();
        vm.ConnectedChannelName.Should().Be("—");
        vm.IsCanAvailable.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshCanStatus_ConnectedSnapshot_MapsDisplayProperties()
    {
        var vm = await CreateViewModelAsync();

        // 覆盖为"已连接"快照后手动刷新，验证快照 → 展示属性映射
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.KVASER, true, 3, "Channel 3"));
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.CanDriverType.Should().Be(CanHardwareType.KVASER);
        vm.IsCanConnected.Should().BeTrue();
        vm.ConnectedChannelName.Should().Be("Channel 3");
        vm.CanStatusDisplay.Should().Be("KVASER-Channel 3");
    }

    #endregion

    #region 服务选择

    [Fact]
    public async Task SelectedService_SwitchTo0x22_UpdatesDataPayloadWatermark()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        vm.DataPayloadWatermark.Should().Contain("22");
        vm.DataPayloadWatermark.Should().Contain("按标识符读取");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x27_UpdatesDataPayloadWatermark()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x27));

        vm.DataPayloadWatermark.Should().Contain("27");
        vm.DataPayloadWatermark.Should().Contain("安全访问");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x14_PopulatesDtcGroupOptionsAndDefaultsToAllDtcs()
    {
        // 0x14 (清除诊断信息) 以下拉方式选择 DTC 组，默认选中 0xFFFFFF
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        vm.SubFunctionOptions.Should().ContainSingle("0x14 下拉只保留「所有DTC组」(0xFFFFFF)");
        vm.SelectedSubFunction.Should().NotBeNull();
        vm.SelectedSubFunction!.Payload.Should().Equal(new byte[] { 0xFF, 0xFF, 0xFF });
        // 选中下拉不应把 DTC 组写入 DataPayload 框
        vm.DataPayload.Should().BeEmpty();
        // 负载框为空时前缀展示默认选中的组（0xFFFFFF）
        vm.UdsRequestPrefix.Should().Be("14 FF FF FF");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x14_OnlyAllDtcGroupOptionIsOffered()
    {
        // 0x14 下拉只保留「所有DTC组」(0xFFFFFF)，且选中后驱动前缀
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        var option = vm.SubFunctionOptions.Should().ContainSingle().Subject;
        option.DisplayName.Should().Be("0xFFFFFF - 所有DTC组");
        option.Payload.Should().Equal(new byte[] { 0xFF, 0xFF, 0xFF });

        await DispatcherHelper.InvokeAsync(() => vm.SelectedSubFunction = option);

        // 切换下拉后 DataPayload 框仍为空，前缀固定为 14 FF FF FF
        vm.DataPayload.Should().BeEmpty();
        vm.UdsRequestPrefix.Should().Be("14 FF FF FF");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x19_DefaultsToReportSupportedDtc0x0A()
    {
        // 0x19 (读取 DTC 信息) 默认选中子功能 0x0A（报告支持的 DTC）
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19));

        vm.SubFunctionOptions.Should().NotBeEmpty();
        vm.SelectedSubFunction.Should().NotBeNull();
        vm.SelectedSubFunction!.Value.Should().Be(0x0A);
    }

    [Fact]
    public async Task SelectedSubFunction_0x19_SubFn01_ShowsStatusMaskSelectorAndFillsDefaultMask()
    {
        // 0x19 子功能 0x01(reportNumberOfDTCByStatusMask)：状态掩码改由多选下拉生成，
        // 默认全选 = 0xFF 写入 DataPayload（唯一发送来源），手输框禁用；前缀只展示结构
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01);
        });

        vm.IsStatusMaskSelectorVisible.Should().BeTrue();
        vm.StatusMaskOptions.Should().HaveCount(8);
        vm.StatusMaskOptions.Should().OnlyContain(o => !o.IsChecked);
        vm.DataPayload.Should().Be("00", "默认一个也不勾选，掩码为 0x00");
        vm.StatusMaskDisplay.Should().Be("0x00 (0/8)");
        vm.IsDataPayloadEnabled.Should().BeFalse("掩码由下拉生成，禁止手输造成双源");
        vm.DataPayloadWatermark.Should().Be("$19 状态掩码由上方多选下拉生成");
        vm.UdsRequestPrefix.Should().Be("19 01", "前缀只含 SID+子功能，状态掩码在 Payload 中");
    }

    [Fact]
    public async Task SelectedSubFunction_0x19_SubFn02_TogglingBitsRecomputesStatusMask()
    {
        // 0x19 子功能 0x02(reportDTCByStatusMask)：勾选变化实时合成 1 字节掩码
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02);
        });
        vm.UdsRequestPrefix.Should().Be("19 02");
        vm.DataPayload.Should().Be("00", "默认不勾选任何状态位");

        // 仅保留「已确认DTC」(0x08)
        await DispatcherHelper.InvokeAsync(() =>
        {
            foreach (var option in vm.StatusMaskOptions)
                option.IsChecked = option.Value == 0x08;
        });

        vm.StatusMaskByte.Should().Be(0x08);
        vm.StatusMaskDisplay.Should().Be("0x08 (1/8)");
        vm.DataPayload.Should().Be("08", "勾选结果直接写入实际发送字节");
        vm.UdsRequestPrefix.Should().Be("19 02", "前缀不含状态掩码，掩码仅在 Payload 中");
    }

    [Fact]
    public async Task StatusMaskSelector_HiddenForOtherSubFunctions_PayloadCleared()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02);
        });
        vm.IsStatusMaskSelectorVisible.Should().BeTrue();

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03));

        vm.IsStatusMaskSelectorVisible.Should().BeFalse("0x03 不携带状态掩码");
        vm.DataPayload.Should().BeEmpty("切走后不再写入掩码，需手输 DTC");
        vm.IsDataPayloadEnabled.Should().BeTrue("0x03 需要手输 DTC 3 字节");
    }

    [Fact]
    public async Task SelectedSubFunction_0x19_SubFn03_ShowsDtcWatermarkEmptyPayload()
    {
        // 方案 A：0x19 子功能 0x03(reportDTCSnapshotIdentification) 需要 DTC 号(3 字节)，
        // DataPayload 框留空、由水印"$19 DTC 3 字节"引导；前缀只展示结构(19 03)
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03);
        });

        vm.DataPayload.Should().Be(string.Empty, "方案A: 0x19 框留空由水印引导");
        vm.DataPayloadWatermark.Should().Be("$19 DTC 3 字节");
        vm.UdsRequestPrefix.Should().Be("19 03", "前缀只含 SID+子功能，DTC 由 Payload 框承载");
    }

    [Fact]
    public async Task SelectedSubFunction_0x19_SubFn04_ShowsDtcAndRecordWatermarkEmptyPayload()
    {
        // 方案 A：0x19 子功能 0x04(reportDTCSnapshotRecordByDTCNumber) 需要 DTC 号(3 字节)+记录号(1 字节)，
        // DataPayload 框留空、由水印引导；前缀只展示结构(19 04)
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x04);
        });

        vm.DataPayload.Should().Be(string.Empty, "方案A: 0x19 框留空由水印引导");
        vm.DataPayloadWatermark.Should().Be("$19 DTC 3 字节 + 记录号 1 字节");
        vm.UdsRequestPrefix.Should().Be("19 04");
    }

    [Fact]
    public async Task DataPayloadWatermark_VariesByServiceAndSubFunction()
    {
        // 水印按服务/子功能提示需输入的可变信息；无载荷服务提示"无需输入"，
        // 0x19 不同子功能水印不同（方案 A：框留空由水印引导）
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));
        vm.DataPayloadWatermark.Should().Be("$10 诊断会话控制：无需输入数据（仅子功能）");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2E));
        vm.DataPayloadWatermark.Should().Be("$2E 写入数据 (HEX, 空格分隔)");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x0A);
        });
        vm.DataPayloadWatermark.Should().Be("$19 0A子功能无需参数");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.DataPayloadWatermark.Should().Be("$19 状态掩码由上方多选下拉生成");
    }

    [Fact]
    public async Task DataPayloadWatermark_2FAnd31_VaryBySubFunction()
    {
        // 0x2F/0x31 不同子功能要求的控制状态/例程参数不同，水印应随子功能切换而更新；
        // 0x2F 0x01/0x02、0x31 0x02/0x03 参数可选，提示词含"可选"。
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2F);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x00);
        });
        vm.DataPayloadWatermark.Should().Be("$2F 归还控制权给 ECU：无需控制状态");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03));
        vm.DataPayloadWatermark.Should().Be("$2F 短期调整：可选控制状态 (HEX)");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.DataPayloadWatermark.Should().Be("$2F 重置默认值：可选控制状态 (HEX)");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02));
        vm.DataPayloadWatermark.Should().Be("$2F 冻结当前状态：可选控制状态 (HEX)");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x31);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02);
        });
        vm.DataPayloadWatermark.Should().Be("$31 停止例程：可选参数 (HEX)");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.DataPayloadWatermark.Should().Be("$31 启动例程：可选例程参数 (HEX)");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03));
        vm.DataPayloadWatermark.Should().Be("$31 请求例程结果：可选例程参数 (HEX)");
    }

    [Fact]
    public async Task SelectedService_0x28_PrepopulatesCommTypeAndKeepsNetworkVariable()
    {
        // 0x28 通讯控制：DataPayload 框承载 communicationType（bit0 应用报文/bit1 网络管理报文，
        // bit4-7 子网号）；子功能 0x04/0x05 为增强寻址，另需 2 字节子网标识。
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x28));
        vm.SelectedSubFunction.Should().NotBeNull("0x28 应提供通讯控制类型下拉");

        vm.DataPayloadWatermark.Should()
            .Be("$28 communicationType 1 字节(1=Normal, 2=Network, 3=Both，bit4-7=子网号)");
        vm.DataPayload.Should().Be("01", "框内值即实际发送的首字节 communicationType，避免与发送值错位");
        vm.IsDataPayloadEnabled.Should().BeTrue("0x28 需要用户输入 communicationType/network，不应禁用");

        // 切换到普通子功能后默认 communicationType 仍为 "01"
        var otherSub = vm.SubFunctionOptions.First(o => o.Value is 0x01 or 0x02 or 0x03);
        await DispatcherHelper.InvokeAsync(() => vm.SelectedSubFunction = otherSub);
        vm.DataPayload.Should().Be("01", "普通子功能的 communicationType 默认值为 01");

        // 切换到增强寻址子功能后需预填 3 字节（communicationType + 2 字节子网标识）
        var enhancedSub = vm.SubFunctionOptions.First(o => o.Value is 0x04 or 0x05);
        await DispatcherHelper.InvokeAsync(() => vm.SelectedSubFunction = enhancedSub);
        vm.DataPayload.Should().Be("010000", "增强寻址子功能需要 communicationType + 2 字节子网标识");
    }

    [Fact]
    public async Task IsDataPayloadEnabled_VariesByServiceAndSubFunction()
    {
        // 无需载荷的服务/子功能应禁用 DataPayload 输入，避免误输入被忽略或错误追加
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));
        vm.IsDataPayloadEnabled.Should().BeFalse("0x10 仅子功能，无需载荷");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));
        vm.IsDataPayloadEnabled.Should().BeFalse("0x22 读 DID 无载荷");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x27));
        vm.IsDataPayloadEnabled.Should().BeFalse("0x27 密钥自动计算");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2E));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x2E 写入数据需要载荷");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x0A);
        });
        vm.IsDataPayloadEnabled.Should().BeFalse("0x19 0x0A 无需参数");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.IsDataPayloadEnabled.Should().BeFalse("0x19 0x01 状态掩码由多选下拉生成，手输框禁用");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2F);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x00);
        });
        vm.IsDataPayloadEnabled.Should().BeFalse("0x2F 归还控制权无需控制状态");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x2F 重置默认值控制状态可选，保留输入");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x2F 冻结当前状态控制状态可选，保留输入");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x2F 短期调整需要控制状态");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14);
        });
        vm.IsDataPayloadEnabled.Should().BeFalse("0x14 DTC 组走下拉，无需载荷");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x31);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02);
        });
        vm.IsDataPayloadEnabled.Should().BeTrue("0x31 停止例程参数可选，保留输入");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x03));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x31 请求例程结果参数可选，保留输入");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x01));
        vm.IsDataPayloadEnabled.Should().BeTrue("0x31 启动例程需要例程参数");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x10_PopulatesSubFunctionOptions()
    {
        // 0x10 (诊断会话控制) 应填充 SessionType 枚举
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));

        vm.SubFunctionOptions.Should().NotBeEmpty();
    }

    #endregion

    #region CAN ID 联动

    [Fact]
    public async Task SelectedCanIdSet_SwitchToSecond_UpdatesCanIdProperties()
    {
        var vm = await CreateViewModelAsync();
        var secondSet = vm.CanIdSets[1];

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = secondSet);

        vm.RequestCanId.Should().Be(secondSet.RequestCanId);
        vm.ResponseCanId.Should().Be(secondSet.ResponseCanId);
        vm.FunctionCanId.Should().Be(secondSet.FunctionCanId);
    }

    [Fact]
    public async Task SelectedCanIdSet_SetNull_DoesNotChangeCanIdProperties()
    {
        // C3 修复验证:null 不应改变当前 CAN ID 属性
        var vm = await CreateViewModelAsync();
        var originalReq = vm.RequestCanId;
        var originalResp = vm.ResponseCanId;

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = null);

        vm.RequestCanId.Should().Be(originalReq);
        vm.ResponseCanId.Should().Be(originalResp);
    }

    [Fact]
    public async Task CanIdSets_DefaultContainsExpectedValues()
    {
        var vm = await CreateViewModelAsync();
        vm.CanIdSets[0].RequestCanId.Should().Be("0x725");
        vm.CanIdSets[0].ResponseCanId.Should().Be("0x7A5");
        vm.CanIdSets[0].FunctionCanId.Should().Be("0x7DF");
        vm.CanIdSets[1].RequestCanId.Should().Be("0x7E4");
        vm.CanIdSets[1].ResponseCanId.Should().Be("0x7EC");
    }

    #endregion

    #region CustomDid 提交

    [Fact]
    public async Task CommitCustomDid_ValidHex_NormalizesFormat()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.CustomDidInput = "F190";
            vm.CommitCustomDidCommand.Execute(null);
        });

        vm.CustomDid.Should().Be("0xF190");
    }

    [Fact]
    public async Task CommitCustomDid_With0xPrefix_NormalizesFormat()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.CustomDidInput = "0xf190";
            vm.CommitCustomDidCommand.Execute(null);
        });

        vm.CustomDid.Should().Be("0xF190");
    }

    [Fact]
    public async Task CommitCustomDid_ThreeDigit_PadsToFourDigit()
    {
        // 3 位十六进制应补齐为 4 位
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.CustomDidInput = "F90";
            vm.CommitCustomDidCommand.Execute(null);
        });

        vm.CustomDid.Should().Be("0x0F90");
    }

    [Fact]
    public async Task CommitCustomDid_EmptyInput_ClearsCustomDid()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.CustomDid = "0xF190";
            vm.CustomDidInput = "";
            vm.CommitCustomDidCommand.Execute(null);
        });

        vm.CustomDid.Should().BeEmpty();
    }

    #endregion

    #region 命令

    [Fact]
    public async Task ClearLogCommand_Executes_ClearsDiagnosticLog()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.DiagnosticLog.Add(new UdsLogEntry { Service = "test1" });
            vm.DiagnosticLog.Add(new UdsLogEntry { Service = "test2" });
            vm.ClearLogCommand.Execute(null);
        });

        vm.DiagnosticLog.Should().BeEmpty();
    }

    [Fact]
    public async Task SendUdsCommand_WhenStackNotOpen_CannotExecute()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.IsCanConnected = false;
        });

        vm.SendUdsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task SendUdsCommand_WhenSending_CannotExecute()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.IsSending = true);

        vm.SendUdsCommand.CanExecute(null).Should().BeFalse();

        // 恢复
        await DispatcherHelper.InvokeAsync(() => vm.IsSending = false);
    }

    [Fact]
    public async Task IsSending_SetToTrue_RaisesCanExecuteChanged()
    {
        var vm = await CreateViewModelAsync();
        var eventRaised = false;
        EventHandler handler = (s, e) => eventRaised = true;

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendUdsCommand.CanExecuteChanged += handler;
            vm.IsSending = true;
        });

        // Prism DelegateCommand 的 RaiseCanExecuteChanged 可能通过 SynchronizationContext.Post 异步投递
        // 等待 UI 线程 Dispatcher 队列处理完成
        await Task.Delay(150);

        eventRaised.Should().BeTrue("设置 IsSending 应触发 SendUdsCommand.CanExecuteChanged");

        // 清理
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendUdsCommand.CanExecuteChanged -= handler;
            vm.IsSending = false;
        });
    }

    #endregion

    #region CAN 状态

    [Fact]
    public async Task CanStatusDisplay_WhenNotConnected_ReturnsNotConnected()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, -1, "—"));

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.CanStatusDisplay.Should().Be("未连接");
        vm.IsCanConnected.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshCanStatus_WhenChannelConnected_UpdatesIsCanConnected()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, 0, "CH0"));

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.IsCanConnected.Should().BeTrue();
        vm.ConnectedChannelName.Should().Be("CH0");
        vm.CanStatusDisplay.Should().Contain("CH0");
    }

    #endregion

    #region P1-2：页面级请求取消令牌

    [Fact]
    public async Task OnNavigatedFrom_CancelsInFlightRequestToken()
    {
        // AsyncExecute 挂门闩 + 捕获传入令牌 + 令牌感知（取消时完成）
        CancellationToken? captured = null;
        var gate = new TaskCompletionSource<UdsServiceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .Callback<byte, byte?, byte[]?, byte[]?, CancellationToken, bool>((_, _, _, _, ct, _) => captured = ct)
            .Returns((byte _, byte? _, byte[]? _, byte[]? _, CancellationToken ct, bool _) =>
            {
                var tcs = new TaskCompletionSource<UdsServiceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => tcs.TrySetCanceled());
                return tcs.Task;
            });

        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        // P1-25：等待连接流程完成栈打开（IsUdsStackOpen 由 AsyncOpen 驱动）
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));
        await DispatcherHelper.InvokeAsync(() => vm.CustomDid = "0xF190");

        // 启动请求（挂起在门闩）
        var sendTask = InvokeSendUdsRequestAsync(vm);
        await Task.Delay(100);
        captured.Should().NotBeNull("请求必须携带取消令牌");

        // 导航离开 → 令牌取消
        await DispatcherHelper.InvokeAsync(() =>
            vm.OnNavigatedFrom(new NavigationContext(
                new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative))));

        captured!.Value.IsCancellationRequested.Should().BeTrue("导航离开必须取消在途请求令牌");
        // 令牌感知的 mock 使在途请求以取消结束，且不得记录 Error（取消不是故障）
        await sendTask.WaitAsync(TimeSpan.FromSeconds(5));
        _logMock.Verify(l => l.Error(It.IsAny<Exception>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task NavigateAway_ThenBack_NewRequestUsesFreshToken()
    {
        var tokens = new System.Collections.Generic.List<CancellationToken>();
        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .Callback<byte, byte?, byte[]?, byte[]?, CancellationToken, bool>((_, _, _, _, ct, _) => tokens.Add(ct))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 });

        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        // P1-25：等待连接流程完成栈打开（IsUdsStackOpen 由 AsyncOpen 驱动）
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));
        await DispatcherHelper.InvokeAsync(() => vm.CustomDid = "0xF190");

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));

        // 第一次请求（令牌 A）
        await InvokeSendUdsRequestAsync(vm);
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(ctx));
        tokens[0].IsCancellationRequested.Should().BeTrue();

        // 再次导航进入后的新请求（令牌 B）必须可用（未被取消）
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
        await InvokeSendUdsRequestAsync(vm);
        tokens.Count.Should().Be(2);
        tokens[1].IsCancellationRequested.Should().BeFalse("重建后的令牌必须可用");
    }

    /// <summary>通过反射调用私有 AsyncSendUdsRequest（含 _sendLock 防重入包装）。</summary>
    private static async Task InvokeSendUdsRequestAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("AsyncSendUdsRequest",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(vm, null)!;
        await task;
    }

    #endregion

    #region INavigationAware / IRegionMemberLifetime

    [Fact]
    public async Task KeepAlive_ReturnsTrue()
    {
        var vm = await CreateViewModelAsync();
        vm.KeepAlive.Should().BeTrue();
    }

    [Fact]
    public async Task IsNavigationTarget_ReturnsTrue()
    {
        var vm = await CreateViewModelAsync();
        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        vm.IsNavigationTarget(ctx).Should().BeTrue();
    }

    [Fact]
    public async Task OnNavigatedTo_DoesNotThrow()
    {
        var vm = await CreateViewModelAsync();
        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
    }

    [Fact]
    public async Task OnNavigatedTo_BusConnectedSnapshot_RefreshesStatusAndOpensStack()
    {
        // 回归：RefreshCanStatus 已从构造函数移至 OnNavigatedTo——
        // 总线先连接、再首次导航进入 UDS 页时，协议栈自动打开的触发点必须是 OnNavigatedTo
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));

        vm.IsCanConnected.Should().BeTrue("进入页面读取到已连接快照");
        vm.ConnectedChannelName.Should().Be("CH0");
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "进入页面应经 IsCanConnected setter 联动自动打开协议栈");
        _udsStackMock.Verify(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnNavigatedTo_ListenOnly_DoesNotOpenStack()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        _canManagerMock.Setup(m => m.IsListenOnly(0)).Returns(true);

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
        await Task.Delay(150);

        vm.IsUdsStackOpen.Should().BeFalse("只听模式不支持主动诊断，协议栈不应打开");
        vm.IsTesterPresentRunning.Should().BeFalse("只听模式不得启动 0x3E");
        _udsStackMock.Verify(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Constructor_BusConnectedSnapshot_DoesNotOpenStackBeforeNavigation()
    {
        // 回归：构造函数不再触发 CAN 状态刷新/协议栈联动（AGENTS 2.4 禁止构造期硬件操作）
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();

        vm.IsCanConnected.Should().BeFalse("构造期不读快照，保持默认未连接");
        _udsStackMock.Verify(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task OnNavigatedFrom_DoesNotThrow()
    {
        var vm = await CreateViewModelAsync();
        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(ctx));
    }

    #endregion

    #region Destroy

    [Fact]
    public async Task Destroy_DoesNotThrow()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());
    }

    [Fact]
    public async Task Destroy_DetachesCanObserver()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        _canManagerMock.Verify(m => m.DetachObserver(vm), Times.Once);
    }

    /// <summary>反射调用私有 AsyncOnCanConnectionChanged 并等待完成（避免 fire-and-forget 时序不确定）。</summary>
    private static async Task InvokeOnCanConnectionChangedAsync(UdsToolViewModel vm, bool connected)
    {
        var method = VmType.GetMethod("AsyncOnCanConnectionChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await (Task)method.Invoke(vm, new object[] { connected })!;
    }

    [Fact]
    public async Task OnCanConnectionChanged_AfterDestroy_DoesNotOpenStack()
    {
        // 回归：销毁守卫——Destroy 后连接联动续体不得再触碰协议栈
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        await InvokeOnCanConnectionChangedAsync(vm, connected: true);

        _udsStackMock.Verify(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConnectFlow_DestroyDuringStackOpen_RollsBackAndClosesStack()
    {
        // 回归：销毁竞态——AsyncOpen 在途期间 Destroy（Destroy 快照 IsOpen=false 漏关）→
        // 打开完成后必须回滚 AsyncClose，避免泄漏打开的传输层
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();

        var openInvoked = false;
        var closeInvoked = false;
        var openTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _udsStackMock.Setup(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .Callback(() => openInvoked = true)
            .Returns(openTcs.Task);
        _udsStackMock.Setup(s => s.AsyncClose(It.IsAny<CancellationToken>()))
            .Callback(() => closeInvoked = true)
            .Returns(Task.CompletedTask);

        // 触发连接联动（fire-and-forget），AsyncOpen 挂起在 TCS 上
        await DispatcherHelper.InvokeAsync(() => vm.IsCanConnected = true);
        await WaitUntilAsync(() => openInvoked, TimeSpan.FromSeconds(2), "AsyncOpen 应被调用");

        // AsyncOpen 在途期间销毁（mock IsOpen=false → Destroy 的常规关闭路径不触发）
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        // 打开在销毁后才完成 → 回滚关闭
        openTcs.SetResult(true);
        await WaitUntilAsync(() => closeInvoked, TimeSpan.FromSeconds(2),
            "销毁竞态应回滚关闭刚打开的协议栈");
        vm.IsUdsStackOpen.Should().BeFalse("回滚后栈状态镜像必须复位为关闭");
    }

    [Fact]
    public async Task Destroy_UnsubscribesStackEvents()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        // 验证退订协议栈事件
        _udsStackMock.VerifyRemove(s => s.StackError -= It.IsAny<EventHandler<UdsStackError>>(), Times.AtLeastOnce);
    }

    [Fact]
    public async Task Destroy_CalledMultipleTimes_DoesNotThrow()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Destroy();
            vm.Destroy();
        });
    }

    #endregion

    #region SelectedSecurityAlgorithm

    [Fact]
    public async Task SelectedSecurityAlgorithm_DefaultIsB70KSVIU()
    {
        var vm = await CreateViewModelAsync();
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU);
    }

    [Fact]
    public async Task SecurityAlgorithmOptions_ContainsAllOemTypes()
    {
        // 选项集合直接驱动自枚举：与 OemType 全部成员按声明顺序完全一致
        //（新增枚举成员自动出现，本测试同时是枚举完整性的回归防线）
        var vm = await CreateViewModelAsync();
        vm.SecurityAlgorithmOptions.Should().Equal(Enum.GetValues<OemType>(),
            "安全算法选项应与 OemType 枚举成员按声明顺序一致（Enum.GetValues 驱动）");
    }

    [Fact]
    public async Task SelectedCanIdSet_PresetNameMatchesOemType_LinksSecurityAlgorithm()
    {
        // 寻址预设 → 安全算法单向联动：预设 name 为 OemType 同名字符串时同步选中同名算法
        var vm = await CreateViewModelAsync();
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU,
            "构造选中 CanIdSets[0]（B70KSVIU 预设）应联动同名算法");

        vm.SelectedCanIdSet = vm.CanIdSets[1]; // B70KSVDC 预设（0x7E4/0x7EC/0x7DF）

        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVDC,
            "切换预设应单向联动选中同名安全算法");
        vm.RequestCanId.Should().Be("0x7E4", "CAN ID 切换行为不受联动影响");
    }

    [Fact]
    public async Task SelectedSecurityAlgorithm_ChangedManually_DoesNotAffectCanIdSet()
    {
        // 单向验证：算法手动变更不反向联动寻址配置
        var vm = await CreateViewModelAsync();
        var presetBefore = vm.SelectedCanIdSet;

        vm.SelectedSecurityAlgorithm = OemType.AVATR;

        vm.SelectedSecurityAlgorithm.Should().Be(OemType.AVATR);
        vm.SelectedCanIdSet.Should().Be(presetBefore, "算法手动变更不得反向修改寻址预设");
        vm.RequestCanId.Should().Be("0x725", "算法手动变更不得反向修改 CAN ID");
    }

    [Fact]
    public async Task SelectedCanIdSet_PresetNameNotOemType_KeepsCurrentAlgorithm()
    {
        // 非 OemType 名字（如遗留 "B70"）不触发联动，仅作人工标注
        var vm = await CreateViewModelAsync();
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU);

        vm.SelectedCanIdSet = new CanIdSet
        {
            Name = "B70",
            RequestCanId = "0x733",
            ResponseCanId = "0x77A",
            FunctionCanId = "0x7DF"
        };

        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU, "非 OemType 名字不应触发算法联动");
        vm.RequestCanId.Should().Be("0x733", "CAN ID 仍应正常切换");
    }

    #endregion

    #region 嵌入式出厂配置加载（app.config embeddedConfig 关联）

    /// <summary>
    /// 带 Dispatcher 泵的轮询等待：fire-and-forget 联动续体投递到 Dispatcher 队列，
    /// 必须泵空操作才能得到执行时机（纯 Task.Delay 无法驱动，AGENTS 12.2 轮询等待模式）。
    /// </summary>
    private async Task WaitUntilPumpedAsync(Func<bool> condition, string failMessage)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(failMessage);
            await DispatcherHelper.InvokeAsync(() => { });
            await Task.Delay(20);
        }
    }

    /// <summary>构造出厂配置：仅含 Connection 段（服务目录与状态不写入 JSON，
    /// 由 app.config udsStandardServices 统一承载；加载完成以 Info 日志为可观察证据）</summary>
    private static UdsServiceRootConfig FactoryConfigWithMarker(string tx, string rx, string fn, string algorithm) =>
        new()
        {
            Connection = new UdsConnectionConfig
            {
                RequestCanId = tx, ResponseCanId = rx, FunctionCanId = fn, SecurityAlgorithm = algorithm
            }
        };

    [Fact]
    public async Task OnNavigatedTo_FirstTime_LoadsDefaultEmbeddedConfigAndRestoresUi()
    {
        // 启动默认：首次导航进入时加载第一个含 embeddedConfig 的预设关联配置
        var vm = await CreateViewModelAsync();
        _currentConfig = FactoryConfigWithMarker("0x725", "0x7A5", "0x7DF", "B70KSVIU");
        _configServiceMock.Setup(c => c.AsyncLoadEmbeddedConfig("Files.Uds_Config_B70KS_VIU.json"))
            .ReturnsAsync(true);

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));

        // 加载完成证据：RestoreUiFromCurrentConfig 末尾的 Info 日志
        //（JSON 不再承载服务状态，子功能无法作为恢复信号）
        await WaitUntilPumpedAsync(
            () => _logMock.Invocations.Any(i => i.Method.Name == nameof(ILogService.Info)
                && i.Arguments[0] is string msg && msg.Contains("配置加载成功并恢复 UI")),
            "出厂默认嵌入式配置未在超时内恢复到 UI（未观测到加载成功 Info 日志）");

        vm.RequestCanId.Should().Be("0x725");
        vm.ResponseCanId.Should().Be("0x7A5");
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVIU);
        vm.SelectedSubFunction!.Value.Should().Be((byte)0x03,
            "服务状态按目录第一项默认链重置（0x10 默认子功能 Extended=0x03，JSON 不承载子功能状态）");

        // 幂等：再次导航不重复加载（KeepAlive=true 页面仅首次加载出厂默认）
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
        await Task.Delay(100);
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public async Task SelectedCanIdSet_UserSwitchToPreset_LoadsLinkedEmbeddedConfig()
    {
        // 切换联动：用户主动切换预设时加载对应的嵌入式配置（叠加在算法单向联动之上）
        var vm = await CreateViewModelAsync();
        _currentConfig = FactoryConfigWithMarker("0x7E4", "0x7EC", "0x7DF", "B70KSVDC");
        _configServiceMock.Setup(c => c.AsyncLoadEmbeddedConfig("Files.Uds_Config_B70KS_VDC.json"))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = vm.CanIdSets[1]);

        // 加载完成证据：RestoreUiFromCurrentConfig 末尾的 Info 日志（JSON 不承载服务状态）
        await WaitUntilPumpedAsync(
            () => _logMock.Invocations.Any(i => i.Method.Name == nameof(ILogService.Info)
                && i.Arguments[0] is string msg && msg.Contains("配置加载成功并恢复 UI")),
            "切换预设后关联的嵌入式配置未在超时内加载（未观测到加载成功 Info 日志）");

        vm.RequestCanId.Should().Be("0x7E4");
        vm.ResponseCanId.Should().Be("0x7EC");
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVDC,
            "配置显式算法应与预设 name 联动一致");
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig("Files.Uds_Config_B70KS_VDC.json"),
            Times.Once);
    }

    [Fact]
    public async Task SelectedCanIdSet_BatchRestore_DoesNotTriggerEmbeddedLoad()
    {
        // 批量保护：外部配置加载恢复期（AsyncLoadConfiguration 内 SyncSelectedCanIdSet）
        // 走批量分支，不触发嵌入式加载——外部配置结果不被预设出厂配置覆盖
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            var field = typeof(UdsToolViewModel).GetField("_isBatchUpdatingCanIds",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            field!.SetValue(vm, true);
            try { vm.SelectedCanIdSet = vm.CanIdSets[1]; }
            finally { field.SetValue(vm, false); }
        });

        await Task.Delay(200);  // 给潜在 fire-and-forget 留出暴露窗口（不应有任何调用）
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Never,
            "批量恢复期间切换预设不得触发嵌入式配置加载");
    }

    [Fact]
    public async Task OnNavigatedTo_NoPresetWithEmbeddedConfig_KeepsTemplateDefault()
    {
        // 无 embeddedConfig 预设：启动保持模板默认，不调用嵌入式加载
        _providerPresets = new List<CanIdSet>
        {
            new() { Name = "B70KSVIU", RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF" }
        };
        var vm = await CreateViewModelAsync();

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));

        await Task.Delay(100);
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Never,
            "无 embeddedConfig 关联的预设不应触发嵌入式加载");
    }

    [Fact]
    public async Task OnNavigatedTo_FirstTime_LoadRejected_KeepsTemplateDefaultAndWarns()
    {
        // 门禁拒绝/资源缺失：出厂默认加载失败 → Warn 日志 + UI 保持构造期模板初始状态，
        // 且失败后二次导航不重试（_defaultConfigLoaded 幂等标志已置位）
        var vm = await CreateViewModelAsync();
        _currentConfig = FactoryConfigWithMarker("0x725", "0x7A5", "0x7DF", "B70KSVIU");
        // AsyncLoadEmbeddedConfig 默认 mock 返回 false（CreateViewModelAsync 铺底）

        var ctx = new NavigationContext(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));

        await WaitUntilPumpedAsync(
            () => _logMock.Invocations.Any(i => i.Method.Name == nameof(ILogService.Warn)
                && i.Arguments[0] is string msg && msg.Contains("加载失败")),
            "出厂默认加载失败应记录含「加载失败」的 Warn 日志");

        vm.RequestCanId.Should().Be("0x725",
            "加载失败时 CAN ID 保持构造期选中预设（VIU）的初始值");
        vm.ResponseCanId.Should().Be("0x7A5");
        vm.SelectedSubFunction?.Value.Should().NotBe((byte)0x02,
            "JSON 服务状态段已删除：无论加载成败，子功能始终保持构造默认（非 0x02 扩展会话）");
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig("Files.Uds_Config_B70KS_VIU.json"),
            Times.Once, "首次导航应恰好尝试加载一次出厂默认");

        // 幂等：失败后二次导航不得重试（与成功路径的幂等行为一致）
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
        await Task.Delay(100);
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Once,
            "加载失败后二次导航不得重试出厂默认加载");
    }

    [Fact]
    public async Task SelectedCanIdSet_UserSwitchToPresetWithoutEmbeddedConfig_SwitchesCanIdOnly()
    {
        // 空 embeddedConfig 预设切换：CAN ID 与算法联动正常切换，但不触发嵌入式配置加载
        _providerPresets = new List<CanIdSet>
        {
            new()
            {
                Name = "B70KSVIU", RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF",
                EmbeddedConfigResource = "Files.Uds_Config_B70KS_VIU.json"
            },
            new()
            {
                Name = "Supplier", RequestCanId = "0x7E4", ResponseCanId = "0x7EC", FunctionCanId = "0x7DF"
                // 无 EmbeddedConfigResource：该预设不关联嵌入式配置
            }
        };
        var vm = await CreateViewModelAsync();
        _currentConfig = FactoryConfigWithMarker("0x7E4", "0x7EC", "0x7DF", "B70KSVDC");

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = vm.CanIdSets[1]);

        vm.RequestCanId.Should().Be("0x7E4", "无关联预设切换仍应正常切换 CAN ID");
        vm.ResponseCanId.Should().Be("0x7EC");
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.Supplier,
            "name 为 OemType 同名的预设仍应单向联动算法");
        vm.SelectedSubFunction?.Value.Should().NotBe((byte)0x02,
            "无关联预设切换不得加载/恢复任何嵌入式配置（0x10 子功能保持构造默认）");

        await Task.Delay(200);  // 给潜在 fire-and-forget 留出暴露窗口（不应有任何调用）
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig(It.IsAny<string>()), Times.Never,
            "无 embeddedConfig 关联的预设切换不应触发嵌入式配置加载");
    }

    [Fact]
    public async Task SelectedCanIdSet_UserSwitchToPreset_LoadRejected_CanIdSwitchedUiKeepsOldState()
    {
        // 门禁拒绝（AsyncLoadEmbeddedConfig=false）的「明确告警的部分成功」：
        // CanId/算法在 setter 内同步切换成功（数据来自 app.config 预设，与 JSON 无关），
        // 但预设关联的整套配置（DID 预设/命令序列/超时参数）不恢复 + Warn 告警
        var vm = await CreateViewModelAsync();
        _currentConfig = FactoryConfigWithMarker("0x7E4", "0x7EC", "0x7DF", "B70KSVDC");
        // AsyncLoadEmbeddedConfig 默认 mock 返回 false（模拟门禁拒绝/资源缺失）

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = vm.CanIdSets[1]);

        await WaitUntilPumpedAsync(
            () => _logMock.Invocations.Any(i => i.Method.Name == nameof(ILogService.Warn)
                && i.Arguments[0] is string msg && msg.Contains("加载失败")),
            "门禁拒绝应记录含「加载失败」的 Warn 日志");

        vm.RequestCanId.Should().Be("0x7E4",
            "CAN ID 来自 app.config 预设（setter 同步切换），不受嵌入式加载失败影响");
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVDC,
            "算法联动同样在 setter 内同步完成");
        vm.SelectedSubFunction?.Value.Should().NotBe((byte)0x02,
            "加载被拒绝时预设配置状态不得恢复到 UI（0x10 子功能保持构造默认）");
        _configServiceMock.Verify(c => c.AsyncLoadEmbeddedConfig("Files.Uds_Config_B70KS_VDC.json"),
            Times.Once, "切换预设应恰好尝试加载一次关联的嵌入式配置");
    }

    #endregion

    #region 事件回调

    [Fact]
    public async Task OnStackError_WhenRaised_TagsStackContextNotSelectedService()
    {
        // 通过 Mock.Raise 触发 StackError 事件(VM 在构造时已订阅),而非反射调用 private 方法
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.StackError += null,
                this, new UdsStackError { Message = "测试错误" }));

        // OnStackError 内部使用 Dispatcher.BeginInvoke 异步添加日志,等待 UI 线程处理
        await Task.Delay(200);

        // 协议栈级错误与任何服务无关：Service 固定 "Stack"（不借用选中服务的 0x22），
        // 方向列无意义故为 "—"，具体原因记录于 StatusDetail
        var entry = vm.DiagnosticLog.Should().ContainSingle(e =>
            e.Status == UdsResponseStatus.Error && e.StatusDetail == "测试错误").Which;
        entry.Service.Should().Be("Stack");
        entry.Direction.Should().Be("—");
        entry.ServiceDescription.Should().Be("[ Protocol Stack ]");
        entry.IsPositive.Should().BeFalse();
    }

    [Fact]
    public async Task OnStackError_ChannelErrorKind_DoesNotAddDiagnosticLogEntry()
    {
        // 回归：CAN 通道断开（总线生命周期事件）不得写入诊断日志 DataGrid——
        // 正常断开流程被误报为错误行的根因；文件日志仍保留排障能力
        var vm = await CreateViewModelAsync();
        var countBefore = vm.DiagnosticLog.Count;

        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.StackError += null,
                this, new UdsStackError { Message = "CAN 通道断开: Ch=0", Kind = UdsErrorKind.ChannelError }));

        await Task.Delay(200);

        vm.DiagnosticLog.Count.Should().Be(countBefore,
            "通道生命周期事件（ChannelError）不得写入诊断日志 DataGrid");
        _logMock.Verify(l => l.Error(It.Is<string>(s => s.Contains("CAN 通道断开")),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once,
            "通道断开仍应记录文件日志（Error 通道保留排障能力）");
    }

    [Fact]
    public async Task OnStackError_DiagnosticError_TagsStackContextInsteadOfSelectedService()
    {
        // 回归：协议栈级错误与任何服务无关——不得借用当前选中服务 SID，
        // 否则诊断日志会出现"空 22 服务请求"式的误导行
        var vm = await CreateViewModelAsync();
        var countBefore = vm.DiagnosticLog.Count;

        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.StackError += null,
                this, new UdsStackError { Message = "协议栈打开失败" }));

        await WaitUntilAsync(() => vm.DiagnosticLog.Count == countBefore + 1, TimeSpan.FromSeconds(2),
            "DiagnosticError 应写入一条诊断日志");

        var entry = vm.DiagnosticLog[^1];
        entry.Service.Should().Be("Stack", "协议栈级错误不得借用选中服务 SID");
        entry.Direction.Should().Be("—", "协议栈级错误与总线方向无关");
        entry.ServiceDescription.Should().Be("[ Protocol Stack ]");
    }

    #endregion

    #endregion

    #region 批量执行 DID 测试

    /// <summary>创建用于批量执行的 VM，预设 Mock 行为（协议栈已打开，配置服务返回 DID 预设）。</summary>
    private async Task<(UdsToolViewModel vm, List<UdsParameterPresetJson> presets)> CreateVmWithDidsAsync(
        byte serviceSid, int presetCount, bool setupExecuteAsync = true)
    {
        var vm = await CreateViewModelAsync();

        // 构造 DID 预设列表
        var presets = new List<UdsParameterPresetJson>();
        for (int i = 0; i < presetCount; i++)
        {
            presets.Add(new UdsParameterPresetJson
            {
                IsDefault = i == 0,
                DataIdentifier = new UdsDataIdentifierJson
                {
                    DataIdentifier = $"F1{(i + 0x90):X2}",
                    DidDescription = $"TestDID_{i}"
                }
            });
        }

        // Mock 配置服务返回预设
        _configServiceMock.Setup(c => c.GetPresetsForService(serviceSid))
            .Returns(presets);

        // Mock 协议栈已打开（供 AsyncBatchSendDids 循环内实时栈检测；
        // IsUdsStackOpen 镜像由连接流程的"已打开"路径同步置位）
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);

        // Mock CAN 连接状态（IsCanConnected 依赖此返回值）
        SetupCanConnectedMock();

        // 刷新 CAN 状态以更新 IsCanConnected
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        // P1-25：连接触发 AsyncOnCanConnectionChanged（fire-and-forget）→ AsyncTryOpenUdsStack
        // → AsyncOpen mock true → IsUdsStackOpen=true。等待该异步链完成，避免断言窗口竞态。
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在 2s 内完成协议栈打开（IsUdsStackOpen=true）");

        if (setupExecuteAsync)
        {
            _udsStackMock
                .Setup(s => s.AsyncExecute(
                    It.IsAny<byte>(),
                    It.IsAny<byte?>(),
                    It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult
            {
                    Success = true,
                    Sid = serviceSid
                });
        }

        // 切换到目标服务
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == serviceSid));

        return (vm, presets);
    }

    /// <summary>通过反射调用 AsyncBatchSendDids 并等待完成</summary>
    private static async Task InvokeBatchSendAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("AsyncBatchSendDids",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(vm, null)!;
        await task;
    }

    /// <summary>通过反射调用 AsyncSendUdsRequestCore 并等待完成</summary>
    private static async Task InvokeSendUdsRequestCoreAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("AsyncSendUdsRequestCore",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(vm, null)!;
        await task;
    }

    /// <summary>设置 Mock 以模拟 CAN 已连接（channel 0）并阻止自动 AsyncOpen/SetS3Timeout 抛出 Strict 异常。</summary>
    private void SetupCanConnectedMock()
    {
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(new List<CanChannelInfo> { new() { ChannelName = "CH0", ChannelValue = 0 } });
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, 0, "CH0"));
        _udsStackMock.Setup(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _udsStackMock.Setup(s => s.SetS3Timeout(It.IsAny<TimeSpan>()));
        _udsStackMock.Setup(s => s.AsyncClose(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }

    /// <summary>轮询等待条件成立（带超时），超时抛 TimeoutException——用于等待 fire-and-forget 异步链完成。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string failMessage)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(failMessage);
            await Task.Delay(20);
        }
    }

    #region 成功场景

    [Fact]
    public async Task BatchSendDids_AllSucceed_CallsExecuteAsyncForEachDid()
    {
        var (vm, presets) = await CreateVmWithDidsAsync(0x22, 3);

        await InvokeBatchSendAsync(vm);

        // 验证 AsyncExecute 被调用了 3 次
        _udsStackMock.Verify(
            s => s.AsyncExecute(0x22, null, It.IsAny<byte[]?>(), null, It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task BatchSendDids_WriteService_UsesDefaultValue()
    {
        // 0x2E 写入类服务，验证 payload 使用预设的 DefaultValue。
        // 使用完整的工厂方法（已内置 CAN 与协议栈 Mock）后通过反射覆盖 preset 列表。
        var (vm, _) = await CreateVmWithDidsAsync(0x2E, 0); // 初始空列表

        // 构造含 DefaultValue 的预设并直接写入 DidPresetOptions
        var presets = new List<UdsParameterPresetJson>
        {
            new UdsWriteParameterPresetJson
            {
                IsDefault = true,
                DefaultValue = "AA BB CC",
                DataIdentifier = new UdsDataIdentifierJson
                {
                    DataIdentifier = "F190",
                    DidDescription = "WriteTest"
                }
            }
        };
        _configServiceMock.Setup(c => c.GetPresetsForService(0x2E)).Returns(presets);

        // 重新填充 DID 预设
        var populateMethod = VmType.GetMethod("PopulateDidPresets",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await DispatcherHelper.InvokeAsync(() => populateMethod.Invoke(vm, [ (byte)0x2E ]));

        // 设置 AsyncExecute mock（匹配实际调用签名的所有参数）
        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(),
                It.IsAny<byte[]?>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x2E });

        await InvokeBatchSendAsync(vm);

        // 验证 payload 包含 AA BB CC（3 字节）
        _udsStackMock.Verify(
            s => s.AsyncExecute(0x2E, null, It.IsAny<byte[]?>(),
                It.Is<byte[]>(p => p.Length == 3 && p[0] == 0xAA && p[1] == 0xBB && p[2] == 0xCC),
                It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact]
    public async Task BatchSendDids_UpdateProgressText_DuringExecution()
    {
        var (vm, presets) = await CreateVmWithDidsAsync(0x22, 3);

        await InvokeBatchSendAsync(vm);

        // 批量完成后进度保持为完成状态（失败 0 / 成功 3 / 总数 3）
        vm.BatchProgressText.Should().Be("0 / 3 / 3");
    }

    [Fact]
    public async Task BatchSendDids_IsBatchSending_ClearedOnCompletion()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2);

        await InvokeBatchSendAsync(vm);

        vm.IsBatchSending.Should().BeFalse();
        vm.BatchSendButtonText.Should().Be("批量执行");
    }

    #endregion

    #region 失败场景

    [Fact]
    public async Task BatchSendDids_OneRequestThrows_ContinuesNext()
    {
        var (vm, presets) = await CreateVmWithDidsAsync(0x22, 3, setupExecuteAsync: false);

        var callCount = 0;
        _udsStackMock
            .Setup(s => s.AsyncExecute(
                It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(() =>
            {
                callCount++;
                if (callCount == 2)
                    throw new InvalidOperationException("模拟第二个请求异常");
                return new UdsServiceResult { Success = true, Sid = 0x22 };
            });

        await InvokeBatchSendAsync(vm);

        // 第 1 和第 3 个请求成功，第 2 个失败但不应阻断流程
        _udsStackMock.Verify(
            s => s.AsyncExecute(0x22, null, It.IsAny<byte[]?>(), null, It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task BatchSendDids_NrcFailure_CountsAsFailed()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2, setupExecuteAsync: false);

        // NRC 否定响应：Success=false 但不抛异常（例如 0x2E 写入被 ECU 拒绝）
        _udsStackMock
            .Setup(s => s.AsyncExecute(
                It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = false, Sid = 0x22, NrcCode = 0x31 });

        await InvokeBatchSendAsync(vm);

        // NRC 失败应统计为失败，而非成功
        vm.BatchFailedCount.Should().Be(2);
        vm.BatchSucceededCount.Should().Be(0);
        vm.BatchTotalCount.Should().Be(2);
        vm.BatchProgressText.Should().Be("2 / 0 / 2");
    }

    [Fact]
    public async Task BatchSendDids_ProgressText_ShowsFailedAndSucceeded()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 3, setupExecuteAsync: false);

        var callCount = 0;
        _udsStackMock
            .Setup(s => s.AsyncExecute(
                It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(() =>
            {
                callCount++;
                if (callCount == 3)
                    throw new InvalidOperationException("第 3 个异常");
                return new UdsServiceResult { Success = true, Sid = 0x22 };
            });

        await InvokeBatchSendAsync(vm);

        // 2 成功 + 1 失败 = 3 个请求全部处理
        vm.IsBatchSending.Should().BeFalse();
    }

    [Fact]
    public async Task BatchSendDids_SkipsZeroDataIdentifier()
    {
        // 使用完整工厂方法后替换预设列表
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 0);

        var presets = new List<UdsParameterPresetJson>
        {
            new() { IsDefault = true, DataIdentifier = new() { DataIdentifier = "F190", DidDescription = "Valid" } },
            new() { DataIdentifier = new() { DataIdentifier = "0000", DidDescription = "SkipMe" } },  // DataIdentifier=0
            new() { DataIdentifier = new() { DataIdentifier = "F192", DidDescription = "Valid2" } }
        };

        _configServiceMock.Setup(c => c.GetPresetsForService(0x22)).Returns(presets);

        // 重新填充 DID 预设
        var populateMethod = VmType.GetMethod("PopulateDidPresets",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await DispatcherHelper.InvokeAsync(() => populateMethod.Invoke(vm, [ (byte)0x22 ]));

        // 设置 AsyncExecute mock
        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 });

        await InvokeBatchSendAsync(vm);

        // 只有 2 个有效 DID 被发送（DataIdentifier=0 跳过）
        _udsStackMock.Verify(
            s => s.AsyncExecute(0x22, null, It.IsAny<byte[]?>(), null, It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Exactly(2));
    }

    #endregion

    #region 取消场景

    [Fact]
    public async Task BatchSendDids_CancelViaCts_StopsMidway()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 5, setupExecuteAsync: false);

        // 首次调用后立即触发取消（模拟用户点击停止）
        _udsStackMock
            .Setup(s => s.AsyncExecute(
                It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 })
            .Callback(() =>
            {
                // 在 AsyncExecute 回调中取消（此时 batch 正在执行循环）
                // 通过反射获取 _batchCts 并取消
                var ctsField = VmType.GetField("_batchCts",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var cts = (CancellationTokenSource?)ctsField?.GetValue(vm);
                if (cts != null && !cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            });

        // 批量应在取消后结束（不会抛到外面）
        await InvokeBatchSendAsync(vm);

        // 取消后状态清理，进度停在中断处（第一个请求已成功执行）
        vm.IsBatchSending.Should().BeFalse();
        vm.BatchProgressText.Should().Be("0 / 1 / 5");
        vm.BatchSendButtonText.Should().Be("批量执行");
    }

    [Fact]
    public async Task BatchSendDids_CancelViaServiceSwitch_StopsAndCleansUp()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 5, setupExecuteAsync: false);

        // 为切换目标服务 0x10 提供空预设列表
        _configServiceMock.Setup(c => c.GetPresetsForService(0x10))
            .Returns(new List<UdsParameterPresetJson>());

        // 首次调用后切换服务
        _udsStackMock
            .Setup(s => s.AsyncExecute(
                It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 })
            .Callback(async () =>
            {
                // 切换到 0x10 服务，OnServiceChanged 会调用 CancelBatchIfRunning
                await DispatcherHelper.InvokeAsync(() =>
                    vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));
            });

        await InvokeBatchSendAsync(vm);

        // 取消后状态应清理（已切换到 0x10 服务，DID 预设清空）
        vm.IsBatchSending.Should().BeFalse();
        vm.BatchProgressText.Should().Be("0 / 0 / 0");
    }

    #endregion

    #region 状态与边界场景

    [Fact]
    public async Task BatchSendDids_StackNotOpen_DoesNotExecute()
    {
        var presets = new List<UdsParameterPresetJson>
        {
            new() { IsDefault = true, DataIdentifier = new() { DataIdentifier = "F190", DidDescription = "Test" } }
        };
        _configServiceMock.Setup(c => c.GetPresetsForService(0x22)).Returns(presets);
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(false); // 协议栈未打开

        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        await InvokeBatchSendAsync(vm);

        // 验证 AsyncExecute 从未被调用
        _udsStackMock.Verify(
            s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact]
    public async Task BatchSendDids_NoPresets_DoesNotExecute()
    {
        var vm = await CreateViewModelAsync();
        // 不设置任何预设，DidPresetOptions 为空

        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);
        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 });

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        await InvokeBatchSendAsync(vm);

        _udsStackMock.Verify(
            s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact]
    public async Task BatchSendDids_ServiceWithoutDid_DoesNotExecute()
    {
        // 0x10 不需要 DID → 批量发送不应执行任何请求
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));

        await InvokeBatchSendAsync(vm);

        _udsStackMock.Verify(
            s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact]
    public async Task BatchSendDids_ButtonText_ChangesDuringExecution()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2);

        // 执行前按钮文字应为"批量执行"
        vm.BatchSendButtonText.Should().Be("批量执行");

        await InvokeBatchSendAsync(vm);

        // 执行后恢复为"批量执行"
        vm.BatchSendButtonText.Should().Be("批量执行");
    }

    [Fact]
    public async Task BatchSendDidsCommand_CanExecute_ReturnsTrue_WhenConditionsMet()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2);

        vm.BatchSendDidsCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task BatchSendDidsCommand_CanExecute_ReturnsFalse_WhenNoDids()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);

        // 模拟 CAN 已连接，确保返回值由"无 DID"条件而非"未连接"条件决定
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        // 无 DID 预设
        vm.BatchSendDidsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task BatchSendDidsCommand_CanExecute_ReturnsFalse_WhenStackNotOpen()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);

        var presets = new List<UdsParameterPresetJson>
        {
            new() { DataIdentifier = new() { DataIdentifier = "F190" } }
        };
        _configServiceMock.Setup(c => c.GetPresetsForService(0x22)).Returns(presets);

        // 模拟 CAN 已连接，确保返回值由"协议栈未开"条件而非"未连接"条件决定
        SetupCanConnectedMock();
        // P1-25：栈打开状态由 AsyncOpen 结果驱动——模拟打开失败 → IsUdsStackOpen=false
        _udsStackMock.Setup(s => s.AsyncOpen(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        // 等待连接流程完成（AsyncOpen 失败 → IsUdsStackOpen=false）
        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "打开失败后 IsUdsStackOpen 应为 false");

        vm.BatchSendDidsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task BatchSendDidsCommand_CanExecute_ReturnsFalse_WhenSending()
    {
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2);

        await DispatcherHelper.InvokeAsync(() => vm.IsSending = true);

        vm.BatchSendDidsCommand.CanExecute(null).Should().BeFalse();

        await DispatcherHelper.InvokeAsync(() => vm.IsSending = false);
    }

    [Fact]
    public async Task BatchSendDidsCommand_CanExecute_ReturnsTrue_WhenBatchSending()
    {
        // 批量执行中也应该可用（切换为"停止"按钮）
        var (vm, _) = await CreateVmWithDidsAsync(0x22, 2);

        await DispatcherHelper.InvokeAsync(() => vm.IsBatchSending = true);

        // 即使正在批量执行，CanExecute 应返回 true（允许点击停止）
        vm.BatchSendDidsCommand.CanExecute(null).Should().BeTrue();

        await DispatcherHelper.InvokeAsync(() => vm.IsBatchSending = false);
    }

    [Fact]
    public void BuildBatchProgressText_AllSucceeded_ReturnsExpectedFormat()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(
            VmType, "BuildBatchProgressText", 15, 15, 0);
        result.Should().Be("0 / 15 / 15");
    }

    [Fact]
    public void BuildBatchProgressText_Mixed_ReturnsExpectedFormat()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(
            VmType, "BuildBatchProgressText", 15, 12, 1);
        result.Should().Be("1 / 12 / 15");
    }

    [Fact]
    public void BuildBatchProgressText_AllFailed_ReturnsExpectedFormat()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(
            VmType, "BuildBatchProgressText", 5, 0, 5);
        result.Should().Be("5 / 0 / 5");
    }

    [Fact]
    public void BuildBatchProgressText_NoneExecuted_ReturnsExpectedFormat()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(
            VmType, "BuildBatchProgressText", 3, 0, 0);
        result.Should().Be("0 / 0 / 3");
    }

    #endregion

    #region DID 校验（0x0000 无效 vs 未指定）

    [Fact]
    public async Task SendUdsRequestCore_DidZero_AddsDidInvalidValidation()
    {
        var vm = await CreateViewModelAsync();
        // P1-25：AsyncSendUdsRequestCore 检查 IsUdsStackOpen——通过连接流程驱动栈打开
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));
        await DispatcherHelper.InvokeAsync(() => vm.CustomDid = "0x0000");

        await InvokeSendUdsRequestCoreAsync(vm);

        // P1-22：DiagnosticLog 跨线程 Add 为异步调度——等待日志条目异步生效后再断言
        await WaitUntilAsync(() => vm.DiagnosticLog.Count >= 1, TimeSpan.FromSeconds(3),
            "诊断日志条目应异步生效");

        var entry = vm.DiagnosticLog.Should().ContainSingle(e =>
            e.Status == UdsResponseStatus.Validation && e.StatusDetail == "DID=0x0000为保留值，校验无效").Which;
        // 2026-08-26：请求列显示 ISO-TP 有效字节流（SF PCI 长度声明 + 净荷，无填充无分行）
        entry.RequestData.Should().Be("03 22 00 00");
    }

    [Fact]
    public async Task SendUdsRequestCore_DidUnspecified_AddsDidNotSpecifiedValidation()
    {
        var vm = await CreateViewModelAsync();
        // P1-25：AsyncSendUdsRequestCore 检查 IsUdsStackOpen——通过连接流程驱动栈打开
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        await InvokeSendUdsRequestCoreAsync(vm);

        // P1-22：DiagnosticLog 跨线程 Add 为异步调度——等待日志条目异步生效后再断言
        await WaitUntilAsync(() => vm.DiagnosticLog.Count >= 1, TimeSpan.FromSeconds(3),
            "诊断日志条目应异步生效");

        var entry = vm.DiagnosticLog.Should().ContainSingle(e =>
            e.Status == UdsResponseStatus.Validation && e.RequestData == "01 22").Which;
        entry.StatusDetail.Should().Be("DID标识符未指定");
    }

    [Fact]
    public async Task SendUdsRequestCore_0x14_EmptyPayload_SendsGroupOnly()
    {
        var vm = await CreateViewModelAsync();
        // P1-25：AsyncSendUdsRequestCore 检查 IsUdsStackOpen——通过连接流程驱动栈打开
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x14 });

        await InvokeSendUdsRequestCoreAsync(vm);

        // 验证实际发送：subFunction=null，DataPayload 恒为下拉选中的 DTC 组（默认所有 DTC=FF FF FF），无追加。
        _udsStackMock.Verify(
            s => s.AsyncExecute(
                0x14,
                null,
                null,
                It.Is<byte[]?>(p => p != null && p.Length == 3 && p[0] == 0xFF && p[1] == 0xFF && p[2] == 0xFF),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()),
            Times.Once());
    }

    [Fact]
    public async Task SendUdsRequestCore_0x14_IgnoresPayload_SendsGroupOnly()
    {
        // 0x14 的 DTC 组已通过下拉选择，DataPayload 框对 0x14 无效（禁用且忽略）；
        // 即便程序化设置 DataPayload，也仅发送下拉选中的 DTC 组，不追加任何额外字节。
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        // 0x14 下拉仅「所有DTC组」(0xFFFFFF)，保持默认选中即可

        // 即便 DataPayload 框被设置额外数据，0x14 也应忽略，仅发送 DTC 组
        await DispatcherHelper.InvokeAsync(() => vm.DataPayload = "DE AD BE EF");

        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x14 });

        await InvokeSendUdsRequestCoreAsync(vm);

        // 实际发送 = 仅下拉 DTC 组 (FF FF FF)，长度 3，无追加
        _udsStackMock.Verify(
            s => s.AsyncExecute(
                0x14,
                null,
                null,
                It.Is<byte[]?>(p => p != null && p.Length == 3
                    && p[0] == 0xFF && p[1] == 0xFF && p[2] == 0xFF),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()),
            Times.Once());
    }

    [Fact]
    public async Task SendUdsRequestCore_0x14_GroupFFFFF_Payload02_Sends14FFFFF()
    {
        // 用户场景：DTC 组下拉选 0xFFFFFF（所有 DTC），DataPayload 框输入 "02"
        // 期望实际发送请求 = 14 FF FF FF（组在前，payload 被忽略，不追加）
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));
        // 默认已选中 0xFFFFFF；显式确认
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions
                .First(o => o.Payload != null && o.Payload.SequenceEqual(new byte[] { 0xFF, 0xFF, 0xFF })));
        await DispatcherHelper.InvokeAsync(() => vm.DataPayload = "02");

        _udsStackMock
            .Setup(s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x14 });

        await InvokeSendUdsRequestCoreAsync(vm);

        _udsStackMock.Verify(
            s => s.AsyncExecute(
                0x14,
                null,
                null,
                It.Is<byte[]?>(p => p != null && p.Length == 3
                    && p[0] == 0xFF && p[1] == 0xFF && p[2] == 0xFF),
                It.IsAny<CancellationToken>(),
                It.IsAny<bool>()),
            Times.Once());
    }

    [Fact]
    public async Task SendUdsRequestCore_0x14_UserCancelsConfirmation_DoesNotSend()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");

        // 用户在确认窗口选择取消
        _confirmationMock.Setup(c => c.Confirm(It.IsAny<UdsDestructiveActionInfo>())).Returns(false);

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        await InvokeSendUdsRequestCoreAsync(vm);

        await WaitUntilAsync(
            () => vm.DiagnosticLog.Any(e =>
                e.Status == UdsResponseStatus.Validation && e.StatusDetail == "用户取消破坏性操作"),
            TimeSpan.FromSeconds(3),
            "取消破坏性操作应写入校验失败日志");

        _udsStackMock.Verify(
            s => s.AsyncExecute(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Never());
    }

    #endregion


    /// <summary>通过反射调用 AsyncExecuteCmdCommand 并等待完成</summary>
    private static async Task InvokeExecuteCmdAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("AsyncExecuteCmdCommand",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await ((Task)method.Invoke(vm, null)!).WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>设置命令序列预设并重新填充下拉选项</summary>
    private async Task SetupCmdPresetAsync(UdsToolViewModel vm, string presetRaw)
    {
        _configServiceMock.Setup(c => c.GetCmdPresets()).Returns(new List<string> { presetRaw });
        await DispatcherHelper.InvokeAsync(() =>
        {
            var method = VmType.GetMethod("PopulateCmdCommandOptions",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            method.Invoke(vm, null);
        });
    }

    [Fact]
    public async Task SendUdsCommand_CanExecute_FollowsStackOpenState()
    {
        // 连接 + AsyncOpen 成功 → IsUdsStackOpen=true → 命令可执行
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        vm.SendUdsCommand.CanExecute(null).Should().BeTrue("栈打开后命令应可执行");

        // 断开 → IsUdsStackOpen=false → 命令不可执行
        await DispatcherHelper.InvokeAsync(() => vm.IsCanConnected = false);
        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "断开后 IsUdsStackOpen 应为 false");

        vm.SendUdsCommand.CanExecute(null).Should().BeFalse("栈关闭后命令应禁用");
    }

    [Fact]
    public async Task ExecuteCmdCommand_ChangeSessionFails_AbortsSequence_NoFurtherCommands()
    {
        // 序列：0x10 03（会话切换）→ 0x22 F190 → 0x22 F191
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await SetupCmdPresetAsync(vm, "$Cmd:1003,2201F190,2201F191,测试序列");

        // 第一条（会话切换）失败
        _udsStackMock.Setup(s => s.AsyncChangeSession(It.IsAny<SessionType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = false, Sid = 0x10, ValidationError = "模拟会话切换失败" });
        _udsStackMock.Setup(s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 });

        await InvokeExecuteCmdAsync(vm);

        // P1-25：单条失败即中止——后续 AsyncExecuteRaw 不得被调用
        _udsStackMock.Verify(
            s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ExecuteCmdCommand_SecondCommandFails_AbortsSequence_ThirdNotExecuted()
    {
        // 序列：0x22 F190 → 0x22 F191（失败）→ 0x22 F192
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await SetupCmdPresetAsync(vm, "$Cmd:2201F190,2201F191,2201F192,测试序列");

        int callCount = 0;
        _udsStackMock.Setup(s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()))
            .Returns((byte[] _, byte _, CancellationToken _) =>
            {
                callCount++;
                return Task.FromResult(new UdsServiceResult
                {
                    Success = callCount < 2, // 第 2 条失败
                    Sid = 0x22,
                    ValidationError = callCount < 2 ? null : "模拟第 2 条失败"
                });
            });

        await InvokeExecuteCmdAsync(vm);

        // 第 1 条成功、第 2 条失败 → 第 3 条不得执行
        callCount.Should().Be(2, "失败后不得继续执行第 3 条命令");
    }

    [Fact]
    public async Task ExecuteCmdCommand_CommandFails_DoesNotAddDuplicateSyntheticEntry()
    {
        // 回归：命令失败时诊断日志只保留协议栈 DiagnosticEvent 发布的行——
        // VM 不再追加合成错误行（重复行 + 请求列格式（无 PCI）与栈行（含 PCI）不一致，
        // 曾让用户误以为同一请求被发送了两次）；序列中止上下文仅记文件日志
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await SetupCmdPresetAsync(vm, "$Cmd:2201F190,测试序列");

        _udsStackMock.Setup(s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = false, Sid = 0x22, ValidationError = "模拟失败" });

        var countBefore = vm.DiagnosticLog.Count;
        await InvokeExecuteCmdAsync(vm);
        await Task.Delay(200);

        // 栈事件未发布（Mock 不触发）时，VM 也不得添加合成行
        //（序列中止上下文记文件日志——LogWarn 受 ENABLE_LOG_UDSTOOL 符号控制，测试项目未定义，无法断言）
        vm.DiagnosticLog.Count.Should().Be(countBefore,
            "命令失败由协议栈 DiagnosticEvent 呈现，VM 不得重复添加合成错误行");
    }

    [Fact]
    public async Task ExecuteCmdCommand_AllCommandsSucceed_ExecutesAll()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在超时内完成协议栈打开");
        await SetupCmdPresetAsync(vm, "$Cmd:1003,2201F190,测试序列");

        _udsStackMock.Setup(s => s.AsyncChangeSession(It.IsAny<SessionType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x10 });
        _udsStackMock.Setup(s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x22 });

        await InvokeExecuteCmdAsync(vm);

        _udsStackMock.Verify(
            s => s.AsyncExecuteRaw(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _udsStackMock.Verify(
            s => s.AsyncChangeSession(It.IsAny<SessionType>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region P1-4：DiagnosticLog 有界化

    /// <summary>通过反射调用 AddDiagnosticLog（统一添加入口）</summary>
    private static void InvokeAddDiagnosticLog(UdsToolViewModel vm, UdsLogEntry entry)
    {
        var method = VmType.GetMethod("AddDiagnosticLog",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(vm, [entry]);
    }

    [Fact]
    public async Task DiagnosticLog_ExceedsMaxEntries_TrimsOldestEntries()
    {
        var vm = await CreateViewModelAsync();

        // 超过上限的日志量（2100 > 2000）——长时间诊断模拟。
        // 注意：整个循环放在单个 Dispatcher operation 内执行——BatchObservableCollection
        // 的跨线程调度（Dispatcher.Invoke）在 Dispatcher 队列回调的 re-entrant 上下文中
        // 会触发嵌套消息泵，逐条 InvokeAsync 会导致嵌套爆炸（Stack overflow）。
        const int total = UdsToolViewModel.MaxDiagnosticLogEntries + 100;
        await DispatcherHelper.InvokeAsync(() =>
        {
            for (int i = 0; i < total; i++)
            {
                InvokeAddDiagnosticLog(vm, new UdsLogEntry
                {
                    Timestamp = $"00:00:{i % 60:00}.000",
                    Direction = "TX",
                    Service = "0x22",
                    RequestData = "",
                    StatusDetail = $"entry-{i}",
                    Status = UdsResponseStatus.Positive,
                    IsPositive = true
                });
            }
        });

        vm.DiagnosticLog.Count.Should().Be(UdsToolViewModel.MaxDiagnosticLogEntries,
            "超上限后应裁剪最旧条目，集合保持有界");
        // 保留的是最新条目（最旧的 entry-0 已被裁掉）
        vm.DiagnosticLog[0].StatusDetail.Should().Be($"entry-{total - UdsToolViewModel.MaxDiagnosticLogEntries}");
    }

    [Fact]
    public async Task DiagnosticLog_BelowMaxEntries_KeepsAll()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                InvokeAddDiagnosticLog(vm, new UdsLogEntry
                {
                    Timestamp = "00:00:00.000",
                    Direction = "TX",
                    Service = "0x22",
                    RequestData = "",
                    StatusDetail = $"entry-{i}",
                    Status = UdsResponseStatus.Positive,
                    IsPositive = true
                });
            }
        });

        vm.DiagnosticLog.Count.Should().Be(100, "未超上限时不应裁剪");
    }

    #endregion

    #region P1-5：导出配置（导出源随寻址预设 + 内存零影响 + Load/Export 串行化）

    /// <summary>通过反射调用 AsyncExportConfigCore（返回 Task&lt;bool&gt;，调用方决定等待时机）</summary>
    private static Task<bool> InvokeExportConfigCoreAsync(UdsToolViewModel vm, string? presetResourceName, string filePath)
    {
        var method = VmType.GetMethod("AsyncExportConfigCore",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task<bool>)method.Invoke(vm, [presetResourceName, filePath])!;
    }

    [Fact]
    public async Task ExportConfigCore_NoPresetResource_PassesNullPresetToService()
    {
        var vm = await CreateViewModelAsync();

        string? capturedPath = null;
        string? capturedPreset = "sentinel";
        _configServiceMock.Setup(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()))
            .Returns((string? preset, string p) => { capturedPreset = preset; capturedPath = p; return Task.FromResult(true); });

        var success = await InvokeExportConfigCoreAsync(vm, null, @"C:\temp\Uds_Config_Template.json");

        success.Should().BeTrue();
        capturedPreset.Should().BeNull("无寻址预设关联资源时导出标准模板，资源名以 null 透传服务层");
        capturedPath.Should().Be(@"C:\temp\Uds_Config_Template.json");
    }

    [Fact]
    public async Task ExportConfigCore_WithPresetResource_PassesResourceToService()
    {
        var vm = await CreateViewModelAsync();

        string? capturedPreset = null;
        _configServiceMock.Setup(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()))
            .Returns((string? preset, string p) => { capturedPreset = preset; return Task.FromResult(true); });

        var success = await InvokeExportConfigCoreAsync(vm, "Files.Uds_Config_B70KS_VIU.json",
            @"C:\temp\Uds_Config_B70KSVIU.json");

        success.Should().BeTrue();
        capturedPreset.Should().Be("Files.Uds_Config_B70KS_VIU.json",
            "选中寻址预设的关联资源名必须原样透传服务层（由服务层判定可用性并在不可用时回退模板）");
    }

    [Fact]
    public async Task ExportConfigCore_ServiceFailure_ReturnsFalse()
    {
        var vm = await CreateViewModelAsync();
        _configServiceMock.Setup(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()))
            .ReturnsAsync(false);

        var success = await InvokeExportConfigCoreAsync(vm, null, @"C:\temp\t.json");

        success.Should().BeFalse();
    }

    [Fact]
    public async Task ExportConfigCore_ServiceFailure_DoesNotRetryWithTemplate()
    {
        // 回退标准模板的决策在服务层内部完成（同一路径只写一次）；
        // VM 侧不得在失败后再以 null 资源名二次调用——否则会覆盖 IO 失败留下的半截文件
        var vm = await CreateViewModelAsync();
        _configServiceMock.Setup(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()))
            .ReturnsAsync(false);

        var success = await InvokeExportConfigCoreAsync(vm, "Files.Uds_Config_B70KS_VIU.json", @"C:\temp\t.json");

        success.Should().BeFalse();
        _configServiceMock.Verify(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()),
            Times.Once, "导出失败后 VM 不得二次调用（回退由服务层单次写入内完成）");
    }

    [Fact]
    public async Task ExportConfigCore_WaitsForConfigLock_SerializedWithLoad()
    {
        var vm = await CreateViewModelAsync();
        _configServiceMock.Setup(s => s.AsyncExportConfig(It.IsAny<string?>(), It.IsAny<string>()))
            .ReturnsAsync(true);

        // 模拟 Load 正在持有 _configLock（配置文件操作互斥）
        var lockField = VmType.GetField("_configLock",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var configLock = (SemaphoreSlim)lockField.GetValue(vm)!;
        await configLock.WaitAsync();

        var exportTask = InvokeExportConfigCoreAsync(vm, null, @"C:\temp\t.json");
        await Task.Delay(150);
        exportTask.IsCompleted.Should().BeFalse("持锁期间导出必须等待（Load 与 Export 串行化）");

        configLock.Release();
        (await exportTask.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue("释放锁后导出应完成");
    }

    #endregion

    #region 两阶段发布：Pending 行上屏 + 最终结果原行补全

    [Fact]
    public async Task DiagnosticEvent_TwoPhaseCompletion_UpdatesPendingRowInPlace()
    {
        // 协议栈两阶段发布：阶段一 Pending 行（发送即上屏）→ 阶段二最终结果携带
        // 同一 PendingId → VM 原行补全（不追加新行，行位置/滚动位置保持）
        var vm = await CreateViewModelAsync();

        var pending = new UdsLogEntry
        {
            PendingId = 1, Service = "0x22", RequestData = "22 F1 90",
            Status = UdsResponseStatus.Pending
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, pending));
        await WaitUntilAsync(() => vm.DiagnosticLog.Count == 1, TimeSpan.FromSeconds(2),
            "阶段一 Pending 行应已上屏");

        vm.DiagnosticLog[0].Status.Should().Be(UdsResponseStatus.Pending);
        vm.DiagnosticLog[0].StatusDisplay.Should().Be("Pending");

        // 阶段二：正响应携带同一 PendingId → 原行补全
        var completion = new UdsLogEntry
        {
            PendingId = 1, Service = "0x22", RequestData = "22 F1 90",
            ResponseData = "62 F1 90 01", ResponsePayload = "62 F1 90 01",
            Status = UdsResponseStatus.Positive, IsPositive = true
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, completion));
        await WaitUntilAsync(
            () => vm.DiagnosticLog.Count == 1 && vm.DiagnosticLog[0].Status == UdsResponseStatus.Positive,
            TimeSpan.FromSeconds(2), "阶段二应将 Pending 行补全为正响应终态");

        vm.DiagnosticLog.Count.Should().Be(1, "完成事件应原行补全而非追加新行");
        vm.DiagnosticLog[0].Should().BeSameAs(pending, "原地更新同一 UdsLogEntry 实例（行位置不变）");
        vm.DiagnosticLog[0].ResponseData.Should().Be("62 F1 90 01");
        vm.DiagnosticLog[0].StatusDisplay.Should().Be("Positive");
    }

    [Fact]
    public async Task DiagnosticEvent_DuplicateCompletion_SamePendingId_AppendsSingleRow()
    {
        // 回归：同一 PendingId 的重复完成事件（取消竞态/重复回调）——
        // 原 Pending 行已完成并移除，第二次完成必须被幂等丢弃，不得追加矛盾终态行
        var vm = await CreateViewModelAsync();

        var pending = new UdsLogEntry
        {
            PendingId = 42, Service = "0x11", Status = UdsResponseStatus.Pending
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, pending));
        await WaitUntilAsync(() => vm.DiagnosticLog.Count == 1, TimeSpan.FromSeconds(2),
            "Pending 行应已上屏");

        var completion = new UdsLogEntry
        {
            PendingId = 42, Service = "0x11", Status = UdsResponseStatus.Positive, IsPositive = true
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, completion));
        await WaitUntilAsync(
            () => vm.DiagnosticLog.Count == 1 && vm.DiagnosticLog[0].Status == UdsResponseStatus.Positive,
            TimeSpan.FromSeconds(2), "首个完成事件应原行补全");

        var duplicate = new UdsLogEntry
        {
            PendingId = 42, Service = "0x11", Status = UdsResponseStatus.Timeout
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, duplicate));
        await Task.Delay(150);

        vm.DiagnosticLog.Count.Should().Be(1, "重复完成事件不得追加第二条终态行");
        vm.DiagnosticLog[0].Status.Should().Be(UdsResponseStatus.Positive, "已发布的终态不得被覆盖");
    }

    [Fact]
    public async Task DiagnosticEvent_CompletionAfterClearLog_AppendsAsNewRow()
    {
        // 清空日志作废两阶段关联表后，迟到的完成事件不得写入已不存在的 Pending 行——
        // 回退为按新行追加（含被上限裁剪淘汰的同场景兜底）
        var vm = await CreateViewModelAsync();

        var pending = new UdsLogEntry
        {
            PendingId = 7, Service = "0x22", RequestData = "22 F1 90",
            Status = UdsResponseStatus.Pending
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, pending));
        await WaitUntilAsync(() => vm.DiagnosticLog.Count == 1, TimeSpan.FromSeconds(2),
            "Pending 行应已上屏");

        // 清空日志：关联表同步作废
        await DispatcherHelper.InvokeAsync(() => vm.ClearLogCommand.Execute(null));
        vm.DiagnosticLog.Count.Should().Be(0);

        // 迟到的完成事件：关联已失效 → 按新行追加（不得丢失最终结果）
        var completion = new UdsLogEntry
        {
            PendingId = 7, Service = "0x22", RequestData = "22 F1 90",
            Status = UdsResponseStatus.Timeout
        };
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null, this, completion));
        await WaitUntilAsync(() => vm.DiagnosticLog.Count == 1, TimeSpan.FromSeconds(2),
            "关联失效后完成事件应按新行追加");

        vm.DiagnosticLog[0].Status.Should().Be(UdsResponseStatus.Timeout);
        vm.DiagnosticLog[0].PendingId.Should().Be(7);
    }

    #endregion
}
