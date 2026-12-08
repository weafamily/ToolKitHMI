using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Allinone.Models.Can;
using Allinone.Services.Can.Common;
using Allinone.Services.Can.Hardware;
using FluentAssertions;
using TSMaster;
using Xunit;

namespace Allinone.Tests.Services
{
    /// <summary>
    /// TOSUN RTR 组帧/解帧纯函数测试（无需真实硬件）。
    /// <para>
    /// 生产方法为 internal static，测试通过反射调用，覆盖回调与 FIFO 两条接收路径共用的
    /// 转换逻辑，避免为测试引入额外的原生注入点。
    /// </para>
    /// </summary>
    public class TosunCanServiceTests
    {
        private const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;

        private static TLIBCANFD CreateTxFrame(int channel, CanMessage message, byte[] buffer)
            => (TLIBCANFD)typeof(TosunCanService)
                .GetMethod("CreateTxFrame", Flags)!
                .Invoke(null, new object[] { channel, message, buffer })!;

        private static CanMessage BuildReceivedMessage(int channel, TLIBCANFD frame)
            => (CanMessage)typeof(TosunCanService)
                .GetMethod("BuildReceivedMessage", Flags)!
                .Invoke(null, new object[] { channel, frame, 1_234L, 5_678L })!;

        private static bool IsIllegalRemoteFd(TLIBCANFD frame)
            => (bool)typeof(TosunCanService)
                .GetMethod("IsIllegalRemoteFd", Flags)!
                .Invoke(null, new object[] { frame })!;

        private static bool IsErrorFrame(TLIBCANFD frame)
            => (bool)typeof(TosunCanService)
                .GetMethod("IsErrorFrame", Flags)!
                .Invoke(null, new object[] { frame })!;

        private static TLIBCANFD ReceivedFrame(
            uint id,
            byte dlc,
            byte[] data,
            bool isFd = false,
            bool isRemote = false,
            bool isExt = false,
            bool isBrs = false,
            bool isError = false)
        {
            var buffer = new byte[64];
            if (data.Length > 0)
                Array.Copy(data, buffer, Math.Min(data.Length, buffer.Length));

            return new TLIBCANFD
            {
                FIdxChn = 0,
                FIdentifier = (int)id,
                FDLC = dlc,
                FIsFD = isFd,
                FIsRemote = isRemote,
                FIsExt = isExt,
                FIsBRS = isBrs,
                FIsTx = false,
                FIsError = isError,
                FData = buffer,
            };
        }

        [Fact]
        public void IsErrorFrame_UsesOfficialFlagOnly()
        {
            IsErrorFrame(ReceivedFrame(0x123, 8, Array.Empty<byte>(), isError: true))
                .Should().BeTrue("官方 TCANFD.is_err/FIsError 是唯一错误帧标志");

            IsErrorFrame(ReceivedFrame(0xFFFFFFFF, 0, Array.Empty<byte>()))
                .Should().BeFalse("未文档化的 rawId=0xFFFFFFFF 不再被当作错误帧");

            IsErrorFrame(ReceivedFrame(0x123, 8, Array.Empty<byte>()))
                .Should().BeFalse();

            IsErrorFrame(ReceivedFrame(0x1FFFFFFF, 8, Array.Empty<byte>(), isExt: true))
                .Should().BeFalse("合法 29 位 ID 0x1FFFFFFF 不得被误判为错误帧");
        }

        private static void EnsureGlobalSessionTargetsValid(params int[] channels)
            => typeof(TosunCanService)
                .GetMethod("EnsureGlobalSessionTargetsValid", Flags)!
                .Invoke(null, new object[] { channels });

        private static IReadOnlyList<int> FindMissingChannels(IEnumerable<int> mappedChannels, int maxChannel)
            => (IReadOnlyList<int>)typeof(TosunCanService)
                .GetMethod("FindMissingChannels", Flags)!
                .Invoke(null, new object[] { mappedChannels, maxChannel })!;

        private static void ValidateFullChannelMapping(IEnumerable<int> mappedChannels, int maxChannel, bool requireFull)
            => typeof(TosunCanService)
                .GetMethod("ValidateFullChannelMapping", Flags)!
                .Invoke(null, new object[] { mappedChannels, maxChannel, requireFull });

        private static (long Delta, bool Reset) ComputeErrorFrameDelta(double current, double baseline)
        {
            var args = new object?[] { current, baseline, null };
            var delta = (long)typeof(TosunCanService)
                .GetMethod("ComputeErrorFrameDelta", Flags)!
                .Invoke(null, args)!;
            return (delta, (bool)args[2]!);
        }

        [Fact]
        public void ComputeErrorFrameDelta_NormalDifference()
        {
            ComputeErrorFrameDelta(120, 100).Should().Be((20L, false));
            ComputeErrorFrameDelta(100, 100).Should().Be((0L, false));
            ComputeErrorFrameDelta(100.9, 100.1).Should().Be((1L, false), "官方计数为整数，按四舍五入取整");
        }

        [Fact]
        public void ComputeErrorFrameDelta_DetectsExternalReset()
        {
            // 其它工具调用 clear_bus_statistics 后 current 会小于基线，必须判定为清零而不是钳 0。
            ComputeErrorFrameDelta(10, 55).Should().Be((0L, true));
        }

        [Fact]
        public void FindMissingChannels_ReturnsGapsWithinRange()
        {
            FindMissingChannels(new[] { 0, 2 }, 2).Should().Equal(1);
            FindMissingChannels(new[] { 0, 1, 2 }, 2).Should().BeEmpty();
            FindMissingChannels(Array.Empty<int>(), 1).Should().Equal(0, 1);
        }

        [Fact]
        public void ValidateFullChannelMapping_OnlyFailsWhenEnabled()
        {
            Action sparseDisabled = () => ValidateFullChannelMapping(new[] { 0, 2 }, 2, requireFull: false);
            sparseDisabled.Should().NotThrow("显式关闭全量映射校验时允许稀疏映射");

            Action sparseEnabled = () => ValidateFullChannelMapping(new[] { 0, 2 }, 2, requireFull: true);
            sparseEnabled.Should().Throw<TargetInvocationException>()
                .WithInnerException<CanServiceException>()
                .WithMessage("*缺少 CH1*");
        }

        [Fact]
        public void GlobalSessionTargets_AllowSparseChannels()
        {
            // 官方 set_can_channel_count 只定义通道总数，未要求所有通道都必须映射。
            Action act = () => EnsureGlobalSessionTargetsValid(0, 2);
            act.Should().NotThrow("稀疏映射（CH0+CH2）是允许的，总数按最大通道号 + 1 计算");
        }

        [Fact]
        public void GlobalSessionTargets_RejectDuplicateOrOutOfRangeChannels()
        {
            Action duplicate = () => EnsureGlobalSessionTargetsValid(0, 2, 2);
            duplicate.Should().Throw<TargetInvocationException>()
                .WithInnerException<CanServiceException>()
                .WithMessage("*重复*");

            Action negative = () => EnsureGlobalSessionTargetsValid(-1, 0);
            negative.Should().Throw<TargetInvocationException>()
                .WithInnerException<CanServiceException>()
                .WithMessage("*越界*");
        }

        [Theory]
        [InlineData(1, "Index out of range")]
        [InlineData(2, "Connect failed")]
        [InlineData(3, "Device not found")]
        [InlineData(10, "HID RX packet report ID invalid")]
        [InlineData(81, "Invalid application channel mapping")]
        [InlineData(97, "cannot find libTSMaster.dll, use \"set_libtsmaster_location\" to set its location before calling initialize_lib_tsmaster")]
        [InlineData(103, "System variable not found")]
        public void TosunReturnCodeDescription_MatchesOfficialTable(int code, string expected)
        {
            CanDriverErrorMapper.GetTosunDescription(code).Should().Be(expected);
        }

        [Fact]
        public void TosunDeviceSubType_MatchesOfficialSdk()
        {
            var local = typeof(TosunDeviceSubType);
            var official = typeof(TLIB_TS_Device_Sub_Type);

            Enum.GetNames(local).Should().BeEquivalentTo(Enum.GetNames(official),
                "本地设备子类型枚举必须与官方 TLIB_TS_Device_Sub_Type 完整一致");

            foreach (var name in Enum.GetNames(official))
            {
                Convert.ToInt32(Enum.Parse(local, name))
                    .Should().Be(Convert.ToInt32(Enum.Parse(official, name)), name);
            }
        }

        [Fact]
        public void CreateTxFrame_RemoteFrame_SetsRtrRequestedDlcAndNoData()
        {
            var message = new CanMessage(
                0, 0, 0x123, Array.Empty<byte>(), CanDirectionType.Tx,
                isRemoteFrame: true, dlc: 8);
            var buffer = new byte[64];
            buffer[0] = 0xEE; // 验证复用缓冲区被清零

            var frame = CreateTxFrame(0, message, buffer);

            frame.FIsRemote.Should().BeTrue();
            frame.FIsFD.Should().BeFalse();
            frame.FDLC.Should().Be(8, "远程帧 DLC 表示请求长度");
            frame.FData.Take(8).Should().OnlyContain(b => b == 0, "远程帧不得携带有效数据");
        }

        [Fact]
        public void CreateTxFrame_ClassicFrame_CopiesDataAndDlc()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[] { 1, 2, 3 }, CanDirectionType.Tx);

            var frame = CreateTxFrame(0, message, new byte[64]);

            frame.FIsRemote.Should().BeFalse();
            frame.FDLC.Should().Be(3);
            frame.FData.Take(3).Should().Equal(1, 2, 3);
        }

        [Fact]
        public void BuildReceivedMessage_RemoteFrame_EmptyDataAndRequestedDlc()
        {
            var rx = ReceivedFrame(0x456, 8, new byte[] { 0xDE, 0xAD }, isRemote: true);

            var message = BuildReceivedMessage(0, rx);

            message.Id.Should().Be(0x456u);
            message.IsRemoteFrame.Should().BeTrue();
            message.DataLength.Should().Be(0, "远程帧不携带数据段");
            message.Dlc.Should().Be(8, "远程帧 DLC 表示请求长度");
            message.Direction.Should().Be(CanDirectionType.Rx);
        }

        [Fact]
        public void BuildReceivedMessage_ClassicFrame_CopiesData()
        {
            var rx = ReceivedFrame(0x123, 3, new byte[] { 0x11, 0x22, 0x33 });

            var message = BuildReceivedMessage(0, rx);

            message.IsRemoteFrame.Should().BeFalse();
            message.Data.ToArray().Should().Equal(0x11, 0x22, 0x33);
            message.Dlc.Should().Be(3);
        }

        [Fact]
        public void IsIllegalRemoteFd_OnlyTrueForRemoteFdCombination()
        {
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isFd: true, isRemote: true))
                .Should().BeTrue();
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isRemote: true))
                .Should().BeFalse();
            IsIllegalRemoteFd(ReceivedFrame(0x1, 8, Array.Empty<byte>(), isFd: true))
                .Should().BeFalse();
        }

        // ───────────────────────── P0-1 回归：原生调用安全约束 ─────────────────────────
        // 这些断言不实例化原生驱动（避免依赖 TSMaster 安装），直接验证生产源码中的调用顺序与入口：
        // 1) 致命异常路径必须先标记 _libraryFaulted，再清理回调，且不得直接触达原生层；
        // 2) 回调注销必须带故障态短路，并统一经 RunNativeAtShutdown 串行执行；
        // 3) 关闭阶段的断开/卸载/回调注销必须经 RunNativeAtShutdown。

        private static string ReadTosunSource([CallerFilePath] string testFilePath = "")
        {
            var relative = Path.Combine("Allinone", "Services", "Can", "Hardware", "TosunCanService.cs");
            // 优先从测试源码位置向上定位仓库根（不受构建输出目录影响）；
            // 再回退到运行目录，兼容源码树被裁剪但产物与仓库同级的场景。
            foreach (var anchor in new[] { Path.GetDirectoryName(testFilePath), AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var dir = string.IsNullOrEmpty(anchor) ? null : new DirectoryInfo(anchor!);
                while (dir != null)
                {
                    var candidate = Path.Combine(dir.FullName, relative);
                    if (File.Exists(candidate)) return File.ReadAllText(candidate);
                    dir = dir.Parent;
                }
            }
            throw new FileNotFoundException("找不到生产源码 TosunCanService.cs", relative);
        }

        /// <summary>从方法签名处截取一段（用于表达式体方法或只需局部窗口的场景）。</summary>
        private static string SliceAfter(string source, string signature, int maxLength = 600)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            if (start < 0) throw new InvalidOperationException($"未找到: {signature}");
            return source.Substring(start, Math.Min(maxLength, source.Length - start));
        }

        /// <summary>提取块体方法的方法体（含外层花括号），通过花括号配对确定边界。</summary>
        private static string ExtractMethodBody(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            if (start < 0) throw new InvalidOperationException($"未找到: {signature}");
            int brace = source.IndexOf('{', start);
            if (brace < 0) throw new InvalidOperationException($"方法缺少方法体: {signature}");

            int depth = 0;
            for (int i = brace; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0) return source.Substring(brace, i - brace + 1);
                }
            }
            throw new InvalidOperationException($"方法体不完整: {signature}");
        }

        [Fact]
        public void FatalNativeExceptionPath_MarksFaultedFirst_AndNeverCallsNative()
        {
            var body = ExtractMethodBody(ReadTosunSource(), "private void HandleFatalNativeException()");

            int faulted = body.IndexOf("_libraryFaulted = true", StringComparison.Ordinal);
            int rxUnregister = body.IndexOf("UnregisterRxCallback()", StringComparison.Ordinal);

            faulted.Should().BeGreaterThanOrEqualTo(0, "致命路径必须标记库已故障");
            rxUnregister.Should().BeGreaterThanOrEqualTo(0, "致命路径仍应清理回调引用");
            faulted.Should().BeLessThan(rxUnregister,
                "必须先置 _libraryFaulted，UnregisterRxCallback 才会短路为“只保活、不调用原生”");
            body.Should().NotContain("tsapp_unregister_event_canfd",
                "致命路径不得直接调用原生 CAN 回调注销");
            body.Should().NotContain("unregister_usb_removal_event",
                "致命路径不得再触达原生 USB 回调注销");
        }

        [Fact]
        public void UnregisterRxCallback_GuardsOnFaulted_AndRoutesNativeThroughShutdownEntry()
        {
            var body = ExtractMethodBody(ReadTosunSource(), "private bool UnregisterRxCallback()");

            int guard = body.IndexOf("_libraryFaulted", StringComparison.Ordinal);
            int nativeCall = body.IndexOf("tsapp_unregister_event_canfd", StringComparison.Ordinal);
            int shutdownEntry = body.IndexOf("RunNativeAtShutdown(", StringComparison.Ordinal);

            guard.Should().BeGreaterThanOrEqualTo(0, "必须带故障态短路");
            nativeCall.Should().BeGreaterThanOrEqualTo(0);
            shutdownEntry.Should().BeGreaterThanOrEqualTo(0);
            guard.Should().BeLessThan(nativeCall, "故障态判断必须位于原生调用之前");
            shutdownEntry.Should().BeLessThan(nativeCall,
                "关闭阶段原生调用必须经 RunNativeAtShutdown 串行执行");
        }

        [Fact]
        public void ShutdownCleanup_RoutesNativeCallsThroughShutdownEntry()
        {
            var source = ReadTosunSource();

            var fini = SliceAfter(source, "private void FiniLibrary()");
            fini.Should().Contain("RunNativeAtShutdown(", "库卸载阶段的原生调用必须经关闭入口");
            fini.IndexOf("RunNativeAtShutdown(", StringComparison.Ordinal)
                .Should().BeLessThan(fini.IndexOf("finalize_lib_tsmaster", StringComparison.Ordinal),
                    "卸载调用必须位于 RunNativeAtShutdown 内");

            var dispose = SliceAfter(source, "protected override void DisposeCore()", 300);
            dispose.Should().Contain("RunNativeAtShutdown(", "最终断开必须经关闭入口");
        }

        /// <summary>
        /// 实时路径不变量：TOSUN 原生接收回调运行在 TSMaster 线程，
        /// 不得逐帧争用通道锁、不得逐帧写日志，否则高频总线会阻塞生命周期操作并放大日志 I/O。
        /// 通道上下文必须经无锁快照 <c>_channelSlots</c> 读取。
        /// </summary>
        [Fact]
        public void NativeReceiveCallback_HotPath_UsesLockFreeChannelLookup_WithoutPerFrameLogging()
        {
            var body = ExtractMethodBody(ReadTosunSource(),
                "TCANFDQueueEvent_Win32 callback = (IntPtr _, ref TLIBCANFD fm) =>");

            body.Should().NotContain("lock (_chLock)",
                "回调热路径不得逐帧争用通道锁，否则连接/断开会被回调阻塞");
            body.Should().NotContain("_channels.TryGetValue",
                "回调必须经 _channelSlots 无锁快照读取通道上下文");
            body.Should().NotContain("CB▸",
                "回调热路径不得逐帧写入口日志（含 1/256 采样）");
            body.Should().Contain("Volatile.Read(ref _channelSlots[ch])",
                "通道查询必须走无锁快照");
        }

        /// <summary>
        /// 故障隔离不变量：新增通道时若目标通道集合不满足全局会话约束（通道号合法且不重复），
        /// 必须在 <c>tsapp_disconnect</c> 之前失败，避免一个非法新通道把已连接通道一并下线。
        /// </summary>
        [Fact]
        public void ReconnectForNewChannel_ValidatesTargetsBeforeGlobalDisconnect()
        {
            var body = ExtractMethodBody(ReadTosunSource(),
                "private void ReconnectActiveSessionForNewChannelLocked(");

            int validate = body.IndexOf("EnsureGlobalSessionTargetsValid(", StringComparison.Ordinal);
            int disconnect = body.IndexOf("tsapp_disconnect", StringComparison.Ordinal);

            validate.Should().BeGreaterThanOrEqualTo(0,
                "新增通道必须在触碰现有会话前校验目标通道集合");
            disconnect.Should().BeGreaterThanOrEqualTo(0);
            validate.Should().BeLessThan(disconnect,
                "集合校验必须先于全局断开，否则可预知的失败会波及已连接通道");
        }

        // ───────────────────────── 第 2 项：TOSUN 映射设置（应用名 / 全量映射） ─────────────────────────

        [Fact]
        public void SetTosunMappingSessionValues_EmptyFallsBackToDefault()
        {
            try
            {
                CanDiagnosticsOptions.SetTosunMappingSessionValues("  ", requireFullChannelMapping: false);
                CanDiagnosticsOptions.TosunMappingSourceAppName
                    .Should().Be(CanDiagnosticsOptions.DefaultTosunMappingAppName);
            }
            finally
            {
                CanDiagnosticsOptions.SetTosunMappingSessionValues(null, requireFullChannelMapping: false);
            }
        }

        [Fact]
        public void SetTosunMappingSessionValues_RejectsInvalidAppName()
        {
            Action tooLong = () => CanDiagnosticsOptions.SetTosunMappingSessionValues(new string('A', 32), false);
            tooLong.Should().Throw<ArgumentException>().WithMessage("*31*");

            Action nonAscii = () => CanDiagnosticsOptions.SetTosunMappingSessionValues("映射", false);
            nonAscii.Should().Throw<ArgumentException>().WithMessage("*ASCII*");
        }

        [Fact]
        public void TosunMappingSourceAppName_EnvironmentOverridesSessionValue()
        {
            try
            {
                CanDiagnosticsOptions.SetTosunMappingSessionValues("SessionApp", requireFullChannelMapping: true);
                Environment.SetEnvironmentVariable("ALLINONE_TOSUN_MAPPING_APP_NAME", "EnvApp");

                CanDiagnosticsOptions.TosunMappingSourceAppName.Should().Be("EnvApp");
                CanDiagnosticsOptions.TosunMappingAppNameIsEnvironmentOverride.Should().BeTrue();
            }
            finally
            {
                Environment.SetEnvironmentVariable("ALLINONE_TOSUN_MAPPING_APP_NAME", null);
                CanDiagnosticsOptions.SetTosunMappingSessionValues(null, requireFullChannelMapping: false);
            }
        }

        [Fact]
        public void ApplyMappingSettings_ClearsMappingCache()
        {
            var type = typeof(TosunCanService);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var service = (TosunCanService)RuntimeHelpers.GetUninitializedObject(type);
            type.GetField("_chLock", flags)!.SetValue(service, new object());
            type.GetField("_cachedChannels", flags)!.SetValue(service,
                new[] { new CanChannelInfo { ChannelValue = 0 } });
            type.GetField("_realMappingLoaded", flags)!.SetValue(service, true);
            type.GetField("<CachedChannelCount>k__BackingField", flags)!.SetValue(service, 1);

            try
            {
                string? error = service.ApplyMappingSettings("MyApp", requireFullChannelMapping: true);

                error.Should().BeNull();
                service.IsMappingLoaded.Should().BeFalse("应用名切换后旧命名空间的映射缓存必须失效");
                service.CachedChannels.Should().BeEmpty();
                service.CachedChannelCount.Should().Be(0);
                CanDiagnosticsOptions.TosunMappingSourceAppName.Should().Be("MyApp");
                CanDiagnosticsOptions.RequireFullChannelMapping.Should().BeTrue();
            }
            finally
            {
                CanDiagnosticsOptions.SetTosunMappingSessionValues(null, requireFullChannelMapping: false);
            }
        }

        // ───────────────────────── 第 3 项：诊断桥接精确白名单 + 校准 ─────────────────────────

        private static bool IsControllerStatusVariable(string suffix)
            => (bool)typeof(TosunCanService).GetMethod("IsControllerStatusVariable", Flags)!
                .Invoke(null, new object[] { suffix })!;

        private static bool IsTransmitErrorVariable(string suffix)
            => (bool)typeof(TosunCanService).GetMethod("IsTransmitErrorVariable", Flags)!
                .Invoke(null, new object[] { suffix })!;

        private static bool IsReceiveErrorVariable(string suffix)
            => (bool)typeof(TosunCanService).GetMethod("IsReceiveErrorVariable", Flags)!
                .Invoke(null, new object[] { suffix })!;

        private static CanBusState MapTosunControllerStatus(double raw, CanErrorCounters? counters)
            => (CanBusState)typeof(TosunCanService).GetMethod("MapTosunControllerStatus", Flags)!
                .Invoke(null, new object?[] { raw, counters })!;

        [Theory]
        [InlineData("ControllerState", true)]
        [InlineData("ControllerStatus", true)]
        [InlineData("BusState", true)]
        [InlineData("BusLoadStatus", false)]
        [InlineData("HardwareStatus", false)]
        [InlineData("ControllerStateExtra", false)]
        public void ControllerStatusVariable_RequiresExactWhitelist(string suffix, bool expected)
        {
            IsControllerStatusVariable(suffix).Should().Be(expected,
                "Status 子串匹配会把 BusLoadStatus 等无关变量误判为控制器状态");
        }

        [Theory]
        [InlineData("TEC", true)]
        [InlineData("TransmitErrorCounter", true)]
        [InlineData("TxErrorCounter", true)]
        [InlineData("RecordCounter", false)]
        [InlineData("TECExtra", false)]
        public void TransmitErrorVariable_RequiresExactWhitelist(string suffix, bool expected)
        {
            IsTransmitErrorVariable(suffix).Should().Be(expected);
        }

        [Theory]
        [InlineData("REC", true)]
        [InlineData("ReceiveErrorCounter", true)]
        [InlineData("RxErrorCounter", true)]
        [InlineData("RecordCounter", false)]
        [InlineData("RECExtra", false)]
        public void ReceiveErrorVariable_RequiresExactWhitelist(string suffix, bool expected)
        {
            IsReceiveErrorVariable(suffix).Should().Be(expected,
                "REC 子串匹配会把 RecordCounter 等无关变量误判为接收错误计数");
        }

        [Fact]
        public void MapTosunControllerStatus_OnlyUsesObservedValuesOrCounterCalibration()
        {
            MapTosunControllerStatus(3, null).Should().Be(CanBusState.ErrorActive, "3 为实测错误主动");
            MapTosunControllerStatus(0, null).Should().Be(CanBusState.BusOff, "0 为实测总线关闭");

            MapTosunControllerStatus(2, new CanErrorCounters(100, 0))
                .Should().Be(CanBusState.ErrorWarning, "未实测档位 1/2 按 TEC/REC 标准阈值校准");
            MapTosunControllerStatus(1, new CanErrorCounters(130, 0))
                .Should().Be(CanBusState.ErrorPassive);
            MapTosunControllerStatus(2, new CanErrorCounters(255, 0))
                .Should().Be(CanBusState.BusOff);

            MapTosunControllerStatus(1, null)
                .Should().Be(CanBusState.Unknown, "读不到 TEC/REC 时不得按健康度顺序猜测");
            MapTosunControllerStatus(99, null).Should().Be(CanBusState.Unknown);
        }

        [Fact]
        public void ChannelDiagnosticsSupport_IsPerChannel()
        {
            var type = typeof(TosunCanService);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var service = (TosunCanService)RuntimeHelpers.GetUninitializedObject(type);

            var mapType = type.GetNestedType("TosunDiagnosticMap", BindingFlags.NonPublic)!;
            var map = Activator.CreateInstance(mapType, nonPublic: true)!;
            mapType.GetField("ControllerStatusName")!.SetValue(map, "ControllerState");

            var dict = (System.Collections.IDictionary)Activator.CreateInstance(
                typeof(System.Collections.Generic.Dictionary<,>)
                    .MakeGenericType(typeof(int), mapType))!;
            dict[0] = map;

            type.GetField("_diagnosticMaps", flags)!.SetValue(service, dict);
            type.GetField("_diagMapLock", flags)!.SetValue(service, new object());

            service.IsBusStateSupported(0).Should().BeTrue();
            service.IsErrorCountersSupported(0).Should().BeFalse("只有状态变量、没有 TEC/REC");
            service.IsBusStateSupported(1).Should().BeFalse("未探测到变量的通道不得声明能力");
        }

        // ───────────────────────── 第 4 项：经典 CAN 发送按帧类型分支 ─────────────────────────

        private static TLIBCAN CreateClassicTxFrame(int channel, CanMessage message, byte[] buffer)
            => (TLIBCAN)typeof(TosunCanService)
                .GetMethod("CreateClassicTxFrame", Flags)!
                .Invoke(null, new object[] { channel, message, buffer })!;

        [Fact]
        public void CreateClassicTxFrame_ClassicFrame_UsesOfficialPropertyMaskAndClassicDlc()
        {
            var message = new CanMessage(0, 0, 0x123, new byte[] { 1, 2, 3 }, CanDirectionType.Tx);
            var buffer = new byte[8];
            buffer[7] = 0xEE; // 验证复用缓冲区被清零

            var frame = CreateClassicTxFrame(2, message, buffer);

            frame.FIdxChn.Should().Be(2);
            frame.FIdentifier.Should().Be(0x123);
            frame.FDLC.Should().Be(3);
            frame.FProperties.Should().Be((byte)0x01,
                "经典帧必须使用官方 MASK_CANProp_DIR_TX，而不是 FD 结构的 FIs* 布尔字段");
            frame.FData.Take(3).Should().Equal(1, 2, 3);
            frame.FData[7].Should().Be(0, "不足 8 字节部分必须清零");
        }

        [Fact]
        public void CreateClassicTxFrame_ExtendedRemote_SetsOfficialBits()
        {
            var message = new CanMessage(0, 0, 0x1ABCDE, Array.Empty<byte>(), CanDirectionType.Tx,
                isExtended: true, isRemoteFrame: true, dlc: 8);

            var frame = CreateClassicTxFrame(0, message, new byte[8]);

            frame.FProperties.Should().Be((byte)0x07,
                "官方位：DIR_TX=0x01 | REMOTE=0x02 | EXTEND=0x04");
            frame.FDLC.Should().Be(8, "远程帧 DLC 表示请求长度");
            frame.FData.Should().OnlyContain(b => b == 0, "远程帧不得携带有效数据");
        }

        // ───────────────────────── 第 6 项：cbsAllErrorFrame 采样 TTL ─────────────────────────

        private static bool IsAllErrorFrameSampleFresh(long sampleTickMs, long nowMs)
            => (bool)typeof(TosunCanService).GetMethod("IsAllErrorFrameSampleFresh", Flags)!
                .Invoke(null, new object[] { sampleTickMs, nowMs })!;

        [Fact]
        public void AllErrorFrameSample_IsFreshOnlyWithinTtl()
        {
            const long now = 1_000_000;

            IsAllErrorFrameSampleFresh(long.MinValue, now).Should().BeFalse("尚未采样时必须触发原生读取");
            IsAllErrorFrameSampleFresh(now - 1, now).Should().BeTrue();
            IsAllErrorFrameSampleFresh(now - 149, now).Should().BeTrue("TTL 内复用采样值");
            IsAllErrorFrameSampleFresh(now - 150, now).Should().BeFalse("到达 TTL 后必须重新采样");
        }

        // ───────────────────────── 官方推荐位时序表 ─────────────────────────

        [Fact]
        public void OfficialBitTimings_MatchTosunRecommendedSamplePoints()
        {
            var field = typeof(TosunCanService).GetField(
                "OfficialBitTimings", BindingFlags.Static | BindingFlags.NonPublic)!;
            var table = (IEnumerable)field.GetValue(null)!;

            var actual = new Dictionary<int, (int Seg1, int Seg2, int Prescaler, int Sjw, double SamplePoint)>();
            foreach (var item in table)
            {
                var pairType = item!.GetType();
                int key = (int)pairType.GetProperty("Key")!.GetValue(item)!;
                var timing = pairType.GetProperty("Value")!.GetValue(item)!;
                var timingType = timing.GetType();
                actual[key] = (
                    (int)timingType.GetProperty("Seg1")!.GetValue(timing)!,
                    (int)timingType.GetProperty("Seg2")!.GetValue(timing)!,
                    (int)timingType.GetProperty("Prescaler")!.GetValue(timing)!,
                    (int)timingType.GetProperty("Sjw")!.GetValue(timing)!,
                    (double)timingType.GetProperty("SamplePointPercent")!.GetValue(timing)!);
            }

            // 500K/2M 采用本机实测稳定值（官方 GUI 默认 500K=80%，TSMaster 预置 2M=75%）；
            // 其余按 TOSUN 官方推荐表：10K/20K/50K/125K/250K 为 16 TQ/87.5%，800K 10 TQ/80%，1M 8 TQ/75%；
            // 100K 未单列，按 ≤500K 档规则补齐。
            var expected = new Dictionary<int, (int Seg1, int Seg2, int Prescaler, int Sjw, double SamplePoint)>
            {
                [10_000] = (13, 2, 250, 2, 87.5),
                [20_000] = (13, 2, 125, 2, 87.5),
                [50_000] = (13, 2, 50, 2, 87.5),
                [100_000] = (13, 2, 25, 2, 87.5),
                [125_000] = (13, 2, 20, 2, 87.5),
                [250_000] = (13, 2, 10, 2, 87.5),
                [500_000] = (63, 16, 1, 2, 80.0),
                [800_000] = (7, 2, 5, 2, 80.0),
                [1_000_000] = (5, 2, 5, 2, 75.0),
                [2_000_000] = (14, 5, 1, 2, 75.0),
            };

            actual.Keys.Should().BeEquivalentTo(expected.Keys);
            foreach (var (bitrate, timing) in expected)
            {
                actual[bitrate].Should().Be(timing, $"{bitrate} bps 的官方位时序参数不得偏离推荐表");
                actual[bitrate].Sjw.Should().BeLessThanOrEqualTo(actual[bitrate].Seg2,
                    "SJW 必须不大于 SEG2");

                // 40MHz 控制器时钟下，由 TSEG/预分频反算的波特率必须与键一致。
                int totalTq = 1 + timing.Seg1 + timing.Seg2;
                (40_000_000L / ((long)totalTq * timing.Prescaler)).Should().Be(bitrate,
                    $"{bitrate} bps 的 SEG/预分频组合必须与 40MHz 控制器时钟自洽");
            }
        }
    }
}
