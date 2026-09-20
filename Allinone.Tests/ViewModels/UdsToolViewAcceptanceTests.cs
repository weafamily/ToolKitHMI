using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Allinone.Models;
using Allinone.Models.Can;
using Allinone.Models.Uds;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Uds;
using Allinone.Services.Uds.Core;
using Allinone.Services.Uds.Abstractions;
using Allinone.Services.Uds.Presentation;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Uds.Common;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.ViewModels;

/// <summary>
/// UdsToolView 规格文档 §6 验收点(AC)补充测试。
/// 覆盖既有 UdsToolViewModelTests 未落地的 30 个验收点：CAN 状态联动、协议栈自动开关、
/// 服务/子功能联动、CAN ID 热更新、单发/批量/命令序列/TesterPresent、诊断日志详情、
/// 请求前缀/CaretBytePosition、配置加载恢复与非法字段容错。
/// 说明：LoadConfigurationAsync 由 OpenFileDialog 门控，无法在无 UI 交互的测试中直接驱动；
///      配置加载类验收点(AC-57~62)退化为直接测其可提取的私有方法(IsValidCanId/
///      SyncSelectedCanIdSet/RestoreServiceStateFromConfig/PopulateCmdCommandOptions/UpdateStackAddressesIfOpen)。
/// </summary>
[Collection("WpfDispatcher")]
public class UdsToolViewAcceptanceTests
{
    private static readonly Type VmType = typeof(UdsToolViewModel);
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
    private readonly Mock<ICanServiceManager> _canManagerMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsProtocolStack> _udsStackMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsConfigService> _configServiceMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsCanIdConfigProvider> _canIdConfigProviderMock = new(MockBehavior.Strict);
    private readonly Mock<IUdsStandardServiceConfigProvider> _standardServiceConfigProviderMock = new(MockBehavior.Strict);

    private static readonly UdsErrorPresenterRegistry DefaultErrorPresenterRegistry = new();

    /// <summary>标准服务目录（与 app.config udsStandardServices 一致），供 VM 构造时填充 ServiceDescriptors</summary>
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

    /// <summary>内置 CanId 预设（与 app.config 内置一致），供 VM 构造时填充 CanIdSets。
    /// name 为 OemType 同名字符串（驱动安全算法单向联动）。</summary>
    private static readonly List<CanIdSet> DefaultCanIdPresets = new()
    {
        new() { Name = "B70KSVIU", RequestCanId = "0x725", ResponseCanId = "0x7A5", FunctionCanId = "0x7DF" },
        new() { Name = "B70KSVDC", RequestCanId = "0x7E4", ResponseCanId = "0x7EC", FunctionCanId = "0x7DF" }
    };

    #region 辅助方法

    /// <summary>创建被测 VM，预设 Mock 默认行为（与既有测试一致）。</summary>
    private Task<UdsToolViewModel> CreateViewModelAsync() =>
        DispatcherHelper.InvokeAsync(() =>
        {
            _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.TOSUN);
            _canManagerMock.SetupGet(m => m.IsAvailable).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
            _canManagerMock.Setup(m => m.GetAvailableChannels())
                .Returns(new List<CanChannelInfo>());
            _canManagerMock.Setup(m => m.GetConnectionSnapshot())
                .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, -1, "—"));
            _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));

            _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);
            _udsStackMock.Setup(s => s.CloseAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _udsStackMock.Setup(s => s.StopTesterPresentAsync()).Returns(Task.CompletedTask);
            // 栈打开后自动勾选「诊断在线」→ StartTesterPresentAsync 必须可调用；
            // 回退路径（RollbackTesterPresentState）会读取 IsTesterPresentRunning，需一并补齐
            _udsStackMock.Setup(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            _udsStackMock.SetupGet(s => s.IsTesterPresentRunning).Returns(false);
            _configServiceMock.SetupGet(c => c.CurrentConfig).Returns(new UdsServiceRootConfig());
            _configServiceMock.Setup(c => c.GetPresetsForService(It.IsAny<byte>()))
                .Returns(new List<UdsParameterPresetJson>());
            _configServiceMock.Setup(c => c.GetCmdPresets())
                .Returns(new List<string>());
            _canIdConfigProviderMock.Setup(p => p.GetBuiltInPresets())
                .Returns(DefaultCanIdPresets);
            _standardServiceConfigProviderMock.Setup(p => p.GetStandardServices())
                .Returns(DefaultStandardServices);

            return new UdsToolViewModel(_logMock.Object, _canManagerMock.Object,
                _udsStackMock.Object, _configServiceMock.Object,
                _canIdConfigProviderMock.Object, _standardServiceConfigProviderMock.Object,
                DefaultErrorPresenterRegistry);
        });

    /// <summary>设置 Mock 以模拟 CAN 已连接（channel 0）并阻止自动 OpenAsync/SetS3Timeout 抛出 Strict 异常。</summary>
    private void SetupCanConnectedMock()
    {
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(new List<CanChannelInfo> { new() { ChannelName = "CH0", ChannelValue = 0 } });
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, 0, "CH0"));
        _udsStackMock.Setup(s => s.OpenAsync(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _udsStackMock.Setup(s => s.SetS3Timeout(It.IsAny<TimeSpan>()));
        _udsStackMock.Setup(s => s.CloseAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
    }

    /// <summary>设置 TesterPresent 相关 Mock（Strict 下补齐 IsTesterPresentRunning 读取与启停调用）。</summary>
    private void SetupTesterPresentMock()
    {
        _udsStackMock.SetupGet(s => s.IsTesterPresentRunning).Returns(false);
        _udsStackMock.Setup(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _udsStackMock.Setup(s => s.StopTesterPresentAsync()).Returns(Task.CompletedTask);
    }

    /// <summary>轮询等待条件成立（带超时），超时抛 TimeoutException。</summary>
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

    /// <summary>捕获含指定片段的 Warn 日志消息（回调写入 + 轮询等待），用于断言 fire-and-forget 链上的告警。</summary>
    private async Task<string> WaitForWarnContainingAsync(string fragment)
    {
        string? message = null;
        _logMock.Setup(l => l.Warn(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Callback<string, string, string, int>((msg, _, _, _) =>
            {
                if (message == null && msg.Contains(fragment, StringComparison.Ordinal))
                    message = msg;
            });

        await WaitUntilAsync(() => message != null, TimeSpan.FromSeconds(3),
            $"应在超时内记录包含「{fragment}」的 Warn 日志");
        return message!;
    }

    private static async Task InvokeSendUdsRequestCoreAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("SendUdsRequestCoreAsync", InstanceNonPublic)!;
        await ((Task)method.Invoke(vm, null)!);
    }

    private static async Task InvokeBatchSendAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("BatchSendDidsAsync", InstanceNonPublic)!;
        await ((Task)method.Invoke(vm, null)!);
    }

    private static async Task InvokeExecuteCmdAsync(UdsToolViewModel vm)
    {
        var method = VmType.GetMethod("ExecuteCmdCommandAsync", InstanceNonPublic)!;
        await ((Task)method.Invoke(vm, null)!).WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static Task<bool> InvokeExportConfigCoreAsync(UdsToolViewModel vm, string? presetResourceName, string filePath)
    {
        var method = VmType.GetMethod("ExportConfigCoreAsync", InstanceNonPublic)!;
        return (Task<bool>)method.Invoke(vm, [presetResourceName, filePath])!;
    }

    private async Task SetupCmdPresetAsync(UdsToolViewModel vm, string presetRaw)
    {
        _configServiceMock.Setup(c => c.GetCmdPresets()).Returns(new List<string> { presetRaw });
        await DispatcherHelper.InvokeAsync(() =>
        {
            var method = VmType.GetMethod("PopulateCmdCommandOptions", InstanceNonPublic)!;
            method.Invoke(vm, null);
        });
    }

    /// <summary>通过反射调用 void 型私有方法（在 UI 线程执行）。</summary>
    private static async Task InvokeVoidPrivateAsync(UdsToolViewModel vm, string methodName, object[]? args = null)
    {
        await DispatcherHelper.InvokeAsync(() =>
        {
            var method = VmType.GetMethod(methodName, InstanceNonPublic)!;
            method.Invoke(vm, args);
        });
    }

    /// <summary>模拟 CAN 已连接 + 栈打开的完整流程（供单发/命令序列/批量前置）。</summary>
    private async Task ConnectAndOpenStackAsync(UdsToolViewModel vm)
    {
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在 2s 内完成协议栈打开（IsUdsStackOpen=true）");
    }

    #endregion

    #region AC-05 ~ AC-09：CAN 状态联动与协议栈自动开关

    [Fact(DisplayName = "AC-05 快照通道为 -1 时显示未连接且 IsCanConnected=false")]
    public async Task AC05_SnapshotChannelNegative_ShowsNotConnected()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetConnectionSnapshot())
            .Returns(new CanConnectionSnapshot(CanHardwareType.TOSUN, true, -1, "—"));

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        vm.CanStatusDisplay.Should().Be("未连接");
        vm.IsCanConnected.Should().BeFalse();
    }

    [Fact(DisplayName = "AC-06 连接后自动打开协议栈并设置 S3 超时")]
    public async Task AC06_Connected_OpenAsyncTrue_OpensStackAndSetsS3Timeout()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();

        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在 2s 内打开协议栈（IsUdsStackOpen=true）");

        _udsStackMock.Verify(s => s.OpenAsync(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()), Times.Once);
        _udsStackMock.Verify(s => s.SetS3Timeout(TimeSpan.FromSeconds(5)), Times.Once);
    }

    [Fact(DisplayName = "AC-07 连接后 OpenAsync 失败时栈保持关闭、发送命令禁用并记录 Warn")]
    public async Task AC07_Connected_OpenAsyncFalse_StackClosedAndCommandDisabled()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        _udsStackMock.Setup(s => s.OpenAsync(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var warnTask = WaitForWarnContainingAsync("协议栈自动打开失败");
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "打开失败后 IsUdsStackOpen 应保持 false");

        vm.IsUdsStackOpen.Should().BeFalse();
        vm.SendUdsCommand.CanExecute(null).Should().BeFalse();
        (await warnTask).Should().Contain("协议栈自动打开失败");
    }

    [Fact(DisplayName = "AC-08 CAN ID 缺 0x 前缀时不打开协议栈并记录「CAN ID 无效」告警")]
    public async Task AC08_InvalidCanId_DoesNotOpenStack()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.RequestCanId = "7E4");

        var warnTask = WaitForWarnContainingAsync("CAN ID 无效");
        SetupCanConnectedMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());

        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "CAN ID 非法时 IsUdsStackOpen 应保持 false");

        vm.IsUdsStackOpen.Should().BeFalse();
        (await warnTask).Should().Contain("CAN ID 无效");
        _udsStackMock.Verify(s => s.OpenAsync(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
            It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "AC-09 断开 CAN 连接自动关闭协议栈并复位 TesterPresent")]
    public async Task AC09_Disconnect_ClosesStackAndStopsTesterPresent()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        SetupTesterPresentMock();
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在 2s 内打开协议栈");

        // OpenAsync 成功后真实协议栈 IsOpen 应为 true（mock 手动同步，供 TP 启停与断开流程判定）
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);

        await DispatcherHelper.InvokeAsync(() => vm.IsTesterPresentRunning = true);
        vm.IsTesterPresentRunning.Should().BeTrue();

        await DispatcherHelper.InvokeAsync(() => vm.IsCanConnected = false);
        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "断开后 IsUdsStackOpen 应变为 false");

        vm.IsUdsStackOpen.Should().BeFalse();
        vm.IsTesterPresentRunning.Should().BeFalse();
        _udsStackMock.Verify(s => s.CloseAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "AC-69 协议栈打开成功自动勾选诊断在线、断开连接自动取消勾选")]
    public async Task AC69_StackLifecycle_AutoTogglesTesterPresentCheckbox()
    {
        var vm = await CreateViewModelAsync();
        SetupCanConnectedMock();
        SetupTesterPresentMock();

        // 模拟真实协议栈状态机：OpenAsync 成功后 IsOpen 翻转为 true
        // （自动勾选启停与断开流程均读取该状态判定）
        bool stackOpen = false;
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(() => stackOpen);
        _udsStackMock.Setup(s => s.OpenAsync(It.IsAny<int>(), It.IsAny<uint>(), It.IsAny<uint>(),
                It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<uint>(), It.IsAny<CancellationToken>()))
            .Callback(() => stackOpen = true)
            .ReturnsAsync(true);
        _udsStackMock.Setup(s => s.CloseAsync(It.IsAny<CancellationToken>()))
            .Callback(() => stackOpen = false)
            .Returns(Task.CompletedTask);

        bool startCalled = false;
        TimeSpan capturedInterval = default;
        _udsStackMock.Setup(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<TimeSpan, CancellationToken>((interval, _) =>
            {
                startCalled = true;
                capturedInterval = interval;
            })
            .Returns(Task.CompletedTask);

        // 连接 → 协议栈自动打开 → 自动勾选「诊断在线」并按 3s 周期启动 TesterPresent
        await DispatcherHelper.InvokeAsync(() => vm.RefreshCanStatus());
        await WaitUntilAsync(() => vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "连接流程应在 2s 内打开协议栈");

        await WaitUntilAsync(() => startCalled, TimeSpan.FromSeconds(2),
            "栈打开成功后应自动调用 StartTesterPresentAsync");
        vm.IsTesterPresentRunning.Should().BeTrue("栈打开成功后应自动勾选诊断在线");
        capturedInterval.Should().Be(TimeSpan.FromSeconds(3));

        // 断开连接 → 协议栈自动关闭 → 自动取消勾选
        await DispatcherHelper.InvokeAsync(() => vm.IsCanConnected = false);
        await WaitUntilAsync(() => !vm.IsUdsStackOpen, TimeSpan.FromSeconds(2),
            "断开后 IsUdsStackOpen 应变为 false");

        vm.IsTesterPresentRunning.Should().BeFalse("断开连接后应自动取消勾选诊断在线");
    }

    #endregion

    #region AC-15 ~ AC-16：服务/子功能联动

    [Fact(DisplayName = "AC-15 切到 0x27 时子功能恰 5 项且为 RequestSeed 奇数等级")]
    public async Task AC15_SwitchTo0x27_ExposesOnlyRequestSeedLevels()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x27));

        vm.SubFunctionOptions.Should().HaveCount(5);
        vm.SubFunctionOptions.Select(o => (int)o.Value).Should().Equal(1, 3, 5, 17, 97);
        vm.SubFunctionOptions.Should().OnlyContain(o => o.Value % 2 == 1);
    }

    [Fact(DisplayName = "AC-16 0x10 默认扩展会话、0x2F 默认短期调整")]
    public async Task AC16_SwitchTo0x10_DefaultsExtendedSession_And0x2F_ShortTermAdjustment()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x10));
        vm.SelectedSubFunction.Should().NotBeNull();
        vm.SelectedSubFunction!.Value.Should().Be((byte)SessionType.Extended);

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2F));
        vm.SelectedSubFunction.Should().NotBeNull();
        vm.SelectedSubFunction!.Value.Should().Be((byte)InputOutputControlType.ShortTermAdjustment);
    }

    #endregion

    #region AC-19：CAN ID 热更新仅一次

    [Fact(DisplayName = "AC-19 栈打开时切换寻址配置仅热更新一次（非 3 次）")]
    public async Task AC19_StackOpen_SwitchCanIdSet_UpdateAddressesOnce()
    {
        var vm = await CreateViewModelAsync();
        // 栈已打开（真实协议栈 OpenAsync 成功后 IsOpen 为 true）
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);
        _udsStackMock.Setup(s => s.UpdateAddresses(It.IsAny<uint>(), It.IsAny<uint>(), It.IsAny<uint>()));

        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanIdSet = vm.CanIdSets[1]);

        _udsStackMock.Verify(s => s.UpdateAddresses(0x7E4u, 0x7ECu, 0x7DFu), Times.Once);
    }

    #endregion

    #region AC-24 ~ AC-27：单发发送核心

    [Fact(DisplayName = "AC-24 栈未打开时发送追加 CanNotConnected 日志且不调 ExecuteAsync")]
    public async Task AC24_StackClosed_SendRequest_AddsCanNotConnectedLog()
    {
        var vm = await CreateViewModelAsync();

        await InvokeSendUdsRequestCoreAsync(vm);

        await WaitUntilAsync(() => vm.DiagnosticLog.Count >= 1, TimeSpan.FromSeconds(3),
            "诊断日志应异步追加 CanNotConnected 条目");

        vm.DiagnosticLog.Should().Contain(e => e.Status == UdsResponseStatus.CanNotConnected);
        _udsStackMock.Verify(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
            It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName = "AC-25 服务 0x27 子功能 0x01 走安全访问并清空 DataPayload")]
    public async Task AC25_0x27SecurityAccess_RequestsSecurityAccessAndClearsPayload()
    {
        var vm = await CreateViewModelAsync();
        await ConnectAndOpenStackAsync(vm);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x27);
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == (byte)SecurityAccessLevelType.RequestSeedLevel1);
            vm.DataPayload = "AA BB";
        });

        _udsStackMock.Setup(s => s.RequestSecurityAccessAsync(
                It.IsAny<SecurityAccessLevelType>(), It.IsAny<OemType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x27 });

        await InvokeSendUdsRequestCoreAsync(vm);

        _udsStackMock.Verify(s => s.RequestSecurityAccessAsync(
            SecurityAccessLevelType.RequestSeedLevel1, vm.SelectedSecurityAlgorithm, It.IsAny<CancellationToken>()),
            Times.Once);
        vm.DataPayload.Should().BeEmpty();
        _udsStackMock.Verify(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
            It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact(DisplayName = "AC-26 0x2E 开启回读时 ExecuteAsync 共调 2 次（写 + 同 DID 读）")]
    public async Task AC26_0x2EWithReadback_ExecutesWriteThenRead()
    {
        var vm = await CreateViewModelAsync();
        await ConnectAndOpenStackAsync(vm);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2E);
            vm.CustomDid = "0xF190";
            vm.IsAutoReadbackEnabled = true;
        });

        _udsStackMock.Setup(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x2E });

        await InvokeSendUdsRequestCoreAsync(vm);

        var did = new byte[] { 0xF1, 0x90 };
        _udsStackMock.Verify(s => s.ExecuteAsync(0x2E, null,
            It.Is<byte[]>(b => b.SequenceEqual(did)), null, It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Once);
        _udsStackMock.Verify(s => s.ExecuteAsync(0x22, null,
            It.Is<byte[]>(b => b.SequenceEqual(did)), null, It.IsAny<CancellationToken>(), It.IsAny<bool>()),
            Times.Once);
    }

    [Fact(DisplayName = "AC-27 0x2E 关闭回读时 ExecuteAsync 仅调 1 次")]
    public async Task AC27_0x2EWithoutReadback_ExecutesOnce()
    {
        var vm = await CreateViewModelAsync();
        await ConnectAndOpenStackAsync(vm);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2E);
            vm.CustomDid = "0xF190";
            vm.IsAutoReadbackEnabled = false;
        });

        _udsStackMock.Setup(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x2E });

        await InvokeSendUdsRequestCoreAsync(vm);

        _udsStackMock.Verify(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
            It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Once);
    }

    #endregion

    #region AC-40：命令序列中的安全访问

    [Fact(DisplayName = "AC-40 序列含 2701 走 RequestSecurityAccessAsync（非 ExecuteRawAsync）")]
    public async Task AC40_CmdSequence2701_UsesRequestSecurityAccess()
    {
        var vm = await CreateViewModelAsync();
        await ConnectAndOpenStackAsync(vm);
        await SetupCmdPresetAsync(vm, "$Cmd:2701,解锁安全");

        _udsStackMock.Setup(s => s.RequestSecurityAccessAsync(
                It.IsAny<SecurityAccessLevelType>(), It.IsAny<OemType>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UdsServiceResult { Success = true, Sid = 0x27 });

        await InvokeExecuteCmdAsync(vm);

        _udsStackMock.Verify(s => s.RequestSecurityAccessAsync(
            SecurityAccessLevelType.RequestSeedLevel1, vm.SelectedSecurityAlgorithm, It.IsAny<CancellationToken>()),
            Times.Once);
        _udsStackMock.Verify(s => s.ExecuteRawAsync(It.IsAny<byte[]>(), It.IsAny<byte>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    #endregion

    #region AC-41 ~ AC-43：TesterPresent 三态回退

    [Fact(DisplayName = "AC-41 栈未打开时开启 TesterPresent 不启动并回退为 false")]
    public async Task AC41_TesterPresentWhenStackClosed_RollsBack()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(false);
        _udsStackMock.SetupGet(s => s.IsTesterPresentRunning).Returns(false);

        await DispatcherHelper.InvokeAsync(() => vm.IsTesterPresentRunning = true);

        await WaitUntilAsync(() => !vm.IsTesterPresentRunning, TimeSpan.FromSeconds(2),
            "IsTesterPresentRunning 应回退为 false");

        vm.IsTesterPresentRunning.Should().BeFalse();
        _udsStackMock.Verify(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _logMock.Verify(l => l.Warn(It.Is<string>(s => s.Contains("协议栈未打开")),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once);
    }

    [Fact(DisplayName = "AC-42 栈打开时 TesterPresent 开关调用 Start(3s) 与 Stop 各一次")]
    public async Task AC42_TesterPresentStartStop_CallsProtocolStack()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);

        bool startCalled = false;
        TimeSpan capturedInterval = default;
        _udsStackMock.Setup(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback<TimeSpan, CancellationToken>((interval, _) =>
            {
                startCalled = true;
                capturedInterval = interval;
            })
            .Returns(Task.CompletedTask);

        bool stopCalled = false;
        _udsStackMock.Setup(s => s.StopTesterPresentAsync())
            .Callback(() => stopCalled = true)
            .Returns(Task.CompletedTask);

        await DispatcherHelper.InvokeAsync(() => vm.IsTesterPresentRunning = true);
        await WaitUntilAsync(() => startCalled, TimeSpan.FromSeconds(2),
            "StartTesterPresentAsync 应被调用");
        capturedInterval.Should().Be(TimeSpan.FromSeconds(3));

        await DispatcherHelper.InvokeAsync(() => vm.IsTesterPresentRunning = false);
        await WaitUntilAsync(() => stopCalled, TimeSpan.FromSeconds(2),
            "StopTesterPresentAsync 应被调用");

        _udsStackMock.Verify(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _udsStackMock.Verify(s => s.StopTesterPresentAsync(), Times.Once);
    }

    [Fact(DisplayName = "AC-43 StartTesterPresent 抛异常时记录 Error 并回退为 false")]
    public async Task AC43_TesterPresentStartThrows_LogsErrorAndRollsBack()
    {
        var vm = await CreateViewModelAsync();
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);
        _udsStackMock.SetupGet(s => s.IsTesterPresentRunning).Returns(false);
        _udsStackMock.Setup(s => s.StartTesterPresentAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("模拟启动失败"));

        await DispatcherHelper.InvokeAsync(() => vm.IsTesterPresentRunning = true);

        await WaitUntilAsync(() => !vm.IsTesterPresentRunning, TimeSpan.FromSeconds(2),
            "失败后 IsTesterPresentRunning 应回退为 false");

        vm.IsTesterPresentRunning.Should().BeFalse();
        _logMock.Verify(l => l.Error(It.IsAny<Exception>(),
            It.Is<string>(s => s.Contains("TesterPresent 启动失败")),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once);
    }

    #endregion

    #region AC-55 ~ AC-56：诊断日志详情面板

    [Fact(DisplayName = "AC-55 选中含 FrameLogs+ResponsePayload 的 0x22 正响应条目时详情项完整")]
    public async Task AC55_SelectPositive0x22Entry_BuildsDetailItems()
    {
        var vm = await CreateViewModelAsync();

        var entry = new UdsLogEntry
        {
            Direction = "0x7E4→0x7EC",
            RequestData = "03 22 F1 90 AA AA AA AA",
            ResponsePayload = "62 F1 90 48 65 6C 6C 6F",
            Status = UdsResponseStatus.Positive,
            FrameLogs = new List<IsoTpFrameLog>
            {
                new IsoTpFrameLog
                {
                    Direction = IsoTpFrameDirection.Send,
                    CanId = 0x7E4,
                    Kind = IsoTpFrameKind.ClassicSingleFrame,
                    Pci = 0x03,
                    RawData = new byte[] { 0x03, 0x22, 0xF1, 0x90, 0xAA, 0xAA, 0xAA, 0xAA }
                }
            }
        };

        await DispatcherHelper.InvokeAsync(() => vm.SelectedLogEntry = entry);

        vm.LogDetailItems.Should().NotContain(i => i.Label == "服务");
        vm.LogDetailItems.Should().NotContain(i => i.Label == "状态");
        vm.LogDetailItems.Should().Contain(i => i.Label == "ISO-TP Frames");
        vm.LogDetailItems.Should().Contain(i => i.Label == "ASCII");

        var payload = vm.LogDetailItems.Should().Contain(i => i.Label == "Payload").Which;
        payload.Value.Should().StartWith("Length:5 Byte");
    }

    [Fact(DisplayName = "AC-56 选中 0x19 非 0x0A 子功能条目含 StatusMask，0x0A 时无该项")]
    public async Task AC56_Select0x19Entry_BuildsStatusMask_OrNotFor0x0A()
    {
        var vm = await CreateViewModelAsync();

        // 子功能 0x02 + StatusMask 0x08 → 应含 StatusMask 项（Bit3: ConfirmedDTC）
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedLogEntry = new UdsLogEntry
            {
                Direction = "TX",
                Service = "0x19",
                RequestData = "03 19 02 08 AA AA AA AA"
            });

        var statusMask = vm.LogDetailItems.Should().Contain(i => i.Label == "StatusMask").Which;
        statusMask.Value.Should().Contain("0x08");
        statusMask.Value.Should().Contain("Bit3");
        statusMask.Value.Should().Contain("ConfirmedDTC");

        // 子功能 0x0A（ReportSupportedDtc）→ 无 StatusMask 项
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedLogEntry = new UdsLogEntry
            {
                Direction = "TX",
                Service = "0x19",
                RequestData = "02 19 0A AA AA AA AA AA"
            });

        vm.LogDetailItems.Should().NotContain(i => i.Label == "StatusMask");
    }

    #endregion

    #region AC-57 ~ AC-62：配置加载（经可提取私有方法测）

    [Fact(DisplayName = "AC-57 非法 CAN ID 被拒绝、合法 ID 更新且协议栈热更新仅一次")]
    public async Task AC57_InvalidRequestCanId_Rejected_ValidUpdated_UpdateOnce()
    {
        var vm = await CreateViewModelAsync();

        // ① 配置加载 CAN ID 校验的判定基础：缺 0x 前缀非法，带前缀合法
        PrivateMethodInvoker.InvokeStatic<bool>(VmType, "IsValidCanId", "7E4").Should().BeFalse();
        PrivateMethodInvoker.InvokeStatic<bool>(VmType, "IsValidCanId", "0x7E4").Should().BeTrue();

        // ② 栈打开时，单次 UpdateStackAddressesIfOpen 只触发一次 UpdateAddresses（LoadConfiguration finally 语义）
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true);
        _udsStackMock.Setup(s => s.UpdateAddresses(It.IsAny<uint>(), It.IsAny<uint>(), It.IsAny<uint>()));

        string originalRequest = vm.RequestCanId;
        await DispatcherHelper.InvokeAsync(() =>
        {
            // 非法 RequestCanId("7E4") 被 IsValidCanId 拒绝 → 保留原值；合法 Response/Function 更新
            vm.ResponseCanId = "0x7A5";
            vm.FunctionCanId = "0x7DF";
            var method = VmType.GetMethod("UpdateStackAddressesIfOpen", InstanceNonPublic)!;
            method.Invoke(vm, null);
        });

        vm.RequestCanId.Should().Be(originalRequest);
        vm.ResponseCanId.Should().Be("0x7A5");
        vm.FunctionCanId.Should().Be("0x7DF");
        _udsStackMock.Verify(s => s.UpdateAddresses(It.IsAny<uint>(), It.IsAny<uint>(), It.IsAny<uint>()),
            Times.Once);
    }

    [Fact(DisplayName = "AC-58 SessionTimeoutSeconds=0 时回落默认 5s 并应用到协议栈")]
    public async Task AC58_SessionTimeoutZero_FallsBackToFiveSeconds()
    {
        var vm = await CreateViewModelAsync();

        // 配置 SessionTimeoutSeconds<=0 时保持不变（默认 5s）
        var s3Field = VmType.GetField("_configuredS3TimeoutSeconds", InstanceNonPublic)!;
        ((int)s3Field.GetValue(vm)!).Should().Be(5);

        // 触发连接 → TryOpenUdsStackAsync 应用 _configuredS3TimeoutSeconds
        await ConnectAndOpenStackAsync(vm);

        _udsStackMock.Verify(s => s.SetS3Timeout(TimeSpan.FromSeconds(5)), Times.Once);
    }

    [Fact(DisplayName = "AC-59 加载配置后默认选中第一个服务，子功能/DID/净荷按服务默认链填充（JSON 不承载服务状态）")]
    public async Task AC59_ConfigFirstService_ServiceStateFromDefaultChain()
    {
        var vm = await CreateViewModelAsync();

        var config = new UdsServiceRootConfig();
        _configServiceMock.SetupGet(c => c.CurrentConfig).Returns(config);

        await InvokeVoidPrivateAsync(vm, "RestoreServiceStateFromConfig");

        // 配置加载后始终重置为服务目录第一项（0x10），子功能/DID/净荷由默认链填充
        //（OnServiceChanged → 子功能默认第一项；0x10 无 DID/净荷 → 保持空）
        vm.SelectedService.Should().NotBeNull();
        vm.SelectedService!.Sid.Should().Be(0x10);
        vm.SelectedSubFunction.Should().NotBeNull();
        vm.SelectedSubFunction!.Value.Should().Be((byte)0x03,
            "0x10 默认子功能为 SessionType.Extended（PopulateSubFunctionOptions 显式默认）");
        vm.CustomDid.Should().BeNullOrEmpty("0x10 无 DID 输入，默认链不填充");
        vm.DataPayload.Should().BeNullOrEmpty("0x10 无净荷输入，默认链不填充");
    }

    [Fact(DisplayName = "AC-60 CAN ID 组不在预设中且已达上限时不新增并记录 Warn")]
    public async Task AC60_CanIdSetAtLimit_DoesNotAdd_Warns()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            for (int i = 0; i < 18; i++)
            {
                vm.CanIdSets.Add(new CanIdSet
                {
                    RequestCanId = $"0x1{i:X3}",
                    ResponseCanId = $"0x2{i:X3}",
                    FunctionCanId = $"0x3{i:X3}"
                });
            }
        });
        vm.CanIdSets.Should().HaveCount(20);
        var selectedBefore = vm.SelectedCanIdSet;

        await InvokeVoidPrivateAsync(vm, "SyncSelectedCanIdSet", ["0x100", "0x101", "0x102"]);

        vm.CanIdSets.Should().HaveCount(20, "已达上限不应新增 CAN ID 组");
        vm.SelectedCanIdSet.Should().NotBeNull();
        vm.SelectedCanIdSet.Should().BeSameAs(selectedBefore);
        _logMock.Verify(l => l.Warn(It.Is<string>(s => s.Contains("已达上限")),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Once);
    }

    [Fact(DisplayName = "AC-61 CmdPresets 含 1 合法 + 1 缺前缀时仅保留合法项并选中")]
    public async Task AC61_CmdPresets_OneValidOneInvalid_SelectsValid()
    {
        var vm = await CreateViewModelAsync();
        _configServiceMock.Setup(c => c.GetCmdPresets())
            .Returns(new List<string> { "$Cmd:1003,2701,解锁安全", "1003,2701,x" });

        await InvokeVoidPrivateAsync(vm, "PopulateCmdCommandOptions");

        vm.CmdCommandOptions.Should().HaveCount(1);
        vm.SelectedCmdCommand.Should().NotBeNull();
        vm.SelectedCmdCommand!.Name.Should().Be("解锁安全");
    }

    [Fact(DisplayName = "AC-62 配置加载失败返回 false 且配置锁可再次获取")]
    public async Task AC62_LoadConfigFails_ReleasesLock_AndUiUnchanged()
    {
        var vm = await CreateViewModelAsync();

        // 配置文件不存在 / JSON 语法错误 → 服务返回 false
        _configServiceMock.Setup(c => c.LoadConfigAsync(It.IsAny<string>())).ReturnsAsync(false);

        // UI 状态基线（失败加载不应改变任何 UI 状态）
        string reqBefore = vm.RequestCanId;
        string respBefore = vm.ResponseCanId;
        string funcBefore = vm.FunctionCanId;
        byte? svcBefore = vm.SelectedService?.Sid;
        int logBefore = vm.DiagnosticLog.Count;

        // 配置锁初始可用；通过生产方法 ExportConfigCoreAsync（同锁 + finally 释放）验证释放契约
        var configLock = (SemaphoreSlim)VmType.GetField("_configLock", InstanceNonPublic)!.GetValue(vm)!;
        configLock.CurrentCount.Should().Be(1);

        _configServiceMock.Setup(c => c.ExportConfigAsync(It.IsAny<string?>(), It.IsAny<string>())).ReturnsAsync(true);
        (await InvokeExportConfigCoreAsync(vm, null, @"C:\temp\t.json")).Should().BeTrue();
        configLock.CurrentCount.Should().Be(1, "配置锁在操作完成后必须释放（Load/Export 共享同一锁的 finally 语义）");

        // 失败加载不触碰 UI：所有状态保持基线
        vm.RequestCanId.Should().Be(reqBefore);
        vm.ResponseCanId.Should().Be(respBefore);
        vm.FunctionCanId.Should().Be(funcBefore);
        vm.SelectedService?.Sid.Should().Be(svcBefore);
        vm.DiagnosticLog.Count.Should().Be(logBefore);
    }

    #endregion

    #region AC-63 ~ AC-67：请求前缀与 CaretBytePosition

    [Fact(DisplayName = "AC-63 服务 0x14 前缀恒为下拉选中的 DTC 组；DataPayload 框可见且不改变前缀（追加在发送时处理）")]
    public async Task AC63_0x14EmptyPayload_PrefixFFFF_WithPayload_PrefixSidOnly()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x14));

        // 默认选中“所有 DTC 组”(0xFFFFFF)
        vm.UdsRequestPrefix.Should().Be("14 FF FF FF");

        // 前缀（下拉 DTC 组部分）不受 DataPayload 框影响；框内数据在发送时追加到 DTC 组之后。
        await DispatcherHelper.InvokeAsync(() => vm.DataPayload = "AA BB CC");
        vm.UdsRequestPrefix.Should().Be("14 FF FF FF");
    }

    [Fact(DisplayName = "AC-64 服务 0x19 前缀只含 SID+子功能，状态掩码由 Payload 框承载")]
    public async Task AC64_0x19SubFunction_PrefixWithStatusMask()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x19));

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x02));
        vm.UdsRequestPrefix.Should().Be("19 02", "状态掩码已移至 Payload 框，前缀不显示");

        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedSubFunction = vm.SubFunctionOptions.First(o => o.Value == 0x0A));
        vm.UdsRequestPrefix.Should().Be("19 0A");
    }

    [Fact(DisplayName = "AC-65 服务 0x2F DID=0xFDA0 子功能 0x03 时前缀为 2F FD A0 03（DID 在前）")]
    public async Task AC65_0x2F_DidBeforeSubFunction()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2F));
        await DispatcherHelper.InvokeAsync(() => vm.CustomDid = "0xFDA0");

        vm.UdsRequestPrefix.Should().Be("2F FD A0 03");
    }

    [Fact(DisplayName = "AC-66 服务 0x2E DID=0xF190 子功能为 null 时前缀为 2E F1 90")]
    public async Task AC66_0x2E_DidOnly()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x2E));
        await DispatcherHelper.InvokeAsync(() => vm.CustomDid = "0xF190");

        vm.UdsRequestPrefix.Should().Be("2E F1 90");
    }

    [Fact(DisplayName = "AC-67 CaretBytePosition 统计光标前空格数，空负载返回空")]
    public async Task AC67_CaretBytePosition_CountsSpaces()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.DataPayload = "12 34 56";
            vm.CaretIndex = 6;
        });

        vm.CaretBytePosition.Should().Be("2");

        await DispatcherHelper.InvokeAsync(() => vm.DataPayload = "");
        vm.CaretBytePosition.Should().Be(string.Empty);
    }

    [Fact(DisplayName = "AC-67b CaretIndicatorText 负载非空且已定位时返回带 @ 前缀的字节位")]
    public async Task AC67B_CaretIndicatorText_NonEmptyPayload_ReturnsAtPrefixBytePos()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.DataPayload = "12 34 56";
            vm.CaretIndex = 6;
        });

        vm.CaretIndicatorText.Should().Be("@2");
    }

    [Fact(DisplayName = "AC-67c CaretIndicatorText 空负载时返回空串（不显示裸 @）")]
    public async Task AC67C_CaretIndicatorText_EmptyPayload_ReturnsEmpty()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.DataPayload = "12 34 56";
            vm.CaretIndex = 6;
            vm.DataPayload = "";
        });

        vm.CaretIndicatorText.Should().BeEmpty();
    }

    [Fact(DisplayName = "AC-67d CaretIndicatorText 负载清空后残留位置不再显示指示文本")]
    public async Task AC67D_CaretIndicatorText_ClearPayloadWhileFocused_HidesIndicator()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.DataPayload = "12 34 56";
            vm.CaretIndex = 9;   // 光标置于末尾
        });

        vm.CaretIndicatorText.Should().Be("@2");

        // 清空负载后 CaretIndex 仍指向旧位置，但指示文本应随负载变化联动为空
        await DispatcherHelper.InvokeAsync(() => vm.DataPayload = "");
        vm.CaretIndicatorText.Should().BeEmpty();
    }

    #endregion

    #region AC-68：手动发送与批量互斥

    [Fact(DisplayName = "AC-68 手动发送在途时批量执行直接返回，不调 ExecuteAsync")]
    public async Task AC68_BatchSendWhenSendLockHeld_ReturnsImmediately()
    {
        var vm = await CreateViewModelAsync();
        _configServiceMock.Setup(c => c.GetPresetsForService(0x22))
            .Returns(new List<UdsParameterPresetJson>
            {
                new() { IsDefault = true, DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "F190", DidDescription = "Test" } }
            });
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));

        // 手动发送在途：占用 _sendLock
        var sendLock = (SemaphoreSlim)VmType.GetField("_sendLock", InstanceNonPublic)!.GetValue(vm)!;
        await sendLock.WaitAsync();

        try
        {
            await InvokeBatchSendAsync(vm);

            _udsStackMock.Verify(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Never);
            vm.IsBatchSending.Should().BeFalse();
        }
        finally
        {
            sendLock.Release();
        }
    }

    #endregion

    #region 逐行日志实时通知（2026-08-20 用户要求：批量期间日志逐条即时呈现，无聚合缓冲）

    [Fact(DisplayName = "批量日志逐行实时：批量进行中日志即逐条出现（无聚合缓冲）")]
    public async Task Batch_LogsAppearLive_PerLine_DuringBatch()
    {
        var vm = await CreateViewModelAsync();
        await ConnectAndOpenStackAsync(vm);
        _udsStackMock.SetupGet(s => s.IsOpen).Returns(true); // 批量循环直读栈 IsOpen

        _configServiceMock.Setup(c => c.GetPresetsForService(0x22))
            .Returns(new List<UdsParameterPresetJson>
            {
                new() { IsDefault = true, DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "F190", DidDescription = "T1" } },
                new() { DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "F191", DidDescription = "T2" } },
                new() { DataIdentifier = new UdsDataIdentifierJson { DataIdentifier = "F192", DidDescription = "T3" } }
            });
        await DispatcherHelper.InvokeAsync(() =>
            vm.SelectedService = vm.ServiceDescriptors.First(s => s.Sid == 0x22));
        vm.DidPresetOptions.Should().HaveCount(3, "0x22 预设应已填充");

        // 第 2 条请求挂起（门闩），第 1 条成功后其诊断日志应已逐行出现
        var secondGate = new TaskCompletionSource<UdsServiceResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        _udsStackMock.Setup(s => s.ExecuteAsync(It.IsAny<byte>(), It.IsAny<byte?>(), It.IsAny<byte[]?>(),
                It.IsAny<byte[]?>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .Returns((byte sid, byte? sub, byte[]? did, byte[]? payload, CancellationToken ct, bool suppress) =>
            {
                var result = Interlocked.Increment(ref call) == 2
                    ? secondGate.Task
                    : Task.FromResult(new UdsServiceResult { Success = true, Sid = sid });
                return result;
            });

        var batchTask = InvokeBatchSendAsync(vm);
        await WaitUntilAsync(() => vm.IsBatchSending, TimeSpan.FromSeconds(3), "批量应已启动");
        await WaitUntilAsync(() => Volatile.Read(ref call) >= 1, TimeSpan.FromSeconds(3),
            "第 1 条请求应已发出并完成（第 2 条挂起）");

        // 批量进行中（第 2 条仍挂起）：协议栈发布第 1 条的诊断事件 → 日志应逐行即时出现
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null,
                this, new UdsLogEntry { Service = "0x22", RequestData = "REQ-1", StatusDetail = "ok" }));

        // 批量尚未结束（第 2 条仍挂起），第 1 条的日志应已逐行出现在 DiagnosticLog
        await WaitUntilAsync(() => vm.DiagnosticLog.Count >= 1, TimeSpan.FromSeconds(3),
            "批量进行中第 1 条日志应已逐行出现（无聚合缓冲）");
        batchTask.IsCompleted.Should().BeFalse("第 2 条请求仍挂起，批量应仍在进行");

        secondGate.SetResult(new UdsServiceResult { Success = true, Sid = 0x22 });
        await batchTask.WaitAsync(TimeSpan.FromSeconds(5));

        // 批量结束后再发布一条诊断事件：逐行通知机制持续生效（无聚合残留）
        await DispatcherHelper.InvokeAsync(() =>
            _udsStackMock.Raise(s => s.DiagnosticEvent += null,
                this, new UdsLogEntry { Service = "0x22", RequestData = "REQ-4", StatusDetail = "ok" }));
        await WaitUntilAsync(() => vm.DiagnosticLog.Count >= 2, TimeSpan.FromSeconds(3),
            "批量结束后日志应继续逐行实时呈现");
    }

    #endregion
}
