using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using Prism.Navigation.Regions;
using Allinone.Globals;
using Allinone.Models.Analog;
using Allinone.Services.Can.Abstractions;
using Allinone.Services.Can.Common;
using Allinone.Services.Logging.Abstractions;
using Allinone.Tests.TestInfrastructure;
using Allinone.ViewModels;
using Xunit;

namespace Allinone.Tests.ViewModels
{
    /// <summary>
    /// AnalogDataViewModel 圆环动画异常路径回归测试。
    /// <para>
    /// <c>AsyncAnimateRing</c> 由 <c>TriggerRingAnimationIfNeeded</c> 以 fire-and-forget 方式启动
    /// （<c>_ = AsyncAnimateRing(card)</c>），故其内部异常必须自行分级处理：致命异常上抛，其余记
    /// Debug 后自吞，且 <c>finally</c> 复位 <c>IsRingAnimating</c>——否则动画标志一旦残留为 true，
    /// 该卡片后续所有 AD 值变化都会被 <c>TriggerRingAnimationIfNeeded</c> 永久跳过（动画静默失效）。
    /// </para>
    /// <para>
    /// P0-12 回归：配置加载在途时导航离开，加载续体不得注册观察者到已销毁 VM（ActivationScope 激活会话失效）。
    /// P1-2 回归：配置加载受取消令牌约束（离开即取消），在途续体既不写卡片状态、也不注册观察者。
    /// </para>
    /// </summary>
    [Collection("WpfDispatcher")]
    public class AnalogDataViewModelTests
    {
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

        /// <summary>线程安全计数器（Interlocked 实现，供 Moq Callback 跨线程自增）。</summary>
        private sealed class Counter
        {
            private int _value;
            public int Value => Volatile.Read(ref _value);
            public void Increment() => Interlocked.Increment(ref _value);
        }

        /// <summary>最小 analog.json：单帧（0x7FF）+ 单信号（Byte0）。</summary>
        private const string AnalogJson =
            "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":2047,\"CanIdHex\":\"0x7FF\",\"DataLength\":8}]," +
            "\"Signals\":[{\"EnumId\":\"AIN_TEST\",\"AdcType\":\"MCU\",\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0}]}";

        /// <summary><c>AnalogDataCardModel.IsRingAnimating</c> 为 internal 字段（跨程序集不可见），经反射读取。</summary>
        private static readonly FieldInfo IsRingAnimatingField = typeof(AnalogDataCardModel)
            .GetField("IsRingAnimating", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("未找到 AnalogDataCardModel.IsRingAnimating 字段");

        private static NavigationContext CreateContext() =>
            new(new Mock<IRegionNavigationService>().Object, new Uri("test", UriKind.Relative));

        /// <summary>带超时的条件轮询（OnNavigatedTo 为 async void，禁止用固定 Task.Delay 断言时序）。</summary>
        private static async Task WaitUntilAsync(Func<bool> condition, string failMessage)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.Elapsed > WaitTimeout)
                    throw new TimeoutException(failMessage);
                await Task.Delay(20);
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

        /// <summary>共享夹具生成的 analog 配置路径（含 10,000 信号，由 DataPageConfigFixture 生成）。</summary>
        private static string FixtureConfigPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Files", "analog.json");

        /// <summary>
        /// 以内嵌读取替身注入共享夹具配置：取消固定路径自动加载后，大配置（10,000 信号，
        /// 用于拉长加载窗口）改由替身供给，保持既有导航竞态断言不变。
        /// </summary>
        private static IJsonConfigLoader CreateFixtureLoader() =>
            new JsonConfigLoader(_ => File.ReadAllText(FixtureConfigPath));

        /// <summary>
        /// 隔离配置来源：由内嵌读取替身返回内存中的最小配置——不污染测试输出目录、不受共享夹具影响。
        /// </summary>
        private static IJsonConfigLoader CreateIsolatedLoader() =>
            new JsonConfigLoader(_ => AnalogJson);

        /// <summary>注入 Rx 报文并等待 UiDispatcher 投递的 UI 更新回调执行完毕（同优先级 FIFO）。</summary>
        private static async Task InjectRxAsync(ICanMessageObserver observer, byte adValue)
        {
            observer.OnMessageReceived(null!, new CanMessage(
                timestampUs: 0,
                channel: 0,
                id: 0x7FF,
                data: new byte[] { adValue, 0, 0, 0, 0, 0, 0, 0 },
                direction: CanDirectionType.Rx));

            await DispatcherHelper.InvokeAsync(() => { });
        }

        private static bool ReadIsRingAnimating(AnalogDataCardModel card) =>
            (bool)IsRingAnimatingField.GetValue(card)!;

        /// <summary>
        /// 回归守卫：动画期间发生非致命异常（以 PropertyChanged 订阅方抛出模拟 UI 绑定/渲染异常）时，
        /// 异常必须被分级自吞并记 Debug，且 <c>finally</c> 复位 <c>IsRingAnimating</c>，
        /// 使后续 AD 值变化仍能正常触发动画。
        /// </summary>
        [Fact]
        public async Task AsyncAnimateRing_SubscriberThrows_LogsDebugAndResetsIsRingAnimating()
        {
            // Arrange：加载单信号配置并注册观察者
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            var vm = new AnalogDataViewModel(logMock.Object, canMock.Object, CreateIsolatedLoader());
            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            // 等观察者注册而非只等卡片数：卡片填充与注册在同一续体内，仅看 Count 会在注册前提前返回
            await WaitUntilAsync(() => observer != null, "配置加载完成后未在超时内注册 CAN 观察者");
            vm.Cards.Should().HaveCount(1, "配置未在超时内加载完成");
            observer.Should().NotBeNull("加载完成后应注册 CAN 观察者");

            var card = vm.Cards[0];

            // 首帧仅建立 PreviousAdValue（old < 0 不触发动画）
            await InjectRxAsync(observer!, 10);
            await WaitUntilAsync(() => card.AdValue == "10", "首帧未在超时内刷新");

            bool subscriberFired = false;
            card.PropertyChanged += (_, e) =>
            {
                // 仅在动画首帧写入的属性上抛出：该写入位于 AsyncAnimateRing 的 try 块内
                if (e.PropertyName == nameof(AnalogDataCardModel.RingOpacity))
                {
                    subscriberFired = true;
                    throw new InvalidOperationException("模拟订阅方异常");
                }
            };

            // Act：10 → 20 为十位变化，经报文回调触发圆环动画（异常在动画首帧抛出并中断动画）
            await InjectRxAsync(observer!, 20);

            // Assert
            subscriberFired.Should().BeTrue("异常须发生在 AsyncAnimateRing 已进入动画之后，否则未覆盖目标路径");
            ReadIsRingAnimating(card).Should().BeFalse(
                "异常被自吞后 finally 必须复位 IsRingAnimating，否则该卡片后续动画被永久跳过");
            logMock.Verify(
                l => l.Debug(
                    It.Is<string>(s => s.IndexOf("圆环动画异常中断", StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "非致命异常须记 Debug 后自吞（不得逃逸为 UnobservedTaskException）");
        }

        // ──────────── 导航竞态与在途加载取消（P0-12 / P1-2 回归守卫） ────────────

        /// <summary>
        /// P0-12 回归：配置加载在途时导航离开，加载续体不得把观察者注册到已销毁 VM；
        /// 再次进入则以新激活会话正常注册。
        /// </summary>
        [Fact]
        public async Task AnalogDataViewModel_NavigateAwayDuringConfigLoad_ObserverNotRegistered()
        {
            var (canMock, attachCount) = CreateCanMock();
            var vm = new AnalogDataViewModel(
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
            // 加载前移除搜索过滤器：避免 CollectionView 过滤导致 Cards.Add 二次方级慢
            await DispatcherHelper.InvokeAsync(() =>
            {
                if (vm.CardsView != null) vm.CardsView.Filter = null;
                vm.OnNavigatedTo(ctx);
            });
            await WaitUntilAsync(() => attachCount.Value >= 1, "再次进入后观察者未在超时内注册");
            await Task.Delay(200);
            attachCount.Value.Should().Be(1);
        }

        /// <summary>
        /// P1-2 回归：导航离开必须把 VM 的取消令牌传给配置加载并取消之——
        /// 续体以取消结束，既不写入卡片状态（AGENTS §11.3），也不注册观察者（P0-12）。
        /// 用可挂起的加载替身确定性地证明"令牌确实传到了加载器"，不依赖文件读取耗时。
        /// </summary>
        [Fact]
        public async Task AnalogDataViewModel_NavigateAway_CancelsInFlightConfigLoad()
        {
            ICanMessageObserver? observer = null;
            var canMock = new Mock<ICanServiceManager>(MockBehavior.Loose);
            canMock.SetupGet(m => m.IsAvailable).Returns(true);
            canMock.Setup(m => m.AttachObserver(It.IsAny<ICanMessageObserver>()))
                .Callback<ICanMessageObserver>(o => observer = o);

            // 挂起的加载：令牌取消时该任务以取消结束，模拟"读文件被取消"
            var loadGate = new TaskCompletionSource<ConfigLoadResult<AnalogFrameConfig>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            bool loaderCalled = false;
            var tokenSeen = CancellationToken.None;
            var loaderMock = new Mock<IJsonConfigLoader>(MockBehavior.Loose);
            loaderMock
                .Setup(l => l.AsyncLoad<AnalogFrameConfig>(
                    It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns<string, CancellationToken>((_, ct) =>
                {
                    loaderCalled = true;
                    tokenSeen = ct;
                    ct.Register(() => loadGate.TrySetCanceled(ct));
                    return loadGate.Task;
                });

            var vm = new AnalogDataViewModel(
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

        /// <summary>外部配置替身：同帧（0x7FF）下两信号，用于验证重载后卡片按文件重建。</summary>
        private const string ExternalAnalogJson =
            "{\"Frames\":[{\"FrameIndex\":0,\"CanId\":2047,\"CanIdHex\":\"0x7FF\",\"DataLength\":8}]," +
            "\"Signals\":[{\"EnumId\":\"AIN_ALPHA\",\"AdcType\":\"MCU\",\"FrameIndex\":0,\"ByteIdx\":0,\"BitOffset\":0}," +
            "{\"EnumId\":\"AIN_BETA\",\"AdcType\":\"MCU\",\"FrameIndex\":0,\"ByteIdx\":1,\"BitOffset\":0}]}";

        /// <summary>
        /// 右键选定合法文件后重载：卡片按外部文件重建（旧卡片清空）、观察者不重复注册，
        /// 且页特异性收尾保证「重载后搜索过滤仍生效」（核心重建过滤视图）。
        /// </summary>
        [Fact]
        public async Task AnalogDataViewModel_ReloadFromValidFile_RebuildsCardsAndKeepsSearchFilter()
        {
            var (canMock, attachCount) = CreateCanMock();
            var vm = new AnalogDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object, canMock.Object, CreateIsolatedLoader());

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "默认（内嵌）配置未在超时内加载完成");

            var tempPath = Path.Combine(Path.GetTempPath(), $"AnalogReload_{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(tempPath, ExternalAnalogJson, new System.Text.UTF8Encoding(false));

                var reload = await DispatcherHelper.InvokeAsync(() => vm.AsyncReloadConfiguration(tempPath));
                await reload;

                vm.Cards.Should().HaveCount(2, "重载须按外部文件重建卡片（旧卡片已清空）");
                vm.Cards.Select(c => c.Title).Should().BeEquivalentTo(new[] { "AIN_ALPHA", "AIN_BETA" });
                attachCount.Value.Should().Be(1, "重载不得重复注册 CAN 观察者");

                // 搜索过滤在重载后仍须生效（过滤视图由共享核心重建）
                var filtered = await DispatcherHelper.InvokeAsync(() =>
                {
                    vm.SearchText = "ALPHA";
                    return vm.CardsView.Cast<AnalogDataCardModel>().Select(c => c.Title).ToList();
                });
                filtered.Should().ContainSingle("重载后搜索过滤仍须生效").Which.Should().Be("AIN_ALPHA");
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
        public async Task AnalogDataViewModel_ReloadFromMissingFile_FallsBackToEmbedded()
        {
            var logMock = new Mock<ILogService>(MockBehavior.Loose);
            var (canMock, _) = CreateCanMock();
            var vm = new AnalogDataViewModel(logMock.Object, canMock.Object, CreateIsolatedLoader());

            await DispatcherHelper.InvokeAsync(() => vm.OnNavigatedTo(CreateContext()));
            await WaitUntilAsync(() => vm.Cards.Count == 1, "默认（内嵌）配置未在超时内加载完成");

            var missingPath = Path.Combine(Path.GetTempPath(), $"AnalogMissing_{Guid.NewGuid():N}.json");
            var reload = await DispatcherHelper.InvokeAsync(() => vm.AsyncReloadConfiguration(missingPath));
            await reload;

            vm.Cards.Should().ContainSingle("外部文件不可用时必须回退内嵌资源，不得清空页面");
            vm.Cards[0].Title.Should().Be("AIN_TEST", "回退命中的是内嵌替身配置");
            logMock.Verify(
                l => l.Warn(
                    It.Is<string>(s => s.IndexOf("外部配置文件不可用", StringComparison.Ordinal) >= 0
                        && s.IndexOf(missingPath, StringComparison.Ordinal) >= 0),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()),
                Times.Once,
                "外部文件不可用必须 Warn 并回退内嵌资源");
        }

        /// <summary>空白路径属于编程错误：必须抛 <see cref="ArgumentNullException"/>，不得静默走内嵌加载。</summary>
        [Fact]
        public async Task AnalogDataViewModel_ReloadWithBlankPath_ThrowsArgumentNullException()
        {
            var vm = new AnalogDataViewModel(
                new Mock<ILogService>(MockBehavior.Loose).Object,
                new Mock<ICanServiceManager>(MockBehavior.Loose).Object,
                CreateIsolatedLoader());

            Func<Task> act = () => vm.AsyncReloadConfiguration("   ");

            var exception = await act.Should().ThrowAsync<ArgumentNullException>();
            exception.Which.ParamName.Should().Be("filePath");
        }
    }
}