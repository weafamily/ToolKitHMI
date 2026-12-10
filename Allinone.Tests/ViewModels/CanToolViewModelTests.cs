using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.J1939;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Can;

namespace Allinone.Tests.ViewModels;

/// <summary>
/// CanToolViewModel 行为测试。
/// 通过 Mock <see cref="ICanServiceManager"/> 隔离硬件依赖,验证 VM 业务逻辑。
/// 使用 WpfDispatcherCollection 确保 Dispatcher 可用。
/// 涉及 <see cref="Globals.BatchObservableCollection{T}"/> 批量操作(如 ClearItemsBatch)的测试,
/// 必须通过 <see cref="DispatcherHelper.InvokeAsync"/> 在 UI 线程执行:BatchObservableCollection
/// 对非 UI 线程的修改经 BeginInvoke(DispatcherPriority.Background) 异步封送,直接操作会异步生效、
/// 断言时序不可控。
/// </summary>
[Collection("WpfDispatcher")]
public class CanToolViewModelTests
{
    private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
    private readonly Mock<ICanServiceManager> _canManagerMock = new(MockBehavior.Strict);

    /// <summary>
    /// 创建被测 VM,预设 Mock 的默认行为。
    /// 经 <see cref="DispatcherHelper.InvokeAsync"/> 在 UI 线程构造(与后续 VM 状态写入同线程,避免跨线程状态竞态)。
    /// </summary>
    private Task<CanToolViewModel> CreateViewModelAsync(
        IJ1939TransportReassembler? j1939Reassembler = null,
        ISystemPowerMonitor? powerMonitor = null) =>
        DispatcherHelper.InvokeAsync(() =>
        {
            _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.TOSUN);
            _canManagerMock.SetupGet(m => m.Capabilities).Returns(
                CanCapabilities.ClassicCan
                | CanCapabilities.CanFd
                | CanCapabilities.BitRateSwitch
                | CanCapabilities.ExtendedId
                | CanCapabilities.BusUsage
                | CanCapabilities.ErrorFrameCount);
            _canManagerMock.Setup(m => m.GetAvailableChannels())
                .Returns(new List<CanChannelInfo>
                {
                    new() { ChannelName = "CH0", ChannelValue = 0 }
                });
            _canManagerMock.Setup(m => m.GetBaudrates(false))
                .Returns(new List<CanBaudrateInfo>
                {
                    new(500000, "500K"),
                    new(250000, "250K")
                });
            _canManagerMock.Setup(m => m.GetBaudrates(true))
                .Returns(new List<CanBaudrateInfo>
                {
                    new(2000000, "2M")
                });
            _canManagerMock.Setup(m => m.AsyncSwitchHardware(It.IsAny<CanHardwareType>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            _canManagerMock.Setup(m => m.IsTosunMappingLoaded()).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
            _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));
            _canManagerMock.Setup(m => m.AsyncGetBusLoad(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(0.0);
            _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));
            _canManagerMock.Setup(m => m.AsyncGetLocalTxErrorCount(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(-1L);
            _canManagerMock.Setup(m => m.AsyncRefreshDiagnostics(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            // 阶段 4：周期发送已下沉驱动层
            _canManagerMock.Setup(m => m.AsyncStartCyclic(It.IsAny<CanMessage>(), It.IsAny<TimeSpan>()))
                .ReturnsAsync(true);
            _canManagerMock.Setup(m => m.AsyncStopCyclic(It.IsAny<int>()))
                .ReturnsAsync(true);
            _canManagerMock.Setup(m => m.IsCyclicActive(It.IsAny<int>()))
                .Returns(true);

            return new CanToolViewModel(_logMock.Object, _canManagerMock.Object,
                j1939Reassembler: j1939Reassembler, powerMonitor: powerMonitor);
        });

    #region 构造函数

    [Fact]
    public async Task DisconnectTimeout_ReleasesButton_NotHandle_AndRetryJoinsSameOperation()
    {
        var vm = await CreateViewModelAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>())).Returns(release.Task);
        _canManagerMock.Setup(m => m.GetCloseStatus(0)).Returns(new CanCloseSnapshot(
            CanHardwareType.KVASER, 0, 7, CanCloseStage.DrainingNativeCalls, TimeSpan.FromSeconds(3)));
        var toggle = typeof(CanToolViewModel).GetMethod("AsyncToggleBus",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        Task Toggle() => (Task)toggle.Invoke(vm, null)!;
        try
        {
            await DispatcherHelper.InvokeAsync(() => { vm.IsBusOn = true; });
            await (await DispatcherHelper.InvokeAsync<Task>(Toggle)).WaitAsync(TimeSpan.FromSeconds(8));
            var retry = await DispatcherHelper.InvokeAsync<Task>(() =>
            {
                vm.IsBusOn.Should().BeTrue();
                vm.ToggleBusCommand.CanExecute(null).Should().BeTrue();
                vm.DisconnectNotice.Should().Contain("关闭未确认").And.Contain("等待原生调用退出");
                vm.CanSendEnabled.Should().BeFalse();
                return Toggle();
            });
            release.SetResult();
            await retry.WaitAsync(TimeSpan.FromSeconds(3));
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.IsBusOn.Should().BeFalse();
                vm.DisconnectNotice.Should().BeEmpty();
            });
            _canManagerMock.Verify(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()), Times.Once);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public void Constructor_NullLog_ThrowsArgumentNullException()
    {
        var act = () => new CanToolViewModel(null!, _canManagerMock.Object);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("log");
    }

    [Fact]
    public void Constructor_NullCanManager_ThrowsArgumentNullException()
    {
        var act = () => new CanToolViewModel(_logMock.Object, null!);
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("canManager");
    }

    [Fact]
    public async Task Constructor_ValidArgs_InitializesMessagesCollection()
    {
        var vm = await CreateViewModelAsync();
        vm.Messages.Should().NotBeNull();
        vm.Messages.Should().BeEmpty();
    }

    #endregion

    #region 驱动类型选择

    [Fact]
    public async Task SelectedDriverType_SetTosun_IsTosunSelectedReturnsTrue()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        vm.IsTosunSelected.Should().BeTrue();
    }

    [Fact]
    public async Task SelectedDriverType_SetKvaser_IsTosunSelectedReturnsFalse()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "KVASER");
        vm.IsTosunSelected.Should().BeFalse();
    }

    [Fact]
    public async Task SelectedDriverType_SetTosun_TriggersHardwareSwitch()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");

        // 等待 AsyncSafeSwitchHardware 内部的异步切换完成
        await Task.Delay(100);

        _canManagerMock.Verify(m => m.AsyncSwitchHardware(CanHardwareType.TOSUN, default), Times.AtLeastOnce);
    }

    #endregion

    #region 通道与波特率

    [Fact]
    public async Task SelectedCanChannel_SetValue_TriggersDefaultBaudrateSelection()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");

        // P1-15：通道枚举已后台化——等待异步切换 + 后台枚举完成后再选中通道
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (vm.CanChannels.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        await DispatcherHelper.InvokeAsync(() =>
        {
            // 选中通道后应自动选中默认波特率(500K)
            vm.SelectedCanChannel = vm.CanChannels.FirstOrDefault();
        });

        vm.SelectedCanBaudrate.Should().NotBeNull();
        vm.SelectedCanBaudrate!.DisplayName.Should().Be("500K");
    }

    #endregion

    #region 命令可用性

    [Fact]
    public async Task ToggleBusCommand_NoDriverSelected_CannotExecute()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "");
        vm.ToggleBusCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task ToggleBusCommand_DriverAndChannelAndBaudrate_CanExecute()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SelectedDriverType = "TOSUN";
            vm.SelectedCanChannel = vm.CanChannels.FirstOrDefault();
            vm.SelectedCanBaudrate = vm.CanBaudrates.FirstOrDefault();
        });

        // 等待硬件切换完成
        await Task.Delay(100);

        vm.ToggleBusCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task OpenTMasterCommand_BusOn_CannotExecuteAndGuardBlocksGui()
    {
        // 回归：总线运行中打开映射窗口会改变 server 映射，使在跑连接与映射失配
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        await Task.Delay(100);
        vm.OpenTMasterCommand.CanExecute(null).Should().BeTrue("TOSUN + 总线关闭时应可用");

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        vm.OpenTMasterCommand.CanExecute(null).Should().BeFalse("总线运行中必须禁用（与其余工具栏配置控件一致）");

        // 命令内部兜底守卫：命令被程序化调用时也不得打开 GUI
        await DispatcherHelper.InvokeAsync(() => vm.OpenTMasterCommand.Execute(null));
        await Task.Delay(100);
        _canManagerMock.Verify(m => m.AsyncOpenTosunGui(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RefreshTosunMappingsCommand_BusOn_CannotExecuteAndGuardSkipsRefresh()
    {
        // 回归：连接态刷新映射会覆盖 _cachedChannels 并经 AsyncRefreshChannels 重建通道列表，
        // 使显示通道/波特率/发送通道与硬件实际连接脱钩
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        await Task.Delay(100);
        vm.RefreshTosunMappingsCommand.CanExecute(null).Should().BeTrue("TOSUN + 总线关闭时应可用");

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        vm.RefreshTosunMappingsCommand.CanExecute(null).Should().BeFalse("总线运行中必须禁用");

        await DispatcherHelper.InvokeAsync(() => vm.RefreshTosunMappingsCommand.Execute(null));
        await Task.Delay(100);
        _canManagerMock.Verify(m => m.RefreshTosunMappings(), Times.Never,
            "连接态不得重读 server 映射覆盖缓存");
    }

    [Fact]
    public async Task TosunToolsCommands_KvaserSelected_CannotExecute()
    {
        // 两个按钮仅在 TOSUN 驱动下可见，CanExecute 同步收敛（非 TOSUN 一律不可用）
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "KVASER");
        await Task.Delay(100);

        vm.IsTosunSelected.Should().BeFalse();
        vm.OpenTMasterCommand.CanExecute(null).Should().BeFalse();
        vm.RefreshTosunMappingsCommand.CanExecute(null).Should().BeFalse();
    }

    #endregion

    #region 帧类型切换与 DLC

    [Fact]
    public async Task SendFrameFormat_SetToFD_RegeneratesDlcOptionsWith15()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SendFrameFormat = CanFrameFormat.CANFD);
        vm.DlcOptions.Should().HaveCount(16);  // 0-15
        vm.DlcOptions.Last().Should().Be("15");
    }

    [Fact]
    public async Task SendFrameFormat_SetToSTD_RegeneratesDlcOptionsWith8()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            // 先切到 FD,再切回 STD
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendFrameFormat = CanFrameFormat.CAN;
        });
        vm.DlcOptions.Should().HaveCount(9);  // 0-8
        vm.DlcOptions.Last().Should().Be("8");
    }

    [Fact]
    public async Task SendFrameFormat_SetToSTD_WhenDlcGreaterThan8_ResetsTo8()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendDlc = "15";
            vm.SendFrameFormat = CanFrameFormat.CAN;
        });
        vm.SendDlc.Should().Be("8");
    }

    [Fact]
    public async Task SendDlc_SetTo8_UpdatesDefaultDataTo8Bytes()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            // 清空已有数据 → RefreshDefaultData 走预设模板补位路径；
            // 初始 SendDlc 已为 "8"（SetProperty 相同值不触发），故先变更为 "7" 再设回 "8"
            vm.SendData = string.Empty;
            vm.SendDlc = "7";
            vm.SendDlc = "8";
        });
        vm.SendData.Should().Be("00 40 3F 00 00 00 00 00", "扩长补位使用 PresetDefaultData 预设模板而非全 0");
    }

    [Fact]
    public async Task SendDlc_SetTo15_CanFd_Generates64BytesData()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendDlc = "15";
        });
        var parts = vm.SendData.Split(' ');
        parts.Should().HaveCount(64);
    }

    #endregion

    #region 扩展帧（Ext ID 显式标志）

    [Fact]
    public async Task SendIsExtended_Default_IsFalse()
    {
        var vm = await CreateViewModelAsync();
        vm.SendIsExtended.Should().BeFalse();
    }

    [Fact]
    public async Task SendId_SetBeyondStandardRange_AutoSwitchesToExtended()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SendId = "0x800");
        vm.SendIsExtended.Should().BeTrue("ID 超出 0x7FF 时自动切到扩展帧");
    }

    [Fact]
    public async Task SendIsExtended_UncheckWhenIdBeyondStandardRange_IsRejected()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendId = "0x800";   // 自动切扩展
            vm.SendIsExtended = false;
        });
        vm.SendIsExtended.Should().BeTrue("标准帧不允许 ID > 0x7FF，取消勾选应被拒绝");
    }

    [Fact]
    public async Task SendIsExtended_LowIdExtendedFrame_IsAllowed()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SendIsExtended = true);
        vm.SendIsExtended.Should().BeTrue("低 ID 也可使用 29 位扩展帧");
        vm.SendId.Should().Be("0x400");
    }

    [Fact]
    public async Task BusConfigText_ReflectsSendIsExtended()
    {
        var vm = await CreateViewModelAsync();
        vm.BusConfigText.Should().Contain("Standard Frame");

        await DispatcherHelper.InvokeAsync(() => vm.SendIsExtended = true);
        vm.BusConfigText.Should().Contain("Extended Frame");

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendId = "0x123";
            vm.SendIsExtended = false;
        });
        vm.BusConfigText.Should().Contain("Standard Frame");
    }

    [Fact]
    public async Task IsExtFrameEditable_LocksWhileBusOn()
    {
        var vm = await CreateViewModelAsync();
        vm.IsExtFrameEditable.Should().BeTrue("总线未运行时允许切换扩展帧标志");

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        vm.IsExtFrameEditable.Should().BeFalse(
            "Bus On 后 IsExtFrame 必须禁用（与 Canfd/Brs 等工具栏配置一致）");

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = false);
        vm.IsExtFrameEditable.Should().BeTrue("Bus Off 后恢复可编辑");
    }

    [Fact]
    public async Task SendMessage_UsesCheckedFrameSettings()
    {
        var vm = await CreateViewModelAsync();
        CanMessage? sent = null;
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => sent = msg)
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.CanfdSupported = true;              // 自动选中 2M（BRS 不再联动）
            vm.BrsEnabled = true;                  // BRS 需显式开启
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendIsExtended = true;              // 低 ID 也允许扩展帧
            vm.IsBusOn = true;

            // 周期 tick 与手动发送共用 AsyncSendMessage：按当前勾选状态组帧
            var sendTask = (Task<bool>)typeof(CanToolViewModel)
                .GetMethod("AsyncSendMessage",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(vm, null)!;
            await sendTask;
        });

        sent.Should().NotBeNull("勾选 Canfd/IsExtFrame 后应实际调用驱动发送");
        sent!.IsCanFd.Should().BeTrue("Canfd 勾选 + FD 帧类型 → 按 CAN FD 报文发送");
        sent.IsExtended.Should().BeTrue("IsExtFrame 勾选 → 发送 29 位扩展帧");
        sent.BitRateSwitch.Should().BeTrue("Brs 勾选 → 携带比特率切换标志");
    }

    [Fact]
    public async Task BrsCheckbox_EnabledOnlyWhenFrameFormatIsCanFd()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.BrsEnabled = true;

            vm.SendFrameFormat = CanFrameFormat.CAN;
            vm.IsBrsEnabled.Should().BeFalse("经典帧没有 BRS 位，BRS 应禁用");
            vm.BrsEnabled.Should().BeFalse("切到经典 CAN 应强制清除 BRS");

            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.IsBrsEnabled.Should().BeTrue("CAN FD 帧才允许选择 BRS");
            vm.BrsEnabled.Should().BeFalse("清除后切回 FD 不自动恢复，需用户显式勾选");
        });
    }

    /// <summary>
    /// P2-3：结构化总线错误应更新状态栏文本（原始枚举 Kind/Subtype + 来源标注），
    /// 驱动未细化时追加 (inferred)，不得归因为本节点 ACK 失败；
    /// 且状态栏更新经 Background 优先级封送（不阻塞接收回调）。
    /// </summary>
    [Fact]
    public async Task BusError_UpdatesLastBusErrorText()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            _canManagerMock.Raise(m => m.BusError += null, vm,
                new CanBusError(0, 1, CanBusErrorKind.ErrorFrame, 0x1,
                    ErrorFrameKind: CanErrorFrameKind.Crc,
                    Snapshot: new CanControllerSnapshot(CanBusState.ErrorActive, 0, 0, 0, 0x8))));

        await Task.Delay(100); // 等待 Background 优先级的 UI 更新落地

        vm.LastBusErrorText.Should().Be("ErrorFrame/Crc [对端]");

        await DispatcherHelper.InvokeAsync(() =>
            _canManagerMock.Raise(m => m.BusError += null, vm,
                new CanBusError(0, 2, CanBusErrorKind.ErrorFrame, 0x2,
                    ErrorFrameKind: CanErrorFrameKind.Ack, IsTransmitError: true)));

        await Task.Delay(300); // 越过 200ms UI 限频窗口

        vm.LastBusErrorText.Should().Be("ErrorFrame/Ack [本节点TX]");

        await DispatcherHelper.InvokeAsync(() =>
            _canManagerMock.Raise(m => m.BusError += null, vm,
                new CanBusError(0, 3, CanBusErrorKind.ErrorFrame, 0x20,
                    ErrorFrameKind: CanErrorFrameKind.Other, SubtypeInferred: true)));

        await Task.Delay(300);

        vm.LastBusErrorText.Should().Be("ErrorFrame/Other(inferred) [方向未定]",
            "驱动不提供方向时不得把未知方向显示为 RX");

        await DispatcherHelper.InvokeAsync(() =>
            _canManagerMock.Raise(m => m.BusError += null, vm,
                new CanBusError(0, 4, CanBusErrorKind.Restart, 0x8)));

        await Task.Delay(300);

        vm.LastBusErrorText.Should().Be("Restart [本节点]");
        vm.GetRecentBusErrors().Should().HaveCount(4);
        vm.GetRecentBusErrors()[^1].Kind.Should().Be(CanBusErrorKind.Restart);
    }

    [Fact]
    public async Task BusError_InferredErrorFrame_ShowsTxDirection()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
            _canManagerMock.Raise(m => m.BusError += null, vm,
                new CanBusError(0, 1, CanBusErrorKind.ErrorFrame, 0x81,
                    ErrorFrameKind: CanErrorFrameKind.Other,
                    IsTransmitError: true,
                    SubtypeInferred: true)));

        await Task.Delay(100);

        vm.LastBusErrorText.Should().Be("ErrorFrame/Other(inferred) [本节点TX]",
            "子类型未细分但方向已由错误码确证时必须保留本节点TX");
    }

    #endregion

    #region 数据输入栅格（AC-66~AC-69）

    [Fact]
    public async Task SendDataRows_DefaultState_Is8x8WithIndexAndActiveFlags()
    {
        var vm = await CreateViewModelAsync();

        vm.SendDataRows.Should().HaveCount(8, "栅格固定 8 行（每行 8 字节）");
        vm.SendDataRows.Should().AllSatisfy(row => row.Cells.Should().HaveCount(8));

        for (var row = 0; row < vm.SendDataRows.Count; row++)
        {
            for (var col = 0; col < 8; col++)
            {
                var cell = vm.SendDataRows[row].Cells[col];
                cell.Index.Should().Be(row * 8 + col, "格子下标必须等于 row*8+col（发送链路字节序）");
                cell.IsActive.Should().Be(row == 0, "DLC 8 时仅首行（Byte 00-07）可编辑");
            }
        }

        var firstRowValues = vm.SendDataRows[0].Cells.Select(c => c.Value).ToArray();
        firstRowValues.Should().Equal(
            new[] { "00", "40", "3F", "00", "00", "00", "00", "00" },
            "默认模板应与 PresetDefaultData 一致");
        vm.SendDataRows[0].Header.Should().Be("Byte 00-07");
        vm.SendDataRows[7].Header.Should().Be("Byte 56-63");
    }

    [Fact]
    public async Task DataCell_Edit_IncrementallyWritesBackSendData()
    {
        var vm = await CreateViewModelAsync();
        var rowCountBefore = vm.SendDataRows.Count;

        await DispatcherHelper.InvokeAsync(() => vm.SendDataRows[0].Cells[2].Value = "AA");

        vm.SendData.Should().Be("00 40 AA 00 00 00 00 00", "单格编辑应增量回写 SendData 对应字节");
        vm.SendDataRows.Should().HaveCount(rowCountBefore, "增量回写不得触发栅格全量重建");
        vm.SendDataRows[0].Cells[2].Value.Should().Be("AA");
    }

    [Fact]
    public async Task SendDlc_ExpandToFd15_PreservesExistingAndFillsTemplate()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendData = "11 22 33 44 55 66 77 88";
            vm.SendDlc = "15";   // FD 编码 → 64 字节
        });

        var bytes = vm.SendData.Split(' ');
        bytes.Should().HaveCount(64, "FD DLC 15 映射为 64 字节");
        bytes.Take(8).Should().Equal(
            new[] { "11", "22", "33", "44", "55", "66", "77", "88" },
            "扩长必须保留已有字节");
        bytes.Skip(8).Should().OnlyContain(b => b == "00", "超出模板长度的新增字节补 0x00");
        vm.SendDataRows.Should().AllSatisfy(row => row.Cells.Should().AllSatisfy(c => c.IsActive.Should().BeTrue()));
    }

    [Fact]
    public async Task SendDlc_ShrinkBackTo8_TruncatesToFirstBytes()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.SendFrameFormat = CanFrameFormat.CANFD;
            vm.SendData = "11 22 33 44 55 66 77 88";
            vm.SendDlc = "15";
            vm.SendDlc = "8";
        });

        vm.SendData.Should().Be("11 22 33 44 55 66 77 88", "截短仅保留前 N 字节");
        vm.SendDataRows[1].Cells.Should().AllSatisfy(c => c.IsActive.Should().BeFalse());
    }

    #endregion

    #region 错误帧计数（AC-70~AC-72）

    [Fact]
    public async Task QueryErrorFrameCount_Success_UpdatesText()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(5L, CanErrorFrameCountSource.Statistics));

        Task? queryTask = null;
        await DispatcherHelper.InvokeAsync(() => { queryTask = InvokeQueryErrorFrameCountAsync(vm, 0); });
        await queryTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => vm.ErrorFrameCount == 5, TimeSpan.FromSeconds(5));

        vm.ErrorFrameText.Should().Be("5 / --");
        _canManagerMock.Verify(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task QueryErrorFrameCount_EventReportingSuppressed_ShowsUnavailableHint()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(
                5L, CanErrorFrameCountSource.Statistics, EventReportingSuppressed: true));

        Task? queryTask = null;
        await DispatcherHelper.InvokeAsync(() => { queryTask = InvokeQueryErrorFrameCountAsync(vm, 0); });
        await queryTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => vm.ErrorFrameCount == 5, TimeSpan.FromSeconds(5));

        vm.LastBusErrorText.Should().Be("驱动未提供错误帧条目",
            "上报开关失败时计数仍可用但没有事件明细，必须说明原因");
    }

    [Fact]
    public async Task QueryErrorFrameCount_EstimatedSource_AppendsEstimateMarker()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(7L, CanErrorFrameCountSource.Estimated));

        Task? queryTask = null;
        await DispatcherHelper.InvokeAsync(() => { queryTask = InvokeQueryErrorFrameCountAsync(vm, 0); });
        await queryTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => vm.ErrorFrameCount == 7, TimeSpan.FromSeconds(5));

        vm.ErrorFrameText.Should().Be("7 (估算) / --",
            "统计不可用回退回调事件时必须标注估算口径，避免与官方统计混淆");
    }

    [Fact]
    public async Task QueryErrorFrameCount_Throws_DegradesToPlaceholder()
    {
        var vm = await CreateViewModelAsync();

        // 先成功查询一次（ErrorFrameCount 从 -1 变为 5），确保后续降级是真实状态回退而非初始值
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(5L, CanErrorFrameCountSource.Statistics));
        Task? queryTask = null;
        await DispatcherHelper.InvokeAsync(() => { queryTask = InvokeQueryErrorFrameCountAsync(vm, 0); });
        await queryTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => vm.ErrorFrameCount == 5, TimeSpan.FromSeconds(5));

        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("驱动句柄异常"));
        await DispatcherHelper.InvokeAsync(() => { queryTask = InvokeQueryErrorFrameCountAsync(vm, 0); });
        await queryTask!.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForAsync(() => vm.ErrorFrameCount == -1, TimeSpan.FromSeconds(5));

        vm.ErrorFrameText.Should().Be("--", "查询失败按不支持处理，显示占位符");
    }

    [Fact]
    public async Task StopStatisticsTimer_ResetsErrorFrameCount()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(3L, CanErrorFrameCountSource.Statistics));
        await DispatcherHelper.InvokeAsync(async () => await InvokeQueryErrorFrameCountAsync(vm, 0));
        await WaitForAsync(() => vm.ErrorFrameCount == 3, TimeSpan.FromSeconds(5));

        await DispatcherHelper.InvokeAsync(() => InvokeStopStatisticsTimer(vm));

        vm.ErrorFrameCount.Should().Be(-1, "统计停止后错误帧计数须复位为占位态");
        vm.ErrorFrameText.Should().Be("--");
    }

    /// <summary>通过反射调用私有 AsyncQueryErrorFrameCount（返回 Task）。</summary>
    private static Task InvokeQueryErrorFrameCountAsync(CanToolViewModel vm, int channel)
    {
        var method = typeof(CanToolViewModel).GetMethod("AsyncQueryErrorFrameCount",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task)method.Invoke(vm, new object[] { channel })!;
    }

    /// <summary>通过反射调用私有 StopStatisticsTimer。</summary>
    private static void InvokeStopStatisticsTimer(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("StopStatisticsTimer",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(vm, null);
    }

    #endregion

    #region OnNavigatedFrom(性能优化§五验证)

    [Fact]
    public async Task OnNavigatedFrom_WhenBusOff_ClearsMessageBuffer()
    {
        var vm = await CreateViewModelAsync();
        // 必须在 UI 线程执行:Messages.ClearItemsBatch() 内部使用 Dispatcher.Invoke
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Messages.Add(new CanMessageModel { Identifier = "0x100" });
            vm.Messages.Add(new CanMessageModel { Identifier = "0x200" });
            vm.IsBusOn = false;

            var navCtx = CreateNavigationContext();
            vm.OnNavigatedFrom(navCtx);
        });

        vm.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task OnNavigatedFrom_WhenBusOn_PreservesMessageBuffer()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Messages.Add(new CanMessageModel { Identifier = "0x100" });
            vm.IsBusOn = true;

            var navCtx = CreateNavigationContext();
            vm.OnNavigatedFrom(navCtx);
        });

        // 总线开启时不应清空(用户切回时可继续查看历史)
        vm.Messages.Should().HaveCount(1);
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
        var result = await DispatcherHelper.InvokeAsync(() =>
            vm.IsNavigationTarget(CreateNavigationContext()));
        result.Should().BeTrue();
    }

    [Fact]
    public async Task OnNavigatedTo_DoesNotThrow()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateNavigationContext()));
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
    public async Task Destroy_ClearsMessages()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Messages.Add(new CanMessageModel { Identifier = "0x100" });
            vm.Destroy();
        });

        vm.Messages.Should().BeEmpty();
    }

    #endregion

    #region J1939 TP 重组统计

    [Fact]
    public async Task J1939Reassembler_SessionStartAndEnd_ResetsSessions()
    {
        var reassembler = new FakeJ1939Reassembler();
        var vm = await CreateViewModelAsync(reassembler);
        var attach = typeof(CanToolViewModel).GetMethod("AttachMessageObserver",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var detach = typeof(CanToolViewModel).GetMethod("DetachMessageObserver",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        // 总线开启：清空上一次会话的重组状态
        await DispatcherHelper.InvokeAsync(() => attach.Invoke(vm, null));
        reassembler.ResetCalls.Should().Be(1);

        // 总线关闭：再次清空，避免残留进行中会话
        await DispatcherHelper.InvokeAsync(() => detach.Invoke(vm, null));
        reassembler.ResetCalls.Should().Be(2);
    }

    /// <summary>测试用 J1939 重组器：计数可注入，Reset 记录调用次数并归零。</summary>
    private sealed class FakeJ1939Reassembler : IJ1939TransportReassembler
    {
        public long CompletedCount { get; set; }

        public long AbortedCount { get; set; }

        public int ActiveSessionCount { get; set; }

        public int ResetCalls { get; private set; }

        public int MaintainCalls { get; private set; }

        public void Maintain(long nowUnixUs) => MaintainCalls++;

        public bool TryProcess(CanMessage message, out J1939Message? completed)
        {
            completed = null;
            return false;
        }

        public void Reset()
        {
            ResetCalls++;
            CompletedCount = 0;
            AbortedCount = 0;
            ActiveSessionCount = 0;
        }
    }

    #endregion

    #region 辅助方法

    /// <summary>
    /// 创建测试用 NavigationContext。
    /// 注意:Uri 必须使用相对路径且不含 "://"(否则被识别为绝对 URI 抛 UriFormatException)。
    /// </summary>
    private static NavigationContext CreateNavigationContext() =>
        new(new Mock<IRegionNavigationService>().Object,
            new Uri("test", UriKind.Relative));

    #endregion

    #region 消息合并线程归属（P1-3 回归）

    [Fact]
    public async Task FlushMessages_CanceledBatch_DoesNotBlockOrPolluteNextSession()
    {
        var vm = await CreateViewModelAsync();
        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var enqueue = typeof(CanToolViewModel).GetMethod("EnqueueMessage", flags)!;
        var flush = typeof(CanToolViewModel).GetMethod("AsyncFlushMessages", flags)!;
        var session = typeof(CanToolViewModel).GetField("_receiveCts", flags)!;
        using var old = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        old.Cancel();
        Task Batch(string key)
        {
            enqueue.Invoke(vm, [MakeModel(key)]);
            return (Task)flush.Invoke(vm, null)!;
        }
        await (await DispatcherHelper.InvokeAsync<Task>(() =>
        {
            session.SetValue(vm, old);
            return Batch("previous");
        })).WaitAsync(TimeSpan.FromSeconds(5));
        await (await DispatcherHelper.InvokeAsync<Task>(() =>
        {
            session.SetValue(vm, current);
            return Batch("current");
        })).WaitAsync(TimeSpan.FromSeconds(5));
        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Messages.Should().ContainSingle().Which.MergeKey.Should().Be("current");
            session.SetValue(vm, null);
        });
    }

    [Fact]
    public async Task FlushMessages_MergesDuplicates_AccumulatesCount_OnUiThread()
    {
        var vm = await CreateViewModelAsync();
        var enqueue = typeof(CanToolViewModel).GetMethod("EnqueueMessage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var flush = typeof(CanToolViewModel).GetMethod("FlushMessages",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        await DispatcherHelper.InvokeAsync(() =>
        {
            enqueue.Invoke(vm, new object[] { MakeModel("1|0x100|Tx") });
            enqueue.Invoke(vm, new object[] { MakeModel("1|0x100|Tx") });   // 同 MergeKey → 合并计数
            enqueue.Invoke(vm, new object[] { MakeModel("2|0x200|Tx") });   // 不同 MergeKey → 新增
            flush.Invoke(vm, null);
        });

        // 等待后台合并决策 + UI 续体完成
        await Task.Delay(300);

        vm.Messages.Should().HaveCount(2, "两个不同 MergeKey 的消息应各保留一条");
        var merged = vm.Messages.First(m => m.MergeKey == "1|0x100|Tx");
        merged.Count.Should().Be(2, "同 MergeKey 的报文应合并并累加计数");
        vm.Messages.First(m => m.MergeKey == "2|0x200|Tx").Count.Should().Be(1);
    }

    [Fact]
    public async Task ClearMessagesCommand_RemovesAllRows()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.Messages.Add(MakeModel("a|0x100|Tx"));
            vm.Messages.Add(MakeModel("b|0x200|Tx"));

            vm.ClearMessagesCommand.Execute(null);
        });

        vm.Messages.Should().BeEmpty("清空报文应移除全部行");
    }

    [Fact]
    public async Task ToggleRecordingCommand_RequiresBusOn()
    {
        var vm = await CreateViewModelAsync();

        vm.ToggleRecordingCommand.CanExecute(null).Should().BeFalse("总线关闭时不允许开始录制");

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        vm.ToggleRecordingCommand.CanExecute(null).Should().BeTrue("总线开启后允许开始录制");
    }

    private static CanMessageModel MakeModel(string mergeKey) => new()
    {
        MergeKey = mergeKey,
        Identifier = "0x100",
        Count = 0,
        RawData = "01 02",
        Timestamp = "00:00:00.000",
        FrameFormatDisplay = "CAN",
        IdFormat = Allinone.Services.Can.Common.CanIdFormat.Standard,
        BrsDisplay = "",
    };

    #endregion

    #region 通道故障（P1-1 回归）

    [Fact]
    public async Task ChannelFaulted_StopsStatisticsTimer()
    {
        var vm = await CreateViewModelAsync();

        // 反射启动总线统计计时器 + 注册内部观察者（模拟总线开启后的状态）
        var startMethod = typeof(CanToolViewModel).GetMethod("StartStatisticsTimer",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        startMethod.Invoke(vm, null);
        var attachMethod = typeof(CanToolViewModel).GetMethod("AttachMessageObserver",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        attachMethod.Invoke(vm, null);

        var timerField = typeof(CanToolViewModel).GetField("_statisticsTimer",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        timerField.GetValue(vm).Should().NotBeNull("总线开启后统计计时器应运行");

        // 取内部匿名观察者并触发 Faulted 通道状态回调（经 Dispatcher 封送）
        var observerField = typeof(CanToolViewModel).GetField("_observer",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var observer = (ICanMessageObserver)observerField.GetValue(vm)!;
        await DispatcherHelper.InvokeAsync(() =>
            observer.OnChannelStatusChanged(this,
                new ChannelStatusInfo(0, ChannelConnectionState.Faulted, "模拟总线故障")));
        await Task.Delay(100);

        // P1-1：Faulted 分支必须停止统计计时器（与正常断开路径对称，防泄漏）
        timerField.GetValue(vm).Should().BeNull("通道故障后统计计时器必须停止（P1-1）");
    }

    #endregion

    #region 总线负载率

    [Fact]
    public async Task BusLoad_InitialValue_ShowsPlaceholder()
    {
        var vm = await CreateViewModelAsync();
        vm.BusLoad.Should().Be(-1, "未连接时负载率应处于不支持态");
        vm.BusLoadText.Should().Be("--");
    }

    [Fact]
    public async Task BusLoad_SetValidValue_BusLoadTextFormatsOneDecimal()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.BusLoad = 45.67);
        vm.BusLoadText.Should().Be("45.7", "有效负载率应格式化为一位小数（单位 % 固定在视图层）");
    }

    [Fact]
    public async Task BusLoad_SetUnsupportedValue_BusLoadTextShowsPlaceholder()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.BusLoad = 12.5);
        await DispatcherHelper.InvokeAsync(() => vm.BusLoad = -1);
        vm.BusLoadText.Should().Be("--", "负载率降级为 -1 后应显示占位符");
    }

    #endregion

    #region 周期发送（P0-2 回归）

    [Fact]
    public async Task PeriodicSend_StartStopRace_NoException_AndStateConsistent()
    {
        var vm = await CreateViewModelAsync();
        // 慢速发送 mock 放大竞态窗口：AsyncSendMessage 进行中触发 StopPeriodic →
        // 旧实现（循环读字段 _periodicTimer!）会 NRE，新实现（PeriodicLoopRunner 局部引用）必须安全。
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .Returns((CanMessage _, CanSendOptions _, CancellationToken _) =>
                Task.Run(async () => { await Task.Delay(30); return true; }));

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.IsBusOn = true;
            vm.SendPeriod = "5";
            vm.SendData = "11 22 33 44 55 66 77 88";

            for (int i = 0; i < 10; i++)
            {
                await InvokeStartPeriodicAsync(vm);
                InvokeStopPeriodic(vm);
            }
        });

        vm.IsPeriodicRunning.Should().BeFalse();
    }

    [Fact]
    public async Task PeriodicSend_TooShortPeriod_ResetsTo10ms()
    {
        // 周期下限 10ms（e1d7851 起）：0x320 等周期帧在实车为 10/20ms，
        // 仅拦截 1ms 这类无实际总线意义的节拍；10/20ms 预设直接生效。
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.IsBusOn = true;
            vm.SendPeriod = "1";  // 低于下限
            vm.SendData = "11 22 33 44 55 66 77 88";

            await InvokeStartPeriodicAsync(vm);
        });

        vm.SendPeriod.Should().Be("10", "低于 10ms 的周期必须重置为 10ms");
        vm.IsPeriodicRunning.Should().BeTrue();
        InvokeStopPeriodic(vm);
    }

    [Fact]
    public async Task PeriodicSend_StartTwice_RestartsCleanly()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.IsBusOn = true;
            vm.SendPeriod = "5";
            vm.SendData = "11 22 33 44 55 66 77 88";

            // 连续两次启动（AsyncStartPeriodic 内部先停旧循环），不得抛异常
            await InvokeStartPeriodicAsync(vm);
            await InvokeStartPeriodicAsync(vm);
            vm.IsPeriodicRunning.Should().BeTrue();

            InvokeStopPeriodic(vm);
        });

        vm.IsPeriodicRunning.Should().BeFalse();
    }

    [Fact]
    public async Task PeriodicSend_BrsChange_RestartsCyclicTask()
    {
        // 运行中改 BRS 必须重启驱动层周期任务（周期任务持有组帧快照），
        // 否则新 BRS 不会作用到后续周期帧。
        var vm = await CreateViewModelAsync();
        int starts = 0;
        int stops = 0;
        _canManagerMock.Setup(m => m.AsyncStartCyclic(It.IsAny<CanMessage>(), It.IsAny<TimeSpan>()))
            .Callback(() => Interlocked.Increment(ref starts))
            .ReturnsAsync(true);
        _canManagerMock.Setup(m => m.AsyncStopCyclic(It.IsAny<int>()))
            .Callback(() => Interlocked.Increment(ref stops))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.IsBusOn = true;
            vm.SendPeriod = "10";
            vm.SendData = "11 22 33 44 55 66 77 88";
            await InvokeStartPeriodicAsync(vm);
        });

        vm.IsPeriodicRunning.Should().BeTrue();
        starts.Should().Be(1, "首次启动应只启动一次周期任务");

        await DispatcherHelper.InvokeAsync(() => vm.BrsEnabled = true);
        await Task.Delay(300); // 等待 fire-and-forget 的重启流程完成

        stops.Should().BeGreaterThanOrEqualTo(1, "运行中改 BRS 应先停止旧周期任务");
        starts.Should().BeGreaterThanOrEqualTo(2, "停止后应按新 BRS 配置重启周期任务");
        vm.IsPeriodicRunning.Should().BeTrue();

        InvokeStopPeriodic(vm);
    }

    [Fact]
    public async Task SendMode_CannotSwitchToSingleWhilePeriodicRunning()
    {
        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(async () =>
        {
            vm.IsBusOn = true;
            vm.SendPeriod = "10";
            vm.SendData = "11 22 33 44 55 66 77 88";

            await InvokeStartPeriodicAsync(vm);
            vm.IsPeriodicRunning.Should().BeTrue();
            vm.CanSelectSingleMode.Should().BeFalse("周期运行中必须禁止切换单次发送");

            vm.SendMode = CanSendMode.Single;
            vm.SendMode.Should().Be(CanSendMode.Period, "运行中的模式切换必须被拒绝");
            vm.IsSingleSendMode.Should().BeFalse();
            vm.IsPeriodicSendMode.Should().BeTrue();

            InvokeStopPeriodic(vm);
            vm.CanSelectSingleMode.Should().BeTrue();

            vm.SendMode = CanSendMode.Single;
            vm.SendMode.Should().Be(CanSendMode.Single, "停止周期后允许切回单次发送");
        });
    }

    /// <summary>通过反射调用私有 AsyncStartPeriodic（返回 Task）。</summary>
    private static Task InvokeStartPeriodicAsync(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("AsyncStartPeriodic",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task)method.Invoke(vm, null)!;
    }

    /// <summary>通过反射调用私有 StopPeriodic。</summary>
    private static void InvokeStopPeriodic(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("StopPeriodic",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        method.Invoke(vm, null);
    }

    /// <summary>通过反射调用私有 AsyncSendMessage（返回 Task&lt;bool&gt;）。</summary>
    private static Task<bool> InvokeSendMessageAsync(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("AsyncSendMessage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task<bool>)method.Invoke(vm, null)!;
    }

    #region R-01/R-03/R-04 回归

    [Fact]
    public async Task SendEnabled_RequiresParsableCanId()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.IsBusOn = true;
            vm.SendChannel = 0;
            vm.SendDlc = "8";

            vm.SendId = "";
            vm.CanSendEnabled.Should().BeFalse("空 CanId 不能当作 0x000 发送");
            vm.SendCommand.CanExecute(null).Should().BeFalse();

            vm.SendId = "XYZ";
            vm.CanSendEnabled.Should().BeFalse("非法十六进制不能静默归 0 后发送");
            vm.SendCommand.CanExecute(null).Should().BeFalse();

            vm.SendId = "0";
            vm.CanSendEnabled.Should().BeTrue("合法 ID 0x000 应允许发送");

            vm.SendId = "0x7FF";
            vm.CanSendEnabled.Should().BeTrue();
        });
    }

    [Fact]
    public async Task ManualSend_DoesNotRetryOnTimeout()
    {
        var vm = await CreateViewModelAsync();
        CanMessage? captured = null;
        _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
            .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => captured = msg)
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.IsBusOn = true;
            vm.SendChannel = 0;
            vm.SendId = "0x400";
            vm.SendDlc = "8";
        });
        var sendTask = await DispatcherHelper.InvokeAsync<Task<bool>>(() => InvokeSendMessageAsync(vm));
        await sendTask;

        captured.Should().NotBeNull();
        captured!.AllowTimeoutRetry.Should().BeFalse("超时语义不明确时不得重发，避免重复上总线");
    }

    [Fact]
    public async Task PeriodicSend_Stop_KeepsStoppingUntilDriverConfirms()
    {
        var vm = await CreateViewModelAsync();
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _canManagerMock.Setup(m => m.AsyncStopCyclic(It.IsAny<int>())).Returns(stop.Task);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.IsBusOn = true;
            vm.SendChannel = 0;
            vm.SendPeriod = "10";
        });
        await DispatcherHelper.InvokeAsync<Task>(() => InvokeStartPeriodicAsync(vm));

        await DispatcherHelper.InvokeAsync(() =>
        {
            InvokeStopPeriodic(vm);
            vm.IsPeriodicRunning.Should().BeFalse();
            vm.IsPeriodicStopping.Should().BeTrue("驱动确认停止前不得宣布已停止");
        });

        stop.SetResult(true);
        for (var i = 0; i < 80 && vm.IsPeriodicStopping; i++)
        {
            await Task.Delay(25);
            await DispatcherHelper.InvokeAsync(() => { });
        }

        vm.IsPeriodicStopping.Should().BeFalse("驱动确认后应退出 Stopping 状态");
    }

    [Fact]
    public async Task PeriodicSend_StartWhileStopping_WaitsForStopConfirmation()
    {
        var vm = await CreateViewModelAsync();
        var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var startCount = 0;
        _canManagerMock.Setup(m => m.AsyncStopCyclic(It.IsAny<int>())).Returns(stop.Task);
        _canManagerMock.Setup(m => m.AsyncStartCyclic(It.IsAny<CanMessage>(), It.IsAny<TimeSpan>()))
            .Callback(() => Interlocked.Increment(ref startCount))
            .ReturnsAsync(true);

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.IsBusOn = true;
            vm.SendChannel = 0;
            vm.SendPeriod = "10";
        });
        await DispatcherHelper.InvokeAsync<Task>(() => InvokeStartPeriodicAsync(vm));
        Volatile.Read(ref startCount).Should().Be(1);

        await DispatcherHelper.InvokeAsync(() => InvokeStopPeriodic(vm));

        var restart = await DispatcherHelper.InvokeAsync<Task>(() => InvokeStartPeriodicAsync(vm));
        await Task.Delay(100);
        Volatile.Read(ref startCount).Should().Be(1, "上一次停止未确认前不得启动新周期任务");

        stop.SetResult(true);
        await restart.WaitAsync(TimeSpan.FromSeconds(3));
        Volatile.Read(ref startCount).Should().Be(2);

        await DispatcherHelper.InvokeAsync(() => InvokeStopPeriodic(vm));
    }

    #endregion

    #endregion

    #region P1-15：硬件 IO 后台化（不冻结 UI）

    /// <summary>通过反射调用私有 AsyncRefreshChannels（CancellationToken 默认值；返回 Task）。</summary>
    private static Task InvokeRefreshChannelsAsync(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("AsyncRefreshChannels",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task)method.Invoke(vm, new object[] { default(System.Threading.CancellationToken) })!;
    }

    /// <summary>通过反射调用私有 AsyncRefreshTosunMappings（CancellationToken 默认值；返回 Task）。</summary>
    private static Task InvokeRefreshTosunMappingsAsync(CanToolViewModel vm)
    {
        var method = typeof(CanToolViewModel).GetMethod("AsyncRefreshTosunMappings",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return (Task)method.Invoke(vm, new object[] { default(System.Threading.CancellationToken) })!;
    }

    [Fact]
    public async Task RefreshChannelsAsync_HardwareEnumOnBackgroundThread_UpdatesUiCollections()
    {
        int uiThreadId = DispatcherHelper.Dispatcher.Thread.ManagedThreadId;
        int? hardwareCallThreadId = null;

        var vm = await CreateViewModelAsync();
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(() =>
            {
                hardwareCallThreadId = Thread.CurrentThread.ManagedThreadId;
                return new List<CanChannelInfo>
                {
                    new() { ChannelName = "CH0", ChannelValue = 0 },
                    new() { ChannelName = "CH1", ChannelValue = 1 }
                };
            });

        // 在 UI 线程启动（await 续体回 UI 线程更新集合），随后等待完成
        Task? refreshTask = null;
        await DispatcherHelper.InvokeAsync(() => { refreshTask = InvokeRefreshChannelsAsync(vm); });
        await refreshTask!.WaitAsync(TimeSpan.FromSeconds(5));

        hardwareCallThreadId.Should().NotBe(uiThreadId, "硬件枚举必须在后台线程执行（P1-15：不冻结 UI）");
        vm.CanChannels.Should().HaveCount(2);
        vm.SendChannelOptions.Should().Contain(new[] { 0, 1 });
        vm.SelectedCanChannel.Should().NotBeNull();
    }

    [Fact]
    public async Task IsChannelConfigEditable_FollowsChannelPresenceAndBusState()
    {
        var vm = await CreateViewModelAsync();

        await DispatcherHelper.InvokeAsync(() =>
        {
            vm.CanChannels.Clear();
            vm.IsChannelConfigEditable.Should().BeFalse("未检测到通道时通道/波特率下拉框应禁用，与 Bus On 复用同一禁用样式");

            vm.CanChannels.Add(new CanChannelInfo { ChannelName = "CH0", ChannelValue = 0 });
            vm.IsChannelConfigEditable.Should().BeTrue("有通道且总线未运行时允许配置");

            vm.IsBusOn = true;
            vm.IsChannelConfigEditable.Should().BeFalse("总线运行后通道配置锁定");

            vm.IsBusOn = false;
            vm.IsChannelConfigEditable.Should().BeTrue("总线关闭后恢复可配置");
        });
    }

    [Fact]
    public async Task RefreshTosunMappingsAsync_Success_BackgroundThread_CascadesChannelRefresh()
    {
        int uiThreadId = DispatcherHelper.Dispatcher.Thread.ManagedThreadId;
        int? mappingCallThreadId = null;
        int channelsCallCount = 0;

        var vm = await CreateViewModelAsync();
        // IsTosunSelected 依赖 SelectedDriverType
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        _canManagerMock.Setup(m => m.RefreshTosunMappings())
            .Returns(() =>
            {
                mappingCallThreadId = Thread.CurrentThread.ManagedThreadId;
                return CanMappingRefreshResult.Success(2);
            });
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(() =>
            {
                channelsCallCount++;
                return new List<CanChannelInfo> { new() { ChannelName = "CH0", ChannelValue = 0 } };
            });

        Task? refreshTask = null;
        await DispatcherHelper.InvokeAsync(() => { refreshTask = InvokeRefreshTosunMappingsAsync(vm); });
        await refreshTask!.WaitAsync(TimeSpan.FromSeconds(5));

        mappingCallThreadId.Should().NotBeNull("RefreshTosunMappings 必须被调用");
        mappingCallThreadId.Should().NotBe(uiThreadId, "TSMaster server 通信必须在后台线程执行（P1-15）");
        _canManagerMock.Verify(m => m.GetAvailableChannels(), Times.AtLeastOnce);
        channelsCallCount.Should().BeGreaterThan(0, "刷新成功后应级联刷新通道列表");
        vm.CanChannels.Should().HaveCount(1);
    }

    [Fact]
    public async Task RefreshTosunMappingsAsync_Failed_NoCascadeRefresh()
    {
        int channelsCallCount = 0;

        var vm = await CreateViewModelAsync();
        // IsTosunSelected 依赖 SelectedDriverType
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        _canManagerMock.Setup(m => m.RefreshTosunMappings())
            .Returns(() => CanMappingRefreshResult.Failed("server 无响应"));
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(() =>
            {
                channelsCallCount++;
                return new List<CanChannelInfo> { new() { ChannelName = "CH0", ChannelValue = 0 } };
            });

        Task? refreshTask = null;
        await DispatcherHelper.InvokeAsync(() => { refreshTask = InvokeRefreshTosunMappingsAsync(vm); });
        await refreshTask!.WaitAsync(TimeSpan.FromSeconds(5));

        channelsCallCount.Should().Be(0, "刷新失败不得级联通道刷新");
    }

    [Fact]
    public async Task RefreshTosunMappings_DirtyAppName_AppliesSettingsBeforeRefresh()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        await DispatcherHelper.InvokeAsync(() => vm.TosunMappingAppName = "NewApp");

        _canManagerMock.Setup(m => m.ApplyTosunMappingSettings("NewApp", It.IsAny<bool>()))
            .Returns(CanOperationResult.Success);
        _canManagerMock.Setup(m => m.RefreshTosunMappings())
            .Returns(CanMappingRefreshResult.Success(0));
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(new List<CanChannelInfo>());

        Task? refreshTask = null;
        await DispatcherHelper.InvokeAsync(() => { refreshTask = InvokeRefreshTosunMappingsAsync(vm); });
        await refreshTask!.WaitAsync(TimeSpan.FromSeconds(5));

        _canManagerMock.Verify(m => m.ApplyTosunMappingSettings("NewApp", It.IsAny<bool>()), Times.Once,
            "刷新前必须提交有变化的映射设置");
        _canManagerMock.Verify(m => m.RefreshTosunMappings(), Times.Once,
            "应用成功后必须继续刷新映射");
    }

    [Fact]
    public async Task RefreshTosunMappings_ApplyFails_AbortsRefresh()
    {
        var vm = await CreateViewModelAsync();
        await DispatcherHelper.InvokeAsync(() => vm.SelectedDriverType = "TOSUN");
        await DispatcherHelper.InvokeAsync(() => vm.TosunMappingAppName = "NewApp");

        _canManagerMock.Setup(m => m.ApplyTosunMappingSettings("NewApp", It.IsAny<bool>()))
            .Returns(CanOperationResult.Fail("应用名非法"));

        Task? refreshTask = null;
        await DispatcherHelper.InvokeAsync(() => { refreshTask = InvokeRefreshTosunMappingsAsync(vm); });
        await refreshTask!.WaitAsync(TimeSpan.FromSeconds(5));

        _canManagerMock.Verify(m => m.RefreshTosunMappings(), Times.Never,
            "设置应用失败必须中止刷新，避免界面与生效值不一致");
    }

    #endregion

    #region 硬件热插拔重扫描

    /// <summary>测试用设备监视器：手动触发 DeviceChanged 事件模拟 WM_DEVICECHANGE。</summary>
    private sealed class FakeDeviceMonitor : IHardwareDeviceMonitor
    {
        public event EventHandler<DeviceChangeEventArgs>? DeviceChanged;
        public void Attach(object handleSource) { }
        public void Detach() { }
        public void RaiseDeviceChanged() => DeviceChanged?.Invoke(this, new DeviceChangeEventArgs(DeviceChangeKind.TreeChanged, null, null, null, null));
    }

    private sealed class FakeSystemPowerMonitor : ISystemPowerMonitor
    {
        public event EventHandler? Suspending;
        public event EventHandler? Resumed;
        public void RaiseSuspending() => Suspending?.Invoke(this, EventArgs.Empty);
        public void RaiseResumed() => Resumed?.Invoke(this, EventArgs.Empty);
    }

    [Fact]
    public async Task SystemResume_UnknownBusState_DisconnectsBus()
    {
        var power = new FakeSystemPowerMonitor();
        var vm = await CreateViewModelAsync(powerMonitor: power);

        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.AsyncGetBusState(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CanBusState.Unknown);
        _canManagerMock.Setup(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _canManagerMock.Setup(m => m.RefreshAvailableChannels())
            .Returns(new List<CanChannelInfo>());

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        await DispatcherHelper.InvokeAsync(() => power.RaiseResumed());

        await WaitForAsync(() => !vm.IsBusOn, TimeSpan.FromSeconds(3));

        _canManagerMock.Verify(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()), Times.Once,
            "恢复后无法确认通道状态时必须主动断开，避免保留假连接");
    }

    [Fact]
    public async Task SystemResume_HealthyBusState_KeepsConnection()
    {
        var power = new FakeSystemPowerMonitor();
        var vm = await CreateViewModelAsync(powerMonitor: power);

        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
        _canManagerMock.Setup(m => m.AsyncGetBusState(0, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CanBusState.ErrorActive);

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        await DispatcherHelper.InvokeAsync(() => power.RaiseResumed());
        await Task.Delay(150);

        vm.IsBusOn.Should().BeTrue("恢复后控制器状态正常时应保持连接");
        _canManagerMock.Verify(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void SuspendResumePowerMonitor_RegistersAndDisposes()
    {
        var log = new Mock<ILogService>(MockBehavior.Loose);
        var monitor = new Allinone.Services.Can.Hardware.SuspendResumePowerMonitor(log.Object);
        monitor.Dispose();

        log.Verify(
            l => l.Warn(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
            Times.Never,
            "PowerRegisterSuspendResumeNotification 应在本机注册成功");
    }

    [Fact]
    public async Task SystemSuspend_DisconnectsBus_AndResume_DoesNotAutoReconnect()
    {
        var power = new FakeSystemPowerMonitor();
        var vm = await CreateViewModelAsync(powerMonitor: power);

        int connected = 0;
        bool disconnected = false;
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(() => connected);
        _canManagerMock.Setup(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()))
            .Callback(() => { disconnected = true; connected = -1; })
            .Returns(Task.CompletedTask);
        _canManagerMock.Setup(m => m.RefreshAvailableChannels())
            .Returns(new List<CanChannelInfo>());

        await DispatcherHelper.InvokeAsync(() => vm.IsBusOn = true);
        await DispatcherHelper.InvokeAsync(() => power.RaiseSuspending());

        await WaitForAsync(() => disconnected && !vm.IsBusOn, TimeSpan.FromSeconds(3));

        _canManagerMock.Verify(m => m.AsyncDisconnectChannel(0, It.IsAny<CancellationToken>()), Times.Once);
        vm.IsBusOn.Should().BeFalse("待机前必须主动断开总线，避免恢复后保留失效连接");

        await DispatcherHelper.InvokeAsync(() => power.RaiseResumed());
        await Task.Delay(150);

        _canManagerMock.Verify(
            m => m.AsyncConnectChannelDetailed(It.IsAny<CanChannelConfig>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "系统恢复后不得自动重连，必须由用户手动打开总线");
    }

    [Fact]
    public async Task DeviceChanged_Event_TriggersRescanAndUpdatesChannels()
    {
        var monitor = new FakeDeviceMonitor();
        // 初始无通道；RefreshAvailableChannels（热插拔重扫描）返回 2 条
        _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.KVASER);
        _canManagerMock.Setup(m => m.GetAvailableChannels())
            .Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.RefreshAvailableChannels())
            .Returns(new List<CanChannelInfo>
            {
                new() { ChannelName = "CH0", ChannelValue = 0 },
                new() { ChannelName = "CH1", ChannelValue = 1 }
            });
        _canManagerMock.Setup(m => m.ApplyPhysicalDeviceRemoval(It.IsAny<DeviceChangeEventArgs>()))
            .Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(false)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(true)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.AsyncSwitchHardware(It.IsAny<CanHardwareType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _canManagerMock.Setup(m => m.IsTosunMappingLoaded()).Returns(false);
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
        _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.AsyncGetBusLoad(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0.0);
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

        CanToolViewModel vm = await DispatcherHelper.InvokeAsync(
            () => new CanToolViewModel(_logMock.Object, _canManagerMock.Object, monitor));

        // 模拟设备插入：触发 WM_DEVICECHANGE
        await DispatcherHelper.InvokeAsync(() => monitor.RaiseDeviceChanged());

        // 等待后台 Task.Run 重扫描 + Dispatcher 续体完成
        await WaitForAsync(() => vm.CanChannels.Count == 2, TimeSpan.FromSeconds(5));

        vm.CanChannels.Should().HaveCount(2, "热插拔事件应强制重扫描并更新通道列表");
        vm.SendChannelOptions.Should().BeEquivalentTo(new[] { 0, 1 });
        _canManagerMock.Verify(m => m.RefreshAvailableChannels(), Times.AtLeastOnce,
            "热插拔必须走强制重扫描（RefreshAvailableChannels），而非缓存读取");
    }

    [Fact]
    public async Task DeviceChanged_WhenChannelIndexShifts_KeepsSelectionByPhysicalChannel()
    {
        var monitor = new FakeDeviceMonitor();
        var scans = new Queue<IReadOnlyList<CanChannelInfo>>();
        scans.Enqueue(new List<CanChannelInfo>
        {
            new() { ChannelName = "CH0", ChannelValue = 0 },
            new() { ChannelName = "CH1", ChannelValue = 1 }
        });
        // 模拟 CH0 被拔掉：CH1 的全局通道编号从 1 平移为 0
        scans.Enqueue(new List<CanChannelInfo>
        {
            new() { ChannelName = "CH1", ChannelValue = 0 }
        });

        _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.KVASER);
        _canManagerMock.Setup(m => m.GetAvailableChannels()).Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.RefreshAvailableChannels()).Returns(() => scans.Dequeue());
        _canManagerMock.Setup(m => m.ApplyPhysicalDeviceRemoval(It.IsAny<DeviceChangeEventArgs>()))
            .Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(false)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(true)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.AsyncSwitchHardware(It.IsAny<CanHardwareType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _canManagerMock.Setup(m => m.IsTosunMappingLoaded()).Returns(false);
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
        _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.AsyncGetBusLoad(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0.0);
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

        CanToolViewModel vm = await DispatcherHelper.InvokeAsync(
            () => new CanToolViewModel(_logMock.Object, _canManagerMock.Object, monitor));

        await DispatcherHelper.InvokeAsync(() => monitor.RaiseDeviceChanged());
        await WaitForAsync(() => vm.CanChannels.Count == 2, TimeSpan.FromSeconds(5));

        // 选中第 2 条（CH1，编号 1）
        await DispatcherHelper.InvokeAsync(() => vm.SelectedCanChannel = vm.CanChannels[1]);
        vm.SelectedCanChannel!.ChannelName.Should().Be("CH1");

        // 再次设备变更：CH0 消失，CH1 编号变为 0
        await DispatcherHelper.InvokeAsync(() => monitor.RaiseDeviceChanged());
        await WaitForAsync(
            () => vm.SelectedCanChannel?.ChannelName == "CH1" && vm.SelectedCanChannel.ChannelValue == 0,
            TimeSpan.FromSeconds(5));

        vm.SelectedCanChannel!.ChannelName.Should().Be("CH1", "应按物理通道保持选中，而不是按旧编号");
        vm.SelectedCanChannel.ChannelValue.Should().Be(0, "CH0 拔出后 CH1 的全局编号应更新为 0");
        vm.SendChannel.Should().Be(0, "发送通道应跟随同一物理设备的新编号");
    }

    [Fact]
    public async Task Destroy_UnsubscribesDeviceChangedEvent()
    {
        var monitor = new FakeDeviceMonitor();
        _canManagerMock.SetupGet(m => m.CurrentHardwareType).Returns(CanHardwareType.KVASER);
        _canManagerMock.Setup(m => m.GetAvailableChannels()).Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.RefreshAvailableChannels()).Returns(new List<CanChannelInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(false)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.GetBaudrates(true)).Returns(new List<CanBaudrateInfo>());
        _canManagerMock.Setup(m => m.AsyncSwitchHardware(It.IsAny<CanHardwareType>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _canManagerMock.Setup(m => m.IsTosunMappingLoaded()).Returns(false);
        _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(-1);
        _canManagerMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.DetachObserver(It.IsAny<ICanMessageObserver>()));
        _canManagerMock.Setup(m => m.AsyncGetBusLoad(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0.0);
        _canManagerMock.Setup(m => m.AsyncGetErrorFrameCountDetail(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CanErrorFrameCount(-1L, CanErrorFrameCountSource.Unknown));

        CanToolViewModel vm = await DispatcherHelper.InvokeAsync(
            () => new CanToolViewModel(_logMock.Object, _canManagerMock.Object, monitor));

        int rescanCount = 0;
        _canManagerMock.Setup(m => m.RefreshAvailableChannels())
            .Callback(() => rescanCount++).Returns(new List<CanChannelInfo>());

        await DispatcherHelper.InvokeAsync(() => vm.Destroy());

        // Destroy 后再触发事件，不应再调用重扫描（无订阅、无泄漏回调）
        await DispatcherHelper.InvokeAsync(() => monitor.RaiseDeviceChanged());
        await Task.Delay(200);

        rescanCount.Should().Be(0, "Destroy 后退订事件，设备变更不再触发重扫描");
    }

    #endregion

    /// <summary>轮询等待条件成立（带超时），避免固定 Task.Delay 假设时序（AGENTS.md 12.2）。</summary>
    private static async Task WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        condition().Should().BeTrue("等待条件超时未满足");
    }
}
