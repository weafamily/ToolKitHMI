using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models;
using Allinone.Services;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;
using Allinone.Services.Logging.Abstractions;
using Allinone.Models.Output;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// OutputDataViewModel 卡片点击测试（P1-6）。
    /// 覆盖：① 负 TestByteIdx 守卫；② 构造失败零状态变更；
    /// ③ 连点竞态代际守卫（旧回滚不覆盖新状态）；④ TestBitOffset 0..7 校验；
    /// ⑤ GetConnectedChannel 竞态降级（不全局弹窗）。
    /// 另含 P0-12 回归（配置加载在途时导航离开，续体不得注册观察者到已销毁 VM）
    /// 与 P1-2 回归（配置加载受取消令牌约束，离开即取消）。
    /// </summary>
    [Collection("WpfDispatcher")]
    public class OutputDataViewModelTests
    {
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(20);

        private readonly Mock<ILogService> _logMock = new(MockBehavior.Loose);
        private readonly Mock<ICanServiceManager> _canManagerMock = new(MockBehavior.Loose);
        private readonly IJsonConfigLoader _configLoader = new JsonConfigLoader();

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

        /// <summary>共享夹具生成的 output 配置路径（含 10,000 信号，由 DataPageConfigFixture 生成）。</summary>
        private static string FixtureConfigPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "output.json");

        /// <summary>
        /// 以内嵌读取替身注入共享夹具配置：取消固定路径自动加载后，大配置（10,000 信号，
        /// 用于拉长加载窗口）改由替身供给，保持既有导航竞态断言不变。
        /// </summary>
        private static IJsonConfigLoader CreateFixtureLoader() =>
            new JsonConfigLoader(_ => File.ReadAllText(FixtureConfigPath));

        /// <summary>以内嵌读取替身构造隔离加载器（外部文件仍按真实路径读取）。</summary>
        private static IJsonConfigLoader CreateLoader(string embeddedJson) =>
            new JsonConfigLoader(_ => embeddedJson);

        // ═══════════════════════════════════════════════════════════
        //  P2-5：构造函数参数非空校验（AGENTS 2.4）
        // ═══════════════════════════════════════════════════════════

        [Fact]
        public void Constructor_NullLog_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(null!, _canManagerMock.Object, _configLoader);
            act.Should().Throw<ArgumentNullException>().WithParameterName("log");
        }

        [Fact]
        public void Constructor_NullCanManager_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(_logMock.Object, null!, _configLoader);
            act.Should().Throw<ArgumentNullException>().WithParameterName("canManager");
        }

        [Fact]
        public void Constructor_NullConfigLoader_ThrowsArgumentNullException()
        {
            var act = () => new OutputDataViewModel(_logMock.Object, _canManagerMock.Object, null!);
            act.Should().Throw<ArgumentNullException>().WithParameterName("configLoader");
        }

        private OutputDataViewModel CreateVm()
        {
            _canManagerMock.Reset();
            _canManagerMock.Setup(m => m.IsAvailable).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
            _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            return new OutputDataViewModel(_logMock.Object, _canManagerMock.Object, _configLoader);
        }

        private static OutputDataCardModel CreateCard(
            uint canId = 0x100, int byteIdx = 0, int bitOffset = 0, bool isPwm = false)
        {
            return new OutputDataCardModel
            {
                EnumId = "TEST_01",
                TestCanId = canId,
                TestByteIdx = byteIdx,
                TestBitOffset = bitOffset,
                IsPwm = isPwm,
                TestDataLen = 64,
                IsCanFdFrame = true
            };
        }

        [Fact]
        public void ExecuteCardClick_NegativeTestByteIdx_IgnoresClick_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(byteIdx: -1);

            vm.CardClickCommand.Execute(card);

            card.IsSelected.Should().BeFalse("负 TestByteIdx 必须忽略点击（不翻转）");
            _canManagerMock.Verify(
                m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ExecuteCardClick_TestBitOffsetOutOfRange_IgnoresClick_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(byteIdx: 0, bitOffset: 8); // DIG 位偏移 ≥8 非法

            vm.CardClickCommand.Execute(card);

            card.IsSelected.Should().BeFalse("TestBitOffset=8 必须忽略点击（不得清整字节误伤同字节信号）");
            _canManagerMock.Verify(
                m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ExecuteCardClick_CanMessageConstructionFails_NoStateChange_NoSend()
        {
            var vm = CreateVm();
            var card = CreateCard(canId: 0xFFFFFFFF); // 超出 29 位 → CanMessage 构造抛 ArgumentException

            vm.CardClickCommand.Execute(card);

            // P1-6 ②：构造失败不得产生任何状态变更（翻转发生在构造之后）
            card.IsSelected.Should().BeFalse("构造失败后 IsSelected 不得被翻转");
            card.PwmDutyCycle.Should().Be(0);
            _canManagerMock.Verify(
                m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public void ExecuteCardClick_StandardFrameWithIdAbove0x7FF_IsRejected_NotInferredAsExtended()
        {
            // 本页面无扩展帧开关：一律按标准帧下发，不因 CanId 超过 0x7FF 而自动改成扩展帧。
            // 严格帧模型下，"标准帧 + 非法 ID" 必须在构造边界被拒绝（此前会下发无效标准帧）。
            var vm = CreateVm();
            CanMessage? sent = null;
            _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => sent = msg)
                .ReturnsAsync(true);
            var card = CreateCard(canId: 0x18DA10F1);

            vm.CardClickCommand.Execute(card);

            sent.Should().BeNull("标准帧 ID 超过 0x7FF 不得下发");
            card.IsSelected.Should().BeFalse("构造失败不得产生状态变更");
            _canManagerMock.Verify(
                m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ExecuteCardClick_RapidClicks_OldFailureRollbackDroppedByGenerationGuard()
        {
            // 连点竞态（P1-6 ③）：第一次发送挂起 → 第二次点击成功 → 第一次失败的回滚
            // 必须被代际守卫丢弃（不得把 PWM 占空比改回随机值覆盖新状态）
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int sendCall = 0;
            _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CanSendOptions _, CancellationToken _) =>
                {
                    if (Interlocked.Increment(ref sendCall) == 1)
                        return gate.Task; // 第一次发送挂起
                    return Task.FromResult(true); // 后续发送成功
                });

            var vm = CreateVm();
            var card = CreateCard(byteIdx: 0, isPwm: true);

            // 点击 1：OFF → ON（PwmDutyCycle = 随机值 > 0），发送挂起
            vm.CardClickCommand.Execute(card);
            card.IsSelected.Should().BeTrue();
            int firstDuty = card.PwmDutyCycle;
            firstDuty.Should().BeGreaterThan(0);

            // 点击 2：ON → OFF（PwmDutyCycle = 0），发送成功
            vm.CardClickCommand.Execute(card);
            card.IsSelected.Should().BeFalse();
            card.PwmDutyCycle.Should().Be(0);

            // 放行第一次发送：失败 → 旧回滚被代际守卫丢弃
            gate.SetResult(false);

            // 等待异步链完成（fire-and-forget）
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (sendCall < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            card.IsSelected.Should().BeFalse("旧操作失败不得覆盖最新操作状态");
            card.PwmDutyCycle.Should().Be(0, "旧操作的回滚不得把 PWM 占空比改回随机值（代际守卫）");
        }

        [Fact]
        public async Task ExecuteCardClick_DutyHBridge_OffClearsDirectionBitAndSharedDutyByte()
        {
            // SA5290x 内部 PWM H 桥（2 bit 方向 + 1 字节正/反转共用占空比）：
            // ON 置方向位并写占空比；OFF 必须同时清方向位与共用占空比字节
            var sent = new List<CanMessage>();
            _canManagerMock.Setup(m => m.IsAvailable).Returns(true);
            _canManagerMock.Setup(m => m.GetConnectedChannel()).Returns(0);
            _canManagerMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => { lock (sent) sent.Add(msg); })
                .ReturnsAsync(true);

            var vm = new OutputDataViewModel(_logMock.Object, _canManagerMock.Object, _configLoader);
            var card = CreateCard(byteIdx: 12, bitOffset: 3);
            card.TestDutyByteIdx = 13;

            // 点击 1：OFF → ON
            await DispatcherHelper.InvokeAsync(() => vm.CardClickCommand.Execute(card));
            await WaitUntilAsync(() => { lock (sent) { return sent.Count >= 1; } }, "ON 未在超时内发出测试帧");

            CanMessage onMsg;
            lock (sent) { onMsg = sent[0]; }
            (onMsg.Data.Span[12] & (1 << 3)).Should().NotBe(0, "ON 必须置方向位");
            onMsg.Data.Span[13].Should().BeInRange((byte)1, (byte)100, "ON 必须写入共用占空比");

            // 点击 2：ON → OFF
            await DispatcherHelper.InvokeAsync(() => vm.CardClickCommand.Execute(card));
            await WaitUntilAsync(() => { lock (sent) { return sent.Count >= 2; } }, "OFF 未在超时内发出测试帧");

            CanMessage offMsg;
            lock (sent) { offMsg = sent[1]; }
            (offMsg.Data.Span[12] & (1 << 3)).Should().Be(0, "OFF 必须清方向位");
            offMsg.Data.Span[13].Should().Be(0, "OFF 必须清零正/反转共用的占空比字节");
            card.PwmDutyCycle.Should().Be(0);
        }

        [Fact]
        public void ExecuteCardClick_GetConnectedChannelThrows_DegradesToWarn_NoEscaping()
        {
            var vm = CreateVm();
            _canManagerMock.Setup(m => m.GetConnectedChannel())
                .Throws(new InvalidOperationException("硬件切换中"));

            var card = CreateCard();
            var act = () => vm.CardClickCommand.Execute(card);

            // P1-6 ⑤：竞态窗口捕获——不得逃逸到全局异常处理
            act.Should().NotThrow();
            card.IsSelected.Should().BeFalse("获取通道失败不得翻转状态");
            _canManagerMock.Verify(
                m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        // ──────────── 导航竞态与在途加载取消（P0-12 / P1-2 回归守卫） ────────────

        /// <summary>
        /// P0-12 回归：配置加载在途时导航离开，加载续体不得把观察者注册到已销毁 VM；
        /// 再次进入则以新激活会话正常注册。
        /// </summary>
        [Fact]
        public async Task OutputDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var (canMock, attachCount) = CreateCanMock();
            canMock.Setup(m => m.GetConnectedChannel()).Returns(-1); // 清空输出路径跳过发送
            var vm = new OutputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, CreateFixtureLoader());

            var ctx = CreateContext();
            // 同一 Dispatcher 动作内：先 OnNavigatedTo（加载挂起）后 OnNavigatedFrom——
            // 离开既使激活会话失效（P0-12），也取消在途加载（P1-2），续体随即以取消结束，
            // 因此该断言不依赖"加载是否已完成"（消除取消生效时机的竞态）
            await DispatcherHelper.InvokeAsync(() =>
            {
                vm.OnNavigatedTo(ctx);
                vm.OnNavigatedFrom(ctx);
            });

            await Task.Delay(200); // 留出取消传播 + 续体收尾时间
            attachCount.Value.Should().Be(0, "导航离开后加载完成的续体不得注册观察者（P0-12）");

            // 再次进入：新激活会话 + 新取消源，加载完成并正常注册
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        /// <summary>
        /// P1-2 回归：导航离开必须把 VM 的取消令牌传给配置加载并取消之——
        /// 续体以取消结束，既不写入卡片/测试帧状态（AGENTS §11.3），也不注册观察者（P0-12）。
        /// 用可挂起的加载替身确定性地证明"令牌确实传到了加载器"，不依赖文件读取耗时。
        /// </summary>
        [Fact]
        public async Task OutputDataViewModel_NavigateAway_CancelsInFlightConfigLoad()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            // 挂起的加载：令牌取消时该任务以取消结束，模拟"读文件被取消"
            var loadGate = new TaskCompletionSource<ConfigLoadResult<OutputFrameConfig>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            bool loaderCalled = false;
            var tokenSeen = CancellationToken.None;
            var loaderMock = new Mock<IJsonConfigLoader>(MockBehavior.Loose);
            loaderMock
                .Setup(l => l.AsyncLoad<OutputFrameConfig>(
                    It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, CancellationToken>((_, ct) =>
                {
                    loaderCalled = true;
                    tokenSeen = ct;
                    ct.Register(() => loadGate.TrySetCanceled(ct));
                    return loadGate.Task;
                });

            var vm = new OutputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, loaderMock.Object);
            var ctx = CreateContext();

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(ctx));
            loaderCalled.Should().BeTrue("OnNavigatedTo 必须同步进入配置加载");
            tokenSeen.CanBeCanceled.Should().BeTrue("加载必须收到可取消令牌（P1-2）");

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(ctx));
            tokenSeen.IsCancellationRequested.Should().BeTrue("导航离开必须取消在途配置加载（P1-2 / §11.3）");

            // 排空 Dispatcher 队列：取消续体（async void 边界内的 catch）先于本次空操作执行完毕
            await DispatcherHelper.InvokeAsync(() => { });

            vm.Cards.Should().BeEmpty("已取消的加载不得写入卡片状态（AGENTS §11.3）");
            observer.Should().BeNull("已取消的加载不得注册观察者（P0-12）");
        }

        // ──────────── 右键菜单重载外部配置 ────────────

        /// <summary>内嵌来源替身：单测试帧（0x5F0）+ 单信号。</summary>
        private const string EmbeddedOutputJson =
            "{\"TestFrames\":[{\"TestFrameIndex\":0,\"CanId\":1520,\"CanIdHex\":\"0x5F0\",\"DataLength\":8}]," +
            "\"Frames\":[{\"FrameIndex\":0,\"CanId\":1534,\"CanIdHex\":\"0x5FE\",\"DataLength\":8}]," +
            "\"Signals\":[{\"EnumId\":\"SO_EMB\",\"TestFrameIndex\":0,\"TestByteIdx\":0,\"TestBitOffset\":0," +
            "\"FrameIndex\":0,\"MonitorByteIdx\":0,\"MonitorBitOffset\":0}]}";

        /// <summary>外部来源替身：测试帧改为 0x5F1 + 两信号（用于区分重载后以新映射发出的清空帧）。</summary>
        private const string ExternalOutputJson =
            "{\"TestFrames\":[{\"TestFrameIndex\":0,\"CanId\":1521,\"CanIdHex\":\"0x5F1\",\"DataLength\":8}]," +
            "\"Frames\":[{\"FrameIndex\":0,\"CanId\":1534,\"CanIdHex\":\"0x5FE\",\"DataLength\":8}]," +
            "\"Signals\":[{\"EnumId\":\"SO_EXT_0\",\"TestFrameIndex\":0,\"TestByteIdx\":0,\"TestBitOffset\":0," +
            "\"FrameIndex\":0,\"MonitorByteIdx\":0,\"MonitorBitOffset\":0}," +
            "{\"EnumId\":\"SO_EXT_1\",\"TestFrameIndex\":0,\"TestByteIdx\":1,\"TestBitOffset\":0," +
            "\"FrameIndex\":0,\"MonitorByteIdx\":1,\"MonitorBitOffset\":0}]}";

        /// <summary>判断已发出报文中是否存在指定 ID、且数据（非）全 0 的一帧（发送回调跨线程，须加锁）。</summary>
        private static bool HasSent(List<CanMessage> sent, uint id, bool nonZero)
        {
            lock (sent)
            {
                var matches = sent.Where(m => m.Id == id).ToList();
                return nonZero
                    ? matches.Any(m => m.Data.Span.ToArray().Any(b => b != 0))
                    : matches.Any(m => m.Data.Span.ToArray().All(b => b == 0));
            }
        }

        /// <summary>
        /// 右键选定合法文件后重载：卡片按外部文件重建、旧输出选中态被清空，
        /// 且以**新**测试帧映射发出全 0 清空帧（避免上一份配置期间已下发的 ECU 输出残留）。
        /// </summary>
        [Fact]
        public async Task OutputDataViewModel_ReloadFromValidFile_ClearsOutputsAndSendsZeroClearFrame()
        {
            var sent = new List<CanMessage>();
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.GetConnectedChannel()).Returns(0);
            canMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .Callback<CanMessage, CanSendOptions, CancellationToken>((msg, _, _) => { lock (sent) sent.Add(msg); })
                .ReturnsAsync(true);

            var vm = new OutputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object,
                CreateLoader(EmbeddedOutputJson));

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "默认（内嵌）配置未在超时内加载完成");

            // 点击卡片使输出 ON——以旧测试帧（0x5F0）发出非 0 报文
            await DispatcherHelper.InvokeAsync(() => vm.CardClickCommand.Execute(vm.Cards[0]));
            await WaitUntilAsync(() => HasSent(sent, 0x5F0, nonZero: true), "点击后未在超时内发出非 0 输出帧");

            var tempPath = Path.Combine(Path.GetTempPath(), $"OutputReload_{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(tempPath, ExternalOutputJson, new System.Text.UTF8Encoding(false));

                var reload = await DispatcherHelper.InvokeAsync(() => vm.AsyncReloadConfiguration(tempPath));
                await reload;

                vm.Cards.Should().HaveCount(2, "重载须按外部文件重建卡片（旧卡片已清空）");
                vm.Cards.Should().OnlyContain(c => !c.IsSelected, "重载后旧输出选中态必须被清空");

                await WaitUntilAsync(
                    () => HasSent(sent, 0x5F1, nonZero: false),
                    "重载后未在超时内以新测试帧（0x5F1）发出全 0 清空帧");
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        /// <summary>
        /// 右键选定文件不存在时沿用回退语义：记 Warn 后回退内嵌资源，页面不得被清空。
        /// </summary>
        [Fact]
        public async Task OutputDataViewModel_ReloadFromMissingFile_FallsBackToEmbedded()
        {
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.GetConnectedChannel()).Returns(-1); // 清空输出路径跳过发送
            canMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            var vm = new OutputDataViewModel(logMock.Object, canMock.Object, CreateLoader(EmbeddedOutputJson));

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "默认（内嵌）配置未在超时内加载完成");

            var missingPath = Path.Combine(Path.GetTempPath(), $"OutputMissing_{Guid.NewGuid():N}.json");
            var reload = await DispatcherHelper.InvokeAsync(() => vm.AsyncReloadConfiguration(missingPath));
            await reload;

            vm.Cards.Should().ContainSingle("外部文件不可用时必须回退内嵌资源，不得清空页面");
            vm.Cards[0].EnumId.Should().Be("SO_EMB", "回退命中的是内嵌替身配置");
            logMock.Verify(
                l => l.Warn(
                    It.Is<string>(s => s.IndexOf("外部配置文件不可用", StringComparison.Ordinal) >= 0
                        && s.IndexOf(missingPath, StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "外部文件不可用必须 Warn 并回退内嵌资源");
        }

        // ──────────── 卡片统计徽标计数契约（TotalCardCount / RunningCardCount） ────────────

        /// <summary>构造 Rx 监控帧（内嵌替身配置的监控帧 0x5FE，Byte0.Bit0 对应唯一卡片）。</summary>
        private static CanMessage CreateRxMessage(bool high) =>
            new(0L, 0, 0x5FE,
                high ? new byte[] { 0x01 } : new byte[] { 0x00 },
                CanDirectionType.Rx);

        /// <summary>加载内嵌替身配置并捕获观察者句柄，供直接驱动帧/通道状态回调。</summary>
        private async Task<(OutputDataViewModel Vm, ICanMessageObserver Observer)> CreateLoadedVmAsync()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.GetConnectedChannel()).Returns(0);
            canMock.Setup(m => m.AsyncSend(It.IsAny<CanMessage>(), It.IsAny<CanSendOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            var vm = new OutputDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object,
                CreateLoader(EmbeddedOutputJson));

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "内嵌替身配置未在超时内加载完成");

            observer.Should().NotBeNull("配置加载完成后必须注册观察者，测试依赖该句柄驱动回调");
            return (vm, observer!);
        }

        /// <summary>加载成功即回填总数；运行中数初态为 0。</summary>
        [Fact]
        public async Task OutputDataViewModel_LoadCompleted_TotalCardCountMatchesCards()
        {
            var (vm, _) = await CreateLoadedVmAsync();

            vm.TotalCardCount.Should().Be(vm.Cards.Count, "总数必须与重建后的卡片集合一致");
            vm.TotalCardCount.Should().Be(1);
            vm.RunningCardCount.Should().Be(0, "新加载的卡片不得处于运行中");
        }

        /// <summary>同一状态重复上报不得重复计数；high→low 精确减一。</summary>
        [Fact]
        public async Task OutputDataViewModel_MonitorFrames_TrackRunningCountWithoutDoubleCounting()
        {
            var (vm, observer) = await CreateLoadedVmAsync();

            observer.OnMessageReceived(this, CreateRxMessage(high: true));
            observer.OnMessageReceived(this, CreateRxMessage(high: true)); // 同状态重复帧
            await DispatcherHelper.InvokeAsync(() => { });

            vm.Cards[0].IsRunning.Should().BeTrue("位=1 必须点亮卡片");
            vm.RunningCardCount.Should().Be(1, "同一状态的重复上报不得重复计数");

            observer.OnMessageReceived(this, CreateRxMessage(high: false));
            await DispatcherHelper.InvokeAsync(() => { });

            vm.Cards[0].IsRunning.Should().BeFalse();
            vm.RunningCardCount.Should().Be(0, "位=0 必须精确减一");
        }

        /// <summary>导航离开：全部卡片熄灭且运行中计数归零。</summary>
        [Fact]
        public async Task OutputDataViewModel_NavigateAway_ResetsRunningCountAndCards()
        {
            var (vm, observer) = await CreateLoadedVmAsync();

            observer.OnMessageReceived(this, CreateRxMessage(high: true));
            await DispatcherHelper.InvokeAsync(() => { });
            vm.RunningCardCount.Should().Be(1);

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedFrom(CreateContext()));

            vm.RunningCardCount.Should().Be(0, "失活页面的统计徽标必须归零");
            vm.Cards.Should().OnlyContain(c => !c.IsRunning);
        }

        /// <summary>重载外部配置：总数按新卡片集合回填，运行中数归零（不残留上一份配置的计数）。</summary>
        [Fact]
        public async Task OutputDataViewModel_Reload_RecomputesTotalAndClearsRunning()
        {
            var (vm, observer) = await CreateLoadedVmAsync();

            observer.OnMessageReceived(this, CreateRxMessage(high: true));
            await DispatcherHelper.InvokeAsync(() => { });
            vm.RunningCardCount.Should().Be(1);

            var tempPath = Path.Combine(Path.GetTempPath(), $"OutputReloadCount_{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(tempPath, ExternalOutputJson, new System.Text.UTF8Encoding(false));

                var reload = await DispatcherHelper.InvokeAsync(() => vm.AsyncReloadConfiguration(tempPath));
                await reload;

                vm.TotalCardCount.Should().Be(2, "总数必须随新配置的卡片集合回填");
                vm.RunningCardCount.Should().Be(0, "重载后旧运行态不得残留");
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        /// <summary>断连后迟到的监控帧（排在清空之后执行）不得把运行中计数重新点亮。</summary>
        [Fact]
        public async Task OutputDataViewModel_LateFrameAfterDisconnect_DoesNotReviveRunningCount()
        {
            var (vm, observer) = await CreateLoadedVmAsync();

            observer.OnMessageReceived(this, CreateRxMessage(high: true));
            await DispatcherHelper.InvokeAsync(() => { });
            vm.RunningCardCount.Should().Be(1);

            // 断连回调同步置标志后排队清空；紧随其后的迟到帧回调虽排在清空之后，也必须放弃写入
            observer.OnChannelStatusChanged(this,
                new ChannelStatusInfo(0, ChannelConnectionState.Disconnected));
            observer.OnMessageReceived(this, CreateRxMessage(high: true));
            await DispatcherHelper.InvokeAsync(() => { });

            vm.RunningCardCount.Should().Be(0, "断连后迟到帧不得重亮运行中计数");
            vm.Cards.Should().OnlyContain(c => !c.IsRunning);
        }
    }
}
