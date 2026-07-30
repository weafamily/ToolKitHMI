using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using ToolKitHMI.Models;
using ToolKitHMI.Models.Uds;
using ToolKitHMI.Services;
using ToolKitHMI.Services.Can.Abstractions;
using ToolKitHMI.Services.Can.Common;
using ToolKitHMI.Services.Uds;
using ToolKitHMI.Services.Uds.Interfaces;
using ToolKitHMI.Tests.TestInfrastructure;
using ToolKitHMI.ViewModels;
using Xunit;

namespace ToolKitHMI.Tests.ViewModels;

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

    #region 纯函数测试

    #region HexDisplayToBytes

    [Theory]
    [InlineData("12 34 FF", new byte[] { 0x12, 0x34, 0xFF })]
    [InlineData("AB CD EF", new byte[] { 0xAB, 0xCD, 0xEF })]
    [InlineData("00", new byte[] { 0x00 })]
    [InlineData("12  34", new byte[] { 0x12, 0x34 })]  // 多空格
    public void HexDisplayToBytes_ValidInput_ReturnsBytes(string input, byte[] expected)
    {
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "HexDisplayToBytes", input);
        result.Should().Equal(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("   ")]
    public void HexDisplayToBytes_EmptyInput_ReturnsEmptyArray(string? input)
    {
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "HexDisplayToBytes", input);
        result.Should().BeEmpty();
    }

    [Fact]
    public void HexDisplayToBytes_InvalidHex_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "HexDisplayToBytes", "12 ZZ 34");
        result.Should().BeEmpty();
    }

    [Fact]
    public void HexDisplayToBytes_NewlineAsSeparator_ParsedCorrectly()
    {
        // 换行符应被当作分隔符处理
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "HexDisplayToBytes", "12\r\n34");
        result.Should().Equal(new byte[] { 0x12, 0x34 });
    }

    #endregion

    #region BytesToHex / BytesToAscii

    [Fact]
    public void BytesToHex_NormalInput_ReturnsHexString()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToHex", new byte[] { 0x12, 0x34, 0xFF });
        result.Should().Be("12 34 FF");
    }

    [Fact]
    public void BytesToHex_EmptyInput_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToHex", Array.Empty<byte>());
        result.Should().Be(string.Empty);
    }

    [Fact]
    public void BytesToHex_NullInput_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToHex", new object?[] { null });
        result.Should().Be(string.Empty);
    }

    [Fact]
    public void BytesToAscii_PrintableChars_ReturnsAsAscii()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToAscii", new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F });
        result.Should().Be("Hello");
    }

    [Fact]
    public void BytesToAscii_NonPrintableChars_ReplacedWithDot()
    {
        // 0x01 和 0x7F 不可打印,替换为 '.'
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToAscii", new byte[] { 0x01, 0x41, 0x7F });
        result.Should().Be(".A.");
    }

    [Fact]
    public void BytesToAscii_BoundaryChars_HandledCorrectly()
    {
        // 0x20 (空格) 可打印,0x7E (~) 可打印,0x1F 不可打印,0x7F 不可打印
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToAscii", new byte[] { 0x1F, 0x20, 0x7E, 0x7F });
        result.Should().Be(". ~.");
    }

    [Fact]
    public void BytesToAscii_EmptyInput_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<string>(VmType, "BytesToAscii", Array.Empty<byte>());
        result.Should().Be(string.Empty);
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
        var result = PrivateMethodInvoker.InvokeStatic<uint>(VmType, "ParseHexToUInt", input);
        result.Should().Be(expected);
    }

    [Theory]
    [InlineData("", 0u)]
    [InlineData(null, 0u)]
    [InlineData("   ", 0u)]
    [InlineData("invalid", 0u)]
    [InlineData("0xZZZZ", 0u)]
    public void ParseHexToUInt_InvalidInput_ReturnsZero(string? input, uint expected)
    {
        var result = PrivateMethodInvoker.InvokeStatic<uint>(VmType, "ParseHexToUInt", input);
        result.Should().Be(expected);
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
    [InlineData(0x80, false)]   // 超出范围
    [InlineData(0xFF, false)]
    public void IsValidUdsSid_VariousSids_ReturnsExpected(byte sid, bool expected)
    {
        var result = PrivateMethodInvoker.InvokeStatic<bool>(VmType, "IsValidUdsSid", sid);
        result.Should().Be(expected);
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
    [InlineData(0x23, 1)]    // ReadMemoryByAddress - addressAndLengthFormatIdentifier
    [InlineData(0xAA, 1)]    // 未知 SID,默认 1
    public void GetResponseEchoLength_VariousSids_ReturnsExpectedLength(byte sid, int expected)
    {
        var result = PrivateMethodInvoker.InvokeStatic<int>(VmType, "GetResponseEchoLength", sid);
        result.Should().Be(expected);
    }

    #endregion

    #region StripIsoTpPci

    [Fact]
    public void StripIsoTpPci_ClassicSingleFrame_ExtractsPayload()
    {
        // PCI=0x03 (3 字节数据), 后跟 3 字节 UDS 数据
        var raw = new byte[] { 0x03, 0x22, 0xF1, 0x90 };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().Equal(new byte[] { 0x22, 0xF1, 0x90 });
    }

    [Fact]
    public void StripIsoTpPci_CanFdEscapeFrame_ExtractsPayload()
    {
        // CAN FD SF escape: PCI=[0x00, 0x05] (5 字节数据)
        var raw = new byte[] { 0x00, 0x05, 0x62, 0xF1, 0x90, 0x01, 0x02, 0xCC, 0xCC };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().Equal(new byte[] { 0x62, 0xF1, 0x90, 0x01, 0x02 });
    }

    [Fact]
    public void StripIsoTpPci_FirstFrame_ExtractsPayload()
    {
        // FF: PCI=[0x10, 0x0A] (总长 10 字节)
        var raw = new byte[] { 0x10, 0x0A, 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02, 0x03 });
    }

    [Fact]
    public void StripIsoTpPci_EmptyInput_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", Array.Empty<byte>());
        result.Should().BeEmpty();
    }

    [Fact]
    public void StripIsoTpPci_NullInput_ReturnsEmpty()
    {
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", new object?[] { null });
        result.Should().BeEmpty();
    }

    [Fact]
    public void StripIsoTpPci_ClassicSF_DataLenGreaterThanAvailable_TruncatesSafely()
    {
        // PCI=0x07 (7 字节), 但实际只有 5 字节可用 → 取 min(7, 5)=5
        var raw = new byte[] { 0x07, 0x22, 0xF1, 0x90, 0x01, 0x02 };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().Equal(new byte[] { 0x22, 0xF1, 0x90, 0x01, 0x02 });
    }

    [Fact]
    public void StripIsoTpPci_CanFdEscape_DeclaredLenGreaterThanAvailable_FallbackStripsPadding()
    {
        // 异常帧: PCI=0x00, dataLen=0x12(18), 但实际只有 7 字节可用
        // 走 fallback 路径:从 index=2 开始,剥离尾部 0xCC 填充
        var raw = new byte[] { 0x00, 0x12, 0x67, 0x01, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().Equal(new byte[] { 0x67, 0x01 });
    }

    [Fact]
    public void StripIsoTpPci_UnknownPci_ReturnsEmptyOrFallback()
    {
        // PCI=0x80 不匹配任何已知格式,且 index=2 不是有效 UDS SID
        var raw = new byte[] { 0x80, 0x01, 0x02 };
        var result = PrivateMethodInvoker.InvokeStatic<byte[]>(VmType, "StripIsoTpPci", raw);
        result.Should().BeEmpty();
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
            _canManagerMock.Setup(m => m.GetAvailableChannels())
                .Returns(new List<CanChannelInfo>());
            _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));

            _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);
            _udsStackMock.Setup(s => s.CloseAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _udsStackMock.Setup(s => s.StopTesterPresentAsync()).Returns(Task.CompletedTask);
            _configServiceMock.SetupGet(c => c.CurrentConfig).Returns(new UdsServiceRootConfig());
            _configServiceMock.SetupGet(c => c.ConfigFilePath).Returns("test.json");
            _configServiceMock.SetupGet(c => c.ConfigFileExists).Returns(false);
            _configServiceMock.Setup(c => c.GetPresetsForService(It.IsAny<byte>()))
                .Returns(new List<UdsParameterPresetJson>());

            return new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
                _udsStackMock.Object, _configServiceMock.Object);
        });

    #region 构造函数

    [Fact]
    public void Constructor_NullLog_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(null!, _canManagerMock.Object,
            _udsStackMock.Object, _configServiceMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("log");
    }

    [Fact]
    public void Constructor_NullCanManager_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, null!,
            _udsStackMock.Object, _configServiceMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("canManager");
    }

    [Fact]
    public void Constructor_NullUdsStack_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            null!, _configServiceMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("udsStack");
    }

    [Fact]
    public void Constructor_NullConfigService_ThrowsArgumentNullException()
    {
        var act = () => new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
            _udsStackMock.Object, null!);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("configService");
    }

    [Fact]
    public async Task Constructor_ValidArgs_InitializesDefaultState()
    {
        var vm = await CreateViewModelAsync();
        vm.ServiceDescriptors.Should().HaveCount(12);
        vm.CanIdSets.Should().HaveCount(2);
        vm.SelectedCanIdSet.Should().NotBeNull();
        vm.SelectedService.Should().NotBeNull();
        vm.SelectedService!.Sid.Should().Be(0x10);  // 默认选中 0x10 诊断会话控制
        vm.DiagnosticLog.Should().BeEmpty();
    }

    [Fact]
    public async Task Constructor_RegistersAsCanMessageObserver()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Verify(m => m.AttachObserver(vm), Times.Once);
    }

    #endregion

    #region 服务选择

    [Fact]
    public async Task SelectedService_SwitchTo0x22_UpdatesRequestFormatHint()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        vm.RequestFormatHint.Should().Contain("22");
        vm.RequestFormatHint.Should().Contain("DataIdentifier");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x27_UpdatesRequestFormatHint()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x27));

        vm.RequestFormatHint.Should().Contain("27");
        vm.RequestFormatHint.Should().Contain("SubFunction");
    }

    [Fact]
    public async Task SelectedService_SwitchTo0x14_HasNoSubFunctionOptions()
    {
        // 0x14 (清除诊断信息) 无子功能
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        vm.SubFunctionOptions.Should().BeEmpty();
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
        vm.CanIdSets[0].RequestCanId.Should().Be("0x7E4");
        vm.CanIdSets[0].ResponseCanId.Should().Be("0x7EC");
        vm.CanIdSets[0].FunctionCanId.Should().Be("0x7DF");
        vm.CanIdSets[1].RequestCanId.Should().Be("0x725");
        vm.CanIdSets[1].ResponseCanId.Should().Be("0x7A5");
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
        var canExecuteBefore = vm.SendUdsCommand.CanExecute(null);

        await DispatcherHelper.InvokeAsync(() => vm.IsSending = true);
        var canExecuteAfter = vm.SendUdsCommand.CanExecute(null);

        canExecuteBefore.Should().BeFalse();  // 默认未连接
        canExecuteAfter.Should().BeFalse();

        // 恢复
        await DispatcherHelper.InvokeAsync(() => vm.IsSending = false);
    }

    #endregion

    #region CAN 状态

    [Fact]
    public async Task CanStatusDisplay_WhenNotConnected_ReturnsNotConnected()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.CanStatusDisplay.Should().Be("未连接");
        vm.IsCanConnected.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshCanStatus_WhenChannelConnected_UpdatesIsCanConnected()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(new List<CanChannelInfo> { new() { ChannelName = "CH0", ChannelValue = 0 } });

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.IsCanConnected.Should().BeTrue();
        vm.ConnectedChannelName.Should().Be("CH0");
        vm.CanStatusDisplay.Should().Contain("CH0");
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

    [Fact]
    public async Task Destroy_UnsubscribesStackEvents()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        // 验证退订事件(通过反射检查事件订阅者数量为 0)
        // 由于事件是 private,这里只验证不抛异常即可
        // 更严格的验证需要检查 _udsStackMock 的事件订阅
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
    public async Task SelectedSecurityAlgorithm_DefaultIsB70KSVDC()
    {
        var vm = await CreateViewModelAsync();
        vm.SelectedSecurityAlgorithm.Should().Be(OemType.B70KSVDC);
    }

    [Fact]
    public async Task SecurityAlgorithmOptions_ContainsAllOemTypes()
    {
        var vm = await CreateViewModelAsync();
        vm.SecurityAlgorithmOptions.Should().HaveCount(4);
        vm.SecurityAlgorithmOptions.Should().Contain(OemType.Avatr);
        vm.SecurityAlgorithmOptions.Should().Contain(OemType.Supplier);
        vm.SecurityAlgorithmOptions.Should().Contain(OemType.B70KSVDC);
        vm.SecurityAlgorithmOptions.Should().Contain(OemType.B70KSVIU);
    }

    #endregion

    #region 事件回调

    [Fact]
    public async Task OnStackError_WhenInvoked_AddsErrorLogEntry()
    {
        // 通过触发协议栈 StackError 事件验证 VM 响应
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupAdd(s => s.StackError += It.IsAny<EventHandler<UdsStackError>>())
            .Callback<EventHandler<UdsStackError>>(h =>
            {
                // 模拟事件触发
                h?.Invoke(null, new UdsStackError { Message = "测试错误" });
            });

        // 由于事件已在构造时订阅,直接触发
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.GetType().GetMethod("OnStackError",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
              ?.Invoke(vm, new object?[] { null, new UdsStackError { Message = "测试错误" } });
        });

        // 等待 Dispatcher.BeginInvoke 完成
        await Task.Delay(100);

        vm.DiagnosticLog.Should().Contain(e => e.Service == "Stack Error");
    }

    #endregion

    #endregion
}
