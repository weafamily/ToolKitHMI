using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Models.Analog;
using Allinone.Models.Input;
using Allinone.Models.Output;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// P0-12 回归：三个数据页（Input/Output/Analog）观察者注册竞态。
    /// 场景：OnNavigatedTo 的配置加载（await 续体总是异步投递到 Dispatcher）期间导航离开——
    /// 旧实现加载完成后无条件注册观察者到已销毁 VM（常驻泄漏）；
    /// 新实现（ActivationScope 激活会话）在途会话失效，不注册。
    /// </summary>

    /// <summary>共享夹具：在测试输出目录生成配置文件（拉长加载窗口），仅生成一次。</summary>
    public sealed class DataPageConfigFixture : IDisposable
    {
        private const int SignalCount = 10_000;

        public string InputConfigPath { get; }
        public string OutputConfigPath { get; }
        public string AnalogConfigPath { get; }

        public DataPageConfigFixture()
        {
            var filesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files");
            Directory.CreateDirectory(filesDir);
            InputConfigPath = Path.Combine(filesDir, "input.json");
            OutputConfigPath = Path.Combine(filesDir, "output.json");
            AnalogConfigPath = Path.Combine(filesDir, "analog.json");

            var options = new JsonSerializerOptions { WriteIndented = false };

            var input = new InputFrameConfig
            {
                Frames = { new InputFrameInfo { FrameIndex = 0, CanId = 0x5FF, CanIdHex = "0x5FF", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                input.Signals.Add(new InputSignalConfig
                {
                    FrameIndex = 0, ByteIdx = i % 64, BitOffset = i % 8,
                    EnumId = $"IN_SIG_{i}", Description = $"信号 {i}"
                });
            input.SignalCount = input.Signals.Count;
            File.WriteAllText(InputConfigPath, JsonSerializer.Serialize(input, options));

            var analog = new AnalogFrameConfig
            {
                Frames = { new InputFrameInfo { FrameIndex = 0, CanId = 0x5FD, CanIdHex = "0x5FD", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                analog.Signals.Add(new AnalogSignalConfig
                {
                    EnumId = $"AIN_{i}", AdcType = "MCU", FrameIndex = 0, ByteIdx = i % 64, BitOffset = 0
                });
            analog.SignalCount = analog.Signals.Count;
            File.WriteAllText(AnalogConfigPath, JsonSerializer.Serialize(analog, options));

            var output = new OutputFrameConfig
            {
                TestFrames = { new OutputTestFrameInfo { TestFrameIndex = 0, CanId = 0x5F0, CanIdHex = "0x5F0", DataLength = 64 } },
                Frames = { new OutputFrameInfo { FrameIndex = 0, CanId = 0x5FE, CanIdHex = "0x5FE", DataLength = 64 } }
            };
            for (int i = 0; i < SignalCount; i++)
                output.Signals.Add(new OutputSignalConfig
                {
                    EnumId = $"SO_{i}", TestFrameIndex = 0, TestByteIdx = i % 64, TestBitOffset = i % 8,
                    FrameIndex = 0, MonitorByteIdx = i % 64, MonitorBitOffset = i % 8
                });
            output.SignalCount = output.Signals.Count;
            File.WriteAllText(OutputConfigPath, JsonSerializer.Serialize(output, options));
        }

        public void Dispose()
        {
            // 配置文件保留在测试输出目录（JsonConfigLoader 查找的 {BaseDir}\Files 目录），不清理避免并行测试竞态
        }
    }

    /// <summary>
    /// P0-12 回归测试：三个数据页观察者注册竞态。
    /// 归属 WpfDispatcher 集合（该集合托管 DataPageConfigFixture）——保证 Dispatcher 生命周期与测试对齐。
    /// 顺序保证：OnNavigatedTo 的 await 捕获 DispatcherSynchronizationContext → 续体总是异步投递，
    /// 因此同一 Dispatcher 动作内"先 OnNavigatedTo 后 OnNavigatedFrom"时，离开必然先于加载续体执行——确定性竞态。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class DataPageActivationTests
    {
        private const int SignalCount = 10_000;
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

        /// <summary>线程安全计数器（Interlocked 实现，供 Moq Callback 跨线程自增）。</summary>
        private sealed class Counter
        {
            private int _value;
            public int Value => Volatile.Read(ref _value);
            public void Increment() => Interlocked.Increment(ref _value);
        }

        private static NavigationContext CreateContext() =>
            new(new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative));

        /// <summary>带超时的条件轮询（替代固定 Task.Delay——加载耗时不确定，轮询确定性强）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, string failMessage)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > WaitTimeout)
                    throw new TimeoutException(failMessage);
                await Task.Delay(50);
            }
        }

        /// <summary>统计 AttachObserver 调用次数的线程安全计数器（经 Moq Callback 自增）。</summary>
        private static (Mock<ICanServiceManager> Mock, Counter AttachCount) CreateCanMock()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            var attachCount = new Counter();
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback(() => attachCount.Increment());
            return (canMock, attachCount);
        }

        // ──────────── Input ────────────

        [Fact]
        public async Task InputDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var (canMock, attachCount) = CreateCanMock();
            var vm = new InputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, new JsonConfigLoader());

            var ctx = CreateContext();
            // 同一 Dispatcher 动作内：先 OnNavigatedTo（加载挂起）后 OnNavigatedFrom——
            // await 续体总是异步投递，离开必然先执行（确定性竞态）
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.OnNavigatedTo(ctx);
                vm.OnNavigatedFrom(ctx);
            });

            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "第一次配置加载未在超时内完成");
            await Task.Delay(200); // 留出续体收尾时间
            attachCount.Value.Should().Be(0, "导航离开后加载完成的续体不得注册观察者（P0-12）");

            // 再次进入：新激活会话正常注册
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        // ──────────── Analog ────────────

        [Fact]
        public async Task AnalogDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var (canMock, attachCount) = CreateCanMock();
            var vm = new AnalogDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, new JsonConfigLoader());

            var ctx = CreateContext();
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.OnNavigatedTo(ctx);
                vm.OnNavigatedFrom(ctx);
            });

            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "第一次配置加载未在超时内完成");
            await Task.Delay(200);
            attachCount.Value.Should().Be(0, "导航离开后加载完成的续体不得注册观察者（P0-12）");

            // 第二次加载前移除搜索过滤器：避免 CollectionView 过滤导致 Cards.Add 二次方级慢
            await DispatcherHelper.InvokeAsync(() =>
            {
                if (vm.CardsView != null) vm.CardsView.Filter = null;
                vm.OnNavigatedTo(ctx);
            });
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        // ──────────── Output ────────────

        [Fact]
        public async Task OutputDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.GetConnectedChannel()).Returns(-1); // 清空输出路径跳过发送
            var attachCount = new Counter();
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback(() => attachCount.Increment());
            var vm = new OutputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, new JsonConfigLoader());

            var ctx = CreateContext();
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.OnNavigatedTo(ctx);
                vm.OnNavigatedFrom(ctx);
            });

            await WaitUntilAsync(() => vm.Cards.Count >= SignalCount, "第一次配置加载未在超时内完成");
            await Task.Delay(200);
            attachCount.Value.Should().Be(0, "导航离开后加载完成的续体不得注册观察者（P0-12）");

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        // ──────────── 配置编码告警（中文乱码回归守卫） ────────────

        /// <summary>
        /// 回归守卫：input.json 以 GBK/ANSI 保存时，中文描述按 UTF-8 解码会产生 U+FFFD（界面显示 □）。
        /// 加载器必须显式 Warn 告警，不得静默乱码；乱码不阻断加载。
        /// 临时替换共享配置文件（同集合串行），finally 还原。
        /// </summary>
        [Fact]
        public async Task InputDataViewModel_NonUtf8ConfigFile_LogsWarnAndKeepsLoading()
        {
            var configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "input.json");
            var original = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var (canMock, _) = CreateCanMock();

            try
            {
                // GBK 字节序列 "没贴片"（0xC3BB 0xCCF9 0xC6AC）：按 UTF-8 解码得到 û + U+FFFD + Ƭ
                var gbkBytes = new byte[] { 0x44, 0x31, 0x39, 0xC3, 0xBB, 0xCC, 0xF9, 0xC6, 0xAC };
                // 以 Latin1 逐字节写回，保证落盘字节原样（不被 UTF-8 重编码）
                var json = "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":1535,\"DataLength\":8}]," +
                           "\"Signals\":[{\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0," +
                           "\"EnumId\":\"SI_X_IN\",\"Description\":\"" +
                           System.Text.Encoding.Latin1.GetString(gbkBytes) + "\"}]}";
                File.WriteAllBytes(configPath, System.Text.Encoding.Latin1.GetBytes(json));

                var vm = new InputDataViewModel(logMock.Object, canMock.Object, new JsonConfigLoader());
                await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
                await WaitUntilAsync(() => vm.Cards.Count >= 1, "非 UTF-8 配置未在超时内完成加载");

                vm.Cards[0].Description.Should().Contain("\uFFFD", "GBK 中文按 UTF-8 解码必然产生替换字符");
                logMock.Verify(
                    l => l.Warn(
                        It.Is<string>(s => s.IndexOf("不是有效的 UTF-8", StringComparison.Ordinal) >= 0),
                        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                    Times.Once,
                    "非 UTF-8 配置必须伴随告警，不得静默乱码");
            }
            finally
            {
                if (original != null)
                    File.WriteAllBytes(configPath, original);
                else
                    File.Delete(configPath);
            }
        }
    }
}
