using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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

        private static TLIBCANFD ReceivedFrame(
            uint id,
            byte dlc,
            byte[] data,
            bool isFd = false,
            bool isRemote = false,
            bool isExt = false,
            bool isBrs = false)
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
                FData = buffer,
            };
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
        /// 故障隔离不变量：新增通道时若目标通道集合不满足全局会话约束（通道号需从 0 连续），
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
    }
}
