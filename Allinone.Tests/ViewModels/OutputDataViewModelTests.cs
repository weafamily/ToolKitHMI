using System;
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
            _canManagerMock.Setup(m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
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
                IsCanFdFrame = false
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
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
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
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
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
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ExecuteCardClick_RapidClicks_OldFailureRollbackDroppedByGenerationGuard()
        {
            // 连点竞态（P1-6 ③）：第一次发送挂起 → 第二次点击成功 → 第一次失败的回滚
            // 必须被代际守卫丢弃（不得把 PWM 占空比改回随机值覆盖新状态）
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int sendCall = 0;
            _canManagerMock.Setup(m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()))
                .Returns((CanMessage _, CancellationToken _) =>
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
                m => m.SendAsync(It.IsAny<CanMessage>(), It.IsAny<CancellationToken>()),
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
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, new JsonConfigLoader());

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
                .Setup(l => l.LoadAsync<OutputFrameConfig>(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, string, CancellationToken>((_, _, ct) =>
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
    }
}
